using System.IO;
using LockHunter.Core.Crypto;
using LockHunter.Core.Format;
using LockHunter.Core.Fs;

namespace LockHunter.Desktop.Services;

public sealed record KeyDetectedInfo(string DriveLetter, Guid VolumeGuid, string Fingerprint);

public sealed record ProvisionResult(Guid VolumeGuid, Guid KeyId, string Fingerprint, string DriveLetter);

/// <summary>
/// Прошивка USB-ключа и чтение LHFS с сырого тома Windows (\\.\X:).
/// Требует прав администратора (см. app.manifest).
/// </summary>
public static class ProvisioningService
{
    public const string HunterFileName = "LOCK.HUNTER";

    public static IReadOnlyList<DriveInfo> GetRemovableDrives() =>
        DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Removable && d.IsReady)
            .OrderBy(d => d.Name)
            .ToList();

    /// <summary>
    /// Одна кнопка: форматнуть носитель целиком в LHFS и записать LOCK.HUNTER.
    /// ВНИМАНИЕ: уничтожает все данные на носителе.
    /// </summary>
    public static ProvisionResult Provision(string driveLetter, string deviceName)
    {
        driveLetter = driveLetter.Trim().TrimEnd(':').ToUpperInvariant();
        var drive = new DriveInfo(driveLetter + ":\\");
        if (drive.DriveType != DriveType.Removable)
            throw new InvalidOperationException("Выбран не съёмный носитель. Прошивка разрешена только для USB-флешек.");

        string systemLetter = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\').TrimEnd(':');
        if (driveLetter.Equals(systemLetter, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя форматировать системный диск!");

        string volumePath = $@"\\.\{driveLetter}:";
        var key = new HunterKey { DeviceName = deviceName, AppVersion = "1.1.0.0" };

        using var stream = new FileStream(volumePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using (var fs = HunterFileSystem.Create(stream, leaveOpen: true))
        {
            key.VolumeGuid = fs.VolumeGuid;
            byte[] hunter = HunterFormat.Create(key);
            fs.WriteFile(HunterFileName, hunter);
            stream.Flush();
            return new ProvisionResult(fs.VolumeGuid, key.KeyId,
                HunterFormat.GetPublicKeyFingerprint(hunter) ?? string.Empty, driveLetter);
        }
    }

    /// <summary>
    /// Попытаться прочитать ключ с тома. null = не наш носитель / нет доступа / чужая подпись.
    /// expectedFingerprint: если задан конфигом, чужой (хоть и валидный) ключ не засчитывается.
    /// </summary>
    public static KeyDetectedInfo? TryReadKeyInfo(string driveLetter, string? expectedFingerprint)
    {
        try
        {
            string volumePath = $@"\\.\{driveLetter.Trim().TrimEnd(':')}:";
            using var stream = new FileStream(volumePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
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

            return new KeyDetectedInfo(driveLetter.Trim().TrimEnd(':').ToUpperInvariant(), fs.VolumeGuid, fp);
        }
        catch
        {
            // Не LHFS, нет прав, носитель занят — для вотчера это просто "не ключ".
            return null;
        }
    }
}
