using LockHunter.Mobile.Services;

namespace LockHunter.Mobile;

public partial class MainPage : ContentPage
{
    private readonly RelayPhoneService _relay;
    private readonly IBiometricAuth _biometric;

    public MainPage(RelayPhoneService relay, IBiometricAuth biometric)
    {
        InitializeComponent();
        _relay = relay;
        _biometric = biometric;

        RelayUrlEntry.Text = PairingStore.RelayUrl;
        PairingIdEntry.Text = PairingStore.PairingId;
        PairingCodeEntry.Text = PairingStore.PairingCode;
        SecretEntry.Text = PairingStore.SecretBase64;

        _relay.Log += msg => MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = msg);
        _relay.ChallengeReceived += payload =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ChallengeLabel.Text = "ПК ждёт подтверждения! Нажмите кнопку ниже и приложите палец.";
                UnlockButton.IsEnabled = true;
                StatusLabel.Text = "Challenge получен от релея.";
            });
    }

    private void ParsePairingString_Clicked(object? sender, EventArgs e)
    {
        if (!PairingStore.TryParsePairingString(PairingStringEntry.Text,
                out string pairingId, out string code, out string secret, out string relayUrl))
        {
            StatusLabel.Text = "Не удалось разобрать строку. Ожидается lockhunter://pair?pairingId=…&code=…&secret=…";
            return;
        }
        if (!string.IsNullOrEmpty(relayUrl)) RelayUrlEntry.Text = relayUrl;
        PairingIdEntry.Text = pairingId;
        PairingCodeEntry.Text = code;
        SecretEntry.Text = secret;
        StatusLabel.Text = "Строка разобрана. Теперь нажмите «Сохранить и подключиться».";
    }

    private async void Connect_Clicked(object? sender, EventArgs e)
    {
        string relayUrl = RelayUrlEntry.Text?.Trim() ?? string.Empty;
        string pairingId = PairingIdEntry.Text?.Trim() ?? string.Empty;
        string code = PairingCodeEntry.Text?.Trim() ?? string.Empty;
        string secretB64 = SecretEntry.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(pairingId) || string.IsNullOrWhiteSpace(secretB64))
        {
            StatusLabel.Text = "Нужны Pairing ID и секрет пары (из строки привязки с ПК).";
            return;
        }

        byte[] secret;
        try { secret = Convert.FromBase64String(secretB64); }
        catch { StatusLabel.Text = "Секрет не является валидным base64."; return; }

        PairingStore.Save(relayUrl, pairingId, code, secretB64);
        ConnectButton.IsEnabled = false;
        StatusLabel.Text = "Подключение к релею…";
        try
        {
            await _relay.ConnectAsync(relayUrl, pairingId, secret);
            StatusLabel.Text = "Подключено. Если ПК заблокируется, здесь появится challenge.";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Не удалось подключиться: {ex.Message}";
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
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
