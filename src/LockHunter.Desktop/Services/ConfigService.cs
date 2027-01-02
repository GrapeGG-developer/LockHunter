using System.Text.Json;
using System.IO;
using LockHunter.Core.Themes;

namespace LockHunter.Desktop.Services;

/// <summary>Локальная конфигурация LockHunter (%LocalAppData%\LockHunter\config.json).</summary>
public sealed class AppConfig
{
    public Guid PcId { get; set; } = Guid.NewGuid();
    public string RelayUrl { get; set; } = "http://localhost:8080";
    public int GraceSeconds { get; set; } = 2;
    public bool AutoStart { get; set; } = true;
    public bool LockOnBoot { get; set; }
    public Guid? VolumeGuid { get; set; }
    public Guid? KeyId { get; set; }
    public string? PublicKeyFingerprint { get; set; }
    public string? PairingId { get; set; }
    public string? PairingCode { get; set; }
    public string? PairingSecretBase64 { get; set; }
    // Аварийного PIN на ПК больше нет (удалён в v1.2.0.4): старые поля PinSaltBase64/PinHashBase64
    // из config.json просто игнорируются при загрузке и исчезают при следующей записи.
    public List<LockTheme> CustomThemes { get; set; } = new();
    public Guid? SelectedThemeId { get; set; }
    public string SelectedThemeName { get; set; } = "Tactical HUD";
    public string AppVersion { get; set; } = "1218";
    /// <summary>Когда последний раз проверяли обновления (авто-проверка не чаще раза в сутки).</summary>
    public DateTime LastUpdateCheckUtc { get; set; } = DateTime.MinValue;
    /// <summary>Автоматически отправлять отчёты об ошибках на GitHub (v1211). Работает только с личным токеном ниже.</summary>
    public bool AutoCrashReports { get; set; }
    /// <summary>Личный fine-grained токен GitHub с правом Issues:write ТОЛЬКО на репозиторий LockHunter.
    /// Хранится локально в config.json (как и секрет пары), в отчёты НЕ попадает. Пусто = автоотправка выключена.</summary>
    public string? CrashReportGitHubToken { get; set; }

    public LockTheme GetSelectedTheme()
    {
        var all = new List<LockTheme>();
        all.AddRange(CustomThemes);
        all.AddRange(BuiltInThemes.All);
        return all.FirstOrDefault(t => SelectedThemeId.HasValue && t.Id == SelectedThemeId.Value)
            ?? all.FirstOrDefault(t => t.Name.Equals(SelectedThemeName, StringComparison.OrdinalIgnoreCase))
            ?? BuiltInThemes.All[0];
    }

    public IReadOnlyList<LockTheme> AllThemes()
    {
        var list = new List<LockTheme>();
        list.AddRange(BuiltInThemes.All);
        list.AddRange(CustomThemes);
        return list;
    }
}

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string ConfigPath { get; }
    public AppConfig Config { get; private set; } = new();
    /// <summary>Ошибка загрузки config.json (если файл был битым) — для лога в UI.</summary>
    public string? LastLoadError { get; private set; }

    public ConfigService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockHunter");
        Directory.CreateDirectory(dir);
        ConfigPath = Path.Combine(dir, "config.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (loaded != null) Config = loaded;
            }
        }
        catch (Exception ex)
        {
            // Битый конфиг не должен ронять приложение: сохраняем повреждённый файл
            // в бэкап (привязка/темы восстановимы вручную) и начинаем с дефолтов.
            LastLoadError = ex.Message;
            try
            {
                string backup = ConfigPath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bak";
                File.Copy(ConfigPath, backup);
            }
            catch { /* бэкап не критичен */ }
            Config = new AppConfig();
        }
    }

    public void Save()
    {
        // Атомарная запись: временный файл + замена со старым бэкапом config.json.bak.
        // Раньше обрыв записи = битый конфиг = потеря привязки телефона при следующем старте.
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOptions));
        if (File.Exists(ConfigPath))
            File.Replace(tmp, ConfigPath, ConfigPath + ".bak");
        else
            File.Move(tmp, ConfigPath);
    }
}
