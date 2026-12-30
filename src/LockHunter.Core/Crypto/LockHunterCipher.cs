using System.Buffers.Binary;
using System.Security.Cryptography;

namespace LockHunter.Core.Crypto;

/// <summary>
/// LockHunterStream — фирменный синметрический шифр с 512-битным ключом,
/// 256-битным nonce и 256-битным тегом аутентификации (Encrypt-then-MAC).
///
/// СМ. docs/CIPHER.md: это самописный шифр (ARX-пермутация LH-Permute на 8x64-bit),
/// он не проходил независимый криптоанализ и НЕ заменяет аудированные стандарты.
/// В .hunter он используется как быстрый слой шифрования, а подлинность
/// постквантового контейнера дополнительно подтверждается подписью ML-DSA-87.
/// </summary>
public static class LockHunterCipher
{
    public const int KeySize = 64;      // 512 бит
    public const int NonceSize = 32;    // 256 бит
    public const int TagSize = 32;      // 256 бит
    public const int BlockSize = 64;

    private const ulong DomainEncrypt = 0x4C485F454E435259UL; // "LH_ENCRY"
    private const ulong DomainMac = 0x4C485F4D41432D56UL;     // "LH_MAC-V"
    private const ulong DomainKdf = 0x4C485F4B44462D31UL;     // "LH_KDF-1"

    // Константы округления (дробные части корней из простых чисел, как в ChaCha/Threefish)
    private static readonly ulong[] Sigma =
    {
        0x243F6A8885A308D3UL, 0x13198A2E03707344UL, 0xA4093822299F31D0UL, 0x082EFA98EC4E6C89UL,
        0x452821E638D01377UL, 0xBE5466CF34E90C6CUL, 0xC0AC29B7C97C50DDUL, 0x3F84D5B5B5470917UL,
        0x9216D5D98979FB1BUL, 0xD1310BA698DFB5ACUL, 0x2FFD72DBD01ADFB7UL, 0xB8E1AFED6A267E96UL,
        0xBA7C9045F12C7F99UL, 0x24A19947B3916CF7UL, 0x0801F2E2858EFC16UL, 0x636920D871574E69UL,
    };

    private const int Rounds = 16;

    private static ulong Rotl(ulong x, int n) => (x << n) | (x >> (64 - n));

    private static void QuarterRound(Span<ulong> s, int a, int b, int c, int d)
    {
        s[a] += s[b]; s[d] ^= s[a]; s[d] = Rotl(s[d], 32);
        s[c] += s[d]; s[b] ^= s[c]; s[b] = Rotl(s[b], 24);
        s[a] += s[b]; s[d] ^= s[a]; s[d] = Rotl(s[d], 16);
        s[c] += s[d]; s[b] ^= s[c]; s[b] = Rotl(s[b], 63);
    }

    /// <summary>ARX-пермутация LH-Permute: 16 раундов, 8 слов по 64 бита.</summary>
    public static void Permute(Span<ulong> s)
    {
        if (s.Length != 8) throw new ArgumentException("Состояние должно быть 8 слов", nameof(s));

        for (int r = 0; r < Rounds; r++)
        {
            QuarterRound(s, 0, 1, 2, 3);
            QuarterRound(s, 4, 5, 6, 7);
            // Диагональное перемешивание (две независимые четвёрки)
            QuarterRound(s, 0, 5, 2, 7);
            QuarterRound(s, 4, 1, 6, 3);

            s[3] ^= Sigma[r] + (ulong)r;
            s[7] ^= Sigma[(r + 8) & 15] ^ Rotl((ulong)r + 1, 17); // (r+8)%16: массив из 16 констант
        }
    }

    private static void WriteUInts(ReadOnlySpan<ulong> s, Span<byte> dst)
    {
        for (int i = 0; i < s.Length; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(i * 8, 8), s[i]);
    }

