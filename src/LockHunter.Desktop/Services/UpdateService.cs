using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace LockHunter.Desktop.Services;

/// <summary>Информация о доступном обновлении из GitHub Releases.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string ZipUrl, string PageUrl);

/// <summary>
/// Система обновлений десктопа (v1.2.0.3+): проверка GitHub Releases,
/// скачивание zip в фоне и самообновление с перезапуском через bat-скрипт
/// (файлы заменяются после выхода процесса, затем приложение стартует снова).
/// Конфиг в %LocalAppData% при обновлении не трогается — привязка и темы сохраняются.
/// </summary>
public static class UpdateService
{
    private const string Repo = "GrapeGG-developer/LockHunter";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
    }

    /// <summary>Есть ли версия новее current? null = актуальная версия или не удалось проверить (сеть).</summary>
    public static async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (!resp.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v'), out var latest) || latest <= current)
            return null;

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
        return zip == null ? null : new UpdateInfo(latest, tag, zip, page);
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

        string srcRoot = File.Exists(Path.Combine(staging, "Desktop", "LockHunter.exe"))
            ? Path.Combine(staging, "Desktop")
            : staging;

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
