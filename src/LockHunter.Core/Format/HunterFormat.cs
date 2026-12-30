using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using LockHunter.Core.Crypto;

namespace LockHunter.Core.Format;

/// <summary>
/// Бинарный формат файла ключа .hunter (v1).
///
/// Структура:
///   [0..4)   Magic "HUNT"
///   [4..6)   Version (uint16 LE) = 1
///   [6..8)   HeaderLength (uint16 LE) = 8 (фиксированный заголовок)
///   [8..40)  Nonce (32 байта)
///   [40..48) CiphertextLength (uint64 LE)
///   [48..52) SignatureLength (uint32 LE)
///   [52..56) PublicKeyLength (uint32 LE)
///   [56..)   Ciphertext (LockHunterCipher: Tag(32) + payload)
///   [...]    Signature ML-DSA-87
///   [...]    PublicKey ML-DSA-87
///
/// Подпись покрывает: заголовок (0..56) + ciphertext.
/// AAD для шифра = первые 40 байт заголовка (magic+version+headerLen+nonce):
/// поля длин (40..56) в AAD не входят (их защищает подпись), иначе MAC не сойдётся.
/// Факт проверки ключа на носителе = валидная подпись + fingerprint публичного ключа,
/// сверенный с локальным конфигом при прошивке (мастер-ключ наружу не нужен).
/// </summary>
public static class HunterFormat
{
    public const string Extension = ".hunter";
    public const ushort CurrentVersion = 1;
    private const int HeaderSize = 56;
    private static readonly byte[] Magic = "HUNT"u8.ToArray();

