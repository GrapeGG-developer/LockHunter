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
    public string? PinSaltBase64 { get; set; }
    public string? PinHashBase64 { get; set; }
    public List<LockTheme> CustomThemes { get; set; } = new();
    public Guid? SelectedThemeId { get; set; }
    public string SelectedThemeName { get; set; } = "Tactical HUD";
    public string AppVersion { get; set; } = "1.1.0.0";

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
        catch
        {
            // Битый конфиг не должен ронять приложение: начинаем с дефолтов.
            Config = new AppConfig();
        }
    }

    public void Save()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
    }
}
