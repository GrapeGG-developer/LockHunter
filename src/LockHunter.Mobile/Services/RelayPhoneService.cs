using LockHunter.Core.Protocol;
using Microsoft.AspNetCore.SignalR.Client;

namespace LockHunter.Mobile.Services;

/// <summary>
/// Телефонная сторона релея: подключается к SignalR-хабу как роль "phone",
/// принимает зашифрованные challenge от ПК и после подтверждения отпечатком
/// отправляет обратно зашифрованный UnlockResponse (секрет пары).
/// </summary>
public sealed class RelayPhoneService
{
    private HubConnection? _connection;
    private byte[]? _secret;
    private string _pairingId = string.Empty;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;
    public UnlockChallengePayload? PendingChallenge { get; private set; }

    public event Action<UnlockChallengePayload>? ChallengeReceived;
    public event Action<string>? Log;
    /// <summary>Хук локального уведомления при новом challenge (ставит Android-слой).</summary>
    public static Action? ChallengeNotifier { get; set; }

    public async Task ConnectAsync(string relayUrl, string pairingId, byte[] secret)
    {
        await DisconnectAsync();
        _pairingId = pairingId;
        _secret = secret;

        string hubUrl = relayUrl.TrimEnd('/') + "/hub/lockhunter";
        _connection = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .WithAutomaticReconnect()
            .Build();

        _connection.On<string>("ReceiveEnvelope", json =>
        {
            try
            {
                var env = RelayJson.Deserialize<RelayEnvelope>(json);
                if (env == null || env.Type != RelayMessageType.UnlockChallenge) return;
                if (_secret == null) { Log?.Invoke("Нет секрета пары — challenge не прочитать."); return; }
                if (!PairingEnvelopeCrypto.TryUnseal(env, _secret, out string payloadJson, out string err))
                {
                    Log?.Invoke($"Challenge не прошёл проверку: {err}");
                    return;
                }
                var payload = RelayJson.Deserialize<UnlockChallengePayload>(payloadJson);
                if (payload == null) return;
                PendingChallenge = payload;
                try { ChallengeNotifier?.Invoke(); } catch { }
                ChallengeReceived?.Invoke(payload);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Ошибка конверта: {ex.Message}");
            }
        });

        await _connection.StartAsync();
        await _connection.InvokeAsync("JoinPairing", pairingId, "phone");
        Log?.Invoke($"Релей: телефон подключён ({hubUrl})");
    }

    /// <summary>Отправить подтверждение разблокировки (вызывать ТОЛЬКО после отпечатка).</summary>
    public async Task SendUnlockResponseAsync()
    {
        var pending = PendingChallenge
            ?? throw new InvalidOperationException("Нет активного challenge от ПК.");
        if (_connection?.State != HubConnectionState.Connected)
            throw new InvalidOperationException("Релей не подключен.");
        if (_secret == null)
            throw new InvalidOperationException("Нет секрета пары.");

        var payload = new UnlockResponsePayload
        {
            Challenge = pending.Challenge,
            Response = "APPROVED",
            PhoneDeviceId = PairingStore.PhoneDeviceId,
        };
        var env = PairingEnvelopeCrypto.Seal(
            RelayMessageType.UnlockResponse, PairingStore.PhoneDeviceId,
            _pairingId, RelayJson.Serialize(payload), _secret);

        await _connection.InvokeAsync("SendEnvelope", RelayJson.Serialize(env));
        PendingChallenge = null;
        Log?.Invoke("Ответ разблокировки отправлен ПК.");
    }

    public async Task DisconnectAsync()
    {
        if (_connection != null)
        {
            try { await _connection.DisposeAsync(); } catch { /* уже отключён */ }
            _connection = null;
        }
    }
}
