using LockHunter.Relay.Hubs;
using LockHunter.Relay.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<RelayStore>();
builder.Services.AddSignalR();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .AllowAnyOrigin()
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();
app.UseCors();
app.MapHub<LockHunterHub>("/hub/lockhunter");

app.MapGet("/health", () => Results.Ok(new { status = "ok", product = "LockHunter Relay", version = "1.0.0" }));

// Создать pairing-сессию: возвращает pairingId + одноразовый 6-значный код.
// ПК показывает QR (pairingId+код) — телефон вводит/сканирует и присоединяется к SignalR-группе.
app.MapPost("/api/pairings", (RelayStore store) =>
{
    var info = store.CreatePairing();
    return Results.Ok(new
    {
        pairingId = info.PairingId,
        code = info.Code,
        createdAt = info.CreatedAt,
    });
});

app.MapGet("/api/pairings/{pairingId}", (string pairingId, RelayStore store) =>
{
    var info = store.Get(pairingId);
    if (info == null) return Results.NotFound(new { error = "pairing not found" });
    return Results.Ok(new
    {
        pairingId = info.PairingId,
        createdAt = info.CreatedAt,
        pcOnline = info.PcOnline,
        phoneOnline = info.PhoneOnline,
        hasActiveChallenge = info.ChallengeExpiresAt > DateTimeOffset.UtcNow,
    });
});

app.MapPost("/api/pairings/{pairingId}/validate", (string pairingId, ValidateRequest req, RelayStore store) =>
    Results.Ok(new { valid = store.ValidateCode(pairingId, req.Code) }));

app.Run();


public sealed record ValidateRequest(string Code);
