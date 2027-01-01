using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Net.Http;

namespace LockHunter.Desktop.Services;

/// <summary>
/// Автоотчёты об ошибках (v1210): каждое необработанное исключение (Dispatcher/AppDomain/Task),
/// а также ручной отчёт из настроек, пишется в %LocalAppData%\LockHunter\reports\crash-*.txt —
/// полный стек, версия, ОС, хвост основного лога и безопасная сводка конфига (БЕЗ секретов пары).
/// Из отчёта можно в один клик открыть предзаполненный GitHub issue или папку с файлами.
/// Частые одинаковые ошибки троттлятся (не чаще раза в 60 сек на ключ) — диалоговый спам невозможен.
/// </summary>
public static class CrashReportService
{
    public static string ReportsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockHunter", "reports");

    private static readonly Dictionary<string, DateTime> _lastByKey = new();
    private static readonly object _gate = new();

    /// <summary>Записать отчёт; возвращает путь к файлу или null при повторе в пределах троттлинга/ошибке записи.</summary>
    public static string? WriteReport(string source, Exception ex, string throttleKey, int throttleSeconds = 60, bool fireAutoSend = true)
    {
        lock (_gate)
        {
            var now = DateTime.Now;
            if (_lastByKey.TryGetValue(throttleKey, out var last) && (now - last).TotalSeconds < throttleSeconds)
                return null;
            _lastByKey[throttleKey] = now;
        }

        string path = Path.Combine(ReportsDir,
            $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
        var sb = new StringBuilder();
        sb.AppendLine("LockHunter crash report");
        sb.AppendLine($"Время: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Источник: {source}");
        sb.AppendLine($"Версия приложения: {SafeVersion()}");
        sb.AppendLine($"ОС: {RuntimeInformation.OSDescription} ({Environment.OSVersion})");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"64-bit процесс: {Environment.Is64BitProcess}");
        sb.AppendLine();
        sb.AppendLine("=== Исключение ===");
        sb.AppendLine(ex.ToString());
        sb.AppendLine();
        sb.AppendLine("=== Сводка конфига (без секретов) ===");
        sb.AppendLine(BuildConfigSummary());
        sb.AppendLine();
        sb.AppendLine("=== Хвост lockhunter.log ===");
        sb.AppendLine(ReadLogTail());

        try
        {
            Directory.CreateDirectory(ReportsDir);
            string text = sb.ToString();
            File.WriteAllText(path, text);
            if (fireAutoSend) FireAutoSend(text, source);
            return path;
        }
        catch { return null; }
    }

    /// <summary>Ручной диагностический отчёт из настроек (без исключения).</summary>
    public static string? WriteManualReport()
    {
        var ex = new Exception("Ручной диагностический отчёт, собранный пользователем из настроек.");
        // Ручной отчёт отправляет сам ManualReport_Click (с силой, мимо троттлинга) — здесь автоотправку не дёргаем, иначе дубль/гонка.
        return WriteReport("manual-settings", ex, "manual", throttleSeconds: 0, fireAutoSend: false);
    }

