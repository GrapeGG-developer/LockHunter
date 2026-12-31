using System.Net.Http;
using System.Text.Json;

namespace LockHunter.Mobile.Services;

/// <summary>Доступное обновление Android-приложения из GitHub Releases.</summary>
public sealed record MobileUpdateInfo(string Version, string ApkUrl, string PageUrl);

/// <summary>
/// Обновления Android-версии (v1.2.0.3+): проверка последнего релиза на GitHub,
/// сравнение версий и скачивание APK прямо в приложении — без ручного
/// скачивания архива с сайта каждый раз. Установку поверх существующей
/// версии обеспечивает стабильная подпись сборки (секрет репозитория).
/// </summary>
public static class UpdateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Android-Updater");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Android-Updater");
    }

    /// <summary>(Info != null — есть обновление; CheckedOk — GitHub ответил).</summary>
    public static async Task<(MobileUpdateInfo? Info, bool CheckedOk)> CheckAsync(
        string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(
                "https://api.github.com/repos/GrapeGG-developer/LockHunter/releases/latest", ct);
            if (!resp.IsSuccessStatusCode) return (null, false);

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            string ver = tag.TrimStart('v');
            if (!Version.TryParse(ver, out var latest) ||
                !Version.TryParse(currentVersion, out var current) ||
                latest <= current)
            {
                return (null, true);
            }

            string page = root.TryGetProperty("html_url", out var p) ? p.GetString() ?? "" : "";
            string? apk = null;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        apk = a.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
            return apk == null ? (null, true) : (new MobileUpdateInfo(ver, apk, page), true);
        }
        catch
        {
            return (null, false);
        }
    }

    public static async Task DownloadAsync(
        string url, string destinationPath, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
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
}
