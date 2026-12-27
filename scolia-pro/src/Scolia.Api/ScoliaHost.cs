using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using Microsoft.AspNetCore.ResponseCompression;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Scolia.Api;
using Scolia.Api.Cloud;
using Scolia.Api.Endpoints;
using Scolia.Api.Security;
using Scolia.Application.Abstractions;
using Scolia.Domain.Security;
using Scolia.Infrastructure;
using Scolia.Infrastructure.Backup;
using Serilog;
using Microsoft.AspNetCore.DataProtection;

namespace Scolia.Api;

/// <summary>
/// Serveur SCOLIA d'un établissement, prêt à démarrer. Sur l'ordinateur, c'est le programme SCOLIA-Serveur.
/// Sur un téléphone qui sert d'ordinateur principal, l'application le démarre en elle-même (<see cref="EmbeddedServer"/>) :
/// mêmes données, mêmes règles, même accès des autres postes par le Wi-Fi.
/// </summary>
public static class ScoliaHost
{
    /// <summary>
    /// Prépare le serveur. Rend null quand un serveur tourne déjà sur ce poste de bureau : sa fenêtre est alors rouverte.
    /// </summary>
    public static async Task<WebApplication?> CreateAsync(string[] args, EmbeddedServer? embedded = null)
    {
        embedded?.StartupPhase?.Invoke("embedded-builder-enter");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = embedded?.DataDirectory ?? AppContext.BaseDirectory,
        });
        if (embedded is not null) builder.Configuration.AddInMemoryCollection(embedded.Settings());

        // Données à côté de l'exécutable (copie portable), sauf configuration contraire.
        var defaultData = Path.Combine(AppContext.BaseDirectory, "donnees");
        var configuredData = builder.Configuration["Scolia:Stockage:DataDirectory"];
        var initialData = string.IsNullOrWhiteSpace(configuredData) ? defaultData : Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredData));
        var retiredAtStartup = AuthorityHandoff.WasRetired(initialData);
        if (retiredAtStartup && builder.Configuration.GetValue("Scolia:Reseau:ServeurDedie", false))
            throw new InvalidOperationException("Ce volume appartient à une autorité retirée. Restaurez l'archive finale sur un nouveau volume.");

        builder.Host.UseSerilog((context, configuration) =>
        {
            var dataDirectory = context.Configuration["Scolia:Stockage:DataDirectory"] is { Length: > 0 } configured ? Environment.ExpandEnvironmentVariables(configured) : defaultData;
            Directory.CreateDirectory(Path.Combine(dataDirectory, "journaux"));
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.File(Path.Combine(dataDirectory, "journaux", "scolia-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 60,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
        });

        var port = builder.Configuration.GetValue("Scolia:Reseau:Port", 5080);
        var lan = !retiredAtStartup && builder.Configuration.GetValue("Scolia:Reseau:AccesReseauLocal", false);
        // Migration volontaire : aucun changement de port ou de protocole sans certificat
        // configuré et approuvé sur tous les clients. Ne pas créer un certificat éphémère.
        var dedicated = builder.Configuration.GetValue("Scolia:Reseau:ServeurDedie", false);
        if (dedicated && (embedded is not null || lan || builder.Configuration.GetSection("Kestrel:Endpoints").Exists()
            || !Path.IsPathFullyQualified(builder.Configuration["Scolia:Stockage:DataDirectory"] ?? string.Empty)
            || port is < 1024 or > 65535))
            throw new InvalidOperationException("Le serveur dédié exige un dossier de données absolu, un port local et aucun autre point d'écoute.");
        var httpsEnabled = builder.Configuration.GetValue("Scolia:Reseau:Https:Actif", false);
        if (dedicated && httpsEnabled)
            throw new InvalidOperationException("Le serveur dédié utilise exclusivement le relais chiffré vers son API locale.");
        var scheme = httpsEnabled ? "https" : "http";
        var configuredUrls = builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        X509Certificate2? httpsCertificate = null;
        if (httpsEnabled)
        {
            var pfx = builder.Configuration["Scolia:Reseau:Https:CertificatPfx"];
            var pass = builder.Configuration["Scolia:Reseau:Https:MotDePassePfx"];
            if (string.IsNullOrWhiteSpace(pfx) || !Path.IsPathRooted(pfx) || !File.Exists(pfx)
                || string.IsNullOrWhiteSpace(pass))
                throw new InvalidOperationException("HTTPS activé, mais certificat PFX absolu ou mot de passe manquant. Aucun retour automatique vers HTTP n'est autorisé.");
            if (!string.IsNullOrWhiteSpace(configuredUrls) &&
                configuredUrls.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Any(url => url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("HTTPS activé : une URL HTTP explicite est interdite. Corrigez ASPNETCORE_URLS avant le démarrage.");
            httpsCertificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, pass);
            if (!httpsCertificate.HasPrivateKey)
                throw new InvalidOperationException("Le certificat HTTPS doit contenir sa clé privée.");
            var now = DateTime.UtcNow;
            if (httpsCertificate.NotBefore.ToUniversalTime() > now || httpsCertificate.NotAfter.ToUniversalTime() <= now)
                throw new InvalidOperationException("Le certificat HTTPS est expiré ou n'est pas encore valide.");
        }
        var desktop = !dedicated && embedded is null && OperatingSystem.IsWindows() && Environment.UserInteractive && !Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();

        // Deuxième lancement sur le même poste : on rouvre la fenêtre au lieu de démarrer un second serveur.
        if (desktop && DesktopLauncher.AlreadyRunning(port))
        {
            // La fenêtre existe déjà : on la fait apparaître au lieu d'en ouvrir une seconde.
            if (!DesktopLauncher.ShowRunningInstance(port)) DesktopLauncher.OpenInBrowser($"{scheme}://localhost:{port}");
            return null;
        }
        if (embedded is null) builder.Host.UseWindowsService(o => o.ServiceName = "SCOLIA");
        if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
            builder.WebHost.UseUrls(lan ? $"{scheme}://0.0.0.0:{port}" : $"{scheme}://localhost:{port}");
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = 60 * 1024 * 1024;
            // Le processus dédié ne publie jamais l'API HTTP sur Internet ; le relais WSS
            // chiffre de bout en bout et vérifie chaque appareil. Aucun autre bind.
            if (dedicated || retiredAtStartup) k.Listen(IPAddress.Loopback, port, listen =>
            {
                if (httpsCertificate is not null) listen.UseHttps(httpsCertificate);
            });
            if (httpsCertificate is not null)
                k.ConfigureHttpsDefaults(options => options.ServerCertificate = httpsCertificate);
        });
        // Compression des réponses texte (interface, JSON) : Brotli d'abord, gzip sinon.
        builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;
            o.Providers.Add<BrotliCompressionProvider>();
            o.Providers.Add<GzipCompressionProvider>();
            o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/javascript", "image/svg+xml", "application/json"]);
        });

        builder.Services.AddScolia(builder.Configuration, defaultData);
        // Licence commerciale : contrôle effectué sur le serveur scolaire, et
        // répliqué à tous les clients via la même API. Secrets protégés localement.
        builder.Services.AddDataProtection();
        builder.Services.AddSingleton<SchoolLicenseService>();
        if (!retiredAtStartup) builder.Services.AddHostedService(sp => sp.GetRequiredService<SchoolLicenseService>());
        // Continuité en ligne : sauvegardes chiffrées par l'école et relève des opérations faites pendant une coupure.
        builder.Services.AddSingleton<Scolia.Api.Cloud.CloudDispatcher>();
        builder.Services.AddSingleton<Scolia.Api.Cloud.CloudContinuityService>();
        if (!retiredAtStartup) builder.Services.AddHostedService(sp => sp.GetRequiredService<Scolia.Api.Cloud.CloudContinuityService>());
        builder.Services.AddSingleton(sp => new RecoveryKeyStore(sp.GetRequiredService<IOptions<ScoliaStorageOptions>>().Value.DataDirectory));
        builder.Services.AddSingleton(sp => new DevicePairingRegistry(sp.GetRequiredService<IOptions<ScoliaStorageOptions>>().Value.DataDirectory));
        if (embedded is not null || dedicated)
        {
            // Clés de cookies et du nuage persistantes sur le volume scolaire ;
            // le compte système du service doit être seul à lire ce dossier.
            builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(
                embedded?.DataDirectory ?? builder.Configuration["Scolia:Stockage:DataDirectory"]!, "cles")));
            embedded?.ConfigureServices?.Invoke(builder.Services);
        }
        builder.Services.AddSingleton(sp => new DataDirectoryLease(sp.GetRequiredService<IOptions<ScoliaStorageOptions>>().Value.DataDirectory));
        builder.Services.AddSingleton(sp => new AuthorityHandoff(sp.GetRequiredService<IOptions<ScoliaStorageOptions>>().Value.DataDirectory));
        if (retiredAtStartup)
        {
            // Ouverture locale en lecture uniquement pour récupérer l'archive si le
            // précédent téléchargement a été interrompu. Pas de relance des tâches métier.
            var background = builder.Services.Where(service => service.ServiceType == typeof(IHostedService) &&
                service.ImplementationType?.Name is "AutomaticBackupWorker" or "ParentNotificationWorker" or "DailyReportWorker" or "LanAnnouncer").ToArray();
            foreach (var service in background) builder.Services.Remove(service);
        }
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<ProblemHandler>();
        builder.Services.AddOpenApi();
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        });

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "scolia.session";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(10);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = SessionFactory.ValidateAsync;
        });
        builder.Services.AddAuthorization(o =>
        {
            foreach (var permission in Permissions.All) o.AddPolicy(permission, p => p.RequireClaim(ScoliaClaims.Permission, permission));
        });
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy("connexion", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

        var app = builder.Build();
        embedded?.StartupPhase?.Invoke("embedded-services-built");
        try
        {
            // Avant la première migration SQLite ou écriture : ne jamais ouvrir deux
            // serveurs sur le même répertoire (y compris avec un autre port).
            _ = app.Services.GetRequiredService<DataDirectoryLease>();
            embedded?.StartupPhase?.Invoke("embedded-storage-enter");
            await app.Services.InitializeDatabaseAsync();
            embedded?.StartupPhase?.Invoke("embedded-storage-ready");
            app.Services.GetRequiredService<RecoveryKeyStore>().EnsureCreated();
            embedded?.StartupPhase?.Invoke("embedded-recovery-key-ready");
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        app.UseExceptionHandler();
        app.UseResponseCompression();
        app.UseForwardedHeaders();
        app.Use(async (http, next) =>
        {
            var h = http.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
            h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data: blob:; font-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-src 'self' blob:; object-src 'self' blob:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
            if (http.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
            await next();
        });
        // Protection CSRF : toute écriture de l'API exige un en-tête personnalisé, impossible à envoyer depuis un autre site.
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
                && http.Request.Headers["X-Scolia"] != "1")
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { title = "Requête refusée : en-tête de sécurité manquant." });
                return;
            }
            await next();
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = c =>
            {
                if (c.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) c.Context.Response.Headers.CacheControl = "no-cache";
                else if (c.Context.Request.Path.StartsWithSegments("/assets")) c.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            },
        });
        app.UseRateLimiter();
        // Retrait volontaire local : attendre les appels métier déjà en cours ;
        // ne jamais laisser l'ancienne base redevenir une autorité par restauration.
        app.Use(async (http, next) =>
        {
            if (!http.Request.Path.StartsWithSegments("/api")) { await next(); return; }
            var handoff = http.RequestServices.GetRequiredService<AuthorityHandoff>();
            if (handoff.IsRetired)
            {
                http.Response.Headers["X-Scolia-Authority-Retired"] = "1";
                if (AuthorityHandoff.RecoveryOnly(http)) { await next(); return; }
                http.Response.StatusCode = StatusCodes.Status410Gone;
                await http.Response.WriteAsJsonAsync(new { title = "Ancien serveur retiré. Rejoignez le nouveau serveur de votre établissement.", code = "serveur_retire" });
                return;
            }
            if (http.Request.Path == "/api/serveur-transfert/retirer" || http.Request.Path == "/api/direct") { await next(); return; }
            using var activity = handoff.Enter();
            if (activity is null)
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await http.Response.WriteAsJsonAsync(new { title = "Transfert du serveur scolaire en cours : aucune écriture validée." });
                return;
            }
            await next();
        });
        app.UseAuthentication();
        // Opérations relevées en ligne et rejouées par ce serveur lui-même, au nom de leur auteur.
        app.UseCloudDispatch();
        // Le transport Render a une clé de salle partagée. Elle ne remplace pas
        // l'autorisation individuelle : un appareil retiré est refusé dès l'appel suivant.
        app.Use(async (http, next) =>
        {
            // L'installation initiale du poste dédié reste locale (SSH). Ne jamais
            // laisser un relais accéder à la création de l'école ni au compte suggéré.
            if (dedicated && http.Request.Headers["X-Scolia-Relay-Connection"] == "1" &&
                http.Request.Path.StartsWithSegments("/api/installation") &&
                !(http.Request.Path == "/api/installation" && HttpMethods.IsGet(http.Request.Method)))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (http.Request.Headers["X-Scolia-Relay-Connection"] == "1" &&
                http.Request.Path.StartsWithSegments("/api") &&
                !http.Request.Path.StartsWithSegments("/api/installation") &&
                http.Request.Path != "/api/sante" &&
                http.Request.Path != "/api/jumelage/accepter" &&
                http.Request.Path != "/api/jumelage/appareil/verifier" &&
                http.Request.Path != "/api/jumelage/preuve-serveur" &&
                !http.RequestServices.GetRequiredService<DevicePairingRegistry>().VerifyRemoteProof(http))
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await http.Response.WriteAsJsonAsync(new { title = "Cet appareil n'est plus autorisé sur le serveur. Un nouveau jumelage est nécessaire." });
                return;
            }
            await next();
        });
        // Compte étudiant : ses résultats publiés et sa session, rien d'autre. Ce verrou passe avant
        // les endpoints, de sorte qu'une route ouverte à « tout compte connecté » lui reste fermée.
        app.Use(async (http, next) =>
        {
            if (http.User.Identity?.IsAuthenticated == true &&
                http.User.HasClaim(ScoliaClaims.Permission, Permissions.OwnResultsRead) &&
                http.Request.Path.StartsWithSegments("/api") &&
                !StudentRoutes.Allowed(http.Request.Path))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { title = "Un accès étudiant ne consulte que ses propres résultats publiés.", code = "acces-etudiant" });
                return;
            }
            // Le parent ne peut pas utiliser une route autorisée à tout compte connecté.
            if (http.User.Identity?.IsAuthenticated == true &&
                http.User.HasClaim(ScoliaClaims.Permission, Permissions.ParentRead) &&
                http.Request.Path.StartsWithSegments("/api") &&
                !(http.Request.Path == "/api/parent/mon-enfant" && HttpMethods.IsGet(http.Request.Method)) &&
                !http.Request.Path.StartsWithSegments("/api/session") &&
                !http.Request.Path.StartsWithSegments("/api/sante"))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { title = "Un accès parental ne consulte que son enfant autorisé.", code = "acces-parent" });
                return;
            }
            await next();
        });
        app.UseAuthorization();
        // Une ancienne version cliente ne sait pas rapprocher son journal d'opérations après restauration.
        // Les écritures rejouables sont suspendues jusqu'à une connexion qui comprend la nouvelle génération.
        // Le répartiteur local authentifié a déjà vérifié la nouvelle délégation et son empreinte de sécurité.
        app.Use(async (http, next) =>
        {
            var relative = (http.Request.Path.Value ?? string.Empty).TrimStart('/').ToLowerInvariant();
            var queueable = Scolia.Domain.Cloud.CloudOperationRules.Queueable(http.Request.Method, relative) ||
                (HttpMethods.IsPost(http.Request.Method) && relative == "api/deliberation/cotes-par-code");
            if (queueable && http.User.Identity?.IsAuthenticated == true &&
                !http.Request.Headers.ContainsKey(CloudDispatcher.SecretHeader))
            {
                var db = http.RequestServices.GetRequiredService<Scolia.Infrastructure.Persistence.ScoliaDbContext>();
                var generation = await BackupService.RecoveryGenerationAsync(db, http.RequestAborted);
                if (generation is not null && http.Request.Headers["X-Scolia-Recovery-Generation"].ToString() != generation)
                {
                    http.Response.StatusCode = StatusCodes.Status409Conflict;
                    await http.Response.WriteAsJsonAsync(new
                    {
                        title = "Le serveur a été restauré. Mettez SCOLIA à jour et reconnectez-vous pour rapprocher les écritures de l'ancienne copie.",
                        code = "reprise_generation"
                    });
                    return;
                }
            }
            await next();
        });
        // Lecture seule de licence : toutes les requêtes d'écriture de tous les
        // appareils sont refusées côté serveur (pas simplement boutons grisés).
        // Cette protection passe AVANT l'idempotence, les verrous et les endpoints.
        app.Use(async (http, next) =>
        {
            var path = http.Request.Path.Value ?? string.Empty;
            var license = http.RequestServices.GetRequiredService<SchoolLicenseService>();
            if (http.Request.Path.StartsWithSegments("/api") &&
                LicenseMutationPolicy.IsWrite(http.Request.Method) &&
                !(license.RecoveryPending
                    ? LicenseMutationPolicy.AllowedDuringRecovery(path, http.Request.Method)
                    : LicenseMutationPolicy.AllowedWhenReadOnly(path, http.Request.Method)) &&
                license.Current.ReadOnly)
            {
                http.Response.StatusCode = StatusCodes.Status423Locked;
                http.Response.Headers["X-Scolia-License"] = "read-only";
                await http.Response.WriteAsJsonAsync(new
                {
                    title = license.RecoveryPending ? "Reprise en cours : restaurez d'abord la copie vérifiée." : "Licence SCOLIA Pro en lecture seule.",
                    code = "licence_lecture_seule",
                    detail = "Consultation et connexion maintenues. Les modifications sont suspendues jusqu'au renouvellement ou à une dérogation.",
                    operation = "retenter_apres_reactivation"
                });
                return;
            }
            await next();
        });
        // Synchronisation différentielle : les postes n'échangent le JSON d'une ressource
        // que si son contenu a réellement changé. Le serveur contrôle toujours les droits
        // AVANT de comparer l'empreinte ; aucune donnée ni version d'un autre compte n'est révélée.
        app.Use(async (http, next) =>
        {
            var path = http.Request.Path.Value ?? string.Empty;
            var conditional = HttpMethods.IsGet(http.Request.Method) &&
                (path is "/api/etablissement" or "/api/etablissement/annees" or
                    "/api/etablissement/sections" or "/api/etablissement/promotions" or
                    "/api/etablissement/categories-frais" or "/api/paiements" or
                    "/api/rapports/tableau-de-bord" or "/api/rapports/aujourdhui" or
                    "/api/pilotage/synthese" or "/api/apprenants" ||
                 (path.StartsWith("/api/apprenants/", StringComparison.Ordinal) &&
                    Guid.TryParse(path["/api/apprenants/".Length..], out _)) ||
                 (path.StartsWith("/api/inscriptions/", StringComparison.Ordinal) &&
                    path.EndsWith("/compte", StringComparison.Ordinal)));
            if (!conditional) { await next(); return; }
            var original = http.Response.Body;
            await using var buffer = new MemoryStream();
            http.Response.Body = buffer;
            try
            {
                await next();
                http.Response.Body = original;
                if (http.Response.StatusCode == StatusCodes.Status200OK &&
                    (http.Response.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    var etag = "\"" + Convert.ToHexString(SHA256.HashData(buffer.ToArray())) + "\"";
                    http.Response.Headers.ETag = etag;
                    if (http.Request.Headers.TryGetValue("If-None-Match", out var known) &&
                        known.Any(k => string.Equals(k, etag, StringComparison.Ordinal)))
                    {
                        http.Response.StatusCode = StatusCodes.Status304NotModified;
                        http.Response.ContentLength = null;
                        http.Response.ContentType = null;
                        return;
                    }
                }
                buffer.Position = 0;
                await buffer.CopyToAsync(original, http.RequestAborted);
            }
            finally { http.Response.Body = original; }
        });
        // Une écriture déjà faite rend sa réponse d'origine avant tout autre contrôle.
        app.UseIdempotency();
        app.UseLiveLocks();

        if (app.Environment.IsDevelopment()) app.MapOpenApi();
        app.MapScoliaEndpoints();
        app.MapAuthorityHandoff();
        app.MapLicenseEndpoints();
        app.MapLiveEndpoints();
        app.MapCloudEndpoints();
        // Demande d'un second lancement : seule une requête venant de ce poste est acceptée.
        if (desktop)
            app.MapGet("/api/bureau/afficher", (HttpContext http) =>
            {
                if (!IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None)) return Results.NotFound();
                DesktopLauncher.Open($"http://localhost:{port}");
                return Results.NoContent();
            });
        app.MapFallbackToFile("index.html");

        var storage = app.Services.GetRequiredService<IOptions<ScoliaStorageOptions>>().Value;
        // Ordinateur principal partagé : Windows ne le met pas en veille tant que les autres postes en dépendent.
        // Le téléphone serveur a son propre mécanisme (service Android au premier plan).
        if (embedded is null && lan && app.Configuration.GetValue("Scolia:Reseau:GarderEveille", true))
            app.Lifetime.ApplicationStarted.Register(() => KeepAwake.Hold(app.Lifetime.ApplicationStopping));
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var listening = app.Urls.FirstOrDefault() ?? $"{scheme}://localhost:{port}";
            var url = listening.Replace("0.0.0.0", "localhost", StringComparison.Ordinal).Replace("[::]", "localhost", StringComparison.Ordinal);
            Log.Information("SCOLIA est prêt : {Url} · données : {Data} · accès réseau local : {Lan}", url, storage.DataDirectory, lan);
            if (!desktop) return;
        #if SCOLIA_DESKTOP
            // L'icône est toujours présente sur un poste de bureau : c'est elle qui permet de quitter SCOLIA.
            // Désactivable : le client natif lance ce serveur sans icône (il en a déjà une).
            if (app.Configuration.GetValue("Scolia:Icone", true)) TrayHost.Start(app, url, storage.DataDirectory, lan, port);
        #endif
            if (app.Configuration.GetValue("Scolia:OuvrirNavigateur", true)) DesktopLauncher.Open(url);
        });
        return app;
    }
}

/// <summary>Seules routes accessibles à un compte étudiant.</summary>
public static class StudentRoutes
{
    private static readonly string[] Prefixes = ["/api/etudiant", "/api/session", "/api/sante", "/api/verifier", "/api/verifier-bulletin"];

    public static bool Allowed(PathString path) =>
        Prefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
}
