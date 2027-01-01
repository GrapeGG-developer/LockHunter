using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Color = System.Windows.Media.Color;
using LockHunter.Core.Themes;
using LockHunter.Desktop.Services;
using UserControl = System.Windows.Controls.UserControl;
using Point = System.Windows.Point;

namespace LockHunter.Desktop.Views;

/// <summary>
/// Визуальное ядро экрана блокировки (v1.2.0.4+): один и тот же контрол рисуется
/// и в полноэкранном LockWindow, и в живом предпросмотре редактора тем внутри
/// главного окна — то есть предпросмотр честно показывает, как будет выглядеть
/// реальная блокировка. Дизайн-поверхность 1600x900 масштабируется Viewbox'ом,
/// поэтому в маленькой рамке превью всё пропорционально так же, как на весь экран.
/// Аварийного PIN здесь нет и не предвидится: разблокировка — флешка или телефон.
/// </summary>
public partial class LockScreenView : UserControl
{
    private LockTheme _theme = new();
    private readonly DispatcherTimer _timer;
    private Storyboard? _pulseStoryboard;
    private Storyboard? _shineStoryboard;
    private bool _pulseActive;
    private bool _shineActive;

    public LockScreenView()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            try { UpdateClock(); }
            catch (Exception ex) { CrashReportService.WriteReport("LockScreenClock", ex, "lockclock"); }
        };
        _timer.Start();
    }

    public void SetKeyStatus(string text, bool ok) =>
        KeyStatusTextBlock.Text = text;

    public void ApplyTheme(LockTheme theme)
    {
        _theme = theme;

        TitleTextBlock.Text = _theme.TitleText;
        TitleTextBlock.FontSize = _theme.TitleFontSize;
        SubtitleTextBlock.Text = _theme.SubtitleText;
        SubtitleTextBlock.FontSize = _theme.SubtitleFontSize;
        CustomTextBlock.Text = _theme.CustomText;
        CustomTextBlock.FontSize = _theme.CustomFontSize;
        ClockTextBlock.FontSize = _theme.ClockFontSize;
        KeyStatusTextBlock.Visibility = _theme.ShowKeyStatus ? Visibility.Visible : Visibility.Collapsed;
        // Подпись-подсказка внизу — только если включена в теме (по умолчанию выключена, v1209).
        HintTextBlock.Visibility = _theme.ShowUnlockHint ? Visibility.Visible : Visibility.Collapsed;
        KeyStatusTextBlock.Text = "Ключ LockHunter не обнаружен";

        // Шрифт / вес / свечение заголовка
        try { TitleTextBlock.FontFamily = new FontFamily(_theme.FontFamilyName); } catch { /* дефолт */ }
        TitleTextBlock.FontWeight = ParseWeight(_theme.TitleFontWeight);
        TitleTextBlock.Effect = _theme.TextGlow
            ? new DropShadowEffect { Color = ParseColor(_theme.AccentColor, Color.FromRgb(0xF5, 0xB3, 0x01)), BlurRadius = 22, ShadowDepth = 0, Opacity = 0.85 }
            : null;

        Brush accent = ParseBrush(_theme.AccentColor, new SolidColorBrush(Color.FromRgb(0xF5, 0xB3, 0x01)));
        Color bgColor = ParseColor(_theme.BackgroundColor, Color.FromRgb(11, 14, 18));
        Brush mainText = ParseBrushOrAuto(_theme.SubtitleColor, bgColor);
        Brush clockText = ParseBrushOrAuto(_theme.ClockColor, bgColor);

        TitleTextBlock.Foreground = _theme.AutoTextColor || string.IsNullOrWhiteSpace(_theme.TitleColor)
            ? accent
            : ParseBrush(_theme.TitleColor!, accent);
        SubtitleTextBlock.Foreground = mainText;
        ClockTextBlock.Foreground = clockText;
        DateTextBlock.Foreground = clockText;
        CustomTextBlock.Foreground = mainText;
        CustomTextBlock.Opacity = 0.75;

        // Фон
        BgLayer.Background = _theme.BackgroundType switch
        {
            ThemeBackgroundType.Gradient => GradientAtAngle(
                ParseColor(_theme.GradientFrom ?? "#0B0E12", bgColor),
                ParseColor(_theme.GradientTo ?? "#0E2A33", bgColor), _theme.GradientAngle),
            ThemeBackgroundType.Image => ImageBrushOrFallback(_theme.ImagePath, bgColor),
            _ => new SolidColorBrush(bgColor),
        };
        RootGrid.Background = new SolidColorBrush(bgColor); // подложка под letterbox Viewbox'а
        OverlayLayer.Opacity = Math.Clamp(_theme.OverlayOpacity, 0, 0.85);

        // Логотип: значок или флешка, размер/прозрачность из темы
        LogoImage.Visibility = _theme.UseLogo ? Visibility.Visible : Visibility.Collapsed;
        LogoImage.Width = Math.Clamp(_theme.LogoSize, 60, 1200);
        LogoImage.Height = double.NaN;
        LogoImage.Opacity = Math.Clamp(_theme.LogoOpacity, 0.1, 1);
        LogoImage.Source = LoadBitmap(_theme.LogoStyle == 1
            ? "pack://application:,,,/Assets/logo-transparent.png"
            : "pack://application:,,,/Assets/appicon-generated.png");

        // Эффекты
        ScanlinesLayer.Visibility = _theme.ShowScanlines ? Visibility.Visible : Visibility.Collapsed;
        if (_theme.ShowScanlines) ScanlinesLayer.Background = MakeScanlinesBrush();
        VignetteLayer.Visibility = _theme.ShowVignette ? Visibility.Visible : Visibility.Collapsed;

        UpdateClock();
        SyncEffects();
    }

    /// <summary>Анимации не перезапускаем при каждом ApplyTheme (редактор дёргает превью на каждый чих):
    /// живой сториборд остаётся, пока эффект включён в теме.</summary>
    private void SyncEffects()
    {
        bool wantPulse = _theme.LogoPulse && LogoImage.Visibility == Visibility.Visible;
        if (wantPulse && !_pulseActive) StartLogoPulse();
        else if (!wantPulse && _pulseActive)
        {
            _pulseStoryboard?.Stop();
            _pulseActive = false;
        }

        if (_theme.ShineSweep && !_shineActive) StartShineSweep();
        else if (!_theme.ShineSweep && _shineActive)
        {
            _shineStoryboard?.Stop();
            _shineStoryboard = null;
            _shineActive = false;
            ShineCanvas.Visibility = Visibility.Collapsed;
        }
    }

    private void StartLogoPulse()
    {
        LogoImage.RenderTransformOrigin = new Point(0.5, 0.5);
        LogoImage.RenderTransform = new ScaleTransform(1, 1);
        var sb = new Storyboard();
        foreach (var prop in new[] { "ScaleX", "ScaleY" })
        {
            var anim = new DoubleAnimation(1.0, 1.045, TimeSpan.FromSeconds(2.4))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(anim, LogoImage);
            Storyboard.SetTargetProperty(anim,
                new PropertyPath($"(UIElement.RenderTransform).(ScaleTransform.{prop})"));
            sb.Children.Add(anim);
        }
        try { sb.Begin(); }
        catch (Exception ex)
        {
            // Анимация не должна ронять превью/блокировку (известный класс WPF-ошибок Visual-родителя).
            CrashReportService.WriteReport("LogoPulse", ex, "pulse");
            _pulseActive = false;
            return;
        }
        _pulseStoryboard = sb;
        _pulseActive = true;
    }

    private void StartShineSweep()
    {
        ShineCanvas.Visibility = Visibility.Visible;
        // Canvas.Left не работает: сам ShineCanvas — ребёнок Grid, а не Canvas, и прикреплённое
        // свойство на нём не резолвится (InvalidOperationException при Begin). Двигаем холст
        // блика через TranslateTransform — работает при любом родителе.
        ShineCanvas.RenderTransform = new TranslateTransform();
        var anim = new DoubleAnimation(-280, 2000, TimeSpan.FromSeconds(6.5))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Storyboard.SetTarget(anim, ShineCanvas);
        Storyboard.SetTargetProperty(anim,
            new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        var sb = new Storyboard();
        sb.Children.Add(anim);
        try { sb.Begin(); }
        catch (Exception ex)
        {
            CrashReportService.WriteReport("ShineSweep", ex, "shine");
            _shineActive = false;
            return;
        }
        _shineStoryboard = sb;
        _shineActive = true;
    }

    private void UpdateClock()
    {
        ClockTextBlock.Visibility = _theme.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        DateTextBlock.Visibility = _theme.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        var now = DateTime.Now;
        string fmt = _theme.ClockSeconds ? "HH:mm:ss" : "HH:mm";
        ClockTextBlock.Text = now.ToString(fmt, CultureInfo.CurrentCulture);
        DateTextBlock.Text = now.ToString("dddd, d MMMM yyyy", new CultureInfo("ru-RU"));
    }

    private static DrawingBrush MakeScanlinesBrush()
    {
        var drawing = new GeometryDrawing
        {
            Brush = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)),
        };
        drawing.Geometry = new RectangleGeometry(new Rect(0, 3, 4, 1));
        drawing.Freeze();
        var brush = new DrawingBrush(drawing)
        {
            Viewport = new Rect(0, 0, 4, 4),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile,
        };
        brush.Freeze();
        return brush;
    }

    private Brush ParseBrushOrAuto(string? hex, Color bgFallback)
    {
        if (!_theme.AutoTextColor && !string.IsNullOrWhiteSpace(hex))
            return ParseBrush(hex, Brushes.White);
        return Luminance(bgFallback) > 0.6
            ? new SolidColorBrush(Color.FromRgb(17, 20, 24))
            : Brushes.White;
    }

    private static FontWeight ParseWeight(string name) => name switch
    {
        "Normal" => FontWeights.Normal,
        "SemiBold" => FontWeights.SemiBold,
        "ExtraBold" => FontWeights.ExtraBold,
        "Black" => FontWeights.Black,
        _ => FontWeights.Bold,
    };

    private static LinearGradientBrush GradientAtAngle(Color from, Color to, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180.0;
        double dx = Math.Cos(rad), dy = Math.Sin(rad);
        var start = new Point(0.5 - dx * 0.5, 0.5 - dy * 0.5);
        var end = new Point(0.5 + dx * 0.5, 0.5 + dy * 0.5);
        return new LinearGradientBrush(from, to, start, end);
    }

    private static BitmapImage? LoadBitmap(string? packUri)
    {
        if (string.IsNullOrWhiteSpace(packUri)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(packUri);
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    private Brush ImageBrushOrFallback(string? path, Color fallback)
    {
        try
        {
            // Путь из темы: абсолютный — как есть; имя файла — ищем в папке Assets (рядом с программой).
            string? resolved = AssetsCatalog.Resolve(path);
            if (resolved != null)
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = new Uri(Path.GetFullPath(resolved));
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                var brush = new ImageBrush(img) { Opacity = Math.Clamp(_theme.ImageOpacity, 0.1, 1) };
                brush.Stretch = _theme.ImageFit switch
                {
                    1 => Stretch.Uniform,
                    2 => Stretch.Fill,
                    _ => Stretch.UniformToFill,
                };
                return brush;
            }
        }
        catch { /* битая картинка — откат на солид */ }
        return new SolidColorBrush(fallback);
    }

    private static Color ParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private static Brush ParseBrush(string hex, Brush fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return fallback; }
    }

    private static double Luminance(Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}
