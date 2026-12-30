using System.Threading;
using LockHunter.Core.Protocol;
using Microsoft.AspNetCore.SignalR.Client;

namespace LockHunter.Desktop.Services;

/// <summary>
/// SignalR-клиент к собственному релею LockHunter (см. LockHunter.Relay).
/// Принимает конверты аварийной разблокировки от телефона (payload шифруется
/// общим секретом пары в PairingEnvelopeCrypto — релей содержимое не видит).
/// Connect/Disconnect сериализованы семафором: параллельные вызовы при
/// автоподключении раньше могли оставить висячее/оборванное соединение.
/// </summary>
public sealed class RelayClientService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private HubConnection? _connection;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;
    public event Action<RelayEnvelope>? EnvelopeReceived;
    public event Action<string>? Log;

    public async Task ConnectAsync(string relayUrl, string pairingId, string role = "pc")
    {
        await _gate.WaitAsync();
        try
        {
            await DisconnectInternalAsync();

            string hubUrl = relayUrl.TrimEnd('/') + "/hub/lockhunter";
            var connection = new HubConnectionBuilder()
                .WithUrl(hubUrl)
                .WithAutomaticReconnect()
                .Build();
            _connection = connection;

            connection.On<string>("ReceiveEnvelope", json =>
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
            connection.Closed += ex =>
            {
                Log?.Invoke($"Релей: соединение закрыто ({ex?.Message ?? "нормально"})");
                return Task.CompletedTask;
            };

            await connection.StartAsync();
            await connection.InvokeAsync("JoinPairing", pairingId, role);
            Log?.Invoke($"Релей: подключено к {hubUrl} (pairing {pairingId[..Math.Min(8, pairingId.Length)]}…)");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SendEnvelopeAsync(RelayEnvelope envelope)
    {
        if (_connection?.State != HubConnectionState.Connected)
            throw new InvalidOperationException("Релей не подключен");
        await _connection.InvokeAsync("SendEnvelope", RelayJson.Serialize(envelope));
    }

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try { await DisconnectInternalAsync(); }
        finally { _gate.Release(); }
    }

    private async Task DisconnectInternalAsync()
    {
        if (_connection != null)
        {
            try { await _connection.DisposeAsync(); } catch { /* уже отключён */ }
            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _gate.Dispose();
        await DisconnectAsync();
    }
}
