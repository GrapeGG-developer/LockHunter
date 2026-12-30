using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using ZXing.Net.Maui;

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
        InitializeComponent();
        _relay = relay;
        _biometric = biometric;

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

    protected override async void OnAppearing()
    {
        base.OnAppearing();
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

    private async void Scan_Clicked(object? sender, EventArgs e)
    {
        var status = await Permissions.RequestAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            StatusLabel.Text = "Нужен доступ к камере для сканирования QR.";
            return;
        }
        BarcodeView.IsVisible = true;
        StatusLabel.Text = "Наведите камеру на QR-код на экране ПК…";
    }

    private void OnBarcodesDetected(object sender, BarcodeDetectionEventArgs e)
    {
        var result = e.Results?.FirstOrDefault();
        if (result == null) return;
        string text = result.Value ?? string.Empty;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            BarcodeView.IsVisible = false;
            await HandlePairingTextAsync(text);
        });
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
