namespace LockHunter.Core.Format;

/// <summary>
/// Содержимое зашифрованного payload файла .hunter.
/// Сериализуется в JSON и шифруется LockHunterCipher.
/// </summary>
public sealed class HunterKey
{
    public Guid KeyId { get; set; } = Guid.NewGuid();
    public Guid VolumeGuid { get; set; } = Guid.NewGuid();
    /// <summary>Главный 512-битный ключ (64 байта, base64).</summary>
    public string MasterKeyBase64 { get; set; } = string.Empty;
    /// <summary>Публичный ключ ML-DSA-87 (base64).</summary>
    public string SigningPublicKeyBase64 { get; set; } = string.Empty;
    /// <summary>Приватный ключ ML-DSA-87 (base64), хранится только внутри шифрованного payload.</summary>
    public string SigningPrivateKeyBase64 { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string AppVersion { get; set; } = "1.0.0";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? RelayPairingId { get; set; }
    public string? PhoneDeviceId { get; set; }
}
