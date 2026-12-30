using LockHunter.Core.Protocol;
using LockHunter.Desktop.EmbeddedRelay;
using Microsoft.AspNetCore.SignalR;

namespace LockHunter.Desktop.EmbeddedRelay;

/// <summary>
/// SignalR-хаб релея. Сервер НЕ расшифровывает payload: конверт зашифрован
/// на устройстве отправителя, релей только пересылает JSON тем, кто в группе
/// pairingId. Подпись ML-DSA внутри конверта проверяет получатель.
/// </summary>
public sealed class LockHunterHub(RelayStore store) : Hub
{
    /// <summary>role: "pc" или "phone".</summary>
    public Task JoinPairing(string pairingId, string role)
    {
        if (store.Get(pairingId) == null)
            return Task.CompletedTask;
        store.Join(Context.ConnectionId, pairingId, role);
        return Groups.AddToGroupAsync(Context.ConnectionId, Normalize(pairingId));
    }

    /// <summary>Переслать конверт остальным участникам той же pairing-группы.</summary>
    public async Task SendEnvelope(string envelopeJson)
    {
        string? pairingId = store.PairingOf(Context.ConnectionId);
        if (pairingId == null) return;

        RelayEnvelope? env = null;
        try { env = RelayJson.Deserialize<RelayEnvelope>(envelopeJson); } catch { /* битый JSON не релеим */ }
        if (env == null || string.IsNullOrWhiteSpace(env.SenderId)) return;
        if (!string.IsNullOrWhiteSpace(env.PairingId) &&
            !env.PairingId.Equals(pairingId, StringComparison.OrdinalIgnoreCase)) return;

        if (env.Type == RelayMessageType.UnlockChallenge && store.Get(pairingId) is { } info)
        {
            info.LastChallenge = envelopeJson;
            info.ChallengeExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        }

        await Clients.OthersInGroup(Normalize(pairingId)).SendAsync("ReceiveEnvelope", envelopeJson);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        store.Leave(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    private static string Normalize(string pairingId) => "pairing-" + pairingId.Trim().ToLowerInvariant();
}
