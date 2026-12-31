using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;

namespace LockHunter.Mobile;

/// <summary>
/// v1.2.0.0: привязка ТОЛЬКО по QR (камера). Challenge приходит локальным
/// уведомлением (push-lite), подтверждение — отпечатком пальца.
/// </summary>
public partial class MainPage : ContentPage
{
    private readonly RelayPhoneService _relay;
    private readonly IBiometricAuth _biometric;

    public MainPage(RelayPhoneService relay, IBiometricAuth biometric)
    {
        CrashLog.WriteInfo("MainPage ctor enter");
        InitializeComponent();
        CrashLog.WriteInfo("MainPage XAML loaded");
        _relay = relay;
        _biometric = biometric;

        try
        {
        // Локальное «push»: уведомление о challenge, даже если приложение свёрнуто.
        RelayPhoneService.ChallengeNotifier = () =>
        {
            try { LocalNotifier.ShowChallenge(); } catch { /* нет разрешения — не падаем */ }
        };

        if (!string.IsNullOrEmpty(PairingStore.RelayUrl))
            RelayUrlEntry.Text = PairingStore.RelayUrl;

        _relay.Log += msg => MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = msg);
        _relay.ChallengeReceived += _ =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ChallengeLabel.Text = "ПК ждёт подтверждения! Нажмите кнопку ниже и приложите палец.";
                UnlockButton.IsEnabled = true;
                StatusLabel.Text = "Challenge получен от релея.";
            });

        if (!string.IsNullOrEmpty(PairingStore.SecretBase64))
            StatusLabel.Text = "Есть сохранённая привязка — подключение выполнится автоматически.";
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            try { StatusLabel.Text = $"Ошибка инициализации: {ex.Message}"; } catch { }
        }
        CrashLog.WriteInfo("MainPage ctor done");
    }

    protected override async void OnAppearing()
    {
        RefreshDiagLabel();
        CrashLog.WriteInfo("MainPage OnAppearing");
        base.OnAppearing();
        try
        {
            if (_relay.IsConnected) return;
            string pid = PairingStore.PairingId;
            string secret = PairingStore.SecretBase64;
            if (!string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(secret))
            {
                try
                {
                    await ConnectInternalAsync(PairingStore.RelayUrl, pid, secret);
                }
                catch (Exception ex)
                {
                    StatusLabel.Text = $"Автоподключение не удалось: {ex.Message}";
                }
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            try { StatusLabel.Text = $"Ошибка при старте: {ex.Message}"; } catch { }
        }

        // Тихая автопроверка обновлений не чаще раза в сутки.
        try
        {
            long lastTicks = Preferences.Get("lh_lastupd", 0L);
            if (DateTime.UtcNow.Ticks - lastTicks > TimeSpan.FromDays(1).Ticks)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (info, ok) = await UpdateService.CheckAsync(AppInfo.Current.VersionString);
                        if (!ok) return;
                        Preferences.Set("lh_lastupd", DateTime.UtcNow.Ticks);
                        if (info != null)
                        {
                            MainThread.BeginInvokeOnMainThread(() =>
                                StatusLabel.Text = $"Доступно обновление {info.Version} — нажмите «Проверить обновления и установить».");
                        }
                    }
                    catch { /* тихо */ }
                });
            }
        }
        catch { /* автопроверка не критична */ }
    }


    private string? _crashTailCache;

    /// <summary>v1210: сводка диагностики на главном экране (видна даже при частично рабочем старте).</summary>
    private void RefreshDiagLabel()
    {
        try
        {
            _crashTailCache = CrashLog.ReadTail(1200);
            DiagLabel.Text = $"Версия {AppInfo.Current.VersionString} ({DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, Android {DeviceInfo.Current.VersionString}).\n" +
                (_crashTailCache == null
                    ? "lockhunter-crash.txt не найден ни в одном каталоге — приложение не доходит до managed-кода. Пришлите скриншот этого экрана."
                    : "Последние маркеры запуска:\n" + _crashTailCache);
        }
        catch (Exception ex)
        {
            DiagLabel.Text = $"Диагностика недоступна: {ex.Message}";
        }
    }

    private async void CopyReport_Clicked(object? sender, EventArgs e)
    {
        string tail = _crashTailCache ?? CrashLog.ReadTail(1600) ?? "(lockhunter-crash.txt не найден)";
        string report = $"LockHunter Android {AppInfo.Current.VersionString}\n{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, Android {DeviceInfo.Current.VersionString}\n\n{tail}";
        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.SetTextAsync(report);
            StatusLabel.Text = "Отчёт скопирован в буфер обмена — вставьте его в сообщение разработчику.";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось скопировать отчёт: {ex.Message}";
        }
    }

    private async void SendReport_Clicked(object? sender, EventArgs e)
    {
        string tail = _crashTailCache ?? CrashLog.ReadTail(1600) ?? "(lockhunter-crash.txt не найден)";
        string body = $"LockHunter Android {AppInfo.Current.VersionString}\n{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, Android {DeviceInfo.Current.VersionString}\n\n{tail}";
        if (body.Length > 1700) body = body[..1700] + "\n…(обрезано)";
        string url = "https://github.com/GrapeGG-developer/LockHunter/issues/new?title=" +
                     Uri.EscapeDataString("Android: проблема запуска (автоотчёт)") +
                     "&body=" + Uri.EscapeDataString(body);
        try
        {
            await Browser.OpenAsync(url, BrowserLaunchMode.SystemPreferred);
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось открыть браузер: {ex.Message}. Используйте «Скопировать отчёт».";
        }
    }

    private async void Scan_Clicked(object? sender, EventArgs e)
    {
        var status = await Permissions.RequestAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            StatusLabel.Text = "Нужен доступ к камере для сканирования QR. Можно также вставить текст привязки из буфера обмена (кнопка ниже).";
            return;
        }
        try
        {
            // v1208: сканирование — отдельный нативный экран (Camera2 + ZXing core).
            // ZXing.Net.Maui убран: его инициализация на старте давала чёрный экран.
            StatusLabel.Text = "Наведите камеру на QR-код на экране ПК…";
            string? text = await QrScanActivity.ScanAsync();
            if (string.IsNullOrEmpty(text))
            {
                StatusLabel.Text = "Сканирование отменено или камера недоступна. Попробуйте ещё раз или вставьте текст привязки из буфера (кнопка ниже).";
                return;
            }
            await HandlePairingTextAsync(text);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            StatusLabel.Text = $"Камера недоступна: {ex.Message}";
        }
    }

    /// <summary>Запасной путь привязки без камеры: текст lockhunter://… из буфера обмена (например, присланный с ПК).</summary>
    private async void Paste_Clicked(object? sender, EventArgs e)
    {
        try
        {
            string? text = await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                StatusLabel.Text = "Буфер обмена пуст. Скопируйте строку привязки lockhunter://… и нажмите кнопку ещё раз.";
                return;
            }
            await HandlePairingTextAsync(text);
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось прочитать буфер обмена: {ex.Message}";
        }
    }

    private async Task HandlePairingTextAsync(string text)
    {
        if (!PairingStore.TryParsePairingString(text,
                out string pairingId, out string code, out string secret, out string relayUrl))
        {
            StatusLabel.Text = "Это не QR привязки LockHunter. Отсканируйте код на экране ПК (вкладка «Телефон и релей»).";
            return;
        }

        string url = !string.IsNullOrEmpty(relayUrl) ? relayUrl : (RelayUrlEntry.Text?.Trim() ?? string.Empty);
        RelayUrlEntry.Text = url;
        PairingStore.Save(url, pairingId, code, secret);
        StatusLabel.Text = "QR принят, подключаюсь к релею…";
        try
        {
            await ConnectInternalAsync(url, pairingId, secret);
            StatusLabel.Text = "Привязано и подключено. Если ПК заблокируется — придёт уведомление.";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось подключиться: {ex.Message}";
        }
    }

    private async void CheckUpdates_Clicked(object? sender, EventArgs e)
    {
        StatusLabel.Text = "Проверка обновлений…";
        try
        {
            string current = AppInfo.Current.VersionString;
            var (info, ok) = await UpdateService.CheckAsync(current);
            Preferences.Set("lh_lastupd", DateTime.UtcNow.Ticks);
            if (!ok)
            {
                StatusLabel.Text = "Не удалось проверить обновления (нет сети или GitHub недоступен).";
                return;
            }
            if (info == null)
            {
                StatusLabel.Text = $"Установлена последняя версия ({current}).";
                return;
            }

            string apkPath = UpdateInstaller.CacheApkPath(info.Version);
            if (!File.Exists(apkPath))
            {
                StatusLabel.Text = $"Найдена версия {info.Version}. Скачиваю обновление…";
                var progress = new Progress<long>(done =>
                    MainThread.BeginInvokeOnMainThread(() =>
                        StatusLabel.Text = $"Скачиваю обновление {info.Version}… {done / 1048576} МБ"));
                await UpdateService.DownloadAsync(info.ApkUrl, apkPath, progress);
            }

            if (!UpdateInstaller.CanInstallPackages())
            {
                StatusLabel.Text = $"Обновление {info.Version} скачано. Разрешите установку неизвестных приложений для LockHunter — и нажмите кнопку ещё раз.";
                UpdateInstaller.OpenInstallPermissionSettings();
                return;
            }

            StatusLabel.Text = $"Устанавливаю версию {info.Version}…";
            UpdateInstaller.OpenApk(apkPath);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            StatusLabel.Text = $"Ошибка обновления: {ex.Message}";
        }
    }

    private async void ManualReconnect_Clicked(object? sender, EventArgs e)
    {
        string pid = PairingStore.PairingId;
        string secret = PairingStore.SecretBase64;
        if (string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(secret))
        {
            StatusLabel.Text = "Нет привязки. Сначала отсканируйте QR на экране ПК.";
            return;
        }
        string url = RelayUrlEntry.Text?.Trim() ?? string.Empty;
        PairingStore.RelayUrl = url;
        try
        {
            await ConnectInternalAsync(url, pid, secret);
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось подключиться: {ex.Message}";
        }
    }

    private async Task ConnectInternalAsync(string relayUrl, string pairingId, string secretBase64)
    {
        byte[] secret = Convert.FromBase64String(secretBase64);

        // Разрешение на уведомления (Android 13+) — для локального push о challenge.
        try
        {
            if (DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.Version.Major >= 13)
                await Permissions.RequestAsync<Permissions.PostNotifications>();
        }
        catch { /* не критично */ }

        await _relay.ConnectAsync(relayUrl, pairingId, secret);
    }

    private async void Unlock_Clicked(object? sender, EventArgs e)
    {
        if (_relay.PendingChallenge == null)
        {
            ChallengeLabel.Text = "Нет активного challenge от ПК.";
            return;
        }

        var (ok, message) = await _biometric.AuthenticateAsync(
            "LockHunter", "Подтвердите отпечаток пальца для разблокировки ПК");
        if (!ok)
        {
            ChallengeLabel.Text = $"Биометрия не пройдена: {message}";
            return;
        }

        try
        {
            await _relay.SendUnlockResponseAsync();
            ChallengeLabel.Text = "Отпечаток подтверждён, ответ отправлен ПК.";
            UnlockButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            ChallengeLabel.Text = $"Не удалось отправить ответ: {ex.Message}";
        }
    }
}
