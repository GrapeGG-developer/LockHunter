using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LockHunter.Desktop.Services;

/// <summary>Один компонент обновления релиза (v1209: компоненты обновляются независимо).</summary>
/// <param name="Key">desktop | relay | android</param>
/// <param name="Title">Человеческое название для UI.</param>
/// <param name="FileName">Имя ассета в релизе.</param>
/// <param name="Url">Прямая ссылка на скачивание.</param>
/// <param name="Size">Размер в байтах (0 — неизвестен).</param>
/// <param name="Sha256">Контрольная сумма из update-manifest.json (null — не проверяем).</param>
public sealed record UpdateComponent(string Key, string Title, string FileName, string Url, long Size, string? Sha256);

/// <summary>Информация о доступном обновлении из GitHub Releases.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string ZipUrl, string PageUrl,
    IReadOnlyList<UpdateComponent> Components)
{
    public UpdateComponent? DesktopComponent => Components.FirstOrDefault(c => c.Key == "desktop");
}

/// <summary>Итог проверки обновлений: HTTP-ошибки (403/429/offline) НЕ выбрасываются исключением,
/// а возвращаются статусом с человеческим сообщением (фикс v1.2.0.4: раньше юзер видел сырой
/// «403 (rate limit exceeded)» от неавторизованного GitHub API).</summary>
public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    RateLimited,
    Offline,
    Failed,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateInfo? Info, string? Message);

