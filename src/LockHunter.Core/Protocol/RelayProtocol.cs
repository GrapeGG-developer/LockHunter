using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LockHunter.Core.Crypto;
using System.Text.Json.Serialization;

namespace LockHunter.Core.Protocol;

/// <summary>
/// Протокол облачного релея LockHunter (SignalR + JSON).
/// Все сообщения — конверт RelayEnvelope, payload шифруется LockHunterCipher
/// на стороне отправителя и расшифровывается получателем по общему ключу пары.
/// </summary>
public enum RelayMessageType
{
    PairingRequest = 1,
    PairingApprove = 2,
    UnlockChallenge = 3,
    UnlockResponse = 4,
    Heartbeat = 5,
    KeyStatus = 6,
    Error = 7,
}

public sealed class RelayEnvelope
{
    public RelayMessageType Type { get; set; }
    public string SenderId { get; set; } = string.Empty;
    public string PairingId { get; set; } = string.Empty;
    /// <summary>Nonce (base64, 32 байта).</summary>
    public string NonceBase64 { get; set; } = string.Empty;
    /// <summary>Зашифрованный payload (base64).</summary>
    public string CiphertextBase64 { get; set; } = string.Empty;
    public long TimestampUnix { get; set; }
    /// <summary>Подпись ML-DSA-87 поверх (Type|SenderId|PairingId|Nonce|Ciphertext|Timestamp).</summary>
    public string SignatureBase64 { get; set; } = string.Empty;
    public string PublicKeyBase64 { get; set; } = string.Empty;
}

public sealed class PairingRequestPayload
{
    public string DeviceName { get; set; } = string.Empty;
    public string PcId { get; set; } = string.Empty;
    public string PairingCode { get; set; } = string.Empty;
}

public sealed class UnlockChallengePayload
{
    public string Challenge { get; set; } = string.Empty;
    public long ExpiresAtUnix { get; set; }
}

public sealed class UnlockResponsePayload
{
    public string Challenge { get; set; } = string.Empty;
    public string Response { get; set; } = string.Empty;
    public string PhoneDeviceId { get; set; } = string.Empty;
}

public sealed class HeartbeatPayload
{
    public bool KeyPresent { get; set; }
    public bool Locked { get; set; }
    public string AppVersion { get; set; } = "1.0.0";
}

public static class RelayJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>
/// Шифрование payload конвертов релея общим секретом пары (ПК+телефон).
/// Секрет генерируется на ПК при pairing и передаётся телефону через QR/ввод кода.
/// Ключ: DeriveKey(secret, salt=pairingId, info="LH-PAIRING", 64 байта) — LockHunterStream.
/// AAD = "Type|SenderId|PairingId". Релей payload не видит (только конверт).
/// </summary>
public static class PairingEnvelopeCrypto
{
    public static RelayEnvelope Seal(RelayMessageType type, string senderId, string pairingId,
        string payloadJson, byte[] sharedSecret)
    {
        if (sharedSecret.Length < 16) throw new ArgumentException("Секрет пары слишком короткий", nameof(sharedSecret));
        byte[] key = LockHunterCipher.DeriveKey(sharedSecret, Encoding.UTF8.GetBytes(pairingId), "LH-PAIRING"u8, LockHunterCipher.KeySize);
        byte[] nonce = LockHunterCipher.GenerateNonce();
        byte[] aad = BuildAad(type, senderId, pairingId);
        byte[] cipher = LockHunterCipher.Encrypt(Encoding.UTF8.GetBytes(payloadJson), aad, key, nonce);
        CryptographicOperations.ZeroMemory(key);
        return new RelayEnvelope
        {
            Type = type,
            SenderId = senderId,
            PairingId = pairingId,
            NonceBase64 = Convert.ToBase64String(nonce),
            CiphertextBase64 = Convert.ToBase64String(cipher),
            TimestampUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
    }

    public static bool TryUnseal(RelayEnvelope env, byte[] sharedSecret, out string payloadJson, out string error)
    {
        payloadJson = string.Empty;
        error = string.Empty;
        try
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Math.Abs(now - env.TimestampUnix) > 600)
            {
                error = "Конверт устарел (допустимое окно 10 минут)";
                return false;
            }
            byte[] key = LockHunterCipher.DeriveKey(sharedSecret, Encoding.UTF8.GetBytes(env.PairingId), "LH-PAIRING"u8, LockHunterCipher.KeySize);
            byte[] nonce = Convert.FromBase64String(env.NonceBase64);
            byte[] cipher = Convert.FromBase64String(env.CiphertextBase64);
            byte[] aad = BuildAad(env.Type, env.SenderId, env.PairingId);
            byte[] plain = new byte[cipher.Length - LockHunterCipher.TagSize];
            bool ok = LockHunterCipher.Decrypt(cipher, aad, key, nonce, plain);
            CryptographicOperations.ZeroMemory(key);
            if (!ok)
            {
                error = "Расшифровка конверта не удалась (неверный секрет пары или подмена)";
                return false;
            }
            payloadJson = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static byte[] BuildAad(RelayMessageType type, string senderId, string pairingId) =>
        Encoding.UTF8.GetBytes($"{type}|{senderId}|{pairingId}");
}