    private static void ReadUInts(ReadOnlySpan<byte> src, Span<ulong> s)
    {
        for (int i = 0; i < s.Length; i++)
            s[i] = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(i * 8, 8));
    }

    private static void XorBlock(ReadOnlySpan<byte> block, Span<ulong> s)
    {
        Span<byte> tmp = stackalloc byte[64];
        WriteUInts(s, tmp);
        for (int i = 0; i < 64; i++) tmp[i] ^= block[i];
        ReadUInts(tmp, s);
    }

    private static void InitState(Span<ulong> s, ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce,
        ulong counter, ulong domain)
    {
        if (key.Length != KeySize) throw new ArgumentException("Ключ должен быть 64 байта", nameof(key));
        if (nonce.Length != NonceSize) throw new ArgumentException("Nonce должен быть 32 байта", nameof(nonce));

        ReadUInts(key, s);
        for (int i = 0; i < 8; i++) s[i] ^= Sigma[i];

        Span<ulong> n = stackalloc ulong[4];
        ReadUInts(nonce, n);
        for (int i = 0; i < 4; i++)
        {
            s[i] ^= n[i];
            s[i + 4] ^= Rotl(n[i], 29);
        }
        s[4] ^= counter;
        s[5] ^= domain;
        s[6] ^= counter ^ domain;
        s[7] ^= Sigma[15] + counter;

        // Initial absorption: два прохода пермутации связывают ключ и nonce
        Permute(s);
        for (int i = 0; i < 8; i++) s[i] ^= key.Slice(i * 8, 8).CastToUInt64();
        Permute(s);
    }

    /// <summary>Генерация 64 байт ключевого потока для给定 счётчика.</summary>
    private static void KeyStreamBlock(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce,
        ulong counter, Span<byte> output)
    {
        Span<ulong> s = stackalloc ulong[8];
        InitState(s, key, nonce, counter, DomainEncrypt);
        WriteUInts(s, output);
    }

    /// <summary>
    /// KDF на базе LH-Permute: из произвольного входного материала получает
    /// детерминированные байты (по умолчанию 128 = ключ шифра + ключ MAC).
    /// </summary>
    public static byte[] DeriveKey(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> info, int outputLength)
    {
        if (outputLength <= 0) throw new ArgumentOutOfRangeException(nameof(outputLength));
        Span<ulong> acc = stackalloc ulong[8];
        for (int i = 0; i < 8; i++) acc[i] = Sigma[i] ^ DomainKdf;

        Absorb(acc, salt);
        Absorb(acc, ikm);
        Absorb(acc, info);
        acc[7] ^= (ulong)outputLength;
        Permute(acc);

        byte[] result = new byte[outputLength];
        Span<byte> block = stackalloc byte[64];
        Span<ulong> s = stackalloc ulong[8];
        ulong counter = 0;
        int offset = 0;
        while (offset < outputLength)
        {
            acc.CopyTo(s);
            s[4] ^= counter++;
            s[7] ^= DomainKdf + counter;
            Permute(s);
            WriteUInts(s, block);
            int take = Math.Min(64, outputLength - offset);
            block.Slice(0, take).CopyTo(result.AsSpan(offset));
            offset += take;
        }
        CryptographicOperations.ZeroMemory(block);
        return result;
    }

    private static void Absorb(Span<ulong> acc, ReadOnlySpan<byte> data)
    {
        // Sponge pad10*1: если данные ровно кратны 64, нужен отдельный блок паддинга.
        Span<byte> padded = stackalloc byte[64];
        int offset = 0;
        while (true)
        {
            padded.Clear();
            int take = Math.Min(64, data.Length - offset);
            if (take > 0) data.Slice(offset, take).CopyTo(padded);
            if (take < 64) padded[take] = 0x80;
            XorBlock(padded, acc);
            Permute(acc);
            offset += take;
            if (take < 64) break;
        }
        CryptographicOperations.ZeroMemory(padded);
    }

    /// <summary>Потоковый MAC на базе LH-Permute, 256-битный тег.</summary>
    public static byte[] ComputeMac(ReadOnlySpan<byte> macKey, ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertext)
    {
        Span<ulong> s = stackalloc ulong[8];
        InitState(s, macKey, nonce, 0, DomainMac);

        Span<byte> lenBlock = stackalloc byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(lenBlock, (ulong)aad.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(lenBlock.Slice(8), (ulong)ciphertext.Length);
        XorBlock(lenBlock, s);
        Permute(s);

        AbsorbData(s, aad);
        AbsorbData(s, ciphertext);

        s[7] ^= 0x8000000000000000UL;
        Permute(s);
        Permute(s);

        byte[] tag = new byte[TagSize];
        WriteUInts(s, lenBlock);
        lenBlock.Slice(0, TagSize).CopyTo(tag);
        CryptographicOperations.ZeroMemory(lenBlock);
        return tag;
    }

    private static void AbsorbData(Span<ulong> s, ReadOnlySpan<byte> data)
    {
        // Тот же корректный pad10*1, что и в Absorb.
        Span<byte> padded = stackalloc byte[64];
        int offset = 0;
        while (true)
        {
            padded.Clear();
            int take = Math.Min(64, data.Length - offset);
            if (take > 0) data.Slice(offset, take).CopyTo(padded);
            if (take < 64) padded[take] = 0x80;
            XorBlock(padded, s);
            Permute(s);
            offset += take;
            if (take < 64) break;
        }
        CryptographicOperations.ZeroMemory(padded);
    }

    /// <summary>
    /// Шифрование по схеме Encrypt-then-MAC. key — 64 байта, nonce генерируется
    /// вызывающей стороной (256 бит случайности, уникачен для каждого ключа).
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce)
    {
        if (key.Length != KeySize) throw new ArgumentException("Ключ 64 байта", nameof(key));
        if (nonce.Length != NonceSize) throw new ArgumentException("Nonce 32 байта", nameof(nonce));

        byte[] cipher = new byte[plaintext.Length];
        Span<byte> ks = stackalloc byte[64];
        ulong counter = 0;
        int offset = 0;
        while (offset < plaintext.Length)
        {
            KeyStreamBlock(key, nonce, counter++, ks);
            int take = Math.Min(64, plaintext.Length - offset);
            for (int i = 0; i < take; i++)
                cipher[offset + i] = (byte)(plaintext[offset + i] ^ ks[i]);
            offset += take;
        }
        CryptographicOperations.ZeroMemory(ks);

        Span<byte> expanded = stackalloc byte[KeySize * 2];
        DeriveKey(key, nonce, "LH-MAC"u8, KeySize * 2).CopyTo(expanded);
        byte[] tag = ComputeMac(expanded.Slice(KeySize), nonce, aad, cipher);
        CryptographicOperations.ZeroMemory(expanded);

        byte[] result = new byte[TagSize + cipher.Length];
        tag.CopyTo(result, 0);
        cipher.CopyTo(result, TagSize);
        CryptographicOperations.ZeroMemory(cipher);
        return result;
    }

    /// <summary>Проверка тега и расшифрование. Возвращает false при любом изменении данных.</summary>
    public static bool Decrypt(ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, Span<byte> plaintext)
    {
        if (sealedData.Length < TagSize) return false;
        if (plaintext.Length != sealedData.Length - TagSize) return false;
        if (key.Length != KeySize || nonce.Length != NonceSize) return false;

        ReadOnlySpan<byte> tag = sealedData.Slice(0, TagSize);
        ReadOnlySpan<byte> cipher = sealedData.Slice(TagSize);

        Span<byte> expanded = stackalloc byte[KeySize * 2];
        DeriveKey(key, nonce, "LH-MAC"u8, KeySize * 2).CopyTo(expanded);
        byte[] expected = ComputeMac(expanded.Slice(KeySize), nonce, aad, cipher);
        CryptographicOperations.ZeroMemory(expanded);

        bool valid = CryptographicOperations.FixedTimeEquals(tag, expected);
        CryptographicOperations.ZeroMemory(expected);
        if (!valid) return false;

        Span<byte> ks = stackalloc byte[64];
        ulong counter = 0;
        int offset = 0;
        while (offset < cipher.Length)
        {
            KeyStreamBlock(key, nonce, counter++, ks);
            int take = Math.Min(64, cipher.Length - offset);
            for (int i = 0; i < take; i++)
                plaintext[offset + i] = (byte)(cipher[offset + i] ^ ks[i]);
            offset += take;
        }
        CryptographicOperations.ZeroMemory(ks);
        return true;
    }

    /// <summary>Генерация криптостойкого 512-битного ключа.</summary>
    public static byte[] GenerateKey()
    {
        byte[] key = new byte[KeySize];
        RandomNumberGenerator.Fill(key);
        return key;
    }

    /// <summary>Генерация криптостойкого 256-битного nonce.</summary>
    public static byte[] GenerateNonce()
    {
        byte[] nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);
        return nonce;
    }
}

internal static class SpanUInt64Extensions
{
    public static ulong CastToUInt64(this ReadOnlySpan<byte> b) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(b);
}
