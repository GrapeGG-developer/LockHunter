using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LockHunter.Desktop.EmbeddedRelay;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LockHunter.Desktop.Services;

/// <summary>
/// Встроенный localhost-релей прямо внутри LockHunter (v1.1.0.0+):
/// ASP.NET Core SignalR-хаб и pairing-API на порту 8080 в том же процессе.
/// Телефон в той же Wi-Fi сети подключается к http://&lt;LAN-IP&gt;:8080 —
/// внешние серверы и Tailscale больше не нужны.
/// </summary>
public sealed class EmbeddedRelayService(int port = 8080) : IAsyncDisposable
{
    private WebApplication? _app;

    public RelayStore Store { get; } = new();
    public bool IsRunning => _app != null;
    public string LocalUrl => $"http://localhost:{port}";
    public string LanUrl => $"http://{GetLanIpv4()}:{port}";

    public async Task StartAsync()
    {
        if (_app != null) return;

        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(Store);
        builder.Services.AddSignalR();
        builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
            .AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

        var app = builder.Build();
        app.UseCors();
        app.MapHub<LockHunterHub>("/hub/lockhunter");
        app.MapGet("/health", () => Results.Ok(new { status = "ok", product = "LockHunter Relay (built-in)", version = "1.2.0.1" }));
        app.MapPost("/api/pairings", (RelayStore store) =>
        {
            var info = store.CreatePairing();
            return Results.Ok(new { pairingId = info.PairingId, code = info.Code, createdAt = info.CreatedAt });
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

        try
        {
            await app.StartAsync();
            _app = app; // только после успешного старта, иначе IsRunning соврёт, а повторный StartAsync станет no-op
        }
        catch
        {
            try { await app.DisposeAsync(); } catch { }
            throw;
        }
    }

    /// <summary>Первый подходящий IPv4 в локальной сети (192.168.* предпочтительнее).</summary>
    public static string GetLanIpv4()
    {
        var candidates = new List<(int Score, string Ip)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                string ip = ua.Address.ToString();
                if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                int score = ip.StartsWith("192.168.") ? 0
                    : ip.StartsWith("10.") ? 1
                    : ip.StartsWith("172.") ? 2 : 3;
                candidates.Add((score, ip));
            }
        }
        IPAddress? fallback = candidates.OrderBy(c => c.Score).FirstOrDefault().Ip is { } best
            ? IPAddress.Parse(best) : null;
        return fallback?.ToString() ?? "127.0.0.1";
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null)
        {
            try { await _app.StopAsync(); } catch { /* уже остановлен */ }
            await _app.DisposeAsync();
            _app = null;
        }
    }

    private sealed record ValidateRequest(string Code);
}
