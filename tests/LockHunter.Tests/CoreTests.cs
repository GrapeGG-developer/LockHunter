using System.Security.Cryptography;
using System.Text;
using LockHunter.Core.Crypto;
using LockHunter.Core.Format;
using LockHunter.Core.Fs;
using LockHunter.Core.Protocol;
using Xunit;

namespace LockHunter.Tests;

public class CipherTests
{
    private static (byte[] Key, byte[] Nonce) Fresh() =>
        (LockHunterCipher.GenerateKey(), LockHunterCipher.GenerateNonce());

    [Fact]
    public void Roundtrip()
    {
        var (key, nonce) = Fresh();
        byte[] plain = Encoding.UTF8.GetBytes("LockHunter super secret payload 123");
        byte[] sealedData = LockHunterCipher.Encrypt(plain, "aad"u8, key, nonce);
        byte[] back = new byte[plain.Length];
        Assert.True(LockHunterCipher.Decrypt(sealedData, "aad"u8, key, nonce, back));
        Assert.Equal(plain, back);
    }

    [Fact]
    public void EmptyPlaintextRoundtrip()
    {
        var (key, nonce) = Fresh();
        byte[] sealedData = LockHunterCipher.Encrypt(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty, key, nonce);
        byte[] back = Array.Empty<byte>();
        Assert.True(LockHunterCipher.Decrypt(sealedData, ReadOnlySpan<byte>.Empty, key, nonce, back));
    }

    [Fact]
    public void LargeRoundtrip()
    {
        var (key, nonce) = Fresh();
        byte[] plain = RandomNumberGenerator.GetBytes(200_000);
        byte[] sealedData = LockHunterCipher.Encrypt(plain, "hdr"u8, key, nonce);
        byte[] back = new byte[plain.Length];
        Assert.True(LockHunterCipher.Decrypt(sealedData, "hdr"u8, key, nonce, back));
        Assert.Equal(plain, back);
    }

    [Fact]
    public void TamperedCiphertextFails()
    {
        var (key, nonce) = Fresh();
        byte[] sealedData = LockHunterCipher.Encrypt("hello hunter"u8, "aad"u8, key, nonce);
        sealedData[^1] ^= 0xFF;
        byte[] back = new byte[12];
        Assert.False(LockHunterCipher.Decrypt(sealedData, "aad"u8, key, nonce, back));
    }

    [Fact]
    public void TamperedTagFails()
    {
        var (key, nonce) = Fresh();
        byte[] sealedData = LockHunterCipher.Encrypt("hello hunter"u8, "aad"u8, key, nonce);
        sealedData[0] ^= 0xFF;
        byte[] back = new byte[12];
        Assert.False(LockHunterCipher.Decrypt(sealedData, "aad"u8, key, nonce, back));
    }

    [Fact]
    public void WrongKeyFails()
    {
        var (key, nonce) = Fresh();
        byte[] sealedData = LockHunterCipher.Encrypt("hello hunter"u8, "aad"u8, key, nonce);
        byte[] wrong = LockHunterCipher.GenerateKey();
        byte[] back = new byte[12];
        Assert.False(LockHunterCipher.Decrypt(sealedData, "aad"u8, wrong, nonce, back));
    }

    [Fact]
    public void WrongAadFails()
    {
        var (key, nonce) = Fresh();
        byte[] sealedData = LockHunterCipher.Encrypt("hello hunter"u8, "aad"u8, key, nonce);
        byte[] back = new byte[12];
        Assert.False(LockHunterCipher.Decrypt(sealedData, "other"u8, key, nonce, back));
    }

    [Fact]
    public void GoldenTestVector()
    {
        // Замороженный вектор формата: любое изменение шифра обязано ломать этот тест осознанно.
        byte[] key = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        byte[] nonce = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] sealedData = LockHunterCipher.Encrypt(
            Encoding.ASCII.GetBytes("LockHunter test vector"), Encoding.ASCII.GetBytes("LH-VECTOR"), key, nonce);
        Assert.Equal(
            "fd889e28733fd8ee2e73de00c39f9f81e5e7fbca7d125b5116e3ca3b1e98c110bec59301a3e4b54531eb175a76c7d3565c6ce28f8f88",
            Convert.ToHexString(sealedData).ToLowerInvariant());
    }

    [Fact]
    public void DeriveKeyIsDeterministicAndSaltSensitive()
    {
        byte[] ikm = RandomNumberGenerator.GetBytes(32);
        byte[] a = LockHunterCipher.DeriveKey(ikm, "salt1"u8, "info"u8, 64);
        byte[] b = LockHunterCipher.DeriveKey(ikm, "salt1"u8, "info"u8, 64);
        byte[] c = LockHunterCipher.DeriveKey(ikm, "salt2"u8, "info"u8, 64);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(64, a.Length);
    }
}

