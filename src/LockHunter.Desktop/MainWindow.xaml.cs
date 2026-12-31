using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Net.Http;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;
using LockHunter.Core.Protocol;
using LockHunter.Core.Themes;
using LockHunter.Desktop.EmbeddedRelay;
using LockHunter.Desktop.Services;
using System.Windows.Media.Animation;
using LockHunter.Desktop.Views;

namespace LockHunter.Desktop;

/// <summary>
/// Координатор приложения: вотчер USB → grace → блокировка оверлеем;
/// прошивка ключа одной кнопкой; темы; релей аварийной разблокировки; PIN.
/// </summary>
public partial class MainWindow : Window
{
    public bool StartHidden { get; set; }

    private ConfigService? _configService;
    private AppConfig Cfg => _configService!.Config;

    /// <summary>v1.2.0.0: блокировка работает ТОЛЬКО с привязанным телефоном —
    /// чтобы пользователь не закрылся сам, потеряв флешку.</summary>
    private bool PhonePaired =>
        !string.IsNullOrEmpty(Cfg.PairingId) && !string.IsNullOrEmpty(Cfg.PairingSecretBase64);

    private UsbWatcherService? _watcher;
    private TrayService? _tray;
    private readonly RelayClientService _relay = new();
    private EmbeddedRelayService? _embeddedRelay;

    private LockWindow? _lockWindow;
    private bool _locked;
    private bool _exiting;
    private CancellationTokenSource? _graceCts;
    private string? _pendingChallenge;
    private long _pendingExpiresUnix;

    public MainWindow()
    {
        InitializeComponent();

        _configService = new ConfigService();
        Cfg.AppVersion = "1.2.0.3"; // всегда текущая метка, а не та, что осталась в старом config.json

        // --- первичный UI из конфига ---
        RelayUrlText.Text = Cfg.RelayUrl;
        GraceSlider.Value = Cfg.GraceSeconds;
        GraceValueText.Text = $"{Cfg.GraceSeconds} сек";
        LockOnBootCheck.IsChecked = Cfg.LockOnBoot;
        AutoStartCheck.IsChecked = SafeAutoStartEnabled();
        ConfigPathText.Text = _configService.ConfigPath;
        VersionTextBlock.Text = $"LockHunter v{Cfg.AppVersion}";

        RefreshThemeList();
        UpdateBoundKeyUi();
        UpdatePairingUi();
        RefreshDrives();

        // --- вотчер USB ---
        _watcher = new UsbWatcherService(() => Cfg.PublicKeyFingerprint);
        _watcher.KeyInserted += info => Dispatcher.Invoke(() => OnKeyInserted(info));
        _watcher.KeyRemoved += info => Dispatcher.Invoke(() => OnKeyRemoved(info));

        // --- релей ---
        _relay.EnvelopeReceived += env => Dispatcher.Invoke(() => OnRelayEnvelope(env));
        _relay.Log += msg => Log(msg);

        // --- трей ---
        _tray = new TrayService(
            showWindow: () => Dispatcher.Invoke(ShowMainWindow),
            lockNow: () => Dispatcher.Invoke(() => LockNow(force: true)),
            exit: () => Dispatcher.Invoke(ExitApp));

        Loaded += OnLoaded;
        Log("LockHunter запущен. Ожидание USB-ключа…");
        if (_configService!.LastLoadError != null)
            Log($"ВНИМАНИЕ: config.json был повреждён ({_configService.LastLoadError}); бэкап сохранён рядом (.broken-*.bak), настройки начаты с дефолтов — привязку телефона придётся создать заново.");
    }

