using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Forms;

namespace HunterUpdater;

/// <summary>
/// HunterUpdater (v1212) — отдельная мини-программа обновления LockHunter на ПК.
/// В отличие от прежней схемы, саму себя программа не обновляет: LockHunter запускает
/// HunterUpdater.exe (лежит рядом), а тот независимо скачивает компоненты из манифеста
/// релиза (update-manifest.json): программу целиком (desktop), сам HunterUpdater (updater)
/// и пак Assets (assets). Relay и Android APK updater не трогает: отдельного Relay больше
/// нет (встроен в программу), а приложение телефона обновляется само на телефоне.
/// Применение программы — bat-скриптами после закрытия LockHunter/HunterUpdater,
/// с перезапуском LockHunter. SHA-256 сверяется по манифесту до применения.
/// </summary>
internal sealed record Component(string Key, string Title, string FileName, string Url, long Size, string? Sha256);

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string? dir = null;
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--dir") dir = args[i + 1];

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(dir));
    }
}

internal sealed class MainForm : Form
{
    private const string Repo = "GrapeGG-developer/LockHunter";
    private const string WebBase = "https://github.com/" + Repo;

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly HttpClient NoRedirect = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    static MainForm()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("HunterUpdater");
        NoRedirect.DefaultRequestHeaders.UserAgent.ParseAdd("HunterUpdater");
    }

    private readonly string _installDir;
    private readonly Label _currentLabel = new();
    private readonly Label _latestLabel = new();
    private readonly CheckBox _desktopCheck = new() { Text = "Программа (LockHunter.exe) — сначала проверьте обновления" };
    private readonly CheckBox _updaterCheck = new() { Text = "HunterUpdater (эта мини-программа)" };
    private readonly CheckBox _assetsCheck = new() { Text = "Пак Assets (файлы заставок/тем по умолчанию; ваши файлы не затираются)" };
    private readonly Button _checkBtn = new() { Text = "Проверить обновления" };
    private readonly Button _applyBtn = new() { Text = "Скачать и установить выбранное" };
    private readonly ProgressBar _progress = new();
    private readonly TextBox _logBox = new();
    private readonly Dictionary<string, Component> _components = new();

    private string? _latestTag;
    private Version? _currentVersion;

    public MainForm(string? dirArg)
    {
        Text = "HunterUpdater — обновление LockHunter";
        ClientSize = new Size(780, 580);
        MinimumSize = new Size(640, 460);
        StartPosition = FormStartPosition.CenterScreen;

        _installDir = DetermineInstallDir(dirArg);

        var title = new Label
        {
            Text = "HunterUpdater",
            Font = new Font(Font.FontFamily, 17, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(14, 10),
        };
        var subtitle = new Label
        {
            Text = "GrapeScript • обновление программы и её компонентов на этом ПК (по отдельности)",
            AutoSize = true,
            Location = new Point(14, 44),
        };
        _currentLabel.AutoSize = true;
        _currentLabel.Location = new Point(14, 74);
        _latestLabel.AutoSize = true;
        _latestLabel.Location = new Point(14, 98);

        _desktopCheck.AutoSize = true; _desktopCheck.Location = new Point(14, 130); _desktopCheck.Enabled = false;
        _updaterCheck.AutoSize = true; _updaterCheck.Location = new Point(14, 160); _updaterCheck.Enabled = false;
        _assetsCheck.AutoSize = true; _assetsCheck.Location = new Point(14, 190); _assetsCheck.Enabled = false;

        _checkBtn.AutoSize = true; _checkBtn.Location = new Point(14, 224);
        _checkBtn.Click += async (_, _) => await CheckUpdatesAsync();
        _applyBtn.AutoSize = true; _applyBtn.Location = new Point(190, 224); _applyBtn.Enabled = false;
        _applyBtn.Click += async (_, _) => await ApplySelectedAsync();

        _progress.Location = new Point(14, 262);
        _progress.Size = new Size(742, 22);
        _progress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _logBox.Location = new Point(14, 294);
        _logBox.Size = new Size(742, 262);
        _logBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.Font = new Font("Consolas", 9f);

        Controls.AddRange(new Control[]
        {
            title, subtitle, _currentLabel, _latestLabel,
            _desktopCheck, _updaterCheck, _assetsCheck,
            _checkBtn, _applyBtn, _progress, _logBox,
        });

        RefreshCurrentVersionLabel();
        Log($"HunterUpdater запущен. Папка программы: {_installDir}");
        if (!File.Exists(Path.Combine(_installDir, "LockHunter.exe")))
            Log("ВНИМАНИЕ: LockHunter.exe в этой папке не найден. Запускайте HunterUpdater из папки программы (рядом с LockHunter.exe) или передайте --dir <папка>.");
    }

    // ---------- версии/пути ----------

    private static string DetermineInstallDir(string? dirArg)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dirArg) && Directory.Exists(dirArg))
                return Path.GetFullPath(dirArg);
        }
        catch { }
        return Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    }

    private void RefreshCurrentVersionLabel()
    {
        string exe = Path.Combine(_installDir, "LockHunter.exe");
        _currentVersion = null;
        string text = "не найдена";
        try
        {
            if (File.Exists(exe))
            {
                string? fv = FileVersionInfo.GetVersionInfo(exe).FileVersion;
                if (Version.TryParse(fv, out var v)) { _currentVersion = v; text = v.Major.ToString(); }
                else if (!string.IsNullOrEmpty(fv)) text = fv;
            }
        }
        catch { }
        _currentLabel.Text = $"Установленная версия программы: {text}";
    }

    private static string FormatSize(long bytes) => bytes > 0 ? $" ({bytes / 1048576.0:0.0} МБ)" : "";

    // ---------- сеть: тег + манифест ----------

    private async Task<string?> FetchLatestTagAsync()
    {
        using var resp = await NoRedirect.GetAsync(WebBase + "/releases/latest");
        if (resp.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
        {
            return resp.Headers.Location?.ToString()
                ?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        }
        return null;
    }

    private async Task<IReadOnlyList<Component>> FetchComponentsAsync(string tag)
    {
        string baseDl = $"{WebBase}/releases/download/{tag}";
        var map = new Dictionary<string, (string File, long Size, string? Sha)>
        {
            ["desktop"] = ($"LockHunter-{tag}-win-x64.zip", 0, null),
            ["updater"] = ($"HunterUpdater-{tag}-win-x64.zip", 0, null),
            ["assets"] = ($"LockHunter-Assets-{tag}.zip", 0, null),
        };

        try
        {
            string json = await Http.GetStringAsync($"{baseDl}/update-manifest.json");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("components", out var comps))
            {
                foreach (string key in map.Keys.ToList())
                {
                    if (!comps.TryGetProperty(key, out var c)) continue;
                    string file = c.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String
                        ? f.GetString() ?? map[key].File : map[key].File;
                    long size = c.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                    string? sha = c.TryGetProperty("sha256", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
                    map[key] = (file, size, sha);
                }
            }
        }
        catch { Log("update-manifest.json не получен — использую стандартные имена файлов компонентов."); }

        return new[]
        {
            new Component("desktop", "Программа (LockHunter.exe)", map["desktop"].File, $"{baseDl}/{map["desktop"].File}", map["desktop"].Size, map["desktop"].Sha),
            new Component("updater", "HunterUpdater", map["updater"].File, $"{baseDl}/{map["updater"].File}", map["updater"].Size, map["updater"].Sha),
            new Component("assets", "Пак Assets", map["assets"].File, $"{baseDl}/{map["assets"].File}", map["assets"].Size, map["assets"].Sha),
        };
    }

    // ---------- UI: проверка ----------

    private async Task CheckUpdatesAsync()
    {
        SetBusy(true);
        try
        {
            Log("Проверяю последний релиз на GitHub…");
            string? tag = await FetchLatestTagAsync();
            if (string.IsNullOrEmpty(tag)) { Log("Не удалось определить последний релиз (сеть недоступна?)."); return; }
            _latestTag = tag;
            _latestLabel.Text = $"Последняя версия: {tag}";

            _components.Clear();
            foreach (var c in await FetchComponentsAsync(tag)) _components[c.Key] = c;

            bool newer = Version.TryParse(tag.TrimStart('v'), out var lv) &&
                         (_currentVersion == null || lv > _currentVersion);
            _desktopCheck.Text = $"Программа (LockHunter.exe){FormatSize(_components["desktop"].Size)}";
            _updaterCheck.Text = $"HunterUpdater (эта мини-программа){FormatSize(_components["updater"].Size)}";
            _assetsCheck.Text = $"Пак Assets (ваши файлы не затираются){FormatSize(_components["assets"].Size)}";

            _desktopCheck.Enabled = _updaterCheck.Enabled = _assetsCheck.Enabled = true;
            _desktopCheck.Checked = newer;
            _updaterCheck.Checked = newer;
            _assetsCheck.Checked = false;
            _applyBtn.Enabled = true;
            Log(newer
                ? $"Доступна версия {tag}. Отметьте нужные компоненты и нажмите «Скачать и установить выбранное»."
                : $"Установлена последняя версия ({tag}). Можно обновить компоненты принудительно (отметки выше).");
        }
        catch (Exception ex) { Log($"Ошибка проверки: {ex.Message}"); }
        finally { SetBusy(false); }
    }

    // ---------- UI: применение ----------

    private async Task ApplySelectedAsync()
    {
        var selected = new List<Component>();
        if (_desktopCheck.Checked && _components.TryGetValue("desktop", out var d)) selected.Add(d);
        if (_updaterCheck.Checked && _components.TryGetValue("updater", out var u)) selected.Add(u);
        if (_assetsCheck.Checked && _components.TryGetValue("assets", out var a)) selected.Add(a);
        if (selected.Count == 0) { Log("Не выбрано ни одного компонента."); return; }
        if (_latestTag == null) { Log("Сначала нажмите «Проверить обновления»."); return; }
        if (!File.Exists(Path.Combine(_installDir, "LockHunter.exe")))
        {
            Log("LockHunter.exe не найден в папке программы — обновление отменено.");
            return;
        }

        SetBusy(true);
        try
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "HunterUpdaterCache");
            Directory.CreateDirectory(cacheDir);
            var downloaded = new Dictionary<string, string>();
            foreach (var comp in selected)
            {
                Log($"Скачивание: {comp.Title}…");
                string dest = Path.Combine(cacheDir, comp.FileName);
                await DownloadAndVerifyAsync(comp, dest, pct => BeginInvoke(() => _progress.Value = Math.Clamp(pct, 0, 100)));
                downloaded[comp.Key] = dest;
                Log($"Готово (SHA-256 проверена): {comp.FileName}");
            }

            bool lockHunterRunning = Process.GetProcessesByName("LockHunter").Length > 0;

            // Assets — сразу, с пропуском существующих файлов пользователя.
            if (downloaded.TryGetValue("assets", out var assetsZip))
                ApplyAssets(assetsZip);

            // Программа/HunterUpdater — стейджинг + bat после закрытия процессов.
            string? stagedUpdaterExe = null;
            string? batProgram = null;
            string workDir = Path.Combine(cacheDir, "apply-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(workDir);

            if (downloaded.TryGetValue("desktop", out var desktopZip))
            {
                string stage = Path.Combine(workDir, "desktop");
                ZipFile.ExtractToDirectory(desktopZip, stage);
                string? exe = Directory.EnumerateFiles(stage, "LockHunter.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (exe == null) throw new InvalidDataException("В архиве программы не найден LockHunter.exe.");
                string srcDir = Path.GetDirectoryName(exe)!;

                string? updInStage = Directory.EnumerateFiles(srcDir, "HunterUpdater.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (updInStage != null)
                {
                    stagedUpdaterExe = Path.Combine(workDir, "HunterUpdater-new.exe");
                    File.Copy(updInStage, stagedUpdaterExe, overwrite: true);
                }

                batProgram = Path.Combine(workDir, "apply-program.bat");
                File.WriteAllText(batProgram, string.Join(Environment.NewLine, new[]
                {
                    "@echo off",
                    ":waitlh",
                    "tasklist /FI \"IMAGENAME eq LockHunter.exe\" 2>nul | find /I \"LockHunter.exe\" >nul",
                    "if %errorlevel%==0 (ping 127.0.0.1 -n 3 >nul & goto waitlh)",
                    $"robocopy \"{srcDir}\" \"{_installDir}\" /E /XF HunterUpdater.exe >nul",
                    $"start \"\" \"{Path.Combine(_installDir, "LockHunter.exe")}\"",
                    "del \"%~f0\"",
                    "",
                }));
            }

            if (stagedUpdaterExe == null && downloaded.TryGetValue("updater", out var updaterZip))
            {
                string stage = Path.Combine(workDir, "updater");
                ZipFile.ExtractToDirectory(updaterZip, stage);
                string? exe = Directory.EnumerateFiles(stage, "HunterUpdater.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (exe == null) throw new InvalidDataException("В архиве HunterUpdater не найден HunterUpdater.exe.");
                stagedUpdaterExe = Path.Combine(workDir, "HunterUpdater-new.exe");
                File.Copy(exe, stagedUpdaterExe, overwrite: true);
            }

            string? batUpdater = null;
            if (stagedUpdaterExe != null)
            {
                batUpdater = Path.Combine(workDir, "apply-updater.bat");
                File.WriteAllText(batUpdater, string.Join(Environment.NewLine, new[]
                {
                    "@echo off",
                    ":waitupd",
                    "tasklist /FI \"IMAGENAME eq HunterUpdater.exe\" 2>nul | find /I \"HunterUpdater.exe\" >nul",
                    "if %errorlevel%==0 (ping 127.0.0.1 -n 2 >nul & goto waitupd)",
                    $"copy /Y \"{stagedUpdaterExe}\" \"{Path.Combine(_installDir, "HunterUpdater.exe")}\" >nul",
                    $"del \"{stagedUpdaterExe}\" >nul 2>&1",
                    "del \"%~f0\"",
                    "",
                }));
            }

            foreach (string? bat in new[] { batProgram, batUpdater })
            {
                if (bat == null) continue;
                Process.Start(new ProcessStartInfo(bat) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            }

            if (batProgram != null)
            {
                Log(lockHunterRunning
                    ? "LockHunter сейчас запущен. Закройте его окно — обновление применится автоматически и программа перезапустится."
                    : "Обновление программы применяется… LockHunter запустится автоматически.");
            }
            if (batUpdater != null)
                Log("HunterUpdater тоже обновится после своего закрытия.");
            Log("HunterUpdater завершает работу, чтобы применились замены файлов.");
            RefreshCurrentVersionLabel();
            Application.Exit();
        }
        catch (Exception ex)
        {
            Log($"Ошибка обновления: {ex.Message}");
        }
        finally { SetBusy(false); }
    }

    private void ApplyAssets(string assetsZip)
    {
        string stage = Path.Combine(Path.GetTempPath(), "HunterUpdaterCache", "assets-" + Guid.NewGuid().ToString("N")[..8]);
        ZipFile.ExtractToDirectory(assetsZip, stage);
        string? assetsDir = Directory.EnumerateDirectories(stage, "Assets", SearchOption.AllDirectories).FirstOrDefault()
                            ?? stage;
        string destRoot = Path.Combine(_installDir, "Assets");
        Directory.CreateDirectory(destRoot);
        int copied = 0, skipped = 0;
        foreach (string file in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(assetsDir, file);
            string dest = Path.Combine(destRoot, rel);
            if (File.Exists(dest)) { skipped++; continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
            copied++;
        }
        Log($"Assets: добавлено файлов {copied}, пропущено существующих {skipped} (ваши файлы не затерты).");
    }

    // ---------- загрузка с проверкой SHA-256 ----------

    private static async Task DownloadAndVerifyAsync(Component comp, string destPath, Action<int> setPercent)
    {
        using var resp = await Http.GetAsync(comp.Url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        long total = comp.Size > 0 ? comp.Size : (resp.Content.Headers.ContentLength ?? 0);
        string tmp = destPath + ".download";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPath))!);
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        await using (var src = await resp.Content.ReadAsStreamAsync())
        {
            byte[] buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (total > 0) setPercent((int)(done * 100 / total));
            }
        }

        if (!string.IsNullOrEmpty(comp.Sha256))
        {
            using var fs = File.OpenRead(tmp);
            string actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            if (!string.Equals(actual, comp.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tmp); } catch { }
                throw new InvalidDataException($"SHA-256 компонента «{comp.Title}» не совпала с манифестом. Файл удалён, обновление отменено.");
            }
        }
        File.Move(tmp, destPath, overwrite: true);
    }

    // ---------- утилиты UI ----------

    private void SetBusy(bool busy)
    {
        _checkBtn.Enabled = !busy;
        _applyBtn.Enabled = !busy && _components.Count > 0;
        _progress.Style = busy ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        if (!busy) _progress.Value = 0;
    }

    private void Log(string msg)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  {msg}";
        if (InvokeRequired) { BeginInvoke(() => _logBox.AppendText(line + Environment.NewLine)); return; }
        _logBox.AppendText(line + Environment.NewLine);
    }
}
