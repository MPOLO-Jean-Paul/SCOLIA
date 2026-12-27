using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

namespace Scolia.MultiSchoolGateway;

/// <summary>
/// Local test gateway. No production entrypoint: only the test recipe supplies synthetic school routes.
/// The caller must dispose the GatewayAuth after stopping the application.
/// </summary>
public static class RecipeGateway
{
    public static WebApplication Build(GatewayAuth auth)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        if (builder.Configuration.GetSection("Kestrel:Endpoints").Exists())
            throw new InvalidOperationException("Points d'écoute externes interdits en recette.");
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Limits.MaxRequestBodySize = 4096;
        });
        builder.Services.AddSingleton(auth);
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
        // No tenant enumeration, arbitrary forwarding, business operation, user or school creation, nor public protocol.
        return app;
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