/// <summary>
/// Система обновлений десктопа (v1209 — по компонентам):
/// проверка последнего релиза, скачивание выбранного компонента в фоне
/// (программа Desktop / отдельный Relay / APK телефона — независимо),
/// контрольная сумма SHA-256 по update-manifest.json релиза, самообновление
/// программы с перезапуском через bat-скрипт (файлы заменяются после выхода
/// процесса, затем приложение стартует снова). Конфиг в %LocalAppData% при
/// обновлении не трогается — привязка и темы сохраняются.
///
/// Проверка v1.2.0.4+: основной путь — редирект github.com/releases/latest → тег
/// (НЕ тратит квоту api.github.com, из-за которой был 403), API — только фолбэк.
/// Манифест компонентов (размеры + SHA-256) тянется с обычного download-URL релиза,
/// тоже без API-квоты; если манифеста нет (старые релизы) — детерминированные URL.
/// </summary>
public static class UpdateService
{
    private const string Repo = "GrapeGG-developer/LockHunter";
    private const string WebBase = "https://github.com/" + Repo;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient NoRedirect = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };
    private static readonly HttpClient DownloadHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
        NoRedirect.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
    }

    /// <summary>Собрать компоненты релиза по тегу: сначала пробуем update-manifest.json
    /// (размеры + SHA-256 для desktop/relay), иначе — детерминированные имена файлов.</summary>
    private static async Task<IReadOnlyList<UpdateComponent>> BuildComponentsAsync(string tag, CancellationToken ct)
    {
        // v1212: PC-компоненты — только desktop/updater/assets. Relay встроен в программу,
        // APK телефона с ПК не качается (телефон обновляется сам), поэтому их здесь нет.
        string baseDl = $"{WebBase}/releases/download/{tag}";
        string desktopFile = $"LockHunter-{tag}-win-x64.zip";
        string updaterFile = $"HunterUpdater-{tag}-win-x64.zip";
        string assetsFile = $"LockHunter-Assets-{tag}.zip";
        long desktopSize = 0, updaterSize = 0, assetsSize = 0;
        string? desktopSha = null, updaterSha = null, assetsSha = null;

        try
        {
            string json = await Http.GetStringAsync($"{baseDl}/update-manifest.json", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("components", out var comps))
            {
                if (comps.TryGetProperty("desktop", out var d))
                {
                    desktopFile = GetStr(d, "file") ?? desktopFile;
                    desktopSize = GetLong(d, "size");
                    desktopSha = GetStr(d, "sha256");
                }
                if (comps.TryGetProperty("updater", out var u))
                {
                    updaterFile = GetStr(u, "file") ?? updaterFile;
                    updaterSize = GetLong(u, "size");
                    updaterSha = GetStr(u, "sha256");
                }
                if (comps.TryGetProperty("assets", out var a))
                {
                    assetsFile = GetStr(a, "file") ?? assetsFile;
                    assetsSize = GetLong(a, "size");
                    assetsSha = GetStr(a, "sha256");
                }
            }
        }
        catch { /* манифеста нет или сеть недоступна — детерминированный фолбэк ниже */ }

        return new[]
        {
            new UpdateComponent("desktop", "Программа (Desktop)", desktopFile, $"{baseDl}/{desktopFile}", desktopSize, desktopSha),
            new UpdateComponent("updater", "HunterUpdater", updaterFile, $"{baseDl}/{updaterFile}", updaterSize, updaterSha),
            new UpdateComponent("assets", "Пак Assets", assetsFile, $"{baseDl}/{assetsFile}", assetsSize, assetsSha),
        };
    }

    private static string? GetStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long GetLong(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    /// <summary>Есть ли версия новее current? Исключений по сети/HTTP не бросает (кроме отмены ct).</summary>
    public static async Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken ct = default)
    {
        // --- основной путь: /releases/latest отвечает 302 на /releases/tag/vX.Y.Z.W ---
        try
        {
            using var resp = await NoRedirect.GetAsync(WebBase + "/releases/latest", ct);
            if (resp.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                string? location = resp.Headers.Location?.ToString();
                string? tag = location?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                if (!string.IsNullOrEmpty(tag) && Version.TryParse(tag.TrimStart('v'), out var latest))
                {
                    if (latest <= current)
                        return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, null);
                    var comps = await BuildComponentsAsync(tag, ct);
                    string zip = comps[0].Url;
                    return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable,
                        new UpdateInfo(latest, tag, zip, location!, comps), null);
                }
            }
            // Не-редирект/неожиданный ответ → пробуем API ниже.
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // github.com недоступен — пробуем API; если и он молчит, вернём Offline ниже.
        }

        // --- фолбэк: GitHub REST API ---
        try
        {
            using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(UpdateCheckStatus.RateLimited, null,
                    "GitHub временно ограничил число проверок (лимит запросов с вашего IP). " +
                    "Установленная версия работает как обычно — попробуйте проверить обновления позже.");
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Failed, null,
                    $"GitHub ответил кодом {(int)resp.StatusCode} при проверке обновлений. Попробуйте позже.");
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v'), out var latest) || latest <= current)
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, null);

            string page = root.TryGetProperty("html_url", out var p) ? p.GetString() ?? "" : "";
            var comps = await BuildComponentsAsync(tag, ct);
            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable,
                new UpdateInfo(latest, tag, comps[0].Url, page, comps), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Offline, null,
                "Не удалось связаться с GitHub (нет сети или соединение блокируется). Проверьте интернет и попробуйте позже.");
        }
    }

    /// <summary>Скачать файл по URL в destPath с прогрессом; при заданной SHA-256 — сверить её после скачивания.</summary>
    public static async Task<string> DownloadToFileAsync(string url, string destPath,
        IProgress<long>? progress = null, string? expectedSha256 = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPath))!);
        using (var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            byte[] buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                progress?.Report(done);
            }
        }

        if (!string.IsNullOrEmpty(expectedSha256))
        {
            using var fs = File.OpenRead(destPath);
            string actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(destPath); } catch { }
                throw new InvalidDataException(
                    "Контрольная сумма скачанного файла не совпала с манифестом релиза (SHA-256). Файл удалён, обновление отменено.");
            }
        }
        return destPath;
    }

    /// <summary>Скачать один компонент (Relay/APK) в указанный файл.</summary>
    public static Task<string> DownloadComponentAsync(UpdateComponent component, string destPath,
        IProgress<long>? progress = null, CancellationToken ct = default) =>
        DownloadToFileAsync(component.Url, destPath, progress, component.Sha256, ct);

    /// <summary>Обновить отдельный Relay: скачать zip, распаковать в папку Relay рядом с программой.</summary>
    public static async Task<string> InstallRelayAsync(UpdateComponent component, string exeDir,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        string root = Path.Combine(Path.GetTempPath(), "LockHunterUpdate");
        Directory.CreateDirectory(root);
        string zipPath = Path.Combine(root, component.FileName);
        await DownloadToFileAsync(component.Url, zipPath, progress, component.Sha256, ct);

        string staging = Path.Combine(root, "relay-staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging);

        string? exe = Directory.EnumerateFiles(staging, "*.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (exe == null)
            throw new InvalidDataException("В архиве Relay не найден исполняемый файл.");
        string srcDir = Path.GetDirectoryName(exe)!;

        string destDir = Path.Combine(exeDir, "Relay");
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcDir, file);
            string dest = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
        return destDir;
    }

    /// <summary>Скачать zip программы, распаковать и запустить скрипт применения после выхода приложения.</summary>
    public static async Task DownloadAndInstallAsync(
        UpdateInfo info, string appDir, IProgress<long>? progress = null, string? expectedSha256 = null, CancellationToken ct = default)
    {
        string root = Path.Combine(Path.GetTempPath(), "LockHunterUpdate");
        Directory.CreateDirectory(root);
        string zipPath = Path.Combine(root, $"LockHunter-{info.Tag}.zip");

        await DownloadToFileAsync(info.ZipUrl, zipPath, progress, expectedSha256, ct);

        string staging = Path.Combine(root, "staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging);

        // Раскладки архива: staging/Desktop (старая) или staging/<корень-релиза>/Desktop (v1.2.0.4+: рядом Assets/).
        string? srcRoot = null;
        var candidates = new List<string> { Path.Combine(staging, "Desktop") };
        try
        {
            candidates.AddRange(Directory.GetDirectories(staging).Select(d => Path.Combine(d, "Desktop")));
        }
        catch { /* пустой staging — ниже фолбэк на staging */ }
        foreach (string candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "LockHunter.exe"))) { srcRoot = candidate; break; }
        }
        srcRoot ??= staging;

        string bat = Path.Combine(root, "apply-update.bat");
        File.WriteAllText(bat, string.Join(Environment.NewLine, new[]
        {
            "@echo off",
            "ping 127.0.0.1 -n 4 >nul",
            $"set SRC=\"{srcRoot}\"",
            $"set APPDIR=\"{appDir}\"",
            "xcopy /E /Y /Q \"%SRC%\\*\" \"%APPDIR%\\\" >nul",
            // С v1209 программа — single-file (один exe). Если в новой сборке нет LockHunter.dll,
            // убираем остатки старой папной сборки, иначе в папке останется мусор из десятков dll.
            "if not exist \"%SRC%\\LockHunter.dll\" (del /Q \"%APPDIR%\\*.dll\" >nul 2>&1 & del /Q \"%APPDIR%\\*.pdb\" >nul 2>&1)",
            $"start \"\" \"{Path.Combine(appDir, "LockHunter.exe")}\"",
            "ping 127.0.0.1 -n 2 >nul",
            "del \"%~f0\"",
            "",
        }));

        Process.Start(new ProcessStartInfo(bat)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}
