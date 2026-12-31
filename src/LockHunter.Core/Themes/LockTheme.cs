namespace LockHunter.Core.Themes;

public enum ThemeBackgroundType
{
    Solid = 0,
    Gradient = 1,
    Image = 2,
    Logo = 3,
}

/// <summary>
/// Настраиваемая заставка блокировки (v1.2.0.0 — максимальная кастомизация).
/// Старые темы из конфига грузятся нормально: новые поля имеют дефолты.
/// </summary>
public sealed class LockTheme
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Midnight";
    public ThemeBackgroundType BackgroundType { get; set; } = ThemeBackgroundType.Solid;
    public string BackgroundColor { get; set; } = "#0B0E12";
    public string? GradientFrom { get; set; }
    public string? GradientTo { get; set; }
    public double GradientAngle { get; set; } = 45;
    public string? ImagePath { get; set; }
    /// <summary>0=Заполнить экран, 1=Вписать целиком, 2=Растянуть.</summary>
    public int ImageFit { get; set; } = 0;
    public double ImageOpacity { get; set; } = 1.0;
    /// <summary>Затемнение поверх фона (0..0.85) — чёрная вуаль для читаемости текста.</summary>
    public double OverlayOpacity { get; set; }
    public bool UseLogo { get; set; } = true;
    /// <summary>0=Значок (сгенерированная иконка флешка+замок), 1=Флешка с надписью LockHunter.</summary>
    public int LogoStyle { get; set; }
    public double LogoSize { get; set; } = 340;
    public double LogoOpacity { get; set; } = 1.0;
    public string AccentColor { get; set; } = "#F5B301";
    public string TitleText { get; set; } = "LockHunter";
    public string SubtitleText { get; set; } = "Компьютер заблокирован";
    public string CustomText { get; set; } = string.Empty;
    public bool ShowClock { get; set; }
    public bool ClockSeconds { get; set; }
    public bool ShowDate { get; set; }
    public bool ShowKeyStatus { get; set; }
    /// <summary>Подпись-подсказка внизу экрана блокировки («Вставьте прошитую флешку… или кнопкой в телефоне»).
    /// По умолчанию ВЫКЛЮЧЕНА (v1209): подпись убрана с экрана блокировки, включить можно в редакторе тем.</summary>
    public bool ShowUnlockHint { get; set; }
    public double TitleFontSize { get; set; } = 64;
    public double SubtitleFontSize { get; set; } = 20;
    public double CustomFontSize { get; set; } = 16;
    public double ClockFontSize { get; set; } = 110;
    public string FontFamilyName { get; set; } = "Segoe UI";
    /// <summary>Normal/SemiBold/Bold/ExtraBold/Black.</summary>
    public string TitleFontWeight { get; set; } = "Bold";
    public double CharacterSpacing { get; set; }
    /// <summary>Цвета текста; null/пусто = авто (по яркости фона / акцент).</summary>
    public string? TitleColor { get; set; }
    public string? SubtitleColor { get; set; }
    public string? ClockColor { get; set; }
    public bool AutoTextColor { get; set; } = true;
    /// <summary>Неоновое свечение заголовка акцентом (DropShadow).</summary>
    public bool TextGlow { get; set; }
    // --- эффекты v1.2.0.0 ---
    public bool ShowScanlines { get; set; }
    public bool ShowVignette { get; set; }
    public bool LogoPulse { get; set; } = true;
    /// <summary>Бегущий блик по экрану.</summary>
    public bool ShineSweep { get; set; }
    // --- свои звуки (mp3/wav) ---
    public string? LockSoundPath { get; set; }
    public string? UnlockSoundPath { get; set; }
    public string? AlarmSoundPath { get; set; }
    public bool IsBuiltIn { get; set; }
}

public static class BuiltInThemes
{
    public static IReadOnlyList<LockTheme> All { get; } = new List<LockTheme>
    {
        new() { Name = "Midnight", BackgroundColor = "#0B0E12", AccentColor = "#F5B301", IsBuiltIn = true },
        new() { Name = "Tactical HUD", BackgroundType = ThemeBackgroundType.Gradient, GradientFrom = "#0B0E12", GradientTo = "#0E2A33", AccentColor = "#22D3EE", IsBuiltIn = true },
        new() { Name = "Crimson Alert", BackgroundColor = "#14060A", AccentColor = "#EF4444", SubtitleText = "Доступ запрещён", ShowVignette = true, IsBuiltIn = true },
        new() { Name = "Neon Hunter", BackgroundType = ThemeBackgroundType.Gradient, GradientFrom = "#0B0E12", GradientTo = "#1A0B2E", AccentColor = "#A855F7", ShowScanlines = true, TextGlow = true, IsBuiltIn = true },
        new() { Name = "Minimal Light", BackgroundColor = "#F4F5F7", AccentColor = "#0B0E12", SubtitleText = "Компьютер заблокирован", IsBuiltIn = true },
        new() { Name = "Logo Hunter", BackgroundType = ThemeBackgroundType.Logo, LogoStyle = 1, BackgroundColor = "#0B0E12", AccentColor = "#22C55E", IsBuiltIn = true },
    };
}
