using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scolia.Infrastructure.Persistence;
using Scolia.Api.Security;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Live;

namespace Scolia.Api.Endpoints;

/// <summary>Annonce d'un poste : la page affichée, l'action en cours, et les verrous qu'il tient encore.</summary>
public sealed record PresenceInput(string? Page, string? Activity, List<string>? Locks);

/// <summary>Réservation d'une action : sa clé (« encaissement:… ») et un libellé lisible pour les autres postes.</summary>
public sealed record LockInput(string Key, string? Label);

/// <summary>
/// Le direct entre les postes de l'établissement : flux des changements (Server-Sent Events), présence et verrous.
/// Le flux reste ouvert ; un commentaire toutes les 15 secondes garde la connexion vivante à travers le Wi-Fi.
/// </summary>
public static class LiveEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    /// <summary>Sujets de la délibération qu'un compte enseignant reçoit en clair : ouverture de l'encodage, remise et renvoi.</summary>
    public static readonly IReadOnlyList<string> TeacherTopics = ["ReglagesDeliberation", "RemiseCotes"];

    /// <summary>Le direct détaillé contient des résumés du journal d'audit et des
    /// identifiants nominatifs. Il est réservé aux comptes habilités à les lire.
    /// Promoteurs et enseignants ne reçoivent qu'un signal de rafraîchissement.</summary>
    public static bool Restricted(ClaimsPrincipal user) =>
        !user.HasClaim(ScoliaClaims.Permission, Permissions.StudentsRead) ||
        !user.HasClaim(ScoliaClaims.Permission, Permissions.AuditRead);

    private static bool Teaching(ClaimsPrincipal user) =>
        user.HasClaim(ScoliaClaims.Permission, Permissions.MarksEncode) ||
        user.HasClaim(ScoliaClaims.Permission, Permissions.JuryEncode);

    public static LiveEvent? ForRestricted(LiveEvent live, bool teaching = true) => live.Kind switch
    {
        "donnees" when teaching && live.Topics.Count > 0 && live.Topics.All(t => TeacherTopics.Contains(t))
            => live with { DeviceId = null, Device = null, User = null },
        "donnees" => live with { DeviceId = null, Device = null, User = null, Summary = null, Topics = [] },
        _ => null,
    };

    private static LiveSnapshot Visible(ClaimsPrincipal principal, LiveSnapshot snapshot) =>
        Restricted(principal) ? snapshot with { Presence = [], Locks = [] } : snapshot;

    private static string? Owner(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier);

    // Ces trois familles sont les seules utilisées par les clients natifs.
    // Le serveur ne traite jamais un nom de verrou fourni par le client
    // comme une autorisation d'écriture ou de lecture d'activité.
    private static bool CanReserve(ClaimsPrincipal user, string key)
    {
        if (Restricted(user)) return false;
        var permission = key switch
        {
            "caisse:arrete" => Permissions.CashClose,
            _ when key.StartsWith("encaissement:", StringComparison.Ordinal) && key.Length > "encaissement:".Length => Permissions.PaymentsCreate,
            _ when key.StartsWith("dossier:", StringComparison.Ordinal) && key.Length > "dossier:".Length => Permissions.StudentsWrite,
            _ => null,
        };
        return permission is not null && user.HasClaim(ScoliaClaims.Permission, permission);
    }

    public static void MapLiveEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/direct").RequireAuthorization();

        g.MapGet("", async (HttpContext http, LiveHub hub, DevicePairingRegistry devices, ScoliaDbContext db, CancellationToken ct) =>
        {
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            var (id, reader) = hub.Subscribe();
            var restricted = Restricted(http.User);
            var remote = http.Request.Headers["X-Scolia-Relay-Connection"] == "1";
            var deviceId = LiveHeaders.DeviceId(http);
            var grantValid = Guid.TryParseExact(http.Request.Headers["X-Scolia-Grant"].ToString(),
                "N", out var grantId);
            // Une session SSE survit à la requête qui a validé le cookie.
            // Recontrôler le compte et le jumelage avant toute donnée, y compris
            // après un retrait de rôle, de compte ou une réinitialisation de mot de passe.
            var owner = Owner(http);
            var stamp = http.User.FindFirstValue(ScoliaClaims.Stamp);
            async Task<bool> StillAllowedAsync() =>
                (!remote || (grantValid && devices.HasGrant(grantId, deviceId))) &&
                Guid.TryParse(owner, out var userId) && stamp is not null &&
                await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.SecurityStamp == stamp, ct);
            try
            {
                if (!await StillAllowedAsync()) return;
                await Write(http, "etat", Visible(http.User, hub.Snapshot()), ct);
                while (!ct.IsCancellationRequested)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    wait.CancelAfter(Heartbeat);
                    try
                    {
                        var live = await reader.ReadAsync(wait.Token);
                        if (!await StillAllowedAsync()) { if (deviceId is not null) hub.Leave(deviceId, owner); break; }
                        if (!restricted) await Write(http, live.Kind, live, ct);
                        // L'identifiant du poste est un en-tête fourni par le client, pas
                        // une preuve d'identité. Aucun événement détaillé ne contourne le filtre.
                        else if (ForRestricted(live, Teaching(http.User)) is { } visible) await Write(http, visible.Kind, visible, ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        if (!await StillAllowedAsync()) { if (deviceId is not null) hub.Leave(deviceId, owner); break; }
                        await http.Response.WriteAsync(": en ligne\n\n", ct);
                        await http.Response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally { hub.Unsubscribe(id); }
        });

        g.MapGet("/etat", (HttpContext http, LiveHub hub) =>
        {
            return Results.Ok(Visible(http.User, hub.Snapshot()));
        });

        g.MapPost("/presence", async (PresenceInput input, HttpContext http, LiveHub hub,
            SchoolLicenseService license, CancellationToken ct) =>
        {
            if (!Identify(http, out var deviceId, out var device, out var user)) return Results.BadRequest(new { title = "Poste non identifié." });
            await license.RecordClientInstallationAsync(deviceId, device,
                http.Request.Headers["X-Scolia-Version"].FirstOrDefault(),
                http.Request.Headers["X-Scolia-Plateforme"].FirstOrDefault(), ct);
            // Un poste en lecture seule reste visible dans le direct, mais
            // ne peut publier de verrous d'édition pouvant bloquer les autres.
            List<string> locks = license.Current.ReadOnly ? [] :
                (input.Locks ?? []).Where(k => k is not null && CanReserve(http.User, k)).Distinct(StringComparer.Ordinal).Take(100).ToList();
            var snapshot = hub.Touch(deviceId, device, user, Clip(input.Page), Clip(input.Activity), locks, Owner(http));
            return Results.Ok(Visible(http.User, snapshot));
        });

        g.MapDelete("/presence", (HttpContext http, LiveHub hub) =>
        {
            if (LiveHeaders.DeviceId(http) is { } deviceId) hub.Leave(deviceId, Owner(http));
            return Results.NoContent();
        });

        g.MapPost("/verrous", (LockInput input, HttpContext http, LiveHub hub) =>
        {
            if (!Identify(http, out var deviceId, out var device, out var user)) return Results.BadRequest(new { title = "Poste non identifié." });
            if (string.IsNullOrWhiteSpace(input.Key) || input.Key.Length > 120) return Results.BadRequest(new { title = "Action à réserver invalide." });
            if (!CanReserve(http.User, input.Key)) return Results.Forbid();
            var (granted, holder) = hub.TryLock(input.Key, Clip(input.Label) ?? input.Key, deviceId, device, user, Owner(http));
            return granted ? Results.Ok(holder) : Results.Json(Busy(holder), statusCode: StatusCodes.Status409Conflict);
        });

        g.MapDelete("/verrous", (string cle, HttpContext http, LiveHub hub) =>
        {
            if (!CanReserve(http.User, cle)) return Results.Forbid();
            if (LiveHeaders.DeviceId(http) is { } deviceId) hub.Release(cle, deviceId, Owner(http));
            return Results.NoContent();
        });
    }

    /// <summary>
    /// Une écriture faite sous un verrou (en-tête X-Scolia-Verrou) est refusée si un autre poste tient ce verrou :
    /// deux encaissements simultanés du même apprenant ne peuvent pas aboutir tous les deux.
    /// </summary>
    public static IApplicationBuilder UseLiveLocks(this IApplicationBuilder app) => app.Use(async (HttpContext http, RequestDelegate next) =>
    {
        if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers[LiveHeaders.LockHeader].ToString() is { Length: > 0 } keys)
        {
            var hub = http.RequestServices.GetRequiredService<LiveHub>();
            var deviceId = LiveHeaders.DeviceId(http);
            foreach (var encoded in keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var key = Uri.UnescapeDataString(encoded);
                if (!CanReserve(http.User, key))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                if (hub.HeldByOther(key, deviceId, Owner(http)) is { } holder)
                {
                    http.Response.StatusCode = StatusCodes.Status409Conflict;
                    await http.Response.WriteAsJsonAsync(Busy(holder));
                    return;
                }
            }
        }
        await next(http);
    });

    private static object Busy(LockEntry holder) => new
    {
        title = $"{holder.Label} : déjà en cours sur {holder.Device} ({holder.User}). Attendez la fin de cette opération.",
        code = "verrou",
        holder,
    };

    private static bool Identify(HttpContext http, out string deviceId, out string device, out string user)
    {
        deviceId = LiveHeaders.DeviceId(http) ?? string.Empty;
        device = LiveHeaders.Device(http) ?? "Poste";
        user = http.User.FindFirstValue(ClaimTypes.Name) ?? "?";
        return deviceId.Length > 0;
    }

    private static string? Clip(string? text) => text is null ? null : text.Length > 80 ? text[..80] : text;

    private static async Task Write(HttpContext http, string kind, object payload, CancellationToken ct)
    {
        await http.Response.WriteAsync($"event: {kind}\ndata: {JsonSerializer.Serialize(payload, Json)}\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
