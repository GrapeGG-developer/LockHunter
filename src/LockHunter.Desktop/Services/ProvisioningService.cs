using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LockHunter.Core.Format;
using LockHunter.Core.Fs;
using Microsoft.Win32.SafeHandles;

namespace LockHunter.Desktop.Services;

public sealed record KeyDetectedInfo(string DriveLetter, Guid VolumeGuid, string Fingerprint);

public sealed record ProvisionResult(Guid VolumeGuid, Guid KeyId, string Fingerprint, string DriveLetter);

/// <summary>
/// Прошивка USB-ключа и чтение LHFS напрямую с физического диска (\\.\PhysicalDriveN),
/// минуя файловую систему тома: открытие тома \\.\X: с записью на ряде систем отдавало
/// ERROR_INVALID_PARAMETER («Параметр задан неверно. : '\D:'», v1.2.0.3 и раньше).
/// Номер диска уточняется через IOCTL_STORAGE_GET_DEVICE_NUMBER, размер — через
/// IOCTL_DISK_GET_LENGTH_INFO, перед записью том блокируется и размонтируется,
/// а его handle удерживается до конца записи. Требует прав администратора.
/// </summary>
public static class ProvisioningService
{
    public const string HunterFileName = "LOCK.HUNTER";

    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D108;
    private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x000700E4;
    private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;
    private const uint FSCTL_LOCK_VOLUME = 0x90018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x90020;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, uint nInBufferSize,
        byte[] lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    public static IReadOnlyList<DriveInfo> GetRemovableDrives()
    {
        var list = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Removable && d.IsReady) list.Add(d); }
            catch { /* пустой картридер/отвалившийся носитель не должен ронять список */ }
        }
        return list.OrderBy(d => d.Name).ToList();
    }

    /// <summary>
    /// Одна кнопка: форматнуть носитель целиком в LHFS и записать LOCK.HUNTER.
    /// ВНИМАНИЕ: уничтожает все данные на носителе.
    /// </summary>
    public static ProvisionResult Provision(string driveLetter, string deviceName)
    {
        driveLetter = SanitizeLetter(driveLetter);
        var drive = new DriveInfo(driveLetter + ":\\");
        if (drive.DriveType != DriveType.Removable)
            throw new InvalidOperationException("Выбран не съёмный носитель. Прошивка разрешена только для USB-флешек.");

        string systemLetter = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\').TrimEnd(':');
        if (driveLetter.Equals(systemLetter, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя форматировать системный диск!");

        var key = new HunterKey { DeviceName = deviceName, AppVersion = "1214" };

        string volumePath = $@"\\.\{driveLetter}:";
        // КРИТИЧНО: номер физического диска определяем ДО блокировки тома.
        // После FSCTL_LOCK_VOLUME + DISMOUNT том заново открыть нельзя (Access denied) —
        // v1.2.0.4 именно так падал с 80070005 на \\.{letter}:, хотя запущен был от администратора.
        string? physicalPath = TryGetPhysicalDrivePath(volumePath);

        FileStream stream;
        FileStream? volumeLock = null;
        bool lockIsStreamItself = false;
        string usedPath = volumePath;
        if (physicalPath != null)
        {
            try
            {
                // Сначала открываем физический диск, затем блокируем/размонтируем том и держим его handle до конца записи.
                stream = OpenDevicePath(physicalPath, driveLetter, write: true);
                usedPath = physicalPath;
                volumeLock = TryLockAndDismountVolume(driveLetter);
            }
            catch (Exception ex) when (ex is InvalidOperationException)
            {
                // v1210: физический диск открыть не удалось (напр. ERROR_INVALID_PARAMETER на \.\PhysicalDriveN
                // у отдельных USB-контроллеров) — пробуем том: открываем ДО блокировки и блокируем тем же handle.
                stream = OpenDevicePath(volumePath, driveLetter, write: true);
                lockIsStreamItself = TryLockOnHandle(stream);
            }
        }
        else
        {
            // Фолбэк: открываем том ДО блокировки и блокируем через тот же самый handle.
            stream = OpenDevicePath(volumePath, driveLetter, write: true);
            lockIsStreamItself = TryLockOnHandle(stream);
        }

        string stage = "определение размера носителя";
        try
        {
            long length = TryGetDeviceLength(stream) ?? throw new InvalidOperationException(
                $"Не удалось определить размер носителя {driveLetter}: ({usedPath}). Закройте окна Проводника для этого диска и попробуйте ещё раз.");

            stage = "запись LHFS (суперблок и LOCK.HUNTER)";
            using (var fs = HunterFileSystem.Create(stream, length, leaveOpen: true))
            {
                key.VolumeGuid = fs.VolumeGuid;
                byte[] hunter = HunterFormat.Create(key);
                fs.WriteFile(HunterFileName, hunter);
                stream.Flush();
                return new ProvisionResult(fs.VolumeGuid, key.KeyId,
                    HunterFormat.GetPublicKeyFingerprint(hunter) ?? string.Empty, driveLetter);
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Сбой на этапе «{stage}» ({usedPath}): {ex.Message}", ex);
        }
        finally
        {
            stream.Dispose();
            if (!lockIsStreamItself) volumeLock?.Dispose();
        }
    }

    /// <summary>
    /// Сброс носителя в обычную флешку (v1210): основной путь — DiskPart (clean + раздел + EXFAT),
    /// который работает и с «сырым» LHFS-диском без буквы/тома Windows; фолбэк — format.com по букве.
    /// В ошибки пробрасываем вывод утилит, а не только код выхода (прежний «format.com код 4» ни о чём не говорил).
    /// </summary>
    public static void ResetToNormal(string driveLetter)
    {
        driveLetter = SanitizeLetter(driveLetter);
        var drive = new DriveInfo(driveLetter + ":\\");
        if (drive.DriveType != DriveType.Removable)
            throw new InvalidOperationException("Выбран не съёмный носитель.");
        string systemLetter = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\').TrimEnd(':');
        if (driveLetter.Equals(systemLetter, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя форматировать системный диск!");

        var errors = new List<string>();

        // --- основной путь: DiskPart по номеру физического диска ---
        string volumePath = $@"\\.{driveLetter}:";
        string? physicalPath = TryGetPhysicalDrivePath(volumePath);
        string? diskNumber = TrailingDigits(physicalPath);
        if (diskNumber != null && int.TryParse(diskNumber, out int diskN) && diskN < 1000)
        {
            string script = Path.Combine(Path.GetTempPath(), $"lh-reset-{Guid.NewGuid():N}.txt");
            try
            {
                File.WriteAllText(script, string.Join(Environment.NewLine, new[]
                {
                    $"select disk {diskN}",
                    "clean",
                    "create partition primary",
                    "format fs=exfat quick label=LOCKHUNTER",
                    "assign",
                    "exit",
                    "",
                }));
                var (code, output) = RunTool("diskpart.exe", "/s \"" + script + "\"", 180_000);
                if (code == 0) return;
                errors.Add($"diskpart (PhysicalDrive{diskN}): код {code}, вывод: {Tail(output)}");
            }
            catch (Exception ex) { errors.Add($"diskpart: {ex.Message}"); }
            finally { try { File.Delete(script); } catch { } }
        }
        else
        {
            errors.Add("не удалось определить номер физического диска для DiskPart");
        }

        // --- фолбэк: format.com по букве тома ---
        try
        {
            var (code, output) = RunTool("format.com", $"{driveLetter}: /FS:EXFAT /Q /Y", 180_000);
            if (code == 0) return;
            errors.Add($"format.com: код {code}, вывод: {Tail(output)}");
        }
        catch (Exception ex) { errors.Add($"format.com: {ex.Message}"); }

        throw new InvalidOperationException(
            "Не удалось сбросить флешку в обычную. " + string.Join(" | ", errors) +
            " Закройте окна Проводника для этого диска и попробуйте ещё раз.");
    }

    /// <summary>Хвост вывода утилиты для текста ошибки (последние ~500 символов).</summary>
    private static string Tail(string text) =>
        text.Length <= 500 ? text : "…" + text[^500..];

    private static string? TrailingDigits(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        int i = path.Length;
        while (i > 0 && char.IsDigit(path[i - 1])) i--;
        return i < path.Length ? path[i..] : null;
    }

    /// <summary>Запустить консольную утилиту, собрать вывод, дождаться с таймаутом.</summary>
    private static (int ExitCode, string Output) RunTool(string exe, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить {exe}");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{exe} не завершился за {timeoutMs / 1000} сек.");
        }
        string output = "";
        try { output = (outTask.Result + Environment.NewLine + errTask.Result).Trim(); } catch { }
        return (proc.ExitCode, output);
    }

    /// <summary>
    /// Попытаться прочитать ключ с носителя (физический диск, фолбэк — том). null = не наш носитель / нет доступа / чужая подпись.
    /// expectedFingerprint: если задан конфигом, чужой (хоть и валидный) ключ не засчитывается.
    /// </summary>
    public static KeyDetectedInfo? TryReadKeyInfo(string driveLetter, string? expectedFingerprint)
    {
        string letter;
        try { letter = SanitizeLetter(driveLetter); }
        catch { return null; }

        try
        {
            using var stream = OpenRawDevice(letter, write: false);
            using var fs = HunterFileSystem.Open(stream, leaveOpen: true);

            if (!fs.Files.Any(f => f.Name.Equals(HunterFileName, StringComparison.OrdinalIgnoreCase)))
                return null;

            byte[] hunter = fs.ReadFile(HunterFileName);
            if (!HunterFormat.VerifySignatureOnly(hunter))
                return null;

            string? fp = HunterFormat.GetPublicKeyFingerprint(hunter);
            if (fp == null) return null;
            if (!string.IsNullOrEmpty(expectedFingerprint) &&
                !fp.Equals(expectedFingerprint, StringComparison.OrdinalIgnoreCase))
                return null;

            return new KeyDetectedInfo(letter, fs.VolumeGuid, fp);
        }
        catch
        {
            // Не LHFS, нет прав, носитель занят — для вотчера это просто "не ключ".
            return null;
        }
    }

    // ================= доступ к сырому устройству =================

    private static string SanitizeLetter(string? s)
    {
        string v = (s ?? string.Empty).Trim().TrimEnd(':', '\\', '/').ToUpperInvariant();
        if (v.Length == 0 || !char.IsAsciiLetterUpper(v[0]))
            throw new ArgumentException($"Некорректная буква диска: '{s}'. Выберите носитель из списка.");
        return v[..1];
    }

    /// <summary>Открыть сырой носитель: сначала физический диск (номер — через IOCTL по тому), фолбэк — сам том.
    /// Для вотчера (чтение): блокировки тома здесь нет, поэтому порядок не критичен.</summary>
    private static FileStream OpenRawDevice(string letter, bool write)
    {
        string volumePath = $@"\\.\{letter}:";
        string path = TryGetPhysicalDrivePath(volumePath) ?? volumePath;
        return OpenDevicePath(path, letter, write);
    }

    private static FileStream OpenDevicePath(string path, string letter, bool write)
    {
        try
        {
            return new FileStream(path, FileMode.Open,
                write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            string code = ex is Win32Exception we ? we.NativeErrorCode.ToString() : ex.HResult.ToString("X8");
            throw new InvalidOperationException(
                $"Не удалось открыть носитель {letter}: (код {code}). Устройство: {path}. " +
                "Закройте окна Проводника для этого диска, завершите программы, использующие флешку, " +
                "не вынимайте носитель и запустите LockHunter от администратора.", ex);
        }
    }

    /// <summary>Номер физического диска тома: сначала IOCTL_STORAGE_GET_DEVICE_NUMBER,
    /// затем IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (read-only handle тома). ВАЖНО: вызывать ДО FSCTL_LOCK_VOLUME.</summary>
    private static string? TryGetPhysicalDrivePath(string volumePath)
    {
        try
        {
            using var vol = new FileStream(volumePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            byte[] buf = new byte[12]; // STORAGE_DEVICE_NUMBER: DeviceType, DeviceNumber, PartitionNumber
            if (DeviceIoControl(vol.SafeFileHandle, IOCTL_STORAGE_GET_DEVICE_NUMBER,
                    IntPtr.Zero, 0, buf, (uint)buf.Length, out uint ret, IntPtr.Zero) && ret >= 12)
            {
                uint number = BitConverter.ToUInt32(buf, 4);
                return $@"\\.\PhysicalDrive{number}";
            }

            // VOLUME_DISK_EXTENTS: ULONG NumberOfDiskExtents (0), padding (4),
            // DISK_EXTENT[0]: StartingOffset (8), Length (16), DiskNumber (24).
            // РАНЬЕЕ читали DiskNumber по смещению 8 (это StartingOffset!) — фолбэк давал неверный PhysicalDriveN.
            byte[] ext = new byte[256];
            if (DeviceIoControl(vol.SafeFileHandle, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
                    IntPtr.Zero, 0, ext, (uint)ext.Length, out uint ret2, IntPtr.Zero) && ret2 >= 32 &&
                BitConverter.ToUInt32(ext, 0) >= 1)
            {
                uint diskNumber = BitConverter.ToUInt32(ext, 24);
                if (diskNumber < 1000)
                    return $@"\\.\PhysicalDrive{diskNumber}";
            }
        }
        catch { /* фолбэк — работаем через том */ }
        return null;
    }

    /// <summary>Заблокировать+размонтировать том через УЖЕ открытый handle (фолбэк-путь). true = поток теперь держит блокировку.</summary>
    private static bool TryLockOnHandle(FileStream stream)
    {
        try
        {
            if (!DeviceIoControl(stream.SafeFileHandle, FSCTL_LOCK_VOLUME,
                    IntPtr.Zero, 0, Array.Empty<byte>(), 0, out _, IntPtr.Zero))
                return false;
            DeviceIoControl(stream.SafeFileHandle, FSCTL_DISMOUNT_VOLUME,
                IntPtr.Zero, 0, Array.Empty<byte>(), 0, out _, IntPtr.Zero);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Размер устройства: IOCTL_DISK_GET_LENGTH_INFO, фолбэк — Stream.Length.</summary>
    private static long? TryGetDeviceLength(FileStream stream)
    {
        try
        {
            byte[] buf = new byte[8]; // GET_LENGTH_INFORMATION.Length (Int64 LE)
            if (DeviceIoControl(stream.SafeFileHandle, IOCTL_DISK_GET_LENGTH_INFO,
                    IntPtr.Zero, 0, buf, (uint)buf.Length, out uint ret, IntPtr.Zero) && ret >= 8)
            {
                long len = BitConverter.ToInt64(buf, 0);
                if (len > 0) return len;
            }
        }
        catch { /* фолбэк ниже */ }

        try
        {
            long len = stream.Length;
            return len > 0 ? len : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Best effort: заблокировать и размонтировать том перед записью сырого диска.
    /// Возвращает открытый handle — КРИТИЧНО держать его открытым до конца записи,
    /// иначе Windows смонтирует том обратно посреди прошивки. null = не вышло (продолжаем без блокировки).
    /// </summary>
    private static FileStream? TryLockAndDismountVolume(string letter)
    {
        try
        {
            var vol = new FileStream($@"\\.\{letter}:", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            bool locked = DeviceIoControl(vol.SafeFileHandle, FSCTL_LOCK_VOLUME,
                IntPtr.Zero, 0, Array.Empty<byte>(), 0, out _, IntPtr.Zero);
            if (locked)
            {
                DeviceIoControl(vol.SafeFileHandle, FSCTL_DISMOUNT_VOLUME,
                    IntPtr.Zero, 0, Array.Empty<byte>(), 0, out _, IntPtr.Zero);
                return vol;
            }
            vol.Dispose();
            return null;
        }
        catch { return null; }
    }
}
