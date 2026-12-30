using System.Diagnostics;
using System.Security.Cryptography;
using LockHunter.Core.Crypto;
using LockHunter.Core.Format;
using LockHunter.Core.Fs;

namespace LockHunter.Cli;

internal static class Program
{
    private const string HunterFileName = "LOCK.HUNTER";

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                PrintHelp();
                return 1;
            }

            string cmd = args[0].ToLowerInvariant();
            string[] rest = args.Skip(1).ToArray();

            return cmd switch
            {
                "provision" => Provision(rest),
                "inspect" => Inspect(rest),
                "verify" => Verify(rest),
                "decrypt-check" => DecryptCheck(rest),
                "bench" => Bench(rest),
                "--help" or "-h" or "help" => Help(),
                _ => Unknown(cmd),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex.Message}");
            return 1;
        }
    }

    // ---------- provision: создать образ носителя + LHFS + LOCK.HUNTER ----------
    private static int Provision(string[] args)
    {
        string image = Req(args, "--image");
        int sizeMb = OptInt(args, "--size-mb", 64);
        string deviceName = Opt(args, "--device-name", Environment.MachineName);
        string? keyOut = Opt(args, "--key-out", null);

        if (sizeMb < 4) throw new ArgumentException("--size-mb должен быть не меньше 4");

        // Создаём файл образа нужного размера (sparse где поддерживается ФС)
        using (var trunc = new FileStream(image, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            trunc.SetLength((long)sizeMb * 1024 * 1024);
        }

        var key = new HunterKey { DeviceName = deviceName, AppVersion = "1.0.0" };

        using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var fs = HunterFileSystem.Create(stream, leaveOpen: true))
        {
            key.VolumeGuid = fs.VolumeGuid;
            byte[] hunter = HunterFormat.Create(key);
            fs.WriteFile(HunterFileName, hunter);
            Console.WriteLine($"Образ создан: {image} ({sizeMb} MiB)");
            Console.WriteLine($"Volume GUID (LHFS): {fs.VolumeGuid}");
            Console.WriteLine($"KeyId:              {key.KeyId}");
            Console.WriteLine($"Файл ключа:         {HunterFileName} ({hunter.Length} байт, ML-DSA-87 подпись)");
            Console.WriteLine($"Fingerprint pubkey: {Fingerprint(key.SigningPublicKeyBase64)}");
        }

        if (keyOut != null)
        {
            File.WriteAllText(keyOut, key.MasterKeyBase64 + "\n");
            Console.WriteLine($"Мастер-ключ (base64) записан в {keyOut} — ВНИМАНИЕ: это секрет, храните офлайн!");
        }
        Console.WriteLine("Готово. Проверка: lockhunter verify --image <образ>");
        return 0;
    }

    // ---------- inspect ----------
    private static int Inspect(string[] args)
    {
        string image = Req(args, "--image");
        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var fs = HunterFileSystem.Open(stream, leaveOpen: true);

        Console.WriteLine($"Volume GUID: {fs.VolumeGuid}");
        Console.WriteLine($"Блоков: {fs.TotalBlocks} x {fs.BlockSize} байт");
        Console.WriteLine("Файлы:");
        foreach (var f in fs.Files)
            Console.WriteLine($"  {f.Name,-24} {f.Length,10} байт  создан {f.CreatedAt:u}");

        if (fs.Files.Any(f => f.Name.Equals(HunterFileName, StringComparison.OrdinalIgnoreCase)))
        {
            byte[] hunter = fs.ReadFile(HunterFileName);
            bool ok = HunterFormat.VerifySignatureOnly(hunter);
            Console.WriteLine(ok
                ? $"{HunterFileName}: подпись ML-DSA-87 валидна"
                : $"{HunterFileName}: ПОДПИСЬ НЕ ВАЛИДНА!");
            return ok ? 0 : 2;
        }
        Console.WriteLine($"{HunterFileName} не найден — это не прошитый ключ LockHunter.");
        return 3;
    }

    // ---------- verify ----------
    private static int Verify(string[] args)
    {
        string image = Req(args, "--image");
        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var fs = HunterFileSystem.Open(stream, leaveOpen: true);

        bool fsOk = fs.VerifyIntegrity(out string report);
        Console.WriteLine(report);
        if (!fsOk)
        {
            Console.WriteLine("LHFS: ЕСТЬ ПОВРЕЖДЕНИЯ");
            return 2;
        }
        Console.WriteLine("LHFS: целостность OK");

        var entry = fs.Files.FirstOrDefault(f => f.Name.Equals(HunterFileName, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            Console.WriteLine("LOCK.HUNTER не найден");
            return 3;
        }
        byte[] hunter = fs.ReadFile(HunterFileName);
        bool sigOk = HunterFormat.VerifySignatureOnly(hunter);
        Console.WriteLine(sigOk ? "Подпись .hunter: OK" : "Подпись .hunter: НЕ ВАЛИДНА");
        return sigOk ? 0 : 2;
    }

    // ---------- decrypt-check: полная расшифровка с известным мастер-ключом ----------
    private static int DecryptCheck(string[] args)
    {
        string image = Req(args, "--image");
        string keyFile = Req(args, "--key-file");
        byte[] master = Convert.FromBase64String(File.ReadAllText(keyFile).Trim());

        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var fs = HunterFileSystem.Open(stream, leaveOpen: true);
        byte[] hunter = fs.ReadFile(HunterFileName);

        if (!HunterFormat.Decrypt(hunter, master, out var parsed, out string err))
        {
            Console.WriteLine($"Расшифровка не удалась: {err}");
            return 2;
        }
        Console.WriteLine($"OK: KeyId={parsed!.KeyId} VolumeGuid={parsed.VolumeGuid} Device={parsed.DeviceName}");
        Console.WriteLine(parsed.VolumeGuid == fs.VolumeGuid
            ? "VolumeGuid в payload совпадает с суперблоком LHFS."
            : "ВНИМАНИЕ: VolumeGuid в payload НЕ совпадает с суперблоком!");
        return parsed.VolumeGuid == fs.VolumeGuid ? 0 : 4;
    }

    // ---------- bench ----------
    private static int Bench(string[] args)
    {
        int mb = OptInt(args, "--mb", 16);
        byte[] plain = RandomNumberGenerator.GetBytes(mb * 1024 * 1024);
        byte[] key = LockHunterCipher.GenerateKey();
        byte[] nonce = LockHunterCipher.GenerateNonce();
        byte[] aad = "bench"u8.ToArray();

        var sw = Stopwatch.StartNew();
        byte[] sealedData = LockHunterCipher.Encrypt(plain, aad, key, nonce);
        sw.Stop();
        double enc = mb / sw.Elapsed.TotalSeconds;

        byte[] back = new byte[plain.Length];
        sw.Restart();
        bool ok = LockHunterCipher.Decrypt(sealedData, aad, key, nonce, back);
        sw.Stop();
        double dec = mb / sw.Elapsed.TotalSeconds;

        Console.WriteLine($"LockHunterStream ({mb} MiB): encrypt {enc:F1} MB/s, decrypt {dec:F1} MB/s, roundtrip={(ok && plain.AsSpan().SequenceEqual(back))}");
        Console.WriteLine("Примечание: самописный шифр, см. docs/CIPHER.md — не аудирован.");
        return ok ? 0 : 1;
    }

    // ---------- helpers ----------
    private static string Fingerprint(string pubKeyBase64) =>
        Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(pubKeyBase64))).ToLowerInvariant();

    private static string Req(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) throw new ArgumentException($"Не указан обязательный аргумент {name}");
        return args[i + 1];
    }

    private static string? Opt(string[] args, string name, string? fallback)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }

    private static int OptInt(string[] args, string name, int fallback)
    {
        string? v = Opt(args, name, null);
        return v != null && int.TryParse(v, out int n) ? n : fallback;
    }

    private static int Help()
    {
        PrintHelp();
        return 0;
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Неизвестная команда: {cmd}");
        PrintHelp();
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            LockHunter CLI — прошивка и проверка USB-ключа (образ носителя)

            Команды:
              provision --image <файл> [--size-mb N] [--device-name ИМЯ] [--key-out <файл>]
                  Создать образ: LHFS (своя ФС с журналом) + LOCK.HUNTER с подписью ML-DSA-87.
                  --key-out: сохранить мастер-ключ (секрет!) для decrypt-check/бэкапа.
              inspect   --image <файл>
                  Список файлов LHFS + проверка подписи LOCK.HUNTER.
              verify    --image <файл>
                  Полная проверка: хеши файлов LHFS + подпись .hunter. Код выхода 0 = OK.
              decrypt-check --image <файл> --key-file <файл с master key base64>
                  Расшифровать payload и сверить VolumeGuid с суперблоком.
              bench [--mb N]
                  Замер скорости LockHunterStream.
            """);
    }
}
