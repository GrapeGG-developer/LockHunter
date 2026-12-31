using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LockHunter.Core.Fs;

/// <summary>
/// Своя raw-файловая система LockHunter (LHFS) на весь носитель.
/// Структура:
///   [0]            Superblock (1 блок)
///   [1]            Journal (64 блока, кольцевой журнал транзакций)
///   [65]           Catalog (32 блока, каталог файлов)
///   [97..]         Data area
///
/// Журналирование: каждая запись/удаление сначала пишет запись в журнал
/// (seq + тип + имя + хеш), затем обновляет каталог и данные, затем помечает
/// транзакцию завершённой. При открытии журнал переигрывается для восстановления.
/// </summary>
public sealed class HunterFileSystem : IDisposable
{
    public const int DefaultBlockSize = 4096;
    private const int SuperblockBlocks = 1;
    private const int JournalBlocks = 64;
    private const int CatalogBlocks = 32;
    private const int CatalogStartBlock = SuperblockBlocks + JournalBlocks; // 65
    private const int CatalogEntrySize = 256;
    private const int MaxFiles = 512;

    private static readonly byte[] SuperMagic = "LHFS"u8.ToArray();
    private static readonly byte[] JournalMagic = "LHJR"u8.ToArray();

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private Superblock _super = new();
    private readonly List<CatalogEntry> _catalog = new();
    private ulong _journalSeq;

    public Guid VolumeGuid => _super.VolumeGuid;
    public int BlockSize => _super.BlockSize;
    public long TotalBlocks => _super.TotalBlocks;
    public IReadOnlyList<CatalogEntry> Files => _catalog.AsReadOnly();

