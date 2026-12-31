using System.Text;
using System.Text.Json;
using LockHunter.Core.Format;
using LockHunter.Core.Fs;
using LockHunter.Core.Protocol;
using LockHunter.Core.Themes;
using Xunit;

namespace LockHunter.Tests;

/// <summary>Дополнительные независимые проверки (v1.2.0.4): большой файл в LHFS,
/// разбор .hunter, JSON challenge, полный круг сериализации темы редактора.</summary>
public sealed class AdditionalTests
{
    [Fact]
    public void LhfsLargeFileRoundtripAndIntegrity()
    {
        byte[] data = new byte[300_000];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);

        using var stream = new MemoryStream(new byte[8 * 1024 * 1024]);
        using (var fs = HunterFileSystem.Create(stream, leaveOpen: true))
        {
            fs.WriteFile("big.bin", data);
        }

        using var fs2 = HunterFileSystem.Open(stream, leaveOpen: true);
        Assert.Equal(data, fs2.ReadFile("big.bin"));
        Assert.True(fs2.VerifyIntegrity(out string report), report);
    }

    [Fact]
    public void HunterFormatDecryptPreservesIdentity()
    {
        var key = new HunterKey { DeviceName = "GrapeGG-test", AppVersion = "1.2.0.4" };
        byte[] blob = HunterFormat.Create(key); // Create заполняет мастер-ключ и ключи подписи в объекте

        Assert.True(HunterFormat.VerifySignatureOnly(blob));
        Assert.False(string.IsNullOrWhiteSpace(HunterFormat.GetPublicKeyFingerprint(blob)));

        // TryParse по дизайну не расшифровывает (нужен мастер-ключ) — полный путь это Decrypt.
        byte[] master = Convert.FromBase64String(key.MasterKeyBase64);
        Assert.True(HunterFormat.Decrypt(blob, master, out var parsed, out string error), error);
        Assert.NotNull(parsed);
        Assert.Equal("GrapeGG-test", parsed!.DeviceName);
        Assert.Equal(key.KeyId, parsed.KeyId);
    }

    [Fact]
    public void ChallengePayloadJsonRoundtrip()
    {
        var payload = new UnlockChallengePayload
        {
            Challenge = "9f3ac21bd77e4a01",
            ExpiresAtUnix = 1_893_456_000,
        };

        string json = RelayJson.Serialize(payload);
        var back = RelayJson.Deserialize<UnlockChallengePayload>(json);

        Assert.NotNull(back);
        Assert.Equal("9f3ac21bd77e4a01", back!.Challenge);
        Assert.Equal(1_893_456_000, back.ExpiresAtUnix);
    }

    [Fact]
    public void ThemeFullJsonRoundtripPreservesEditorFields()
    {
        var theme = new LockTheme
        {
            Name = "Неон",
            BackgroundType = ThemeBackgroundType.Gradient,
            GradientFrom = "#102030",
            GradientTo = "#405060",
            GradientAngle = 123,
            ImagePath = "bg-night.png",
            ImageFit = 1,
            ImageOpacity = 0.42,
            OverlayOpacity = 0.3,
            LogoStyle = 1,
            LogoSize = 222,
            LogoOpacity = 0.77,
            TitleText = "СТОЙ",
            CustomText = "строка1\nстрока2",
            ClockSeconds = true,
            AutoTextColor = false,
            TitleColor = "#FF0000",
            ShowScanlines = true,
            TextGlow = true,
            LockSoundPath = "lock.mp3",
            UnlockSoundPath = "unlock.wav",
            AlarmSoundPath = "alarm.mp3",
        };

        string json = JsonSerializer.Serialize(theme);
        var back = JsonSerializer.Deserialize<LockTheme>(json);

        Assert.NotNull(back);
        Assert.Equal(123, back!.GradientAngle);
        Assert.Equal("bg-night.png", back.ImagePath);
        Assert.Equal(0.42, back.ImageOpacity);
        Assert.Equal(0.3, back.OverlayOpacity);
        Assert.Equal(222, back.LogoSize);
        Assert.Equal("строка1\nстрока2", back.CustomText);
        Assert.True(back.ClockSeconds);
        Assert.False(back.AutoTextColor);
        Assert.Equal("#FF0000", back.TitleColor);
        Assert.True(back.ShowScanlines);
        Assert.True(back.TextGlow);
        Assert.Equal("lock.mp3", back.LockSoundPath);
        Assert.Equal("alarm.mp3", back.AlarmSoundPath);
    }

    [Fact]
    public void LhfsOverwriteKeepsIntegrityAfterManyWrites()
    {
        using var stream = new MemoryStream(new byte[8 * 1024 * 1024]);
        using (var fs = HunterFileSystem.Create(stream, leaveOpen: true))
        {
            for (int i = 0; i < 10; i++)
                fs.WriteFile("seq.bin", Encoding.UTF8.GetBytes($"v{i}-" + new string('x', i * 1000)));
        }

        using var fs2 = HunterFileSystem.Open(stream, leaveOpen: true);
        Assert.True(fs2.VerifyIntegrity(out string report), report);
        byte[] last = fs2.ReadFile("seq.bin");
        Assert.Equal((byte)'v', last[0]);
        Assert.Equal((byte)'9', last[1]); // последняя запись — i=9 ("v9-...")
    }

    [Fact]
    public void LhfsCreateWithExplicitLengthUsesGivenSize()
    {
        // Для физических дисков размер берётся из IOCTL, а не из Stream.Length (v1.2.0.4).
        using var stream = new MemoryStream(new byte[8 * 1024 * 1024]);
        using (var fs = HunterFileSystem.Create(stream, totalLengthBytes: 4L * 1024 * 1024, leaveOpen: true))
        {
            Assert.Equal(4L * 1024 * 1024 / HunterFileSystem.DefaultBlockSize, fs.TotalBlocks);
            fs.WriteFile("k.bin", Encoding.UTF8.GetBytes("explicit-length"));
        }

        using var fs2 = HunterFileSystem.Open(stream, leaveOpen: true);
        Assert.Equal("explicit-length", Encoding.UTF8.GetString(fs2.ReadFile("k.bin")));
    }
}
