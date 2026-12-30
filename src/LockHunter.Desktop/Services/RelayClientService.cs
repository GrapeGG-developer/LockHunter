using LockHunter.Core.Protocol;
using Microsoft.AspNetCore.SignalR.Client;

namespace LockHunter.Desktop.Services;

/// <summary>
/// SignalR-клиент к собственному релею LockHunter (см. LockHunter.Relay).
/// Принимает конверты аварийной разблокировки от телефона (payload шифруется
/// общим секретом пары в PairingEnvelopeCrypto — релей содержимое не видит).
/// </summary>
public sealed class RelayClientService : IAsyncDisposable
{
    private HubConnection? _connection;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;
    public event Action<RelayEnvelope>? EnvelopeReceived;
    public event Action<string>? Log;

    public async Task ConnectAsync(string relayUrl, string pairingId, string role = "pc")
    {
        await DisconnectAsync();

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
                if (env != null) EnvelopeReceived?.Invoke(env);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Релей: битый конверт: {ex.Message}");
            }
        });
        _connection.Closed += ex =>
        {
            Log?.Invoke($"Релей: соединение закрыто ({ex?.Message ?? "нормально"})");
            return Task.CompletedTask;
        };

        await _connection.StartAsync();
        await _connection.InvokeAsync("JoinPairing", pairingId, role);
        Log?.Invoke($"Релей: подключено к {hubUrl} (pairing {pairingId[..Math.Min(8, pairingId.Length)]}…)");
    }

    public async Task SendEnvelopeAsync(RelayEnvelope envelope)
    {
        if (_connection?.State != HubConnectionState.Connected)
            throw new InvalidOperationException("Релей не подключен");
        await _connection.InvokeAsync("SendEnvelope", RelayJson.Serialize(envelope));
    }

    public async Task DisconnectAsync()
    {
        if (_connection != null)
        {
            try { await _connection.DisposeAsync(); } catch { /* уже отключён */ }
            _connection = null;
        }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