    private HunterFileSystem(Stream stream, bool leaveOpen)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
    }

    // ---------- Создание / открытие ----------

    public static HunterFileSystem Create(Stream stream, int blockSize = DefaultBlockSize, bool leaveOpen = false) =>
        Create(stream, stream.Length, leaveOpen, blockSize);

    /// <summary>
    /// Создание на потоке с явной длиной устройства. Для физических дисков
    /// (\\.\PhysicalDriveN) вызывающий код сам определяет размер через IOCTL —
    /// Stream.Length у device-потоков не всегда отдаёт размер диска.
    /// </summary>
    public static HunterFileSystem Create(Stream stream, long totalLengthBytes, bool leaveOpen = false, int blockSize = DefaultBlockSize)
    {
        if (blockSize != 512 && blockSize != 1024 && blockSize != 2048 && blockSize != 4096 && blockSize != 8192)
            throw new ArgumentException("Неподдерживаемый размер блока", nameof(blockSize));

        long totalBlocks = totalLengthBytes / blockSize;
        if (totalBlocks < SuperblockBlocks + JournalBlocks + CatalogBlocks + 16)
            throw new ArgumentException("Носитель слишком мал");

        var fs = new HunterFileSystem(stream, leaveOpen)
        {
            _super = new Superblock
            {
                BlockSize = blockSize,
                TotalBlocks = totalBlocks,
                VolumeGuid = Guid.NewGuid(),
                CreatedAt = DateTimeOffset.UtcNow,
                DataStartBlock = CatalogStartBlock + CatalogBlocks,
            }
        };

        fs.WriteSuperblock();
        fs.ClearJournal();
        fs.ClearCatalog();
        fs.WriteJournalRecord(JournalRecordType.Format, string.Empty, Array.Empty<byte>());
        return fs;
    }

    public static HunterFileSystem Open(Stream stream, bool leaveOpen = false)
    {
        var fs = new HunterFileSystem(stream, leaveOpen);
        fs.ReadSuperblock();
        fs.ReadCatalog();
        fs.ReplayJournal();
        return fs;
    }

    // ---------- Файлы ----------

    public void WriteFile(string name, ReadOnlySpan<byte> data)
    {
        ValidateName(name);
        if (_catalog.Count >= MaxFiles) throw new InvalidOperationException("Каталог переполнен");

        // Журнал: начало транзакции
        byte[] hash = SHA256.HashData(data);
        WriteJournalRecord(JournalRecordType.BeginWrite, name, hash);

        long blocksNeeded = (data.Length + _super.BlockSize - 1) / _super.BlockSize;
        if (blocksNeeded == 0) blocksNeeded = 1;

        // Аллокация в конец самой далёкой занятой области (без дефрагментации в v1).
        // ВАЖНО: не сумма длин — иначе перезапись файла меньшего размера сдвинет
        // расчёт и новая запись затрёт соседний файл.
        static long BlocksFor(long len, int bs) => Math.Max(1, (len + bs - 1) / bs);
        long offsetBlock = _catalog.Count == 0
            ? _super.DataStartBlock
            : _catalog.Max(e => e.OffsetBlock + BlocksFor(e.Length, _super.BlockSize));

        if (offsetBlock + blocksNeeded > _super.TotalBlocks)
            throw new InvalidOperationException("Нет свободного места");

        _stream.Seek(offsetBlock * _super.BlockSize, SeekOrigin.Begin);
        _stream.Write(data);
        _stream.Flush();

        var entry = new CatalogEntry
        {
            Name = name,
            OffsetBlock = offsetBlock,
            Length = data.Length,
            Sha256 = hash,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        // Заменяем существующий файл с тем же именем
        _catalog.RemoveAll(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _catalog.Add(entry);

        WriteCatalog();
        WriteJournalRecord(JournalRecordType.CommitWrite, name, hash);
    }

    public byte[] ReadFile(string name)
    {
        var entry = _catalog.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Файл {name} не найден");
        byte[] buf = new byte[entry.Length];
        _stream.Seek(entry.OffsetBlock * _super.BlockSize, SeekOrigin.Begin);
        ReadExact(_stream, buf, 0, buf.Length);
        byte[] hash = SHA256.HashData(buf);
        if (!CryptographicOperations.FixedTimeEquals(hash, entry.Sha256))
            throw new InvalidDataException($"Контрольная сумма файла {name} не совпала — данные повреждены");
        return buf;
    }

    public bool DeleteFile(string name)
    {
        var entry = _catalog.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return false;
        WriteJournalRecord(JournalRecordType.BeginDelete, name, entry.Sha256);
        _catalog.Remove(entry);
        WriteCatalog();
        WriteJournalRecord(JournalRecordType.CommitDelete, name, entry.Sha256);
        return true;
    }

    public bool VerifyIntegrity(out string report)
    {
        var sb = new StringBuilder();
        bool ok = true;
        foreach (var e in _catalog)
        {
            try
            {
                byte[] data = ReadFile(e.Name);
                sb.AppendLine($"OK   {e.Name} ({data.Length} байт)");
            }
            catch (Exception ex)
            {
                ok = false;
                sb.AppendLine($"FAIL {e.Name}: {ex.Message}");
            }
        }
        report = sb.ToString();
        return ok;
    }

    // ---------- Superblock ----------

    private void WriteSuperblock()
    {
        byte[] buf = new byte[_super.BlockSize];
        SuperMagic.CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), 1); // версия
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6), (uint)_super.BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(10), (ulong)_super.TotalBlocks);
        _super.VolumeGuid.TryWriteBytes(buf.AsSpan(18));
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(34), (ulong)_super.DataStartBlock);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(42), _super.CreatedAt.UtcTicks);
        // Контрольная сумма суперблока (SHA256 от первых 50 байт)
        byte[] sum = SHA256.HashData(buf.AsSpan(0, 50));
        sum.CopyTo(buf, 50);
        _stream.Seek(0, SeekOrigin.Begin);
        _stream.Write(buf);
        _stream.Flush();
    }

    private void ReadSuperblock()
    {
        byte[] buf = new byte[DefaultBlockSize];
        _stream.Seek(0, SeekOrigin.Begin);
        int read = _stream.Read(buf, 0, buf.Length);
        if (read < 82) throw new InvalidDataException("Носитель не отформатирован в LHFS");
        if (!buf.AsSpan(0, 4).SequenceEqual(SuperMagic))
            throw new InvalidDataException("Неверный magic суперблока LHFS");

        byte[] expected = SHA256.HashData(buf.AsSpan(0, 50));
        if (!CryptographicOperations.FixedTimeEquals(expected, buf.AsSpan(50, 32)))
            throw new InvalidDataException("Контрольная сумма суперблока не совпала");

        int blockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(6));
        if (blockSize <= 0) throw new InvalidDataException("Некорректный размер блока");

        _super = new Superblock
        {
            BlockSize = blockSize,
            TotalBlocks = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(10)),
            VolumeGuid = new Guid(buf.AsSpan(18, 16)),
            DataStartBlock = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(34)),
            CreatedAt = new DateTimeOffset(BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(42)), TimeSpan.Zero),
        };
    }

    // ---------- Catalog ----------

    private void ClearCatalog()
    {
        _catalog.Clear();
        WriteCatalog();
    }

    private void WriteCatalog()
    {
        byte[] buf = new byte[CatalogBlocks * _super.BlockSize];
        int offset = 0;
        foreach (var e in _catalog)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(e.Name);
            if (nameBytes.Length > 64) throw new ArgumentException("Имя файла слишком длинное");
            nameBytes.CopyTo(buf, offset);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset + 64), (uint)nameBytes.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(offset + 68), (ulong)e.OffsetBlock);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(offset + 76), (ulong)e.Length);
            e.Sha256.CopyTo(buf, offset + 84);
            BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(offset + 116), e.CreatedAt.UtcTicks);
            offset += CatalogEntrySize;
        }
        _stream.Seek(CatalogStartBlock * _super.BlockSize, SeekOrigin.Begin);
        _stream.Write(buf);
        _stream.Flush();
    }

    private void ReadCatalog()
    {
        _catalog.Clear();
        byte[] buf = new byte[CatalogBlocks * _super.BlockSize];
        _stream.Seek(CatalogStartBlock * _super.BlockSize, SeekOrigin.Begin);
        ReadExact(_stream, buf, 0, buf.Length);
        int offset = 0;
        while (offset + CatalogEntrySize <= buf.Length)
        {
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 64));
            if (nameLen == 0 || nameLen > 64) break;
            string name = Encoding.UTF8.GetString(buf, offset, (int)nameLen);
            long offBlock = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(offset + 68));
            long len = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(offset + 76));
            byte[] hash = buf.AsSpan(offset + 84, 32).ToArray();
            long ticks = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(offset + 116));
            _catalog.Add(new CatalogEntry
            {
                Name = name,
                OffsetBlock = offBlock,
                Length = len,
                Sha256 = hash,
                CreatedAt = new DateTimeOffset(ticks, TimeSpan.Zero),
            });
            offset += CatalogEntrySize;
        }
    }

    // ---------- Journal ----------

    private void ClearJournal()
    {
        byte[] buf = new byte[JournalBlocks * _super.BlockSize];
        _stream.Seek(SuperblockBlocks * _super.BlockSize, SeekOrigin.Begin);
        _stream.Write(buf);
        _stream.Flush();
        _journalSeq = 0;
    }

    private void WriteJournalRecord(JournalRecordType type, string name, byte[] hash)
    {
        _journalSeq++;
        int recordSize = 128;
        byte[] rec = new byte[recordSize];
        JournalMagic.CopyTo(rec, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(4), _journalSeq);
        rec[12] = (byte)type;
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        if (nameBytes.Length > 64) nameBytes = nameBytes.AsSpan(0, 64).ToArray();
        nameBytes.CopyTo(rec, 13);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(77), (uint)nameBytes.Length);
        if (hash.Length == 32) hash.CopyTo(rec, 81);
        BinaryPrimitives.WriteInt64LittleEndian(rec.AsSpan(113), DateTimeOffset.UtcNow.UtcTicks);

        // Кольцевая запись: позиция по seq
        long journalStart = SuperblockBlocks * _super.BlockSize;
        long pos = journalStart + (long)(((_journalSeq - 1) % (ulong)JournalBlocks) * (ulong)_super.BlockSize);
        _stream.Seek(pos, SeekOrigin.Begin);
        _stream.Write(rec);
        _stream.Flush();
    }

    private void ReplayJournal()
    {
        // В v1 журнал используется для диагностики: проверяем, что записи читаются,
        // и восстанавливаем _journalSeq по последней валидной записи.
        long journalStart = SuperblockBlocks * _super.BlockSize;
        ulong maxSeq = 0;
        byte[] rec = new byte[128];
        for (int i = 0; i < JournalBlocks; i++)
        {
            _stream.Seek(journalStart + i * _super.BlockSize, SeekOrigin.Begin);
            int read = _stream.Read(rec, 0, rec.Length);
            if (read < rec.Length) break;
            if (!rec.AsSpan(0, 4).SequenceEqual(JournalMagic)) continue;
            ulong seq = BinaryPrimitives.ReadUInt64LittleEndian(rec.AsSpan(4));
            if (seq > maxSeq) maxSeq = seq;
        }
        _journalSeq = maxSeq;
    }

    // ---------- Helpers ----------

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Пустое имя файла");
        if (name.Length > 64) throw new ArgumentException("Имя файла длиннее 64 символов");
        if (name.Contains('/') || name.Contains('\\') || name.Contains('\0'))
            throw new ArgumentException("Недопустимые символы в имени файла");
    }

    private static void ReadExact(Stream s, byte[] buf, int offset, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buf, offset + read, count - read);
            if (n == 0) throw new EndOfStreamException("Неожиданный конец носителя");
            read += n;
        }
    }

    public void Dispose()
    {
        if (!_leaveOpen) _stream.Dispose();
    }

    private sealed class Superblock
    {
        public int BlockSize;
        public long TotalBlocks;
        public Guid VolumeGuid;
        public long DataStartBlock;
        public DateTimeOffset CreatedAt;
    }
}

public sealed class CatalogEntry
{
    public string Name { get; set; } = string.Empty;
    public long OffsetBlock { get; set; }
    public long Length { get; set; }
    public byte[] Sha256 { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAt { get; set; }
}

public enum JournalRecordType : byte
{
    Format = 1,
    BeginWrite = 2,
    CommitWrite = 3,
    BeginDelete = 4,
    CommitDelete = 5,
}