    // ================= жизненный цикл =================

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Cfg.AutoStart)
        {
            try { AutoStartService.SetEnabled(true); } catch { /* подскажем в настройках */ }
        }
        if (StartHidden) Hide();

        _watcher!.Start();

        // Встроенный localhost-релей (v1.1.0.0): SignalR-хаб внутри приложения, порт 8080.
        _embeddedRelay = new EmbeddedRelayService(8080);
        bool paired = !string.IsNullOrEmpty(Cfg.PairingId) && !string.IsNullOrEmpty(Cfg.PairingSecretBase64);
        _ = Task.Run(async () =>
        {
            try
            {
                await _embeddedRelay.StartAsync();
                Log($"Встроенный релей: {_embeddedRelay.LocalUrl} · телефон (та же Wi-Fi): {_embeddedRelay.LanUrl}");
                Dispatcher.Invoke(() =>
                {
                    EmbeddedRelayUrlText.Text = _embeddedRelay.LanUrl;
                    if (string.IsNullOrWhiteSpace(RelayUrlText.Text) || RelayUrlText.Text.Contains("localhost"))
                        RelayUrlText.Text = _embeddedRelay.LocalUrl;
                    UpdatePairingUi();
                });
            }
            catch (Exception ex)
            {
                Log($"Встроенный релей не запустился: {ex.Message}");
            }

            if (paired)
            {
                try { await ConnectRelayInternal(); }
                catch (Exception ex) { Log($"Релей: автоподключение не удалось: {ex.Message}"); }
            }
        });

        // Авто-проверка обновлений не чаще раза в сутки (тихо, в фоне).
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            try
            {
                if ((DateTime.UtcNow - Cfg.LastUpdateCheckUtc).TotalDays < 1) return;
                var current = Version.TryParse(Cfg.AppVersion, out var v) ? v : new Version(0, 0, 0, 0);
                var info = await UpdateService.CheckAsync(current);
                Cfg.LastUpdateCheckUtc = DateTime.UtcNow;
                _configService!.Save();
                if (info != null)
                {
                    Dispatcher.Invoke(() =>
                    {
                        Log($"Доступно обновление {info.Tag}. Откройте «Настройки» → «Проверить обновления» для установки.");
                        UpdateResultText.Text = $"Доступна версия {info.Tag}. Нажмите «Проверить обновления» для установки в приложении.";
                        _tray?.ShowBalloon("LockHunter", $"Доступна версия {info.Tag}. Откройте Настройки для обновления.");
                    });
                }
            }
            catch { /* тихая проверка: без сети молчим */ }
        });

        if (Cfg.LockOnBoot)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500);
                Dispatcher.Invoke(() =>
                {
                    if (!_watcher!.AnyKeyPresent && !_locked) LockNow();
                });
            });
        }
    }

    private bool SafeAutoStartEnabled()
    {
        try { return AutoStartService.IsEnabled(); } catch { return Cfg.AutoStart; }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void ShowMainWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Второй запуск exe при висящем трее: показать окно, но не поверх активной блокировки.</summary>
    internal void RequestShowFromSecondInstance()
    {
        if (_locked) return;
        ShowMainWindow();
    }

    private void ExitApp()
    {
        _exiting = true;
        _watcher?.Stop();
        _tray?.Dispose();
        _ = _relay.DisposeAsync();
        if (_embeddedRelay != null) _ = _embeddedRelay.DisposeAsync();
        Application.Current.Shutdown();
    }

    // ================= навигация =================

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        StatusPanel.Visibility = tag == "status" ? Visibility.Visible : Visibility.Collapsed;
        ProvisionPanel.Visibility = tag == "provision" ? Visibility.Visible : Visibility.Collapsed;
        ThemesPanel.Visibility = tag == "themes" ? Visibility.Visible : Visibility.Collapsed;
        PhonePanel.Visibility = tag == "phone" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        FrameworkElement shown = tag switch
        {
            "status" => StatusPanel,
            "provision" => ProvisionPanel,
            "themes" => ThemesPanel,
            "phone" => (FrameworkElement)PhonePanel,
            "settings" => (FrameworkElement)SettingsPanel,
            _ => StatusPanel,
        };
        AnimateIn(shown);
    }

    /// <summary>Выезжающая анимация панели: подъём + проявление (CubicEase, 280 мс).</summary>
    private static void AnimateIn(FrameworkElement element)
    {
        element.RenderTransform = new System.Windows.Media.TranslateTransform(0, 18);
        element.Opacity = 0;
        var sb = new Storyboard();
        var animY = new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animY, element);
        Storyboard.SetTargetProperty(animY, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        var animO = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animO, element);
        Storyboard.SetTargetProperty(animO, new PropertyPath("Opacity"));
        sb.Children.Add(animY);
        sb.Children.Add(animO);
        sb.Begin();
    }

    // ================= статус / журнал =================

    private void Log(string msg)
    {
        try { Dispatcher.Invoke(() =>
        {
            LogList.Items.Add($"{DateTime.Now:HH:mm:ss}  {msg}");
            while (LogList.Items.Count > 250) LogList.Items.RemoveAt(0);
            if (LogList.Items.Count > 0)
            {
                LogList.ScrollIntoView(LogList.Items[^1]);
                LogList.SelectedIndex = LogList.Items.Count - 1;
            }
        }); } catch { /* приложение завершается — журнал не обязателен */ }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "Б", "КБ", "МБ", "ГБ" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }

    private void RefreshDrives()
    {
        try { RefreshDrivesCore(); }
        catch (Exception ex) { try { Log($"Список носителей не обновился: {ex.Message}"); } catch { } }
    }

    private void RefreshDrivesCore()
    {
        var drives = ProvisioningService.GetRemovableDrives();

        StatusDrivesList.Items.Clear();
        if (drives.Count == 0)
            StatusDrivesList.Items.Add("Съёмных носителей не найдено — вставьте флешку.");
        foreach (var d in drives)
            StatusDrivesList.Items.Add($"{d.Name}  {d.VolumeLabel}  •  {FormatSize(d.TotalSize)}");

        DriveCombo.Items.Clear();
        foreach (var d in drives)
        {
            string letter = d.Name.TrimEnd('\\').TrimEnd(':');
            DriveCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{letter}:  {d.VolumeLabel}  •  {FormatSize(d.TotalSize)}",
                Tag = letter,
            });
        }
        if (DriveCombo.Items.Count > 0) DriveCombo.SelectedIndex = 0;
    }

    private void RefreshDrives_Click(object sender, RoutedEventArgs e)
    {
        RefreshDrives();
        _watcher?.ScanNow();
        UpdateStatusUi();
    }

    private void UpdateBoundKeyUi()
    {
        VolumeGuidText.Text = Cfg.VolumeGuid?.ToString() ?? "Не прошит — вкладка «Прошивка флешки»";
        KeyIdText.Text = Cfg.KeyId?.ToString() ?? "—";
        FingerprintText.Text = Cfg.PublicKeyFingerprint ?? "—";
    }

    private void UpdateStatusUi()
    {
        bool keyPresent = _watcher?.AnyKeyPresent ?? false;
        var known = _watcher?.KnownKeys.FirstOrDefault();

        if (_locked)
        {
            StatusBadgeText.Text = "ЗАБЛОКИРОВАНО";
            StatusDetailText.Text = "Вставьте прошитый ключ LockHunter, разблокируйте с телефона или введите аварийный PIN на экране блокировки.";
            StatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x14, 0x18));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            SidebarStatusText.Text = "Статус: заблокировано";
        }
        else if (keyPresent)
        {
            StatusBadgeText.Text = "КЛЮЧ НА МЕСТЕ";
            StatusDetailText.Text = known != null
                ? $"Носитель {known.DriveLetter}: • VolumeGuid {known.VolumeGuid}. " +
                  (PhonePaired ? "ПК разблокирован, блокировка активна." : "ПК разблокирован. ВНИМАНИЕ: телефон не привязан — блокировка при вытаскивании отключена до привязки.")
                : "ПК разблокирован.";
            StatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x2E, 0x1A));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            SidebarStatusText.Text = "Статус: ключ на месте";
        }
        else
        {
            StatusBadgeText.Text = "НЕТ КЛЮЧА";
            StatusDetailText.Text = Cfg.VolumeGuid == null
                ? "Ключ ещё не прошит. Откройте вкладку «Прошивка флешки» — одна кнопка отформатирует флешку и запишет LOCK.HUNTER."
                : "Ключ не вставлен. При вытаскивании прошитого ключа экран заблокируется после grace-периода.";
            StatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x33, 0x27, 0x0A));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB3, 0x01));
            SidebarStatusText.Text = "Статус: нет ключа";
        }

        _tray?.SetStatus(keyPresent, _locked);
        _lockWindow?.SetKeyStatus(
            keyPresent ? "Ключ LockHunter обнаружен" : "Ключ LockHunter не обнаружен", keyPresent);
    }

    // ================= ключ: вставлен / вынут =================

    private void OnKeyInserted(KeyDetectedInfo info)
    {
        _graceCts?.Cancel();
        Log($"Ключ обнаружен: {info.DriveLetter}: VolumeGuid={info.VolumeGuid}");

        if (Cfg.VolumeGuid == null)
        {
            // Первое обнаружение прошитого ключа: привязываем его к этому ПК.
            Cfg.VolumeGuid = info.VolumeGuid;
            Cfg.PublicKeyFingerprint = info.Fingerprint;
            _configService!.Save();
            UpdateBoundKeyUi();
            Log("Ключ привязан к этому компьютеру (VolumeGuid + fingerprint сохранены).");
        }

        if (Cfg.VolumeGuid == info.VolumeGuid && _locked)
            UnlockNow("ключ вставлен");
        else
            UpdateStatusUi();
    }

    private void OnKeyRemoved(KeyDetectedInfo info)
    {
        Log($"Ключ вынут ({info.DriveLetter}:). Grace {Cfg.GraceSeconds} сек…");
        PlaySound(Cfg.GetSelectedTheme().AlarmSoundPath);
        UpdateStatusUi();

        _graceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _graceCts = cts;
        int grace = Cfg.GraceSeconds;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(grace), cts.Token);
                Dispatcher.Invoke(() =>
                {
                    if (!(_watcher?.AnyKeyPresent ?? false)) LockNow();
                });
            }
            catch (TaskCanceledException) { /* ключ вернули в grace-период */ }
        });
    }

    // ================= блокировка =================

    private void LockNow_Click(object sender, RoutedEventArgs e) => LockNow(force: true);

    /// <summary>Реальная блокировка: только флешка или телефон (PIN нет).
    /// Без привязанного телефона автоблокировка не включается (force — ручной тест из UI/трея).</summary>
    private void LockNow(bool force = false)
    {
        if (_locked) return;
        if (!force && !PhonePaired)
        {
            Log("Блокировка ОТКЛЮЧЕНА: телефон не привязан. Вкладка «Телефон и релей» → создать пару (QR) — тогда блокировка при вытаскивании ключа включится.");
            UpdateStatusUi();
            return;
        }
        var theme = Cfg.GetSelectedTheme();
        PlaySound(theme.LockSoundPath);
        _lockWindow = new LockWindow(theme, preview: false, pinVerifier: null);
        _lockWindow.Show();
        _locked = true;
        Log($"Экран заблокирован (тема «{theme.Name}»). Разблокировка: флешка или телефон.");
        UpdateStatusUi();
        SendUnlockChallengeIfPaired();
    }

    private void UnlockNow(string reason)
    {
        if (!_locked) { UpdateStatusUi(); return; }
        _lockWindow?.UnlockAndClose();
        _lockWindow = null;
        _locked = false;
        _pendingChallenge = null;
        PlaySound(Cfg.GetSelectedTheme().UnlockSoundPath);
        Log($"Разблокировано: {reason}");
        UpdateStatusUi();
    }


    // ================= прошивка =================

    private async void Provision_Click(object sender, RoutedEventArgs e)
    {
        if (DriveCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string letter)
        {
            MessageBox.Show(this, "Выберите съёмный носитель из списка.", "Прошивка флешки",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"ВСЕ данные на носителе {letter}: будут УНИЧТОЖЕНЫ.\nПродолжить прошивку?",
            "Прошивка флешки", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        ProvisionBtn.IsEnabled = false;
        ProvisionResultText.Text = "Идёт прошивка… не вынимайте флешку!";
        try
        {
            string deviceName = DeviceNameText.Text.Trim();
            if (string.IsNullOrWhiteSpace(deviceName)) deviceName = Environment.MachineName;

            var result = await Task.Run(() => ProvisioningService.Provision(letter, deviceName));

            Cfg.VolumeGuid = result.VolumeGuid;
            Cfg.KeyId = result.KeyId;
            Cfg.PublicKeyFingerprint = result.Fingerprint;
            // Старая пара с телефоном относилась к прежнему ключу — сбрасываем.
            Cfg.PairingId = null;
            Cfg.PairingCode = null;
            Cfg.PairingSecretBase64 = null;
            _configService!.Save();

            UpdateBoundKeyUi();
            UpdatePairingUi();
            RefreshDrives();
            _watcher?.ScanNow();

            ProvisionResultText.Text =
                $"Готово!\nVolumeGUID: {result.VolumeGuid}\nKeyId: {result.KeyId}\nFingerprint: {result.Fingerprint}";
            Log($"Флешка {letter}: прошита. VolumeGuid={result.VolumeGuid}");
            ProvisionResultText.Text += "\n\n⚠ Теперь привяжите ТЕЛЕФОН: вкладка «Телефон и релей» → «Создать пару» → отсканировать QR в приложении телефона. Пока телефон не привязан, блокировка ОТКЛЮЧЕНА — случайно не заблочитесь без ключа.";
            StatusPanel.Visibility = Visibility.Collapsed;
            ProvisionPanel.Visibility = Visibility.Collapsed;
            ThemesPanel.Visibility = Visibility.Collapsed;
            PhonePanel.Visibility = Visibility.Visible;
            SettingsPanel.Visibility = Visibility.Collapsed;
            AnimateIn(PhonePanel);
        }
        catch (Exception ex)
        {
            ProvisionResultText.Text = $"Ошибка: {ex.Message}";
            Log($"Прошивка не удалась: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Прошивка флешки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ProvisionBtn.IsEnabled = true;
        }
    }

    // ================= темы =================

    private void RefreshThemeList()
    {
        var selected = Cfg.GetSelectedTheme();
        ThemeList.ItemsSource = Cfg.AllThemes().ToList();
        for (int i = 0; i < ThemeList.Items.Count; i++)
        {
            if (ThemeList.Items[i] is LockTheme t &&
                (t.Id == selected.Id || t.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase)))
            {
                ThemeList.SelectedIndex = i;
                break;
            }
        }
    }

    private LockTheme? SelectedTheme() => ThemeList.SelectedItem as LockTheme;

    private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedTheme() is { } t) LoadThemeToEditor(t);
    }

    private void LoadThemeToEditor(LockTheme t)
    {
        ThemeNameText.Text = t.Name;
        ThemeBgColorText.Text = t.BackgroundColor;
        ThemeAccentText.Text = t.AccentColor;
        ThemeGradientFromText.Text = t.GradientFrom ?? "";
        ThemeGradientToText.Text = t.GradientTo ?? "";
        ThemeImagePathText.Text = t.ImagePath ?? "";
        ThemeTitleText.Text = t.TitleText;
        ThemeSubtitleText.Text = t.SubtitleText;
        ThemeCustomText.Text = t.CustomText;
        ThemeShowClockCheck.IsChecked = t.ShowClock;
        ThemeShowDateCheck.IsChecked = t.ShowDate;
        ThemeUseLogoCheck.IsChecked = t.UseLogo;
        ThemeShowKeyStatusCheck.IsChecked = t.ShowKeyStatus;
        ThemeLogoSizeSlider.Value = t.LogoSize;
        ThemeLogoOpacitySlider.Value = t.LogoOpacity;
        ThemeTitleSizeSlider.Value = t.TitleFontSize;
        ThemeSubtitleSizeSlider.Value = t.SubtitleFontSize;
        ThemeCustomSizeSlider.Value = t.CustomFontSize;
        ThemeClockSizeSlider.Value = t.ClockFontSize;
        ThemeGradientAngleSlider.Value = t.GradientAngle;
        ThemeImageOpacitySlider.Value = t.ImageOpacity;
        ThemeOverlayOpacitySlider.Value = t.OverlayOpacity;
        ThemeTitleColorText.Text = t.TitleColor ?? "";
        ThemeSubtitleColorText.Text = t.SubtitleColor ?? "";
        ThemeClockColorText.Text = t.ClockColor ?? "";
        ThemeAutoColorCheck.IsChecked = t.AutoTextColor;
        ThemeScanlinesCheck.IsChecked = t.ShowScanlines;
        ThemeVignetteCheck.IsChecked = t.ShowVignette;
        ThemePulseCheck.IsChecked = t.LogoPulse;
        ThemeShineCheck.IsChecked = t.ShineSweep;
        ThemeGlowCheck.IsChecked = t.TextGlow;
        ThemeSecondsCheck.IsChecked = t.ClockSeconds;
        ThemeLockSoundText.Text = t.LockSoundPath ?? "";
        ThemeUnlockSoundText.Text = t.UnlockSoundPath ?? "";
        ThemeAlarmSoundText.Text = t.AlarmSoundPath ?? "";
        ThemeFontCombo.Text = t.FontFamilyName;
        SelectComboByTag(ThemeLogoStyleCombo, t.LogoStyle.ToString());
        SelectComboByTag(ThemeImageFitCombo, t.ImageFit.ToString());

        string tag = ((int)t.BackgroundType).ToString();
        foreach (ComboBoxItem item in ThemeBgTypeCombo.Items)
        {
            if (item.Tag as string == tag) { ThemeBgTypeCombo.SelectedItem = item; break; }
        }
    }

    private void ReadEditorToTheme(LockTheme t)
    {
        if (!string.IsNullOrWhiteSpace(ThemeNameText.Text)) t.Name = ThemeNameText.Text.Trim();
        if (ThemeBgTypeCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out int bg))
            t.BackgroundType = (ThemeBackgroundType)bg;
        t.BackgroundColor = ThemeBgColorText.Text.Trim();
        t.AccentColor = ThemeAccentText.Text.Trim();
        t.GradientFrom = ThemeGradientFromText.Text.Trim();
        t.GradientTo = ThemeGradientToText.Text.Trim();
        t.ImagePath = ThemeImagePathText.Text.Trim();
        t.TitleText = ThemeTitleText.Text;
        t.SubtitleText = ThemeSubtitleText.Text;
        t.CustomText = ThemeCustomText.Text;
        t.ShowClock = ThemeShowClockCheck.IsChecked == true;
        t.ShowDate = ThemeShowDateCheck.IsChecked == true;
        t.UseLogo = ThemeUseLogoCheck.IsChecked == true;
        t.ShowKeyStatus = ThemeShowKeyStatusCheck.IsChecked == true;
        t.LogoSize = ThemeLogoSizeSlider.Value;
        t.LogoOpacity = ThemeLogoOpacitySlider.Value;
        t.TitleFontSize = ThemeTitleSizeSlider.Value;
        t.SubtitleFontSize = ThemeSubtitleSizeSlider.Value;
        t.CustomFontSize = ThemeCustomSizeSlider.Value;
        t.ClockFontSize = ThemeClockSizeSlider.Value;
        t.GradientAngle = ThemeGradientAngleSlider.Value;
        t.ImageOpacity = ThemeImageOpacitySlider.Value;
        t.OverlayOpacity = ThemeOverlayOpacitySlider.Value;
        bool autoColor = ThemeAutoColorCheck.IsChecked == true;
        t.AutoTextColor = autoColor;
        t.TitleColor = autoColor ? null : NullIfBlank(ThemeTitleColorText.Text);
        t.SubtitleColor = autoColor ? null : NullIfBlank(ThemeSubtitleColorText.Text);
        t.ClockColor = autoColor ? null : NullIfBlank(ThemeClockColorText.Text);
        t.ShowScanlines = ThemeScanlinesCheck.IsChecked == true;
        t.ShowVignette = ThemeVignetteCheck.IsChecked == true;
        t.LogoPulse = ThemePulseCheck.IsChecked == true;
        t.ShineSweep = ThemeShineCheck.IsChecked == true;
        t.TextGlow = ThemeGlowCheck.IsChecked == true;
        t.ClockSeconds = ThemeSecondsCheck.IsChecked == true;
        t.LockSoundPath = NullIfBlank(ThemeLockSoundText.Text);
        t.UnlockSoundPath = NullIfBlank(ThemeUnlockSoundText.Text);
        t.AlarmSoundPath = NullIfBlank(ThemeAlarmSoundText.Text);
        if (!string.IsNullOrWhiteSpace(ThemeFontCombo.Text)) t.FontFamilyName = ThemeFontCombo.Text.Trim();
        if (ThemeLogoStyleCombo.SelectedItem is ComboBoxItem ls && int.TryParse(ls.Tag as string, out int lv)) t.LogoStyle = lv;
        if (ThemeImageFitCombo.SelectedItem is ComboBoxItem fi && int.TryParse(fi.Tag as string, out int fv)) t.ImageFit = fv;
    }

    private static string? NullIfBlank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag as string == tag) { combo.SelectedItem = item; break; }
        }
    }

    private static LockTheme CloneTheme(LockTheme t) => new()
    {
        Name = t.Name,
        BackgroundType = t.BackgroundType,
        BackgroundColor = t.BackgroundColor,
        GradientFrom = t.GradientFrom,
        GradientTo = t.GradientTo,
        ImagePath = t.ImagePath,
        UseLogo = t.UseLogo,
        AccentColor = t.AccentColor,
        TitleText = t.TitleText,
        SubtitleText = t.SubtitleText,
        CustomText = t.CustomText,
        ShowClock = t.ShowClock,
        ShowDate = t.ShowDate,
        ShowKeyStatus = t.ShowKeyStatus,
        TitleFontSize = t.TitleFontSize,
        SubtitleFontSize = t.SubtitleFontSize,
        GradientAngle = t.GradientAngle,
        ImageFit = t.ImageFit,
        ImageOpacity = t.ImageOpacity,
        OverlayOpacity = t.OverlayOpacity,
        LogoStyle = t.LogoStyle,
        LogoSize = t.LogoSize,
        LogoOpacity = t.LogoOpacity,
        ClockSeconds = t.ClockSeconds,
        CustomFontSize = t.CustomFontSize,
        ClockFontSize = t.ClockFontSize,
        FontFamilyName = t.FontFamilyName,
        TitleFontWeight = t.TitleFontWeight,
        CharacterSpacing = t.CharacterSpacing,
        TitleColor = t.TitleColor,
        SubtitleColor = t.SubtitleColor,
        ClockColor = t.ClockColor,
        AutoTextColor = t.AutoTextColor,
        TextGlow = t.TextGlow,
        ShowScanlines = t.ShowScanlines,
        ShowVignette = t.ShowVignette,
        LogoPulse = t.LogoPulse,
        ShineSweep = t.ShineSweep,
        LockSoundPath = t.LockSoundPath,
        UnlockSoundPath = t.UnlockSoundPath,
        AlarmSoundPath = t.AlarmSoundPath,
        IsBuiltIn = false,
    };

    private void ThemeNew_Click(object sender, RoutedEventArgs e)
    {
        var src = SelectedTheme() ?? Cfg.GetSelectedTheme();
        var copy = CloneTheme(src);
        copy.Name = src.Name + " (моя)";
        Cfg.CustomThemes.Add(copy);
        _configService!.Save();
        RefreshThemeList();
        ThemeList.SelectedItem = copy;
        LoadThemeToEditor(copy);
        Log($"Создана своя тема «{copy.Name}».");
    }

    private void ThemeSave_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedTheme();
        if (t == null) return;

        if (t.IsBuiltIn)
        {
            // Встроенные не правим: сохраняем как свою копию с текущими полями редактора.
            var copy = CloneTheme(t);
            ReadEditorToTheme(copy);
            Cfg.CustomThemes.Add(copy);
            _configService!.Save();
            RefreshThemeList();
            ThemeList.SelectedItem = copy;
            Log($"Встроенная тема сохранена как своя копия «{copy.Name}».");
        }
        else
        {
            ReadEditorToTheme(t);
            _configService!.Save();
            RefreshThemeList();
            ThemeList.SelectedItem = t;
            Log($"Тема «{t.Name}» сохранена.");
        }
    }

    private void ThemeApply_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedTheme();
        if (t == null) return;
        Cfg.SelectedThemeId = t.IsBuiltIn ? null : t.Id;
        Cfg.SelectedThemeName = t.Name;
        _configService!.Save();
        Log($"Текущая тема заставки: «{t.Name}».");
    }

    private void ThemeSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not Slider s) return;
        var block = FindName(s.Name.Replace("Slider", "Value")) as TextBlock;
        if (block == null) return;
        block.Text = s.Name.Contains("Opacity")
            ? $"{(int)Math.Round(s.Value * 100)}%"
            : s.Name.Contains("Angle") ? $"{(int)Math.Round(s.Value)}°"
            : $"{(int)Math.Round(s.Value)}";
    }

    private System.Windows.Media.MediaPlayer? _soundPlayer;

    private void PlaySound(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            _soundPlayer?.Close();
            _soundPlayer = new System.Windows.Media.MediaPlayer();
            _soundPlayer.Open(new Uri(Path.GetFullPath(path)));
            _soundPlayer.Play();
        }
        catch (Exception ex)
        {
            Log($"Звук не сыграл ({path}): {ex.Message}");
        }
    }

    private void BrowseSound_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Звуки|*.mp3;*.wav|Все файлы|*.*",
            Title = "Выберите свой звук",
        };
        if (dlg.ShowDialog() != true) return;
        string tag = (sender as Button)?.Tag?.ToString() ?? "";
        if (tag == "lock") ThemeLockSoundText.Text = dlg.FileName;
        else if (tag == "unlock") ThemeUnlockSoundText.Text = dlg.FileName;
        else if (tag == "alarm") ThemeAlarmSoundText.Text = dlg.FileName;
    }

    private void TestSound_Click(object sender, RoutedEventArgs e)
    {
        string tag = (sender as Button)?.Tag?.ToString() ?? "";
        string? path = tag == "lock" ? ThemeLockSoundText.Text
            : tag == "unlock" ? ThemeUnlockSoundText.Text
            : ThemeAlarmSoundText.Text;
        if (string.IsNullOrWhiteSpace(path)) { Log("Сначала выберите файл звука."); return; }
        PlaySound(path);
    }

    private async void ResetDrive_Click(object sender, RoutedEventArgs e)
    {
        if (DriveCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string letter)
        {
            MessageBox.Show(this, "Выберите съёмный носитель из списка.", "Сброс флешки",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var confirm = MessageBox.Show(this,
            $"Флешка {letter}: будет отформатирована в ОБЫЧНУЮ (EXFAT) средствами Windows.\nРазметка Hunter (LHFS) и ключ LOCK.HUNTER будут уничтожены.",
            "Сброс флешки в обычную", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        ResetBtn.IsEnabled = false;
        ProvisionResultText.Text = "Идёт сброс флешки в обычную… не вынимайте носитель!";
        try
        {
            await Task.Run(() => ProvisioningService.ResetToNormal(letter));
            Cfg.VolumeGuid = null;
            Cfg.KeyId = null;
            Cfg.PublicKeyFingerprint = null;
            _configService!.Save();
            UpdateBoundKeyUi();
            RefreshDrives();
            _watcher?.ScanNow();
            ProvisionResultText.Text = $"Готово: {letter}: — обычная EXFAT флешка, Hunter удалён.\nПривязка телефона сохранена — можно прошить заново.";
            Log($"Флешка {letter}: сброшена в обычную (EXFAT).");
        }
        catch (Exception ex)
        {
            ProvisionResultText.Text = $"Ошибка сброса: {ex.Message}";
            Log($"Сброс флешки не удался: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Сброс флешки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ResetBtn.IsEnabled = true;
        }
    }

    private void ThemePreview_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedTheme() ?? Cfg.GetSelectedTheme();
        var preview = CloneTheme(t);
        ReadEditorToTheme(preview);
        var w = new LockWindow(preview, preview: true, pinVerifier: null);
        w.Show();
    }

    // ================= телефон / релей =================

    private void UpdatePairingUi()
    {
        PairingIdValueText.Text = Cfg.PairingId ?? "—";
        PairingCodeValueText.Text = Cfg.PairingCode ?? "—";
        PairingQrText.Text = BuildPairingString();
        try
        {
            string ps = PairingQrText.Text;
            PairingQrImage.Source = ps.StartsWith("lockhunter://") ? QrCodeImage.Build(ps) : null;
        }
        catch { PairingQrImage.Source = null; }
    }

    private string BuildPairingString()
    {
        if (string.IsNullOrEmpty(Cfg.PairingId) || string.IsNullOrEmpty(Cfg.PairingSecretBase64))
            return "Пара не создана. Нажмите «Создать пару с телефоном».";
        string relayForPhone = _embeddedRelay?.LanUrl ?? Cfg.RelayUrl;
        return $"lockhunter://pair?pairingId={Cfg.PairingId}&code={Cfg.PairingCode}&secret={Cfg.PairingSecretBase64}&relay={Uri.EscapeDataString(relayForPhone)}";
    }

    private async void CreatePairing_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(Cfg.PairingId))
        {
            var old = MessageBox.Show(this,
                "Создать новую пару? Старая привязка телефона перестанет работать.",
                "Телефон и релей", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (old != MessageBoxResult.Yes) return;
        }

        // Встроенный релей: пара создаётся локально, без HTTP и внешних серверов.
        if (_embeddedRelay is { IsRunning: true })
        {
            var info = _embeddedRelay.Store.CreatePairing();
            Cfg.PairingId = info.PairingId;
            Cfg.PairingCode = info.Code;
            Cfg.PairingSecretBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            Cfg.RelayUrl = _embeddedRelay.LocalUrl;
            RelayUrlText.Text = _embeddedRelay.LocalUrl;
            _configService!.Save();
            UpdatePairingUi();
            Log($"Пара создана локально (встроенный релей): код {Cfg.PairingCode}. Телефону: {_embeddedRelay.LanUrl}");
            try { await ConnectRelayInternal(); }
            catch (Exception ex) { Log($"Релей: подключение не удалось: {ex.Message}"); }
            return;
        }

        Cfg.RelayUrl = RelayUrlText.Text.Trim();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            string url = Cfg.RelayUrl.TrimEnd('/') + "/api/pairings";
            using var resp = await http.PostAsync(url, null);
            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Релей вернул {(int)resp.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            Cfg.PairingId = doc.RootElement.GetProperty("pairingId").GetString();
            Cfg.PairingCode = doc.RootElement.GetProperty("code").GetString();
            Cfg.PairingSecretBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            _configService!.Save();
            UpdatePairingUi();
            Log($"Пара создана: pairingId={Cfg.PairingId}, код {Cfg.PairingCode}. Введите их в приложении телефона.");
            await ConnectRelayInternal();
        }
        catch (Exception ex)
        {
            Log($"Создание пары не удалось: {ex.Message}");
            MessageBox.Show(this,
                $"Не удалось создать пару.\n{ex.Message}\n\nПроверьте, что релей запущен (LockHunter.Relay) и URL верный.",
                "Телефон и релей", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ConnectRelay_Click(object sender, RoutedEventArgs e)
    {
        Cfg.RelayUrl = RelayUrlText.Text.Trim();
        _configService!.Save();
        try { await ConnectRelayInternal(); }
        catch (Exception ex)
        {
            Log($"Релей: подключение не удалось: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Релей", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ConnectRelayInternal()
    {
        if (string.IsNullOrEmpty(Cfg.PairingId) || string.IsNullOrEmpty(Cfg.PairingSecretBase64))
            throw new InvalidOperationException("Пара с телефоном не создана (pairingId/секрет пусты).");
        await _relay.ConnectAsync(Cfg.RelayUrl, Cfg.PairingId, "pc");
    }

    private void SendChallenge_Click(object sender, RoutedEventArgs e) => SendUnlockChallengeIfPaired();

    private void SendUnlockChallengeIfPaired()
    {
        if (string.IsNullOrEmpty(Cfg.PairingId) || string.IsNullOrEmpty(Cfg.PairingSecretBase64))
        {
            Log("Релей: пара с телефоном не создана — challenge не отправлен.");
            return;
        }
        if (!_relay.IsConnected)
        {
            Log("Релей: нет соединения — challenge не отправлен. Проверьте вкладку «Телефон и релей».");
            return;
        }

        _pendingChallenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _pendingExpiresUnix = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        string payload = RelayJson.Serialize(new UnlockChallengePayload
        {
            Challenge = _pendingChallenge,
            ExpiresAtUnix = _pendingExpiresUnix,
        });
        var env = PairingEnvelopeCrypto.Seal(
            RelayMessageType.UnlockChallenge, Cfg.PcId.ToString(), Cfg.PairingId,
            payload, Convert.FromBase64String(Cfg.PairingSecretBase64));

        _ = Task.Run(async () =>
        {
            try
            {
                await _relay.SendEnvelopeAsync(env);
                Log("Релей: challenge отправлен телефону (живёт 5 минут).");
            }
            catch (Exception ex) { Log($"Релей: отправка challenge не удалась: {ex.Message}"); }
        });
    }

    private void OnRelayEnvelope(RelayEnvelope env)
    {
        if (env.Type != RelayMessageType.UnlockResponse)
        {
            Log($"Релей: получено сообщение {env.Type} (игнорирую).");
            return;
        }
        if (string.IsNullOrEmpty(Cfg.PairingSecretBase64))
        {
            Log("Релей: нет секрета пары — не могу проверить ответ телефона.");
            return;
        }

        byte[] secret = Convert.FromBase64String(Cfg.PairingSecretBase64);
        if (!PairingEnvelopeCrypto.TryUnseal(env, secret, out string json, out string err))
        {
            Log($"Релей: ответ телефона не прошёл проверку: {err}");
            return;
        }
        var payload = RelayJson.Deserialize<UnlockResponsePayload>(json);
        if (payload == null) { Log("Релей: пустой payload ответа."); return; }

        if (!_locked) { Log("Релей: телефон ответил, но ПК не заблокирован — игнорирую."); return; }
        if (payload.Challenge != _pendingChallenge) { Log("Релей: challenge не совпал — отказ."); return; }
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > _pendingExpiresUnix) { Log("Релей: challenge истёк — отказ."); return; }

        UnlockNow($"телефон {payload.PhoneDeviceId}");
    }

    // ================= настройки =================

    private void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        Cfg.AutoStart = AutoStartCheck.IsChecked == true;
        try
        {
            AutoStartService.SetEnabled(Cfg.AutoStart);
            _configService!.Save();
            Log($"Автозапуск: {(Cfg.AutoStart ? "включён" : "выключен")}.");
        }
        catch (Exception ex)
        {
            Log($"Автозапуск не удалось изменить: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Автозапуск", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LockOnBoot_Click(object sender, RoutedEventArgs e)
    {
        Cfg.LockOnBoot = LockOnBootCheck.IsChecked == true;
        _configService!.Save();
        Log($"Auto-boot lock: {(Cfg.LockOnBoot ? "включён" : "выключен")}.");
    }

    private void GraceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configService == null) return; // событие при InitializeComponent, конфиг ещё не загружен
        int v = (int)Math.Round(e.NewValue);
        GraceValueText.Text = $"{v} сек";
        Cfg.GraceSeconds = v;
        _configService.Save();
    }


    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        UpdateResultText.Text = "Проверка обновлений…";
        try
        {
            var current = Version.TryParse(Cfg.AppVersion, out var v) ? v : new Version(0, 0, 0, 0);
            var info = await UpdateService.CheckAsync(current);
            Cfg.LastUpdateCheckUtc = DateTime.UtcNow;
            _configService!.Save();
            if (info == null)
            {
                UpdateResultText.Text = $"Установлена последняя версия ({Cfg.AppVersion}).";
                return;
            }

            var confirm = MessageBox.Show(this,
                $"Доступна версия {info.Tag}.\n\nСкачать и установить сейчас? Приложение перезапустится, настройки и привязка телефона сохранятся.",
                "Обновление LockHunter", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                UpdateResultText.Text = $"Доступна версия {info.Tag}: {info.PageUrl}";
                return;
            }

            UpdateResultText.Text = $"Скачивание версии {info.Tag}… 0 МБ";
            var progress = new Progress<long>(done =>
                UpdateResultText.Text = $"Скачивание версии {info.Tag}… {done / 1048576} МБ");
            string appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            await UpdateService.DownloadAndInstallAsync(info, appDir, progress);
            UpdateResultText.Text = "Обновление применено, перезапуск…";
            ExitApp(); // bat-скрипт заменит файлы после выхода и запустит новую версию
        }
        catch (Exception ex)
        {
            UpdateResultText.Text = $"Не удалось проверить/установить обновления: {ex.Message}";
        }
    }
}
