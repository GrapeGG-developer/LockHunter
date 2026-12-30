using System.Text.Json;
using LockHunter.Core.Themes;
using Xunit;

namespace LockHunter.Tests;

/// <summary>Темы, сохранённые старой версией (без полей v1.2.0.0), должны загружаться с дефолтами.</summary>
public sealed class ThemeBackwardCompatTests
{
    [Fact]
    public void OldThemeJson_WithoutV12Fields_GetsSaneDefaults()
    {
        const string json = """
            {"Name":"Старая тема","BackgroundColor":"#101418","TitleText":"СТОЙ","AccentColor":"#FF0000"}
            """;

        var theme = JsonSerializer.Deserialize<LockTheme>(json);

        Assert.NotNull(theme);
        Assert.Equal("Старая тема", theme!.Name);
        Assert.Equal("СТОЙ", theme.TitleText);
        Assert.Equal(64, theme.TitleFontSize);
        Assert.Equal(340, theme.LogoSize);
        Assert.Equal(1.0, theme.ImageOpacity);
        Assert.Equal(1.0, theme.LogoOpacity);
        Assert.True(theme.AutoTextColor);
        Assert.True(theme.LogoPulse);
        Assert.Equal("Segoe UI", theme.FontFamilyName);
        Assert.False(theme.ShowScanlines);
        Assert.Null(theme.LockSoundPath);
    }
}
