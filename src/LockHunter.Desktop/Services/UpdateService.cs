using System.Net.Http;
using System.Text.Json;

namespace LockHunter.Desktop.Services;

/// <summary>Проверка обновлений через GitHub Releases (публичный репозиторий).</summary>
public static class UpdateService
{
    private const string Repo = "GrapeGG-developer/LockHunter";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<string> CheckForUpdatesAsync(string currentVersion)
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-Updater");
        string url = $"https://api.github.com/repos/{Repo}/releases/latest";
        using var resp = await Http.GetAsync(url);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return "Релизы ещё не опубликованы (репозиторий создан, первый релиз — после сборки на Windows).";
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        string page = doc.RootElement.TryGetProperty("html_url", out var p) ? p.GetString() ?? "" : "";

        string latest = tag.TrimStart('v');
        return latest == currentVersion
            ? $"Установлена последняя версия ({currentVersion})."
            : $"Доступна версия {latest}. Скачать: {page}";
    }
}
