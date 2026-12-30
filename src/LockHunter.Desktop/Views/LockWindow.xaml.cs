using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;
using Stretch = System.Windows.Media.Stretch;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LockHunter.Core.Themes;

namespace LockHunter.Desktop.Views;

/// <summary>
/// Полноэкранный оверлей блокировки (поверх всех окон, перехватывает ввод).
/// ВАЖНО (честно): это НЕ Secure Desktop Windows и не замена LockWorkStation —
/// оверлей блокирует сценарии случайного/быстрого доступа, но опытный
/// атакующий с доступом к сессии может его обойти. См. docs/ARCHITECTURE.md.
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

        // Мягкая пульсация логотипа (дыхание) — живо, но не раздражает.
        LogoImage.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        LogoImage.RenderTransform = new ScaleTransform(1, 1);
        var pulse = new DoubleAnimation(1.0, 1.045, TimeSpan.FromSeconds(2.4))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        var sb = new Storyboard();
        sb.Children.Add(pulse);
        Storyboard.SetTarget(pulse, LogoImage);
        Storyboard.SetTargetProperty(pulse, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleX)"));
        var pulseY = new DoubleAnimation(1.0, 1.045, TimeSpan.FromSeconds(2.4))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        sb.Children.Add(pulseY);
        Storyboard.SetTarget(pulseY, LogoImage);
        Storyboard.SetTargetProperty(pulseY, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleY)"));
        sb.Begin();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateClock();
        _timer.Start();

        ClosePreviewButton.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;

        if (!preview)
        {
            // Глушим ввод: Ooverlay не даёт кликать/печатать "под собой".
            PreviewKeyDown += (_, e) =>
            {
                // В поле PIN разрешаем ввод, Enter — попытка разблокировки.
                if (e.OriginalSource is PasswordBox)
                {
                    if (e.Key == Key.Enter) TryPin();
                    return;
                }
                e.Handled = true;
            };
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
        ClockTextBlock.Text = now.ToString("HH:mm", CultureInfo.CurrentCulture);
        DateTextBlock.Text = now.ToString("dddd, d MMMM yyyy", new CultureInfo("ru-RU"));
    }

    private void ApplyTheme()
    {
        TitleTextBlock.Text = _theme.TitleText;
        TitleTextBlock.FontSize = _theme.TitleFontSize;
        SubtitleTextBlock.Text = _theme.SubtitleText;
        SubtitleTextBlock.FontSize = _theme.SubtitleFontSize;
        CustomTextBlock.Text = _theme.CustomText;
        KeyStatusTextBlock.Visibility = _theme.ShowKeyStatus ? Visibility.Visible : Visibility.Collapsed;
        KeyStatusTextBlock.Text = "Ключ LockHunter не обнаружен";

        var accent = ParseBrush(_theme.AccentColor, new SolidColorBrush(Color.FromRgb(0xF5, 0xB3, 0x01)));
        TitleTextBlock.Foreground = accent;

        System.Windows.Media.Color bgColor = ParseColor(_theme.BackgroundColor, System.Windows.Media.Color.FromRgb(11, 14, 18));
        Brush mainText = Luminance(bgColor) > 0.6 ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 20, 24)) : Brushes.White;
        SubtitleTextBlock.Foreground = mainText;
        ClockTextBlock.Foreground = mainText;
        DateTextBlock.Foreground = mainText;

        RootGrid.Background = _theme.BackgroundType switch
        {
            ThemeBackgroundType.Gradient => new LinearGradientBrush(
                ParseColor(_theme.GradientFrom ?? "#0B0E12", bgColor),
                ParseColor(_theme.GradientTo ?? "#0E2A33", bgColor), new Point(0, 0), new Point(1, 1)),
            ThemeBackgroundType.Image => ImageBrushOrFallback(_theme.ImagePath, bgColor),
            _ => new SolidColorBrush(bgColor),
        };

        LogoImage.Visibility = (_theme.UseLogo || _theme.BackgroundType == ThemeBackgroundType.Logo)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static System.Windows.Media.Brush ImageBrushOrFallback(string? path, System.Windows.Media.Color fallback)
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
                return new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            }
        }
        catch { /* битая картинка — откат на солид */ }
        return new SolidColorBrush(fallback);
    }

    private static System.Windows.Media.Color ParseColor(string hex, System.Windows.Media.Color fallback)
    {
        try { return (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private static System.Windows.Media.Brush ParseBrush(string hex, System.Windows.Media.Brush fallback)
    {
        try { return new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(hex)); }
        catch { return fallback; }
    }

    private static double Luminance(System.Windows.Media.Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}
