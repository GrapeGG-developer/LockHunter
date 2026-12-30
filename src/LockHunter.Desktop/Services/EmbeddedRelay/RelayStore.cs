using System.Collections.Concurrent;

namespace LockHunter.Desktop.EmbeddedRelay;

/// <summary>
/// Временное in-memory хранилище релея (v1). При рестарте сервера pairing-сессии
/// теряются — это нормально для аварийной разблокировки: ПК перепривяжется
/// при следующем подключении. Для продакшна позже добавим Redis/БД.
/// </summary>
public sealed class RelayStore
{
    private readonly ConcurrentDictionary<string, PairingInfo> _pairings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _connectionToPairing = new();
    private readonly ConcurrentDictionary<string, string> _connectionToRole = new();

    public PairingInfo CreatePairing()
    {
        var info = new PairingInfo
        {
            PairingId = Guid.NewGuid().ToString("N"),
            Code = Random.Shared.Next(100000, 999999).ToString(),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        _pairings[info.PairingId] = info;
        return info;
    }

    public PairingInfo? Get(string pairingId) =>
        _pairings.TryGetValue(pairingId.Trim(), out var info) ? info : null;

    public bool ValidateCode(string pairingId, string code) =>
        Get(pairingId)?.Code == code.Trim();

    public void Join(string connectionId, string pairingId, string role)
    {
        _connectionToPairing[connectionId] = pairingId.Trim();
        _connectionToRole[connectionId] = role.Trim().ToLowerInvariant();
        if (Get(pairingId) is { } info)
        {
            if (role.Equals("pc", StringComparison.OrdinalIgnoreCase)) info.PcOnline = true;
            if (role.Equals("phone", StringComparison.OrdinalIgnoreCase)) info.PhoneOnline = true;
        }
    }

    public string? PairingOf(string connectionId) =>
        _connectionToPairing.TryGetValue(connectionId, out var id) ? id : null;

    public void Leave(string connectionId)
    {
        if (_connectionToPairing.TryRemove(connectionId, out var pairingId) &&
            _connectionToRole.TryRemove(connectionId, out var role) &&
            Get(pairingId) is { } info)
        {
            if (role == "pc") info.PcOnline = false;
            if (role == "phone") info.PhoneOnline = false;
        }
    }

    public int PairingCount => _pairings.Count;
}

public sealed class PairingInfo
{
    public required string PairingId { get; init; }
    public required string Code { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public volatile bool PcOnline;
    public volatile bool PhoneOnline;
    /// <summary>Последний challenge аварийной разблокировки (base64 payload), одноразовый.</summary>
    public string? LastChallenge;
    public DateTimeOffset? ChallengeExpiresAt;
}