    private static string SafeVersion()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return info ?? asm.GetName().Version?.ToString() ?? "?";
        }
        catch { return "?"; }
    }

    private static string BuildConfigSummary()
    {
        try
        {
            string cfgPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockHunter", "config.json");
            if (!File.Exists(cfgPath)) return "(config.json не найден)";
            using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
            var r = doc.RootElement;
            string Flag(string name) =>
                r.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null &&
                !(v.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(v.GetString()))
                    ? "да" : "нет";
            string Str(string name) =>
                r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string Num(string name) =>
                r.TryGetProperty(name, out var v) ? v.ToString() : "";
            // Секрет пары и код НЕ включаем намеренно.
            return string.Join(Environment.NewLine, new[]
            {
                $"VolumeGuid привязан: {Flag("VolumeGuid")}",
                $"KeyId прошит: {Flag("KeyId")}",
                $"Телефон привязан: {Flag("PairingId")}",
                $"Тема: {Str("SelectedThemeName")}",
                $"Grace (сек): {Num("GraceSeconds")}",
                $"LockOnBoot: {Num("LockOnBoot")}",
                $"AutoStart: {Num("AutoStart")}",
                $"RelayUrl задан: {Flag("RelayUrl")}",
            });
        }
        catch (Exception ex) { return $"(не удалось прочитать config.json: {ex.Message})"; }
    }

    private static string ReadLogTail()
    {
        try
        {
            string log = App.LogPath;
            if (!File.Exists(log)) return "(лог не найден)";
            var lines = File.ReadAllLines(log);
            int take = Math.Min(lines.Length, 80);
            return string.Join(Environment.NewLine, lines.Skip(lines.Length - take));
        }
        catch { return "(лог недоступен)"; }
    }

    /// <summary>Предзаполненный GitHub issue из текста отчёта (1720 символов — лимит URL разумности).</summary>
    public static string BuildGitHubIssueUrl(string reportText)
    {
        string body = reportText.Length > 1720 ? reportText[..1720] + "\n…(обрезано, полный текст — в файле отчёта)" : reportText;
        string title = "Ошибка LockHunter (автоотчёт)";
        return "https://github.com/GrapeGG-developer/LockHunter/issues/new?title=" +
               Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(body);
    }

    public static void OpenGitHubIssue(string reportText)
    {
        var psi = new ProcessStartInfo(BuildGitHubIssueUrl(reportText)) { UseShellExecute = true };
        Process.Start(psi);
    }

    // ---------- v1211: автоматическая отправка на GitHub (личный токен пользователя) ----------

    private static readonly HttpClient SendHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static DateTime _lastAutoSendAt = DateTime.MinValue;

    static CrashReportService()
    {
        try { SendHttp.DefaultRequestHeaders.UserAgent.ParseAdd("LockHunter-CrashReporter"); } catch { }
    }

    private static (bool Enabled, string? Token) ReadAutoSendSettings()
    {
        try
        {
            string cfgPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockHunter", "config.json");
            if (!File.Exists(cfgPath)) return (false, null);
            using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
            var r = doc.RootElement;
            bool enabled = r.TryGetProperty("AutoCrashReports", out var e) && e.ValueKind == JsonValueKind.True;
            string? token = r.TryGetProperty("CrashReportGitHubToken", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString() : null;
            return (enabled, string.IsNullOrWhiteSpace(token) ? null : token.Trim());
        }
        catch { return (false, null); }
    }

    /// <summary>Отправить отчёт issue на GitHub. Возвращает URL issue или null (выключено/троттлинг/ошибка — ошибка в StartupTrace).</summary>
    public static async Task<string?> SendReportAsync(string reportText, string sourceTitle, bool force = false)
    {
        var (enabled, token) = ReadAutoSendSettings();
        if (!enabled || string.IsNullOrEmpty(token)) return null;

        lock (_gate)
        {
            if (!force && (DateTime.Now - _lastAutoSendAt).TotalMinutes < 5)
            {
                App.StartupTrace("Crash auto-send skipped: throttle (5 мин с прошлой отправки).");
                return null;
            }
            _lastAutoSendAt = DateTime.Now;
        }

        string title = $"[auto-crash] {SafeVersion()} — {sourceTitle}";
        if (title.Length > 180) title = title[..180];
        string body = reportText.Length > 20000 ? reportText[..20000] + "\n…(обрезано при отправке)" : reportText;
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["title"] = title,
            ["body"] = body,
        });

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post,
                "https://api.github.com/repos/GrapeGG-developer/LockHunter/issues");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await SendHttp.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                App.StartupTrace($"Crash auto-send failed: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
                return null;
            }
            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            string? url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            App.StartupTrace($"Crash auto-send OK: {url}");
            return url;
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Crash auto-send failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Задача текущей фоновой автоотправки (для ожидания при фатальном краше AppDomain).</summary>
    public static Task? LastSendTask { get; private set; }

    /// <summary>Человекочитаемое состояние автоотправки — пишется в лог при старте программы.</summary>
    public static string DescribeAutoSendState()
    {
        var (enabled, token) = ReadAutoSendSettings();
        if (!enabled) return "выключена (Настройки → Диагностика)";
        return string.IsNullOrEmpty(token)
            ? "ВКЛЮЧЕНА, но токен GitHub не задан — укажите его в Настройки → Диагностика"
            : "включена, токен задан";
    }

    private static void FireAutoSend(string reportText, string source)
    {
        try
        {
            var (enabled, token) = ReadAutoSendSettings();
            if (!enabled)
            {
                App.StartupTrace("Crash auto-send: отключена в настройках — отчёт только в файл.");
                return;
            }
            if (string.IsNullOrEmpty(token))
            {
                App.StartupTrace("Crash auto-send: включена, но токен GitHub не задан — отчёт только в файл.");
                return;
            }
            App.StartupTrace("Crash auto-send: отправка отчёта на GitHub…");
            LastSendTask = Task.Run(async () =>
            {
                try { await SendReportAsync(reportText, source); } catch { }
            });
        }
        catch { }
    }

    public static void OpenReportsFolder()
    {
        try
        {
            Directory.CreateDirectory(ReportsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ReportsDir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch { /* пользователь откроет сам */ }
    }
}