public class PostQuantumTests
{
    [Fact]
    public void SignVerifyRoundtripAndTamper()
    {
        using var signer = new PostQuantumSigner();
        var (pub, priv) = signer.GenerateKeyPair();
        Assert.Equal(PostQuantumSigner.PublicKeySize, pub.Length);
        Assert.Equal(PostQuantumSigner.PrivateKeySize, priv.Length);

        byte[] data = Encoding.UTF8.GetBytes("signed by LockHunter");
        byte[] sig = signer.Sign(priv, data);
        Assert.True(signer.Verify(pub, data, sig));

        byte[] tampered = data.ToArray();
        tampered[0] ^= 0xFF;
        Assert.False(signer.Verify(pub, tampered, sig));
    }
}

public class HunterFormatTests
{
    private static (HunterKey Key, byte[] Master) MakeKey()
    {
        byte[] master = LockHunterCipher.GenerateKey();
        var key = new HunterKey
        {
            MasterKeyBase64 = Convert.ToBase64String(master),
            DeviceName = "test-pc",
            AppVersion = "1.0.0",
        };
        return (key, master);
    }

    [Fact]
    public void CreateVerifyDecryptRoundtrip()
    {
        var (key, master) = MakeKey();
        byte[] file = HunterFormat.Create(key);

        Assert.Equal("HUNT", Encoding.ASCII.GetString(file, 0, 4));
        Assert.True(HunterFormat.VerifySignatureOnly(file));

        Assert.True(HunterFormat.Decrypt(file, master, out var parsed, out string err), err);
        Assert.NotNull(parsed);
        Assert.Equal(key.KeyId, parsed!.KeyId);
        Assert.Equal("test-pc", parsed.DeviceName);
    }

    [Fact]
    public void TamperedFileFailsSignature()
    {
        var (key, master) = MakeKey();
        byte[] file = HunterFormat.Create(key);
        file[^100] ^= 0xFF; // публичный ключ в конце файла
        Assert.False(HunterFormat.VerifySignatureOnly(file));
        Assert.False(HunterFormat.Decrypt(file, master, out _, out _));
    }

    [Fact]
    public void WrongMasterKeyFailsDecrypt()
    {
        var (key, _) = MakeKey();
        byte[] file = HunterFormat.Create(key);
        byte[] wrong = LockHunterCipher.GenerateKey();
        Assert.False(HunterFormat.Decrypt(file, wrong, out _, out string err));
        Assert.False(string.IsNullOrEmpty(err));
    }

    [Fact]
    public void GarbageIsNotHunter()
    {
        Assert.False(HunterFormat.VerifySignatureOnly(RandomNumberGenerator.GetBytes(500)));
        Assert.False(HunterFormat.Decrypt(RandomNumberGenerator.GetBytes(500),
            LockHunterCipher.GenerateKey(), out _, out _));
    }
}

public class FileSystemTests : IDisposable
{
    private readonly MemoryStream _stream = new(new byte[8 * 1024 * 1024]);

    public void Dispose() => _stream.Dispose();

    [Fact]
    public void WriteReopenRead()
    {
        HunterFileSystem? fs = null;
        HunterFileSystem fs2 = null!;
        using (fs = HunterFileSystem.Create(_stream, leaveOpen: true))
        {
            fs.WriteFile("LOCK.HUNTER", "hunter-bytes"u8);
            fs.WriteFile("readme.txt", "hello"u8);
            Assert.Equal(2, fs.Files.Count);
        }
        using (fs2 = HunterFileSystem.Open(_stream, leaveOpen: true))
        {
            Assert.Equal("hunter-bytes", Encoding.UTF8.GetString(fs2.ReadFile("LOCK.HUNTER")));
            Assert.Equal("hello", Encoding.UTF8.GetString(fs2.ReadFile("readme.txt")));
        }
    }