    public static byte[] Create(HunterKey key, PostQuantumSigner? signer = null)
    {
        signer ??= new PostQuantumSigner();

        // Если ключи подписи не заданы — генерируем
        if (string.IsNullOrEmpty(key.SigningPublicKeyBase64) || string.IsNullOrEmpty(key.SigningPrivateKeyBase64))
        {
            var (pub, priv) = signer.GenerateKeyPair();
            key.SigningPublicKeyBase64 = Convert.ToBase64String(pub);
            key.SigningPrivateKeyBase64 = Convert.ToBase64String(priv);
        }

        if (string.IsNullOrEmpty(key.MasterKeyBase64))
        {
            key.MasterKeyBase64 = Convert.ToBase64String(LockHunterCipher.GenerateKey());
        }

        byte[] masterKey = Convert.FromBase64String(key.MasterKeyBase64);
        byte[] nonce = LockHunterCipher.GenerateNonce();
        byte[] payloadJson = JsonSerializer.SerializeToUtf8Bytes(key);

        // Заголовок-заглушка для AAD (длины подставим после шифрования)
        byte[] header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)HeaderSize);
        nonce.CopyTo(header, 8);

        // AAD = стабильная часть заголовка (0..40), не зависящая от полей длин ниже.
        byte[] sealedPayload = LockHunterCipher.Encrypt(payloadJson, header.AsSpan(0, 40), masterKey, nonce);

        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40), (ulong)sealedPayload.Length);

        byte[] pubKey = Convert.FromBase64String(key.SigningPublicKeyBase64);
        byte[] privKey = Convert.FromBase64String(key.SigningPrivateKeyBase64);

        // Размер подписи ML-DSA-87 фиксирован (4627), поэтому сначала подписываем
        // черновой заголовок, узнаём длину, вписываем её и переподписываем финально.
        byte[] toSign = new byte[HeaderSize + sealedPayload.Length];
        header.CopyTo(toSign, 0);
        sealedPayload.CopyTo(toSign, HeaderSize);
        byte[] signature = signer.Sign(privKey, toSign);

        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), (uint)signature.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(52), (uint)pubKey.Length);

        header.CopyTo(toSign, 0);
        signature = signer.Sign(privKey, toSign);

        byte[] result = new byte[HeaderSize + sealedPayload.Length + signature.Length + pubKey.Length];
        header.CopyTo(result, 0);
        sealedPayload.CopyTo(result, HeaderSize);
        signature.CopyTo(result, HeaderSize + sealedPayload.Length);
        pubKey.CopyTo(result, HeaderSize + sealedPayload.Length + signature.Length);

        System.Security.Cryptography.CryptographicOperations.ZeroMemory(payloadJson);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(masterKey);
        return result;
    }

    public static bool TryParse(ReadOnlySpan<byte> data, out HunterKey? key, out string error)
    {
        key = null;
        error = string.Empty;

        if (data.Length < HeaderSize)
        {
            error = "Файл слишком короткий";
            return false;
        }

        if (!data.Slice(0, 4).SequenceEqual(Magic))
        {
            error = "Неверный magic, это не .hunter файл";
            return false;
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2));
        if (version != CurrentVersion)
        {
            error = $"Неподдерживаемая версия формата: {version}";
            return false;
        }

        ReadOnlySpan<byte> nonce = data.Slice(8, 32);
        ulong cipherLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(40, 8));
        uint sigLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4));
        uint pubLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));

        long expected = HeaderSize + (long)cipherLen + sigLen + pubLen;
        if (data.Length != expected)
        {
            error = $"Повреждён файл: ожидалось {expected} байт, получено {data.Length}";
            return false;
        }

        ReadOnlySpan<byte> header = data.Slice(0, HeaderSize);
        ReadOnlySpan<byte> cipher = data.Slice(HeaderSize, (int)cipherLen);
        ReadOnlySpan<byte> signature = data.Slice(HeaderSize + (int)cipherLen, (int)sigLen);
        ReadOnlySpan<byte> pubKey = data.Slice(HeaderSize + (int)cipherLen + (int)sigLen, (int)pubLen);

        // 1) Проверка постквантовой подписи
        byte[] toVerify = new byte[HeaderSize + (int)cipherLen];
        header.CopyTo(toVerify);
        cipher.CopyTo(toVerify.AsSpan(HeaderSize));
        using var signer = new PostQuantumSigner();
        if (!signer.Verify(pubKey.ToArray(), toVerify, signature.ToArray()))
        {
            error = "Подпись ML-DSA-87 не совпала — файл модифицирован";
            return false;
        }

        // 2) Расшифровка payload (ключ нужен для расшифровки — берём из временного буфера,
        //    в реальном сценарии ключ передаётся отдельно; здесь для теста/проверки структуры
        //    возвращаем ошибку, если ключ не передан через Decrypt)
        error = "Файл валиден по подписи, но для чтения нужен мастер-ключ. Используйте Decrypt().";
        return false;
    }

    /// <summary>Полная проверка подписи + расшифровка с известным мастер-ключом.</summary>
    public static bool Decrypt(ReadOnlySpan<byte> data, byte[] masterKey, out HunterKey? key, out string error)
    {
        key = null;
        error = string.Empty;

        if (data.Length < HeaderSize || !data.Slice(0, 4).SequenceEqual(Magic))
        {
            error = "Неверный формат .hunter";
            return false;
        }

        ReadOnlySpan<byte> nonce = data.Slice(8, 32);
        ulong cipherLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(40, 8));
        uint sigLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4));
        uint pubLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));

        if (data.Length != HeaderSize + (long)cipherLen + sigLen + pubLen)
        {
            error = "Повреждён файл";
            return false;
        }

        ReadOnlySpan<byte> header = data.Slice(0, HeaderSize);
        ReadOnlySpan<byte> cipher = data.Slice(HeaderSize, (int)cipherLen);
        ReadOnlySpan<byte> signature = data.Slice(HeaderSize + (int)cipherLen, (int)sigLen);
        ReadOnlySpan<byte> pubKey = data.Slice(HeaderSize + (int)cipherLen + (int)sigLen, (int)pubLen);

        byte[] toVerify = new byte[HeaderSize + (int)cipherLen];
        header.CopyTo(toVerify);
        cipher.CopyTo(toVerify.AsSpan(HeaderSize));
        using var signer = new PostQuantumSigner();
        if (!signer.Verify(pubKey.ToArray(), toVerify, signature.ToArray()))
        {
            error = "Подпись не совпала";
            return false;
        }

        byte[] plain = new byte[(int)cipherLen - LockHunterCipher.TagSize];
        if (!LockHunterCipher.Decrypt(cipher, header.Slice(0, 40), masterKey, nonce.ToArray(), plain))
        {
            error = "Расшифровка не удалась (неверный ключ или повреждение)";
            return false;
        }

        try
        {
            key = JsonSerializer.Deserialize<HunterKey>(plain);
            if (key == null)
            {
                error = "Пустой payload";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"Ошибка JSON: {ex.Message}";
            return false;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Быстрая проверка: является ли файл валидным .hunter (magic + подпись), без ключа.</summary>
    public static bool VerifySignatureOnly(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !data.Slice(0, 4).SequenceEqual(Magic)) return false;
        ulong cipherLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(40, 8));
        uint sigLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4));
        uint pubLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));
        if (data.Length != HeaderSize + (long)cipherLen + sigLen + pubLen) return false;

        ReadOnlySpan<byte> header = data.Slice(0, HeaderSize);
        ReadOnlySpan<byte> cipher = data.Slice(HeaderSize, (int)cipherLen);
        ReadOnlySpan<byte> signature = data.Slice(HeaderSize + (int)cipherLen, (int)sigLen);
        ReadOnlySpan<byte> pubKey = data.Slice(HeaderSize + (int)cipherLen + (int)sigLen, (int)pubLen);

        byte[] toVerify = new byte[HeaderSize + (int)cipherLen];
        header.CopyTo(toVerify);
        cipher.CopyTo(toVerify.AsSpan(HeaderSize));
        using var signer = new PostQuantumSigner();
        return signer.Verify(pubKey.ToArray(), toVerify, signature.ToArray());
    }
    /// <summary>SHA256 fingerprint публичного ключа ML-DSA-87 из файла (hex lower), или null если файл не .hunter.</summary>
    public static string? GetPublicKeyFingerprint(ReadOnlySpan<byte> data)
    {
        byte[]? pub = TryGetPublicKey(data);
        if (pub == null) return null;
        string fp = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pub)).ToLowerInvariant();
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(pub);
        return fp;
    }

    /// <summary>Извлечь публичный ключ из заголовка/хвоста файла, или null при битой структуре.</summary>
    public static byte[]? TryGetPublicKey(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !data.Slice(0, 4).SequenceEqual(Magic)) return null;
        ulong cipherLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(40, 8));
        uint sigLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4));
        uint pubLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));
        if (pubLen == 0 || data.Length != HeaderSize + (long)cipherLen + sigLen + pubLen) return null;
        return data.Slice(HeaderSize + (int)cipherLen + (int)sigLen, (int)pubLen).ToArray();
    }
}
