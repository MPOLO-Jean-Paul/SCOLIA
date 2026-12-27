using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using System.Text;
using System.Text.Json.Serialization;
using Scolia.Application.Dtos;
using Scolia.Domain.School;

namespace Scolia.MultiSchoolGateway;

/// <summary>
/// Local test gateway. No production entrypoint: only the test recipe supplies synthetic school routes.
/// The caller must dispose the GatewayAuth after stopping the application.
/// </summary>
public static class RecipeGateway
{
    public static WebApplication Build(GatewayAuth auth, StagedBootstrapReceiver? stagedBootstrap = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        if (builder.Configuration.GetSection("Kestrel:Endpoints").Exists())
            throw new InvalidOperationException("Points d'écoute externes interdits en recette.");
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Limits.MaxRequestBodySize = 32 * 1024;
        });
        builder.Services.AddSingleton(auth);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (!IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None) ||
                http.Request.Headers.ContainsKey("Forwarded") || http.Request.Headers.ContainsKey("X-Forwarded-For") ||
                http.Request.Headers.ContainsKey("X-Scolia-Relay-Connection"))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (http.Request.QueryString.HasValue)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await next(http);
        });
        app.MapGet("/health", () => Results.Ok(new { status = "ok", mode = "recipe-auth-only" }));
        app.MapPost("/v1/session/login", async (GatewayLogin input, HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
        {
            var outcome = await gateway.LoginAsync(input, http.Connection.RemoteIpAddress!, ct);
            return outcome.Status == GatewayStatus.Ok ? Results.Ok(outcome.Session) : Failure(outcome.Status);
        });
        app.MapGet("/v1/session", async (HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
        {
            var outcome = await gateway.VerifyAsync(Bearer(http), http.Connection.RemoteIpAddress!, ct);
            return outcome.Status == GatewayStatus.Ok
                ? Results.Ok(new { identity = outcome.Identity, expiresUtc = outcome.ExpiresUtc })
                : Failure(outcome.Status);
        });
        app.MapPost("/v1/session/logout", async (HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
        {
            await gateway.LogoutAsync(Bearer(http), ct);
            return Results.NoContent();
        });
        // The four operations are individually declared; no wildcard/rewrite/proxy route.
        app.MapGet("/v1/metier/promotions", async (HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
            BusinessReply(http, await gateway.BusinessAsync(Bearer(http), http.Connection.RemoteIpAddress!, BusinessAction.Promotions, ct: ct)));
        app.MapGet("/v1/metier/apprenants", async (HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
            BusinessReply(http, await gateway.BusinessAsync(Bearer(http), http.Connection.RemoteIpAddress!, BusinessAction.FirstLearners, ct: ct)));
        app.MapGet("/v1/metier/mes-cours", async (HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
            BusinessReply(http, await gateway.BusinessAsync(Bearer(http), http.Connection.RemoteIpAddress!, BusinessAction.OwnCourses, ct: ct)));
        app.MapPost("/v1/metier/apprenants", async (StudentCreate input, HttpContext http, GatewayAuth gateway, CancellationToken ct) =>
        {
            var header = http.Request.Headers["Idempotency-Key"];
            if (header.Count != 1 || !Guid.TryParse(header[0], out var operation) || operation == Guid.Empty)
                return Results.Json(new { message = "Identifiant d'opération stable obligatoire." }, statusCode: 400);
            return BusinessReply(http, await gateway.BusinessAsync(Bearer(http), http.Connection.RemoteIpAddress!,
                BusinessAction.RegisterLearner, input, operation, ct));
        });
        if (stagedBootstrap is not null)
        {
            app.MapPost("/v1/bootstrap/stage", (SignedBootstrapOperation signed, HttpContext http) =>
                Results.Ok(stagedBootstrap.Stage(signed, http.Connection.RemoteIpAddress!)));
        }
        // No tenant enumeration, arbitrary forwarding, active user/school creation, finance, or public protocol.
        return app;
    }

    private static IResult BusinessReply(HttpContext http, BusinessOutcome outcome)
    {
        if (outcome.Json is { } data)
        {
            if (outcome.Replayed) http.Response.Headers["Idempotent-Replayed"] = "true";
            // Only authorized JSON. Never forward native Set-Cookie, locations or arbitrary headers.
            return Results.Content(Encoding.UTF8.GetString(data), "application/json", Encoding.UTF8, outcome.Status);
        }
        return Results.Json(new
        {
            message = outcome.Status switch
            {
                401 => "Connexion refusée.",
                403 => "Action non autorisée.",
                429 => "Trop de demandes.",
                503 => "Confirmation indisponible; conserver le même identifiant avant toute reprise.",
                409 => "Conflit d'opération.",
                _ => "Action refusée."
            }
        }, statusCode: outcome.Status);
    }

    private static string? Bearer(HttpContext http)
    {
        var values = http.Request.Headers.Authorization;
        if (values.Count != 1 || values[0] is not { Length: 50 } value ||
            !value.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        return value[7..];
    }

    private static IResult Failure(GatewayStatus status) => status switch
    {
        GatewayStatus.Throttled => Results.Json(new { message = "Trop de tentatives. Réessayez plus tard." }, statusCode: 429),
        GatewayStatus.Unavailable => Results.Json(new { message = "Service temporairement indisponible." }, statusCode: 503),
        _ => Results.Json(new { message = "Connexion refusée." }, statusCode: 401)
    };
}