    [Fact]
    public void OverwriteDoesNotClobberNeighbour()
    {
        // Регрессия на аллокацию "суммой длин": после перезаписи A меньшим
        // размером следующая запись B не должна затереть A.
        using (var fs = HunterFileSystem.Create(_stream, leaveOpen: true))
        {
            fs.WriteFile("a.bin", new byte[9000]);          // 3 блока
            fs.WriteFile("b.bin", Encoding.UTF8.GetBytes("B-DATA"));
            fs.WriteFile("a.bin", Encoding.UTF8.GetBytes("A2")); // перезапись меньшим
            fs.WriteFile("c.bin", Encoding.UTF8.GetBytes("C-DATA"));
        }
        using var fs2 = HunterFileSystem.Open(_stream, leaveOpen: true);
        Assert.Equal("A2", Encoding.UTF8.GetString(fs2.ReadFile("a.bin")));
        Assert.Equal("B-DATA", Encoding.UTF8.GetString(fs2.ReadFile("b.bin")));
        Assert.Equal("C-DATA", Encoding.UTF8.GetString(fs2.ReadFile("c.bin")));
        Assert.True(fs2.VerifyIntegrity(out string report), report);
    }

    [Fact]
    public void DeleteRemovesFromCatalog()
    {
        using (var fs = HunterFileSystem.Create(_stream, leaveOpen: true))
        {
            fs.WriteFile("keep.txt", "1"u8);
            fs.WriteFile("drop.txt", "2"u8);
            Assert.True(fs.DeleteFile("drop.txt"));
            Assert.False(fs.DeleteFile("drop.txt"));
        }
        using var fs2 = HunterFileSystem.Open(_stream, leaveOpen: true);
        Assert.Single(fs2.Files);
        Assert.Throws<FileNotFoundException>(() => fs2.ReadFile("drop.txt"));
    }

    [Fact]
    public void CorruptDataIsDetected()
    {
        using (var fs = HunterFileSystem.Create(_stream, leaveOpen: true))
        {
            fs.WriteFile("data.bin", "known-data-1234567890"u8);
        }
        // Портим данные файла напрямую в образе (мимо каталога)
        _stream.Seek(97L * 4096 + 3, SeekOrigin.Begin);
        _stream.WriteByte(0xEE);
        _stream.Flush();
        using var fs2 = HunterFileSystem.Open(_stream, leaveOpen: true);
        Assert.Throws<InvalidDataException>(() => fs2.ReadFile("data.bin"));
    }

    [Fact]
    public void VolumeGuidSurvivesReopen()
    {
        Guid guid;
        using (var fs = HunterFileSystem.Create(_stream, leaveOpen: true))
        {
            guid = fs.VolumeGuid;
            Assert.NotEqual(Guid.Empty, guid);
        }
        using var fs2 = HunterFileSystem.Open(_stream, leaveOpen: true);
        Assert.Equal(guid, fs2.VolumeGuid);
    }
}

public class PairingCryptoTests
{
    [Fact]
    public void SealUnsealRoundtrip()
    {
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var env = PairingEnvelopeCrypto.Seal(RelayMessageType.UnlockChallenge, "pc-1", "pair-42",
            "{\"challenge\":\"abc\"}", secret);
        Assert.True(PairingEnvelopeCrypto.TryUnseal(env, secret, out string json, out string err), err);
        Assert.Contains("abc", json);
    }

    [Fact]
    public void WrongSecretFails()
    {
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var env = PairingEnvelopeCrypto.Seal(RelayMessageType.UnlockChallenge, "pc-1", "pair-42", "{}", secret);
        byte[] wrong = RandomNumberGenerator.GetBytes(32);
        Assert.False(PairingEnvelopeCrypto.TryUnseal(env, wrong, out _, out _));
    }

    [Fact]
    public void PublicKeyFingerprintMatchesManual()
    {
        var key = new HunterKey { MasterKeyBase64 = Convert.ToBase64String(LockHunterCipher.GenerateKey()), DeviceName = "fp-test" };
        byte[] file = HunterFormat.Create(key);
        string? fp = HunterFormat.GetPublicKeyFingerprint(file);
        Assert.NotNull(fp);
        Assert.Equal(64, fp!.Length);
        // стабилен при повторном вызове
        Assert.Equal(fp, HunterFormat.GetPublicKeyFingerprint(file));
        Assert.Null(HunterFormat.GetPublicKeyFingerprint(RandomNumberGenerator.GetBytes(128)));
    }
}
