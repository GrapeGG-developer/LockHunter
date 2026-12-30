namespace LockHunter.Core.Themes;

public enum ThemeBackgroundType
{
    Solid = 0,
    Gradient = 1,
    Image = 2,
    Logo = 3,
}

/// <summary>
/// Настраиваемая заставка блокировки. Пользователь может создать свои темы
/// (фон, текст, акцентный цвет, часы/дата, логотип).
/// </summary>
public sealed class LockTheme
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Midnight";
    public ThemeBackgroundType BackgroundType { get; set; } = ThemeBackgroundType.Solid;
    public string BackgroundColor { get; set; } = "#0B0E12";
    public string? GradientFrom { get; set; }
    public string? GradientTo { get; set; }
    public string? ImagePath { get; set; }
    public bool UseLogo { get; set; } = true;
    public string AccentColor { get; set; } = "#F5B301";
    public string TitleText { get; set; } = "LockHunter";
    public string SubtitleText { get; set; } = "Компьютер заблокирован";
    public string CustomText { get; set; } = string.Empty;
    public bool ShowClock { get; set; } = true;
    public bool ShowDate { get; set; } = true;
    public bool ShowKeyStatus { get; set; } = true;
    public double TitleFontSize { get; set; } = 64;
    public double SubtitleFontSize { get; set; } = 20;
    public bool IsBuiltIn { get; set; }
}

public static class BuiltInThemes
{
    public static IReadOnlyList<LockTheme> All { get; } = new List<LockTheme>
    {
        new() { Name = "Midnight", BackgroundColor = "#0B0E12", AccentColor = "#F5B301", IsBuiltIn = true },
        new() { Name = "Tactical HUD", BackgroundType = ThemeBackgroundType.Gradient, GradientFrom = "#0B0E12", GradientTo = "#0E2A33", AccentColor = "#22D3EE", IsBuiltIn = true },
        new() { Name = "Crimson Alert", BackgroundColor = "#14060A", AccentColor = "#EF4444", SubtitleText = "Доступ запрещён", IsBuiltIn = true },
        new() { Name = "Neon Hunter", BackgroundType = ThemeBackgroundType.Gradient, GradientFrom = "#0B0E12", GradientTo = "#1A0B2E", AccentColor = "#A855F7", IsBuiltIn = true },
        new() { Name = "Minimal Light", BackgroundColor = "#F4F5F7", AccentColor = "#0B0E12", SubtitleText = "Компьютер заблокирован", IsBuiltIn = true },
        new() { Name = "Logo Hunter", BackgroundType = ThemeBackgroundType.Logo, BackgroundColor = "#0B0E12", AccentColor = "#22C55E", IsBuiltIn = true },
    };
}
