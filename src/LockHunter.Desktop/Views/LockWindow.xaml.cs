using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

namespace LockHunter.Desktop.Views;

/// <summary>
/// Полноэкранный оверлей блокировки (v1.2.0.0): разблокировка ТОЛЬКО прошитой
/// флешкой или подтверждением с телефона. PIN-панель существует лишь в режиме
/// предпросмотра (чтобы видеть вёрстку и закрывать превью), в реальной
/// блокировке она скрыта полностью.
/// </summary>
public partial class LockWindow : Window
{
    private readonly LockTheme _theme;
    private readonly bool _preview;
    private readonly Func<string, bool>? _pinVerifier;
    private readonly DispatcherTimer _timer;
    private bool _allowClose;

    public event Action? UnlockedByPin;

    public LockWindow(LockTheme theme, bool preview = false, Func<string, bool>? pinVerifier = null)
    {
        InitializeComponent();
        _theme = theme;
        _preview = preview;
        _pinVerifier = pinVerifier;

        ApplyTheme();
        UpdateClock();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateClock();
        _timer.Start();

        // PIN — только предпросмотр.
        PinPanelRoot.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        ClosePreviewButton.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        if (!preview)
            HintTextBlock.Text = "Вставьте прошитую флешку LockHunter или подтвердите разблокировку с телефона";

        if (!preview)
        {
            PreviewKeyDown += (_, e) => e.Handled = true;
            PreviewMouseDown += (_, e) => e.Handled = true;
            PreviewMouseWheel += (_, e) => e.Handled = true;
            Deactivated += (_, _) =>
            {
                if (!_allowClose) { Topmost = true; Activate(); }
            };
        }
        else
        {
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        }
    }

    public void SetKeyStatus(string text, bool ok) =>
        KeyStatusTextBlock.Text = text;

    public void UnlockAndClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_preview && !_allowClose)
        {
            e.Cancel = true;
            return;
        }
        _timer.Stop();
        base.OnClosing(e);
    }

    private void PinButton_Click(object sender, RoutedEventArgs e) => TryPin();
    private void ClosePreviewButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TryPin()
    {
        if (_pinVerifier != null && _pinVerifier(PinBox.Password))
        {
            _allowClose = true;
            UnlockedByPin?.Invoke();
            Close();
        }
        else
        {
            KeyStatusTextBlock.Text = "Неверный аварийный PIN";
            PinBox.Clear();
            PinBox.Focus();
        }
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

    private void ApplyTheme()
    {
        TitleTextBlock.Text = _theme.TitleText;
        TitleTextBlock.FontSize = _theme.TitleFontSize;
        SubtitleTextBlock.Text = _theme.SubtitleText;
        SubtitleTextBlock.FontSize = _theme.SubtitleFontSize;
        CustomTextBlock.Text = _theme.CustomText;
        CustomTextBlock.FontSize = _theme.CustomFontSize;
        ClockTextBlock.FontSize = _theme.ClockFontSize;
        KeyStatusTextBlock.Visibility = _theme.ShowKeyStatus ? Visibility.Visible : Visibility.Collapsed;
        KeyStatusTextBlock.Text = "Ключ LockHunter не обнаружен";

        // Шрифт / вес / межбуквенный интервал / свечение
        try { TitleTextBlock.FontFamily = new FontFamily(_theme.FontFamilyName); } catch { /* дефолт */ }
        TitleTextBlock.FontWeight = ParseWeight(_theme.TitleFontWeight);
        // CharacterSpacing в WPF TextBlock нет — поле темы зарезервировано.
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
        OverlayLayer.Opacity = Math.Clamp(_theme.OverlayOpacity, 0, 0.85);

        // Логотип: значок или флешка, размер/прозрачность из темы
        LogoImage.Visibility = _theme.UseLogo ? Visibility.Visible : Visibility.Collapsed;
        LogoImage.Width = Math.Clamp(_theme.LogoSize, 60, 900);
        LogoImage.Height = double.NaN;
        LogoImage.Opacity = Math.Clamp(_theme.LogoOpacity, 0.1, 1);
        LogoImage.Source = LoadBitmap(_theme.LogoStyle == 1
            ? "pack://application:,,,/Assets/logo-transparent.png"
            : "pack://application:,,,/Assets/appicon-generated.png");

        // Эффекты
        ScanlinesLayer.Visibility = _theme.ShowScanlines ? Visibility.Visible : Visibility.Collapsed;
        if (_theme.ShowScanlines) ScanlinesLayer.Background = MakeScanlinesBrush();
        VignetteLayer.Visibility = _theme.ShowVignette ? Visibility.Visible : Visibility.Collapsed;

        if (_theme.LogoPulse && LogoImage.Visibility == Visibility.Visible)
            StartLogoPulse();
        if (_theme.ShineSweep)
            StartShineSweep();
    }

    private void StartLogoPulse()
    {
        LogoImage.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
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
        sb.Begin();
    }

    private void StartShineSweep()
    {
        ShineCanvas.Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(-260, 2400, TimeSpan.FromSeconds(6.5))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Storyboard.SetTarget(anim, ShineCanvas);
        Storyboard.SetTargetProperty(anim, new PropertyPath("Canvas.Left"));
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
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
        Color bg = bgFallback;
        return Luminance(bg) > 0.6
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
        var start = new System.Windows.Point(0.5 - dx * 0.5, 0.5 - dy * 0.5);
        var end = new System.Windows.Point(0.5 + dx * 0.5, 0.5 + dy * 0.5);
        return new LinearGradientBrush(from, to, start, end);
    }

    private static BitmapImage? LoadBitmap(string packUri)
    {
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
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = new Uri(Path.GetFullPath(path));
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
