using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace LockHunter.Desktop.Services;

/// <summary>Информация о доступном обновлении из GitHub Releases.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string ZipUrl, string PageUrl);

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
/// Система обновлений десктопа: проверка последнего релиза, скачивание zip в фоне
/// и самообновление с перезапуском через bat-скрипт (файлы заменяются после выхода
/// процесса, затем приложение стартует снова). Конфиг в %LocalAppData% при обновлении
/// не трогается — привязка и темы сохраняются.
///
/// Проверка v1.2.0.4+: основной путь — редирект github.com/releases/latest → тег
/// (НЕ тратит квоту api.github.com, из-за которой был 403), API — только фолбэк.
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
                    string page = location!;
                    string zip = $"{WebBase}/releases/download/{tag}/LockHunter-{tag}-win-x64.zip";
                    return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable,
                        new UpdateInfo(latest, tag, zip, page), null);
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
            string? zip = null;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Relay", StringComparison.OrdinalIgnoreCase))
                    {
                        zip = a.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
            // Имя архива детерминировано — если в API ассета нет, строим URL сами.
            zip ??= $"{WebBase}/releases/download/{tag}/LockHunter-{tag}-win-x64.zip";
            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable,
                new UpdateInfo(latest, tag, zip, page), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Offline, null,
                "Не удалось связаться с GitHub (нет сети или соединение блокируется). Проверьте интернет и попробуйте позже.");
        }
    }

    /// <summary>Скачать zip, распаковать и запустить скрипт применения после выхода приложения.</summary>
    public static async Task DownloadAndInstallAsync(
        UpdateInfo info, string appDir, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        string root = Path.Combine(Path.GetTempPath(), "LockHunterUpdate");
        Directory.CreateDirectory(root);
        string zipPath = Path.Combine(root, $"LockHunter-{info.Tag}.zip");

        using (var resp = await DownloadHttp.GetAsync(info.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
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
            $"xcopy /E /Y /Q \"%SRC%\\*\" \"{appDir}\\\" >nul",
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
