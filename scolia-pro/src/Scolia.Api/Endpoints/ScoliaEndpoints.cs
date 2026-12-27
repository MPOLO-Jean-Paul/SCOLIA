using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using System.Text;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Scolia.Api.Security;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Domain.Common;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Security;
using Scolia.Domain.School;
using Scolia.Domain.Students;
using Scolia.Infrastructure.Backup;
using Scolia.Infrastructure.Import;
using Scolia.Infrastructure.Persistence;
using Scolia.Infrastructure.Documents;

namespace Scolia.Api.Endpoints;

public static class ScoliaEndpoints
{
    private const string Pdf = "application/pdf";
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static IResult Table(TableDocument table, string? format, string baseName, ReportService reports) =>
        string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase)
            ? Results.File(reports.Excel(table), Xlsx, $"{baseName}.xlsx")
            : new InlineFileResult(reports.Pdf(table), Pdf, $"{baseName}.pdf");

    private static async Task<IResult> DashboardExport(ReportService reports, DashboardQuery query, string expectedSelection,
        string? format, bool promoter, CancellationToken ct)
    {
        var chosen = format ?? "xlsx";
        var bytes = await reports.DashboardExportAsync(query, expectedSelection, chosen, promoter, ct);
        return Results.File(bytes, chosen == "xlsx" ? Xlsx : Pdf,
            (promoter ? "pilotage-selection" : "tableau-bord-selection") + "." + chosen);
    }

    // Les mots de passe des archives et les bases téléchargées ne doivent jamais
    // transiter en clair depuis un autre appareil du réseau local.
    private static bool TrustedBackupTransport(HttpContext http) =>
        http.Request.IsHttps || IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None);

    private static string PublicBase(HttpContext http, IConfiguration config) =>
        config["Scolia:UrlPublique"] is { Length: > 0 } configured ? configured : $"{http.Request.Scheme}://{http.Request.Host}";

    public static void MapScoliaEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/sante", (CancellationToken ct) => Results.Ok(new { statut = "ok", version = typeof(ScoliaEndpoints).Assembly.GetName().Version?.ToString(), cardGenerator = DocumentService.CardGeneratorId, identityCardGenerator = CardGeneratorManifest.IdentityId, heure = DateTime.Now }));

        // ---------- Installation et session ----------
        api.MapGet("/installation", (SetupService setup, CancellationToken ct) => setup.StatusAsync(ct));
        // Le logo figure sur l'écran de connexion et les pages publiques de vérification.
        api.MapGet("/etablissement/logo", async (SchoolService s, CancellationToken ct) => await s.GetLogoAsync(ct) is { } logo ? Results.File(logo.Content, logo.Type)
            : Results.NotFound());
        api.MapGet("/installation/annee-proposee", (IClock clock) => Results.Ok(new { label = SetupService.DefaultYearLabel(clock.Today) }));
        // Préremplir l'identifiant sans publier la liste des comptes sur le réseau.
        // Seul un client sur le même appareil que le serveur peut lire cette suggestion.
        api.MapGet("/installation/compte-local", async (HttpContext http, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (!IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None)) return Results.NotFound();
            var userName = await db.Users.AsNoTracking().Where(u => u.IsActive)
                .OrderByDescending(u => u.LastLoginUtc).ThenBy(u => u.UserName)
                .Select(u => u.UserName).FirstOrDefaultAsync(ct);
            return Results.Ok(new { userName });
        });
        api.MapPost("/installation", async (SetupRequest input, SetupService setup, ScoliaDbContext db,
            SchoolLicenseService licenses, HttpContext http, CancellationToken ct) =>
        {
            if (input.RecoveryMode)
            {
                // L'installation provisoire est locale, ne contient aucun jeu de démonstration ou compte métier.
                if (!LicenseEndpoints.IsServerLocal(http) && !(http.RequestServices.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing") && http.Connection.RemoteIpAddress is null))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (input.LoadDemoData || input.Accounts is { Count: > 0 })
                    throw new DomainException("reprise", "Le poste de reprise doit rester vide : aucun exemple ni compte métier.");
                if (await db.Schools.AnyAsync(ct) || await db.Users.AnyAsync(ct))
                    throw new ConflictException("SCOLIA est déjà configuré.");
                await licenses.PrepareRecoveryAsync(true, ct);
            }
            else if (licenses.RecoveryPending && !await db.Users.AnyAsync(ct) && !await db.Schools.AnyAsync(ct))
                await licenses.PrepareRecoveryAsync(false, ct);
            var admin = await setup.InitializeAsync(input, ct);
            var configuredSchool = await db.Schools.AsNoTracking().FirstAsync(ct);
            await licenses.QueueAutomaticRegistrationAsync(
                SchoolLicenseService.AutomaticSchoolIdentity.FromProfile(configuredSchool), ct);
            await SessionFactory.SignInAsync(http, admin);
            return Results.Ok(await SessionFactory.DescribeAsync(db, admin, licenses.RecoveryPending, ct));
        }).RequireRateLimiting("connexion");

        api.MapPost("/session", async (LoginRequest input, UserService users, ScoliaDbContext db, SchoolLicenseService licenses, HttpContext http, CancellationToken ct) =>
        {
            var user = await users.LoginAsync(input.UserName, input.Password, ct);
            await SessionFactory.SignInAsync(http, user);
            return Results.Ok(await SessionFactory.DescribeAsync(db, user, licenses.RecoveryPending, ct));
        }).RequireRateLimiting("connexion");
        api.MapGet("/organisation/gestion", async (ManagementModeService management, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await management.ReadAsync(ct);
        }).RequireAuthorization(Permissions.SettingsWrite);
        api.MapGet("/organisation/serveur-central", async Task<IResult> (IConfiguration config, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (!Uri.TryCreate(config["Scolia:Central:Origin"], UriKind.Absolute, out var origin)
                || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0
                || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
                return Results.NotFound();
            var schoolId = await db.Schools.AsNoTracking().Select(school => (Guid?)school.Id).FirstOrDefaultAsync(ct);
            return schoolId is null ? Results.NotFound() : Results.Ok(new { origin = origin.AbsoluteUri, schoolId });
        }).RequireAuthorization(Permissions.SettingsWrite);
        api.MapGet("/etablissement/portail-web", (IConfiguration config) =>
            SchoolPortal.ReadOrigin(config["Scolia:WebPortal:Origin"]) is { } portal
                ? Results.Ok(new { origin = portal.AbsoluteUri }) : Results.NotFound())
            .RequireAuthorization();
        api.MapPut("/organisation/gestion", async (ManagementModeChange input, ManagementModeService management,
            ScoliaDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var user = await management.ChangeAsync(input, ct);
            await SessionFactory.SignInAsync(http, user);
            http.Response.Headers.CacheControl = "no-store";
            return await SessionFactory.DescribeAsync(db, user, ct: ct);
        }).RequireAuthorization(Permissions.SettingsWrite).RequireRateLimiting("connexion");
        // Restauration depuis la connexion : code confidentiel détenu par le responsable du serveur.
        api.MapPost("/session/recuperation", async Task<IResult> (RecoveryInput input, RecoveryKeyStore codes,
            UserService users, CancellationToken ct) =>
        {
            if (input.NewPassword != input.Confirmation)
                return Results.BadRequest(new { title = "Les mots de passe ne correspondent pas." });
            var accepted = await codes.ValidateAndRotateAsync(input.RecoveryCode,
                () => users.RecoverPasswordAsync(input.UserName, input.NewPassword, ct), ct);
            return accepted ? Results.NoContent() : Results.Unauthorized();
        }).RequireRateLimiting("connexion");
        api.MapGet("/session", async (ICurrentUser current, ScoliaDbContext db, SchoolLicenseService licenses, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id, ct);
            return user is null ? Results.Unauthorized() : Results.Ok(await SessionFactory.DescribeAsync(db, user, licenses.RecoveryPending, ct));
        }).RequireAuthorization();
        api.MapDelete("/session", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });
        api.MapPost("/session/mot-de-passe", async (PasswordChange input, UserService users, ICurrentUser current, ScoliaDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var user = await users.ChangeOwnPasswordAsync(current.Id!.Value, input, ct);
            await SessionFactory.SignInAsync(http, user);
            return Results.Ok(await SessionFactory.DescribeAsync(db, user, ct: ct));
        }).RequireAuthorization();

        // ---------- Invitation d'un appareil : preuve à usage unique, pas le mot de passe du serveur ----------
        api.MapPost("/jumelage/inviter", async Task<IResult> (HttpContext http, ICurrentUser current,
            ScoliaDbContext db, DevicePairingRegistry registry, IHostEnvironment host, CancellationToken ct) =>
        {
            // L'invitation n'autorise que l'appareil et le serveur : jamais les droits du responsable.
            if (!IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None)
                && !(host.IsEnvironment("Testing") && http.Connection.RemoteIpAddress is null))
                return Results.Forbid();
            var owner = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id && u.IsActive, ct);
            if (owner is null) return Results.Unauthorized();
            var invitation = registry.Invite(owner.Id, owner.SecurityStamp);
            return Results.Ok(new PairingInvitation(invitation.Token, invitation.ExpiresUtc));
        }).RequireAuthorization(Permissions.UsersManage).RequireRateLimiting("connexion");

        api.MapPost("/jumelage/accepter", async Task<IResult> (PairingAccept request, HttpContext http,
            DevicePairingRegistry registry, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (request.DeviceId != LiveHeaders.DeviceId(http)) return Results.Unauthorized();
            var accepted = registry.Redeem(request.InvitationToken, request.DeviceId, request.DeviceName);
            if (accepted is null) return Results.Unauthorized();
            var a = accepted.Value;
            var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(
                u => u.Id == a.Owner && u.IsActive && u.SecurityStamp == a.Stamp, ct);
            if (account is null) { registry.Revoke(a.GrantId, a.Owner); return Results.Unauthorized(); }
            // AUCUN cookie de session émis ici. Chaque utilisateur doit fournir
            // son identifiant et son mot de passe sur l'écran de connexion.
            var school = await db.Schools.AsNoTracking().OrderBy(s => s.CreatedAtUtc)
                .Select(s => s.Name).FirstOrDefaultAsync(ct);
            return Results.Ok(new PairingAccepted(a.GrantId, a.Secret, a.ExpiresUtc,
                school ?? "SCOLIA"));
        }).RequireRateLimiting("connexion");

        // Découverte UDP seule = non fiable ; ce défi permet de reconnaître
        // le serveur autorisé si son adresse change, sans exposer le secret client.
        api.MapPost("/jumelage/preuve-serveur", (DeviceProofRequest request, HttpContext http,
            DevicePairingRegistry registry) =>
        {
            if (request.DeviceId != LiveHeaders.DeviceId(http)) return Results.Unauthorized();
            var proof = registry.ProveIdentity(request.GrantId, request.DeviceId, request.Nonce);
            return proof is null ? Results.Unauthorized() : Results.Ok(new DeviceProofReply(proof));
        }).RequireRateLimiting("connexion");

        // Les anciennes versions pouvaient transformer un QR en session administrateur.
        // Fermer explicitement ce chemin : une clé d'appareil n'est PAS un mot de passe.
        api.MapPost("/session/appareil", () => Results.Unauthorized())
            .RequireRateLimiting("connexion");
        api.MapPost("/session/appareil/renouveler", () => Results.Unauthorized())
            .RequireRateLimiting("connexion");

        // Reconnaître le poste déjà lié sans ouvrir de session utilisateur.
        // La preuve reste limitée à ce poste ; elle sert à la reconnexion LAN/WSS.
        api.MapPost("/jumelage/appareil/verifier", (DeviceLoginRequest request, HttpContext http,
            DevicePairingRegistry registry) =>
        {
            if (request.DeviceId != LiveHeaders.DeviceId(http)) return Results.Unauthorized();
            var linked = registry.AuthorizeAndRefresh(request.GrantId, request.DeviceId, request.Secret);
            return linked is null ? Results.Unauthorized()
                : Results.Ok(new DeviceLinkVerified(linked.Value.ExpiresUtc));
        }).RequireRateLimiting("connexion");

        // Première connexion du Promoteur : mémoriser uniquement l'appareil
        // authentifié et son compte en lecture seule, sans privilèges administratifs.
        api.MapPost("/jumelage/mon-appareil", async Task<IResult> (HttpContext http,
            ICurrentUser current, DevicePairingRegistry registry, ScoliaDbContext db,
            CancellationToken ct) =>
        {
            var deviceId = LiveHeaders.DeviceId(http);
            if (string.IsNullOrWhiteSpace(deviceId)) return Results.Unauthorized();
            var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(
                u => u.Id == current.Id && u.IsActive, ct);
            if (account is null) return Results.Unauthorized();
            if (account.Role != Role.Promoteur) return Results.Forbid();
            var issued = registry.EnrollOwnDevice(account.Id, account.SecurityStamp,
                deviceId, LiveHeaders.Device(http));
            return issued is null ? Results.BadRequest()
                : Results.Ok(new DeviceSelfRegistration(issued.Value.GrantId,
                    issued.Value.Secret, issued.Value.ExpiresUtc));
        }).RequireAuthorization(Permissions.PilotageRead).RequireRateLimiting("connexion");

        api.MapGet("/jumelage/appareils", (DevicePairingRegistry registry) =>
            Results.Ok(registry.ListAll())).RequireAuthorization(Permissions.UsersManage);

        api.MapPost("/jumelage/appareils/{grantId:guid}/revoquer", async Task<IResult> (Guid grantId,
            DeviceRevocationRequest request, DevicePairingRegistry registry, ICurrentUser current,
            IPasswordService passwords, IAuditLog audit, ScoliaDbContext db, CancellationToken ct) =>
        {
            var reason = request.Reason?.Trim() ?? string.Empty;
            if (reason.Length is < 5 or > 250)
                throw new DomainException("motif", "Indiquez un motif de retrait (5 à 250 caractères).");
            var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id && u.IsActive, ct);
            if (account is null || string.IsNullOrEmpty(request.Password) || request.Password.Length > 512 ||
                !passwords.Verify(account.PasswordHash, request.Password, out _))
                throw new DomainException("motDePasse", "Mot de passe incorrect. Aucun appareil retiré.");
            if (!registry.RevokeAny(grantId)) return Results.NotFound();
            audit.Record("appareil.revoque", "Appareil", grantId.ToString(), $"Autorisation d'appareil retirée. Motif : {reason}.");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.UsersManage).RequireRateLimiting("connexion");

        // ---------- Vérification publique des reçus (QR code) ----------
        api.MapGet("/verifier/{code}", (string code, PaymentService payments, CancellationToken ct) => payments.VerifyAsync(code, ct)).RequireRateLimiting("connexion");
        // Vérification publique des bulletins de délibération officiels (QR code) : nom masqué, résultat figé.
        api.MapGet("/verifier-bulletin/{code}", (string code, DeliberationService s, CancellationToken ct) => s.VerifyBulletinAsync(code, ct)).RequireRateLimiting("connexion");
        api.MapGet("/verifier-document/{code}", async (string code, EnrollmentDocumentService s, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await s.VerifyAsync(code, ct));
        }).RequireRateLimiting("connexion");

        var secured = api.MapGroup("").RequireAuthorization();
        secured.MapGet("/recherche", (string? q, SearchService search, ICurrentUser current, CancellationToken ct) =>
            search.SearchAsync(q, current.HasPermission(Permissions.PaymentsRead), ct)).RequireAuthorization(Permissions.StudentsRead);
        // Révision des données : les postes la comparent pour recharger l'écran après une écriture faite ailleurs.
        secured.MapGet("/revision", (DataRevision revision) => Results.Ok(new { revision = revision.Value, epoch = revision.Epoch }));

        MapCards(secured);
        MapSchool(secured);
        MapStudents(secured);
        MapFinance(secured);
        MapReports(secured);
        // Pilotage séparé : tableaux et exports exclusivement agrégés, sans dossier ni reçu nominatif.
        secured.MapGet("/pilotage/synthese", ([AsParameters] DashboardQuery query, ReportService reports, CancellationToken ct) =>
            reports.FilteredPromoterDashboardAsync(query, ct)).RequireAuthorization(Permissions.PilotageRead);
        secured.MapGet("/pilotage/filtres", (ReportService reports, CancellationToken ct) =>
            reports.DashboardFiltersAsync(ct)).RequireAuthorization(Permissions.PilotageRead);
        secured.MapGet("/pilotage/export", async ([AsParameters] DashboardQuery query, string expectedSelection, string? format,
            ReportService reports, CancellationToken ct) =>
            await DashboardExport(reports, query, expectedSelection, format, true, ct))
            .RequireAuthorization(Permissions.PilotageRead);
        MapAcademics(secured);
        MapDeliberation(secured);
        MapParentNotifications(secured);
        MapStaff(secured);
        MapAdministration(secured);
    }

    private static void MapSchool(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/etablissement");
        g.MapGet("", (SchoolService s, CancellationToken ct) => s.GetSchoolAsync(ct));
        g.MapPut("", (SchoolUpdate input, SchoolService s, CancellationToken ct) => s.UpdateSchoolAsync(input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/logo", async (IFormFile? fichier, SchoolService s, CancellationToken ct) =>
        {
            if (fichier is null) { await s.SetLogoAsync(null, null, ct); return Results.NoContent(); }
            using var ms = new MemoryStream();
            await fichier.CopyToAsync(ms, ct);
            await s.SetLogoAsync(ms.ToArray(), fichier.ContentType, ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.SettingsWrite).DisableAntiforgery();

        g.MapGet("/annees", (SchoolService s, CancellationToken ct) => s.YearsAsync(ct));
        g.MapPost("/annees", (AcademicYearCreate input, SchoolService s, CancellationToken ct) => s.CreateYearAsync(input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/annees/{id:guid}/calendrier", (Guid id, AcademicYearScheduleUpdate input, SchoolService s, CancellationToken ct) =>
            s.UpdateYearScheduleAsync(id, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/annees/{id:guid}/courante", async (Guid id, SchoolService s, CancellationToken ct) => { await s.SetCurrentYearAsync(id, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/annees/{id:guid}/cloture", async (Guid id, SchoolService s, BackupService backups, CancellationToken ct) =>
        {
            // La clôture est volontaire : une sauvegarde complète est faite avant que l'année ne soit figée.
            await backups.CreateAsync("avantcloture", ct);
            await s.CloseYearAsync(id, ct);
            return Results.NoContent();
        })
            .RequireAuthorization(Permissions.SettingsWrite);

        // Même administration / établissement : les cycles sont un sous-module
        // de configuration protégé, sans accès à la caisse ou aux données ITM.
        g.MapGet("/cycles", (SchoolCycleConfigurationService s, CancellationToken ct) =>
            s.GetAsync(ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/cycles", (SchoolCycleConfigurationInput input, SchoolCycleConfigurationService s,
            CancellationToken ct) => s.ConfigureAsync(input, ct))
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/cycles/{cycleId:guid}/periodes",
            (Guid cycleId, SchoolPlanningService s, CancellationToken ct) =>
                s.PeriodsAsync(cycleId, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/cycles/{cycleId:guid}/periodes",
            (Guid cycleId, SchoolPeriodCreate input, SchoolPlanningService s, CancellationToken ct) =>
                s.AddPeriodAsync(cycleId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/cycles/promotions/{promotionId:guid}/matieres",
            (Guid promotionId, SchoolPlanningService s, CancellationToken ct) =>
                s.SubjectsAsync(promotionId, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/cycles/promotions/{promotionId:guid}/matieres",
            (Guid promotionId, AnnualSubjectCreate input, SchoolPlanningService s, CancellationToken ct) =>
                s.AddSubjectAsync(promotionId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);

        // Règlement pédagogique EPST / LMD par année : proposition SCOLIA, modification,
        // validation tracée puis réouverture motivée. ITM/IM n'est pas concerné.
        g.MapGet("/reglements", (AcademicRegulationService s, CancellationToken ct) =>
            s.ListAsync(ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/reglements/{scope}", (string scope, AcademicRegulationInput input,
            AcademicRegulationService s, CancellationToken ct) => s.SaveAsync(scope, input, ct))
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/reglements/{scope}/validation", (string scope, AcademicRegulationService s,
            CancellationToken ct) => s.ValidateAsync(scope, ct))
            .RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/reglements/{scope}/reouverture", (string scope, AcademicRegulationReopen input,
            AcademicRegulationService s, CancellationToken ct) => s.ReopenAsync(scope, input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);

        g.MapPut("/cycles/matieres/{subjectId:guid}/maximum",
            (Guid subjectId, AnnualSubjectMaxUpdate input, SchoolPlanningService s, CancellationToken ct) =>
                s.SetSubjectMaxAsync(subjectId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);

        // Résultats officiels du primaire et du secondaire (règlement validé exigé).
        g.MapGet("/cycles/promotions/{promotionId:guid}/resultats",
            (Guid promotionId, EpstResultsService s, CancellationToken ct) =>
                s.ClassAsync(promotionId, ct)).RequireAuthorization(Permissions.AcademicsRead);

        // Bulletins officiels de l'établissement : toute la classe, ou un seul élève.
        g.MapGet("/cycles/promotions/{promotionId:guid}/bulletins.pdf",
            async (Guid promotionId, Guid? inscription, EpstResultsService s, IAcademicDocumentService docs, HttpContext http, CancellationToken ct) =>
            {
                // Documents nominatifs de mineurs : interdits aux caches partagés.
                http.Response.Headers.CacheControl = "private, no-store, max-age=0";
                http.Response.Headers.Pragma = "no-cache";
                var print = await s.PrintAsync(promotionId, inscription, ct);
                return new InlineFileResult(docs.EpstBulletins(print), Pdf,
                    inscription is null ? "bulletins-classe.pdf" : "bulletin-eleve.pdf");
            })
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/cycles/promotions/{promotionId:guid}/conduite",
            (Guid promotionId, EpstConductInput input, EpstConductService s, CancellationToken ct) =>
                s.SaveAsync(promotionId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);

        // Délibération de fin d'année EPST : jury, première session, repêchage, clôture.
        g.MapGet("/cycles/promotions/{promotionId:guid}/deliberation",
            (Guid promotionId, EpstDeliberationService s, CancellationToken ct) =>
                s.GetAsync(promotionId, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/cycles/promotions/{promotionId:guid}/deliberation/eleves/{enrollmentId:guid}/jury",
            (Guid promotionId, Guid enrollmentId, EpstJuryInput input, EpstDeliberationService s, CancellationToken ct) =>
                s.SetJuryAsync(promotionId, enrollmentId, input, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/cycles/promotions/{promotionId:guid}/deliberation/premiere-session",
            (Guid promotionId, EpstDeliberationService s, CancellationToken ct) =>
                s.CloseFirstSessionAsync(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPut("/cycles/promotions/{promotionId:guid}/deliberation/eleves/{enrollmentId:guid}/repechage",
            (Guid promotionId, Guid enrollmentId, EpstRepechageInput input, EpstDeliberationService s, CancellationToken ct) =>
                s.SaveRepechageAsync(promotionId, enrollmentId, input, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapGet("/cycles/promotions/{promotionId:guid}/palmares.pdf",
            async (Guid promotionId, EpstDeliberationService s, IAcademicDocumentService docs, HttpContext http, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store, max-age=0";
                http.Response.Headers.Pragma = "no-cache";
                return new InlineFileResult(docs.EpstPalmares(await s.PalmaresAsync(promotionId, ct)), Pdf,
                    "proces-verbal-palmares.pdf");
            })
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapPost("/cycles/promotions/{promotionId:guid}/deliberation/cloture",
            (Guid promotionId, EpstDeliberationService s, CancellationToken ct) =>
                s.CloseAsync(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);

        // Examens nationaux : finalistes, export pour l'inscription, résultats saisis.
        g.MapGet("/examens-nationaux/{exam}", (string exam, NationalExamService s, CancellationToken ct) =>
            s.CandidatesAsync(exam, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/examens-nationaux/{exam}/liste", async (string exam, string? format, NationalExamService s,
            ReportService reports, CancellationToken ct) =>
                Table(await s.TableAsync(exam, ct), format, $"candidats-{exam.ToLowerInvariant()}", reports))
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/examens-nationaux/{exam}/eleves/{enrollmentId:guid}",
            (string exam, Guid enrollmentId, NationalExamResultInput input, NationalExamService s, CancellationToken ct) =>
                s.SaveAsync(exam, enrollmentId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);

        // LMD : structures, calendrier semestriel et maquettes de cours séparés
        // des délibérations ITM. Tous les changements exigent SettingsWrite.
        g.MapGet("/lmd/structures", (LmdPlanningService s, CancellationToken ct) =>
            s.StructuresAsync(ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/lmd/structures", (LmdStructureInput input, LmdPlanningService s, CancellationToken ct) =>
            s.AddStructureAsync(input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/lmd/semestres", (LmdPlanningService s, CancellationToken ct) =>
            s.SemestersAsync(ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/lmd/semestres", (LmdSemesterCalendarInput input, LmdPlanningService s, CancellationToken ct) =>
            s.SaveSemestersAsync(input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/lmd/promotions/{promotionId:guid}/programme",
            (Guid promotionId, LmdPlanningService s, CancellationToken ct) =>
                s.ProgramAsync(promotionId, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/lmd/promotions/{promotionId:guid}/ues",
            (Guid promotionId, LmdTeachingUnitInput input, LmdPlanningService s, CancellationToken ct) =>
                s.AddTeachingUnitAsync(promotionId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPost("/lmd/promotions/{promotionId:guid}/ecs",
            (Guid promotionId, LmdTeachingElementInput input, LmdPlanningService s, CancellationToken ct) =>
                s.AddTeachingElementAsync(promotionId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);

        // Université LMD : notes des EC, résultats partiels du S1, première et deuxième session, dettes, tranches.
        g.MapGet("/lmd/promotions/{promotionId:guid}/resultats",
            (Guid promotionId, string? etape, LmdResultsService s, CancellationToken ct) =>
                s.ResultsAsync(promotionId, etape, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/lmd/promotions/{promotionId:guid}/ecs/{elementId:guid}/notes",
            (Guid promotionId, Guid elementId, int? session, LmdResultsService s, CancellationToken ct) =>
                s.SheetAsync(promotionId, elementId, session ?? 1, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/lmd/promotions/{promotionId:guid}/ecs/{elementId:guid}/notes",
            (Guid promotionId, Guid elementId, LmdMarkSheetInput input, LmdResultsService s, CancellationToken ct) =>
                s.SaveMarksAsync(promotionId, elementId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/lmd/promotions/{promotionId:guid}/publication-s1",
            (Guid promotionId, LmdResultsService s, CancellationToken ct) =>
                s.PublishS1Async(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPut("/lmd/promotions/{promotionId:guid}/etudiants/{enrollmentId:guid}/jury",
            (Guid promotionId, Guid enrollmentId, LmdJuryInput input, LmdResultsService s, CancellationToken ct) =>
                s.SetJuryAsync(promotionId, enrollmentId, input, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/lmd/promotions/{promotionId:guid}/premiere-session",
            (Guid promotionId, LmdResultsService s, CancellationToken ct) =>
                s.CloseFirstSessionAsync(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/lmd/promotions/{promotionId:guid}/cloture",
            (Guid promotionId, LmdResultsService s, CancellationToken ct) =>
                s.CloseAsync(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapGet("/lmd/promotions/{promotionId:guid}/releves.pdf",
            async (Guid promotionId, string? etape, Guid? inscription, LmdResultsService s, IAcademicDocumentService docs, HttpContext http, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store, max-age=0";
                http.Response.Headers.Pragma = "no-cache";
                var print = await s.TranscriptAsync(promotionId, etape, inscription, ct);
                return new InlineFileResult(docs.LmdTranscripts(print), Pdf,
                    inscription is null ? "releves-promotion.pdf" : "releve-etudiant.pdf");
            })
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/lmd/promotions/{promotionId:guid}/proces-verbal.pdf",
            async (Guid promotionId, string? etape, LmdResultsService s, IAcademicDocumentService docs, HttpContext http, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store, max-age=0";
                http.Response.Headers.Pragma = "no-cache";
                var print = await s.TranscriptAsync(promotionId, etape, null, ct);
                return new InlineFileResult(docs.LmdMinutes(print), Pdf, "proces-verbal-lmd.pdf");
            })
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/lmd/dettes", (Guid? etudiant, LmdResultsService s, CancellationToken ct) =>
            s.DebtsAsync(etudiant, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/lmd/dettes/{debtId:guid}/apurement",
            (Guid debtId, LmdDebtClearInput input, LmdResultsService s, CancellationToken ct) =>
                s.ClearDebtAsync(debtId, input, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPut("/lmd/promotions/{promotionId:guid}/tranches",
            (Guid promotionId, LmdInstallmentsInput input, LmdFeesService s, CancellationToken ct) =>
                s.SetInstallmentsAsync(promotionId, input, ct)).RequireAuthorization(Permissions.SettingsWrite);

        // Attribution des branches EPST et des EC LMD aux enseignants (le secrétariat).
        g.MapGet("/programme/attributions", (Guid? enseignant, CurriculumTeachingService s, CancellationToken ct) =>
            s.ItemsAsync(enseignant, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/programme/enseignants", (CurriculumTeachingService s, CancellationToken ct) =>
            s.TeachersAsync(ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/programme/{itemId:guid}/attribution",
            (Guid itemId, CurriculumAssignInput input, CurriculumTeachingService s, CancellationToken ct) =>
                s.AssignAsync(itemId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPut("/programme/classes/{promotionId:guid}/titulaire",
            (Guid promotionId, CurriculumAssignInput input, CurriculumTeachingService s, CancellationToken ct) =>
                s.AssignClassAsync(promotionId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/programme/{itemId:guid}/retrait-attribution",
            (Guid itemId, CurriculumUnassignInput input, CurriculumTeachingService s, CancellationToken ct) =>
                s.UnassignAsync(itemId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);

        // Registre scolaire distinct de l'ITM : aucun seuil, moyenne ou décision
        // inventés dans un aperçu. L'écriture est interdite aux profils non activés.
        g.MapGet("/cycles/evaluations/{enrollmentId:guid}/apercu",
            (Guid enrollmentId, SchoolCycleAssessmentService s, CancellationToken ct) =>
                s.PreviewAsync(enrollmentId, ct)).RequireAuthorization(Permissions.AcademicsRead);
        g.MapPost("/cycles/evaluations/{enrollmentId:guid}",
            (Guid enrollmentId, SchoolCycleAssessmentInput input, SchoolCycleAssessmentService s, CancellationToken ct) =>
                s.SaveAsync(enrollmentId, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        // Document de consultation distinct du bulletin officiel et des
        // délibérations ITM. Les droits sont ceux de la lecture pédagogique.
        g.MapGet("/cycles/evaluations/{enrollmentId:guid}/apercu.pdf",
            async (Guid enrollmentId, SchoolCycleAssessmentService s,
                HttpContext http, CancellationToken ct) =>
            {
                // Document nominatif d'un mineur : interdit aux caches partagés.
                http.Response.Headers.CacheControl = "private, no-store, max-age=0";
                http.Response.Headers.Pragma = "no-cache";
                var preview = await s.PrintPreviewAsync(enrollmentId, ct);
                return new InlineFileResult(
                    SchoolCycleBulletinPdf.Build(preview),
                    Pdf, "apercu-pedagogique-non-officiel.pdf");
            })
            .RequireAuthorization(Permissions.AcademicsRead);


        g.MapGet("/sections", (SchoolService s, CancellationToken ct) => s.SectionsAsync(ct));
        g.MapPost("/sections", (SectionUpsert input, SchoolService s, CancellationToken ct) => s.UpsertSectionAsync(null, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/sections/{id:guid}", (Guid id, SectionUpsert input, SchoolService s, CancellationToken ct) => s.UpsertSectionAsync(id, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapDelete("/sections/{id:guid}", async (Guid id, SchoolService s, CancellationToken ct) => { await s.DeleteSectionAsync(id, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.SettingsWrite);

        g.MapGet("/categories-frais", (FeeCategoryService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapGet("/categories-frais/calendriers", () => new { supported = true });
        g.MapPost("/categories-frais", (FeeCategoryUpsert input, FeeCategoryService s, CancellationToken ct) => s.UpsertAsync(null, input, ct))
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/categories-frais/{id:guid}", (Guid id, FeeCategoryUpsert input, FeeCategoryService s, CancellationToken ct) => s.UpsertAsync(id, input, ct))
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapDelete("/categories-frais/{id:guid}", async (Guid id, FeeCategoryService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.SettingsWrite);

        g.MapPost("/programmes-itm/apercu", (ItmCatalogRequest input, SchoolService s, CancellationToken ct) => s.PreviewItmCatalogAsync(input, ct))
            .RequireAuthorization(Permissions.SettingsWrite, Permissions.AcademicsWrite);
        g.MapPost("/programmes-itm/importer", (ItmCatalogRequest input, SchoolService s, CancellationToken ct) => s.ImportItmCatalogAsync(input, ct))
            .RequireAuthorization(Permissions.SettingsWrite, Permissions.AcademicsWrite);

        g.MapGet("/promotions", (Guid? anneeId, SchoolService s, CancellationToken ct) => s.PromotionsAsync(anneeId, ct));
        g.MapPost("/promotions", (PromotionUpsert input, SchoolService s, CancellationToken ct) => s.UpsertPromotionAsync(null, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapPut("/promotions/{id:guid}", (Guid id, PromotionUpsert input, SchoolService s, CancellationToken ct) => s.UpsertPromotionAsync(id, input, ct)).RequireAuthorization(Permissions.SettingsWrite);
        g.MapDelete("/promotions/{id:guid}", async (Guid id, SchoolService s, CancellationToken ct) => { await s.DeletePromotionAsync(id, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.SettingsWrite);
    }

    private static void MapStudents(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/apprenants").RequireAuthorization(Permissions.StudentsRead);
        g.MapGet("", (string? q, Guid? promotionId, string? statut, Guid? anneeId, int? page, int? taille, Guid? sectionId,
                string? sexe, string? paiement, Guid? periodeId, DateOnly? inscritMois, bool? effectifs, StudentService s, CancellationToken ct) =>
            s.SearchAsync(q, promotionId, statut, anneeId, page ?? 1, taille ?? 50, sectionId, sexe, paiement, periodeId, inscritMois, effectifs == true, ct));
        g.MapGet("/registre.xlsx", async (Guid? promotionId, DateOnly? inscritMois, int? version,
            LegacyImportService workbooks, HttpContext http, CancellationToken ct) =>
        {
            var bytes = await workbooks.ExportRegistryAsync(promotionId, inscritMois, version == 2, ct);
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(bytes, Xlsx, "registre-apprenants-scolia.xlsx");
        }).RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/{id:guid}", (Guid id, StudentService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapGet("/doublons", (string? nom, string? postNom, string? prenom, Guid? exclure, StudentService s, CancellationToken ct) =>
            s.FindDuplicatesAsync(nom ?? string.Empty, postNom ?? string.Empty, prenom ?? string.Empty, exclure, ct));
        g.MapGet("/doublons/groupes", (StudentService s, CancellationToken ct) => s.DuplicateGroupsAsync(ct));
        g.MapPost("", (StudentCreate input, StudentService s, CancellationToken ct) => s.CreateAsync(input, ct)).RequireAuthorization(Permissions.StudentsWrite);
        g.MapPut("/{id:guid}", (Guid id, StudentUpsert input, StudentService s, CancellationToken ct) => s.UpdateAsync(id, input, ct)).RequireAuthorization(Permissions.StudentsWrite);
        g.MapDelete("/{id:guid}", async (Guid id, StudentService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.SettingsWrite);
        g.MapGet("/{id:guid}/photo", async (Guid id, StudentService s, CancellationToken ct) => await s.GetPhotoAsync(id, ct) is { Length: > 0 } photo ? Results.File(photo, "image/jpeg") : Results.NotFound());
        g.MapPut("/{id:guid}/photo", async (Guid id, IFormFile? fichier, StudentService s, CancellationToken ct) =>
        {
            byte[]? content = null;
            if (fichier is not null)
            {
                using var ms = new MemoryStream();
                await fichier.CopyToAsync(ms, ct);
                content = ms.ToArray();
                // Type lu dans le fichier, pas dans l'en-tête de l'envoi (souvent absent depuis les applications).
                if (ImageKind.Detect(content) is not ("image/jpeg" or "image/png" or "image/webp"))
                    throw new DomainException("photo", "La photo doit être au format JPEG, PNG ou WebP.");
            }
            await s.SetPhotoAsync(id, content, ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.StudentsWrite).DisableAntiforgery();
        g.MapPost("/{id:guid}/inscriptions", (Guid id, EnrollRequest input, StudentService s, CancellationToken ct) => s.EnrollAsync(id, input, ct)).RequireAuthorization(Permissions.StudentsWrite);

        var e = api.MapGroup("/inscriptions").RequireAuthorization(Permissions.StudentsRead);
        e.MapPost("/{id:guid}/documents/{kind}", async (Guid id, string kind, [FromBody] DocumentIssueOptions? options, EnrollmentDocumentService s, HttpContext http, IConfiguration config, CancellationToken ct) =>
        {
            var issued = await s.IssueAsync(id, kind, PublicBase(http, config), options, ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Scolia-Document-Reference"] = issued.Reference;
            return Results.File(issued.Pdf, Pdf, issued.FileName);
        }).RequireAuthorization(Permissions.StudentsWrite);
        e.MapPut("/{id:guid}/statut", async (Guid id, StatusChange input, StudentService s, CancellationToken ct) => { await s.ChangeStatusAsync(id, input, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.StudentsWrite);
        e.MapPut("/{id:guid}/promotion", async (Guid id, [FromBody] EnrollRequest input, StudentService s, CancellationToken ct) => { await s.ChangePromotionAsync(id, input.PromotionId, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.StudentsWrite);
        e.MapGet("/{id:guid}/compte", (Guid id, AccountService a, CancellationToken ct) => a.AccountDtoAsync(id, ct)).RequireAuthorization(Permissions.StudentFinanceRead);
        e.MapGet("/{id:guid}/releve.pdf", async (Guid id, PaymentService p, CancellationToken ct) => new InlineFileResult(await p.StatementPdfAsync(id, ct), Pdf, "releve.pdf"))
            .RequireAuthorization(Permissions.StudentFinanceRead);
        e.MapGet("/{id:guid}/prises-en-charge", (Guid id, SponsorshipService s, CancellationToken ct) => s.ListAsync(id, ct)).RequireAuthorization(Permissions.StudentFinanceRead);
        e.MapPost("/{id:guid}/prises-en-charge", (Guid id, SponsorshipUpsert input, SponsorshipService s, CancellationToken ct) => s.UpsertAsync(id, null, input, ct))
            .RequireAuthorization(Permissions.SponsorshipManage);
        e.MapPut("/{id:guid}/prises-en-charge/{sid:guid}", (Guid id, Guid sid, SponsorshipUpsert input, SponsorshipService s, CancellationToken ct) => s.UpsertAsync(id, sid, input, ct))
            .RequireAuthorization(Permissions.SponsorshipManage);
        e.MapPost("/{id:guid}/prises-en-charge/{sid:guid}/fin", async (Guid id, Guid sid, CancelRequest input, SponsorshipService s, CancellationToken ct) =>
        {
            await s.EndAsync(id, sid, input.Reason, ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.SponsorshipManage);

        api.MapGet("/prises-en-charge", (SponsorshipService s, CancellationToken ct) => s.AllAsync(ct)).RequireAuthorization(Permissions.PaymentsRead);
        api.MapGet("/reinscriptions/plan", (Guid anneeId, StudentService s, CancellationToken ct) => s.ReEnrollmentPlanAsync(anneeId, ct)).RequireAuthorization(Permissions.StudentsWrite);
        api.MapPost("/reinscriptions", (ReEnrollmentRequest input, StudentService s, CancellationToken ct) => s.ReEnrollAsync(input, ct)).RequireAuthorization(Permissions.StudentsWrite);
    }

    private static void MapFinance(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/paiements").RequireAuthorization(Permissions.PaymentsRead);
        g.MapGet("", ([AsParameters] ReceiptQuery q, PaymentService p, CancellationToken ct) => p.ListAsync(q, ct));
        g.MapGet("/export", async ([AsParameters] ReceiptQuery q, string? format, PaymentService p, ReportService r, CancellationToken ct) =>
            Table(await r.ReceiptsTableAsync(p, q, ct), format, "journal-encaissements", r));
        g.MapPost("/apercu", (PaymentRequest input, PaymentService p, CancellationToken ct) => p.PreviewAsync(input.EnrollmentId, input.FeeItemIds, input.Amount == 0m ? null : input.Amount, ct))
            .RequireAuthorization(Permissions.PaymentsCreate);
        g.MapPost("", (PaymentRequest input, PaymentService p, CancellationToken ct) => p.CreateAsync(input, ct)).RequireAuthorization(Permissions.PaymentsCreate);
        // Encaissement par lot : un reçu par apprenant, contrôle avant écriture, résultat ligne par ligne.
        g.MapGet("/lot/candidats", (Guid? promotionId, string? q, PaymentBatchService b, CancellationToken ct) => b.CandidatesAsync(promotionId, q, ct));
        g.MapPost("/lot/apercu", (BatchPaymentRequest input, PaymentBatchService b, CancellationToken ct) => b.PreviewAsync(input, ct))
            .RequireAuthorization(Permissions.PaymentsCreate);
        g.MapPost("/lot", (BatchPaymentRequest input, PaymentBatchService b, CancellationToken ct) => b.RecordAsync(input, ct))
            .RequireAuthorization(Permissions.PaymentsCreate);
        g.MapGet("/{id:guid}", (Guid id, PaymentService p, CancellationToken ct) => p.GetAsync(id, ct));
        g.MapPost("/{id:guid}/annulation", (Guid id, CancelRequest input, PaymentService p, CancellationToken ct) => p.CancelAsync(id, input.Reason, ct))
            .RequireAuthorization(Permissions.PaymentsCancel);
        g.MapGet("/{id:guid}/recu.pdf", async (Guid id, PaymentService p, HttpContext http, IConfiguration config, CancellationToken ct) =>
            new InlineFileResult(await p.ReceiptPdfAsync(id, PublicBase(http, config), ct), Pdf, "recu.pdf"));

        var d = api.MapGroup("/depenses").RequireAuthorization(Permissions.PaymentsRead);
        d.MapGet("", (DateOnly? du, DateOnly? au, string? categorie, string? q, int? page, int? taille, CashService c, CancellationToken ct) =>
            c.ExpensesAsync(du, au, categorie, q, page ?? 1, taille ?? 50, ct));
        d.MapGet("/categories", (CashService c, CancellationToken ct) => c.CategoriesAsync(ct));
        d.MapGet("/inventaire", (string? q, InventoryService s, CancellationToken ct) => s.SearchAsync(q, ct));
        d.MapPost("/inventaire", (StockItemCreate input, InventoryService s, CancellationToken ct) => s.CreateAsync(input, ct)).RequireAuthorization(Permissions.ExpensesWrite);
        d.MapGet("/inventaire/{id:guid}/mouvements", (Guid id, DateOnly? du, DateOnly? au, InventoryService s, CancellationToken ct) => s.HistoryAsync(id, du, au, ct));
        d.MapPost("/inventaire/{id:guid}/mouvements", (Guid id, StockMovementInput input, InventoryService s, CancellationToken ct) =>
            s.MoveAsync(id, input, ct)).RequireAuthorization(Permissions.ExpensesWrite);
        d.MapGet("/budgets", (Guid? anneeId, ExpenseBudgetService budgets, CancellationToken ct) => budgets.ReadAsync(anneeId, ct));
        d.MapPut("/budgets", (ExpenseBudgetInput input, ExpenseBudgetService budgets, CancellationToken ct) => budgets.SaveAsync(input, ct))
            .RequireAuthorization(Permissions.ExpensesWrite);
        d.MapGet("/export", async (DateOnly? du, DateOnly? au, string? format, ReportService r, CancellationToken ct) =>
            Table(await r.ExpensesTableAsync(du, au, ct), format, "registre-des-depenses", r));
        d.MapPost("", (ExpenseCreate input, CashService c, CancellationToken ct) => c.CreateExpenseAsync(input, ct)).RequireAuthorization(Permissions.ExpensesWrite);
        d.MapPost("/{id:guid}/annulation", (Guid id, CancelRequest input, CashService c, CancellationToken ct) => c.CancelExpenseAsync(id, input.Reason, ct))
            .RequireAuthorization(Permissions.PaymentsCancel); // Annuler n'est pas saisir : même droit que l'annulation d'un reçu.

        var k = api.MapGroup("/caisse").RequireAuthorization(Permissions.PaymentsRead);
        k.MapGet("/situation", (DateOnly? date, CashService c, CancellationToken ct) => c.SituationAsync(date, ct));
        k.MapGet("/arretes", (CashService c, CancellationToken ct) => c.ClosingsAsync(ct));
        k.MapPost("/arretes", (CashClosingRequest input, CashService c, CancellationToken ct) => c.CloseAsync(input, ct)).RequireAuthorization(Permissions.CashClose);
    }

    private static void MapParentNotifications(RouteGroupBuilder api)
    {
        var group=api.MapGroup("/notifications-parents").RequireAuthorization(Permissions.StudentsWrite).RequireAuthorization(Permissions.StudentsRead);
        group.MapPost("/relance/preparer", (Scolia.Infrastructure.Reports.ParentPreparationService.PrepareInput input, Scolia.Infrastructure.Reports.ParentPreparationService s, CancellationToken ct) =>
            s.PrepareAsync(input,"arrears",ct)).RequireAuthorization(Permissions.ReportsRead).RequireAuthorization(Permissions.PaymentsRead);
        group.MapPost("/bulletin/preparer", (Scolia.Infrastructure.Reports.ParentPreparationService.PrepareInput input, Scolia.Infrastructure.Reports.ParentPreparationService s, CancellationToken ct) =>
            s.PrepareAsync(input,"bulletin",ct)).RequireAuthorization(Permissions.DeliberationManage);
        group.MapPost("/consentement-automatique", (Scolia.Infrastructure.Reports.ParentPreparationService.AutomaticConsentInput input, Scolia.Infrastructure.Reports.ParentPreparationService s, CancellationToken ct) => s.AuthorizeAutomaticAsync(input,ct));
        group.MapDelete("/consentement/{inscriptionId:guid}", (Guid inscriptionId, Scolia.Infrastructure.Reports.ParentPreparationService s, CancellationToken ct) => s.RevokeAsync(inscriptionId,ct));
    }

    private static void MapReports(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/rapports").RequireAuthorization(Permissions.ReportsRead);
        g.MapGet("/tableau-de-bord", ([AsParameters] DashboardQuery query, ReportService r, CancellationToken ct) => r.FilteredDashboardAsync(query, ct));
        g.MapGet("/tableau-de-bord/filtres", (ReportService r, CancellationToken ct) => r.DashboardFiltersAsync(ct));
        g.MapGet("/tableau-de-bord/export", async ([AsParameters] DashboardQuery query, string expectedSelection, string? format,
            ReportService r, CancellationToken ct) =>
            await DashboardExport(r, query, expectedSelection, format, false, ct));
        g.MapGet("/aujourdhui", (ReportService r, CancellationToken ct) => r.TodayAsync(ct));
        g.MapGet("/debiteurs", ([AsParameters] DebtorQuery q, ReportService r, CancellationToken ct) => r.DebtorsAsync(q, ct));
        g.MapGet("/debiteurs/export", async ([AsParameters] DebtorQuery q, string? format, ReportService r, CancellationToken ct) =>
            Table(await r.DebtorsTableAsync(q, ct), format, "retards-de-paiement", r));
        g.MapGet("/suivi-mensuel", ([AsParameters] MonthlyQuery q, ReportService r, CancellationToken ct) => r.MonthlyAsync(q, ct));
        g.MapGet("/suivi-mensuel/export", async ([AsParameters] MonthlyQuery q, string? format, ReportService r, CancellationToken ct) =>
            Table(await r.MonthlyTableAsync(q, ct), format, "suivi-mensuel-paiements", r));
        // Le client natif transmet une sélection explicite : aucun repli silencieux sur toutes les promotions.
        g.MapGet("/suivi-mensuel/export/selection", async (Guid periodeId, string promotionScope, int expectedCount, string expectedSelection,
            string? etat, string? q, string? format, ReportService r, CancellationToken ct) =>
        {
            Guid? promotionId = null;
            if (!string.Equals(promotionScope, "all", StringComparison.Ordinal))
            {
                if (!Guid.TryParse(promotionScope, out var id) || id == Guid.Empty)
                    return Results.BadRequest(new { title = "Promotion invalide : sélectionnez une promotion ou Toutes." });
                promotionId = id;
            }
            if (periodeId == Guid.Empty || expectedCount < 0 || expectedSelection.Length != 64 || format is not ("xlsx" or "pdf" or "docx"))
                return Results.BadRequest(new { title = "Sélection d’export invalide." });
            if (!string.IsNullOrEmpty(etat) && etat is not ("nonpaye" or "retard" or "paye" or "couvert"))
                return Results.BadRequest(new { title = "État de paiement invalide." });
            var table = await r.MonthlyTableAsync(new MonthlyQuery(periodeId, promotionId, etat, q), expectedSelection, ct);
            if (table.Rows.Count != expectedCount)
                return Results.Conflict(new { title = "La liste a changé. Actualisez le suivi mensuel avant d’exporter." });
            if (format == "docx")
                return Results.File(TableWordWriter.Write(table), "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    "suivi-mensuel-paiements.docx");
            return Table(table, format, "suivi-mensuel-paiements", r);
        });
        g.MapGet("/promotions/export", async (string? format, ReportService r, CancellationToken ct) =>
            Table(await r.PromotionsTableAsync(ct), format, "situation-par-promotion", r));
        g.MapGet("/apprenants/export", async (string? format, ReportService r, CancellationToken ct) =>
            Table(await r.StudentsTableAsync(ct), format, "liste-generale-apprenants", r));
        g.MapGet("/liste-classe/{promotionId:guid}", async (Guid promotionId, string? format, ReportService r, CancellationToken ct) =>
            Table(await r.ClassListAsync(promotionId, ct), format, "liste-nominative", r));

        // ---------- Rapport journalier : PDF du jour, envoi automatique à l'heure choisie ----------
        g.MapGet("/journalier", async (DateOnly? date, DailyReportService r, IClock clock, CancellationToken ct) =>
        {
            var day = date ?? clock.Today;
            var (pdf, _) = await r.BuildAsync(day, ct);
            return Results.File(pdf, "application/pdf", DailyReportService.FileName(day));
        });
        var daily = g.MapGroup("/journalier").RequireAuthorization(Permissions.SettingsWrite);
        daily.MapGet("/reglages", (Scolia.Infrastructure.Reports.DailyReportStore store) => DailyReportView(store.Load()));
        daily.MapPut("/reglages", async (DailyReportInput input, Scolia.Infrastructure.Reports.DailyReportStore store, IAuditLog log, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (!Scolia.Infrastructure.Reports.DailyReportSettings.TryTime(input.Time, out var at))
                throw new DomainException("heure", "Heure invalide : choisissez par exemple 18:00.");
            var numbers = (input.Recipients ?? []).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct().ToList();
            foreach (var n in numbers)
                if (n.Count(char.IsDigit) is < 9 or > 15) throw new DomainException("numeros", $"Numéro invalide : {n}. Exemple : 0812345678 ou +243812345678.");
            var emails = (input.EmailRecipients ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var e in emails)
                if (!System.Net.Mail.MailAddress.TryCreate(e, out var parsed) || parsed.Address != e || !e.Contains('.'))
                    throw new DomainException("emails", $"Adresse e-mail invalide : {e}. Exemple : direction@ecole.cd");
            if (input.Enabled && numbers.Count == 0 && emails.Count == 0)
                throw new DomainException("numeros", "Ajoutez au moins un numéro WhatsApp ou une adresse e-mail qui recevra le rapport.");
            if (!Scolia.Infrastructure.Reports.WhatsAppCloudSender.IsValidVersion(input.WhatsAppApiVersion))
                throw new DomainException("version", $"Version de l'API WhatsApp invalide : {input.WhatsAppApiVersion}. Exemple : v24.0, ou laissez vide.");
            if (input.SmtpPort is { } port && port is < 1 or > 65535)
                throw new DomainException("smtpPort", "Port de messagerie invalide : 587 en général.");
            if (!string.IsNullOrWhiteSpace(input.SmtpFrom) && !System.Net.Mail.MailAddress.TryCreate(input.SmtpFrom.Trim(), out _))
                throw new DomainException("smtpFrom", $"Adresse d'envoi invalide : {input.SmtpFrom}.");
            store.Update(s =>
            {
                s.Enabled = input.Enabled;
                s.Time = at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                s.Recipients = numbers;
                s.WhatsAppPhoneNumberId = string.IsNullOrWhiteSpace(input.WhatsAppPhoneNumberId) ? null : input.WhatsAppPhoneNumberId.Trim();
                s.WhatsAppTemplate = string.IsNullOrWhiteSpace(input.WhatsAppTemplate) ? null : input.WhatsAppTemplate.Trim();
                if (!string.IsNullOrWhiteSpace(input.WhatsAppLanguage)) s.WhatsAppLanguage = input.WhatsAppLanguage.Trim();
                s.WhatsAppApiVersion = string.IsNullOrWhiteSpace(input.WhatsAppApiVersion) ? null : input.WhatsAppApiVersion.Trim();
                // Le jeton ne revient jamais à l'écran : vide le garde, « effacer » le retire.
                if (input.ClearToken) s.WhatsAppToken = null;
                else if (!string.IsNullOrWhiteSpace(input.WhatsAppToken)) s.WhatsAppToken = input.WhatsAppToken.Trim();
                // Messagerie : même règle pour le mot de passe, jamais renvoyé à l'écran.
                s.EmailRecipients = emails;
                s.SmtpHost = string.IsNullOrWhiteSpace(input.SmtpHost) ? null : input.SmtpHost.Trim();
                s.SmtpPort = input.SmtpPort ?? 587;
                s.SmtpSsl = input.SmtpSsl ?? true;
                s.SmtpUser = string.IsNullOrWhiteSpace(input.SmtpUser) ? null : input.SmtpUser.Trim();
                s.SmtpFrom = string.IsNullOrWhiteSpace(input.SmtpFrom) ? null : input.SmtpFrom.Trim();
                if (input.ClearSmtpPassword) s.SmtpPassword = null;
                else if (!string.IsNullOrEmpty(input.SmtpPassword)) s.SmtpPassword = input.SmtpPassword;
                // Réglage changé : le rapport du jour part à la nouvelle heure, sans renvoyer ceux des jours passés.
                s.LastDate = DateOnly.FromDateTime(DateTime.Now).AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            });
            log.Record("rapport.journalier.reglages", "RapportJournalier", null,
                input.Enabled ? $"Rapport journalier programmé à {at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} pour {numbers.Count} numéro(s) et {emails.Count} adresse(s) e-mail." : "Rapport journalier automatique désactivé.");
            await db.SaveChangesAsync(ct);
            return DailyReportView(store.Load());
        });
        daily.MapPost("/envoyer", async (DateOnly? date, Scolia.Infrastructure.Reports.DailyReportRunner runner, IClock clock, CancellationToken ct) =>
        {
            var run = await runner.RunAsync(date ?? clock.Today, send: true, "manuel", ct);
            return new DailyReportResult(run.FileName, run.Status, run.Summary.Text);
        });
    }

    private static DailyReportViewDto DailyReportView(Scolia.Infrastructure.Reports.DailyReportSettings s) =>
        new(s.Enabled, s.Time, s.Recipients, s.WhatsAppPhoneNumberId, s.WhatsAppTemplate, s.WhatsAppLanguage,
            !string.IsNullOrWhiteSpace(s.WhatsAppToken), s.WhatsAppReady, s.LastStatus,
            s.EmailRecipients, s.SmtpHost, s.SmtpPort, s.SmtpSsl, s.SmtpUser, s.SmtpFrom, !string.IsNullOrEmpty(s.SmtpPassword), s.EmailReady,
            s.WhatsAppApiVersion);

    public sealed record DailyReportInput(bool Enabled, string? Time, List<string>? Recipients, string? WhatsAppPhoneNumberId,
        string? WhatsAppToken, bool ClearToken, string? WhatsAppTemplate, string? WhatsAppLanguage,
        List<string>? EmailRecipients = null, string? SmtpHost = null, int? SmtpPort = null, bool? SmtpSsl = null,
        string? SmtpUser = null, string? SmtpPassword = null, bool ClearSmtpPassword = false, string? SmtpFrom = null,
        string? WhatsAppApiVersion = null);
    public sealed record DailyReportViewDto(bool Enabled, string Time, List<string> Recipients, string? WhatsAppPhoneNumberId,
        string? WhatsAppTemplate, string WhatsAppLanguage, bool HasToken, bool WhatsAppReady, string? LastStatus,
        List<string> EmailRecipients, string? SmtpHost, int SmtpPort, bool SmtpSsl, string? SmtpUser, string? SmtpFrom,
        bool HasSmtpPassword, bool EmailReady, string? WhatsAppApiVersion);
    public sealed record DailyReportResult(string FileName, string Status, string Summary);

    private static void MapCards(RouteGroupBuilder api)
    {
        // Cartes d'accès aux examens (V79 : Scolarité > Cartes). Export réservé aux comptes qui peuvent écrire les apprenants.
        var g = api.MapGroup("/cartes").RequireAuthorization(Permissions.StudentsRead);
        g.MapGet("/candidats", (Guid? promotionId, string? recherche, bool? sortis, CardService s, CancellationToken ct) =>
            s.CandidatesAsync(promotionId, recherche, sortis ?? false, ct));
        g.MapPost("/export", async (CardExportRequest input, CardService s, HttpContext http, CancellationToken ct) =>
        {
            var result = await s.ExportAsync(input, ct);
            http.Response.Headers["X-Cartes-Ecartees"] = result.Skipped.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var word = result.FileName.EndsWith(".docx", StringComparison.Ordinal);
            return Results.File(result.Bytes, word ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document" : "application/pdf", result.FileName);
        }).RequireAuthorization(Permissions.StudentsWrite);
        g.MapGet("/lots", (CardService s, CancellationToken ct) => s.BatchesAsync(ct));
        // Identité scolaire distincte des cartes d'accès ; seul le secrétariat autorisé à écrire les dossiers y accède.
        g.MapGet("/identite/candidats", (Guid? promotionId, string? recherche, CardService s, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return s.IdentityCandidatesAsync(promotionId, recherche, ct);
        }).RequireAuthorization(Permissions.StudentsWrite);
        g.MapPost("/identite/export", async (IdentityCardExportRequest input, CardService s, HttpContext http, CancellationToken ct) =>
        {
            var result = await s.ExportIdentityAsync(input, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Cartes-Ecartees"] = result.Skipped.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.File(result.Bytes, "application/pdf", result.FileName);
        }).RequireAuthorization(Permissions.StudentsWrite);
    }

    /// <summary>Délibération (fusion d'ITMCD) : codes anonymes, encodage des cotes, jury, clôture et documents officiels.</summary>
    private static void MapDeliberation(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/deliberation").RequireAuthorization(Permissions.AcademicsRead);
        g.MapPut("/reglages", (DeliberationSettingsDto input, DeliberationService s, CancellationToken ct) => s.UpdateSettingsAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);

        // Autorités et épreuves du jury (projet Délibération).
        g.MapGet("/autorites", (DeliberationService s, CancellationToken ct) => s.AuthoritiesAsync(ct));
        g.MapPut("/autorites", (AuthoritiesDto input, DeliberationService s, CancellationToken ct) => s.UpdateAuthoritiesAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/epreuves-jury", (Guid promotionId, DeliberationService s, CancellationToken ct) => s.CreateJuryEvaluationsAsync(promotionId, ct))
            .RequireAuthorization(Permissions.DeliberationManage);

        // Codes anonymes : les apprenants déjà inscrits reçoivent un code officiel reconnu par la délibération.
        g.MapGet("/codes", (Guid? promotionId, DeliberationService s, CancellationToken ct) => s.CodesAsync(promotionId, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/codes/attribution", (CodeAssignmentRequest input, DeliberationService s, CancellationToken ct) => s.AssignCodesAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);
        g.MapPut("/codes/{enrollmentId:guid}", (Guid enrollmentId, CodeChangeRequest input, DeliberationService s, CancellationToken ct) => s.SetCodeAsync(enrollmentId, input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);
        g.MapGet("/codes/liste", async (Guid? promotionId, string? format, DeliberationService s, ReportService reports, CancellationToken ct) =>
            Table(await s.CodesTableAsync(promotionId, ct), format, "codes-anonymes", reports)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/codes/import", (CodeImportRequest input, DeliberationService s, CancellationToken ct) => s.ImportCodesAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage);
        g.MapGet("/codes/resolution", (string code, DeliberationService s, CancellationToken ct) => s.LookupAsync(code, ct)).RequireAuthorization(Permissions.AcademicsWrite);

        // Encodage : feuille par cours, ou saisie anonyme par code.
        g.MapGet("/cours", (Guid promotionId, DeliberationService s, CancellationToken ct) => s.CoursesAsync(promotionId, ct));
        // Remise officielle des cotes (ITMCD) : feuille complète, puis seul le jury la corrige ou la renvoie avec un motif.
        g.MapPost("/renvoi", async (Guid coursId, string nature, MarkReturnRequest input, DeliberationService s, CancellationToken ct) =>
        {
            await s.ReturnAsync(coursId, nature, input, ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.DeliberationManage);
        // Suivi de l'encodage et relevés par cours (moniteur et export d'ITMCD).
        g.MapGet("/suivi", (Guid? promotionId, string? periode, DeliberationService s, CancellationToken ct) => s.ProgressAsync(promotionId, periode, ct));
        g.MapGet("/suivi/export", async (Guid? promotionId, string? periode, string? format, DeliberationService s, ReportService reports, CancellationToken ct) =>
            Table(await s.ProgressTableAsync(promotionId, periode, ct), format, "suivi-encodage", reports));

        // Jury.
        g.MapGet("/resultats", (Guid promotionId, string periode, DeliberationService s, CancellationToken ct) => s.BoardAsync(promotionId, periode, ct));
        g.MapGet("/resultats/{enrollmentId:guid}", (Guid enrollmentId, Guid promotionId, string periode, DeliberationService s, CancellationToken ct) =>
            s.StudentAsync(promotionId, periode, enrollmentId, ct));
        g.MapPut("/decisions", (JuryDecisionRequest input, DeliberationService s, CancellationToken ct) => s.DecideAsync(input, ct)).RequireAuthorization(Permissions.DeliberationManage);
        g.MapPost("/cloture", (SessionCloseRequest input, DeliberationService s, CancellationToken ct) => s.CloseAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage).RequireRateLimiting("connexion");
        g.MapPost("/reouverture", (SessionReopenRequest input, DeliberationService s, CancellationToken ct) => s.ReopenAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage).RequireRateLimiting("connexion");

        // Feuilles de cotes : le secrétariat (scolarite.lire / scolarite.ecrire) ou l'enseignant sur ses seuls cours
        // attribués (cotes.encoder) ; le service vérifie l'attribution à chaque appel et masque les noms à l'enseignant.
        var sheets = api.MapGroup("/deliberation");
        // Les règles de l'encodage sont lisibles par tout compte qui encode : l'enseignant sait ce qui lui est permis.
        sheets.MapGet("/reglages", (DeliberationService s, CancellationToken ct) => s.SettingsAsync(ct));
        sheets.MapGet("/annonces", (DeliberationService s, CancellationToken ct) => s.AnnouncementsAsync(ct));
        sheets.MapGet("/mes-cours", (DeliberationService s, CancellationToken ct) => s.MyCoursesAsync(ct)).RequireAuthorization(Permissions.MarksEncode);
        // Accès étudiants (universités) : le secrétariat les crée ; l'étudiant ne lit que ses résultats publiés.
        var studentAccounts = api.MapGroup("/comptes-etudiants").RequireAuthorization(Permissions.UsersManage);
        studentAccounts.MapGet("", (Guid? promotionId, StudentAccountService s, CancellationToken ct) => s.ListAsync(promotionId, ct));
        studentAccounts.MapPost("/{studentId:guid}", (Guid studentId, StudentAccountService s, CancellationToken ct) => s.IssueAsync(studentId, ct));
        studentAccounts.MapPost("/promotions/{promotionId:guid}", (Guid promotionId, StudentAccountService s, CancellationToken ct) =>
            s.IssuePromotionAsync(promotionId, ct));
        studentAccounts.MapPost("/acces/{userId:guid}/code-provisoire", (Guid userId, StudentAccountService s, CancellationToken ct) =>
            s.ResetAsync(userId, ct));
        studentAccounts.MapPut("/acces/{userId:guid}/statut", (Guid userId, StudentAccountStatusInput input, StudentAccountService s, CancellationToken ct) =>
            s.SetActiveAsync(userId, input, ct));
        var parentAccounts = api.MapGroup("/comptes-parents").RequireAuthorization(Permissions.UsersManage);
        parentAccounts.MapGet("/{studentId:guid}", (Guid studentId, ParentPortalService s, CancellationToken ct) => s.ListAsync(studentId, ct));
        parentAccounts.MapPost("/{studentId:guid}", (Guid studentId, ParentAuthorizationInput input, ParentPortalService s, CancellationToken ct) => s.IssueAsync(studentId, input, ct));
        parentAccounts.MapPost("/{studentId:guid}/{userId:guid}/revoquer", (Guid studentId, Guid userId, ParentRevocationInput input, ParentPortalService s, CancellationToken ct) => s.RevokeAsync(studentId, userId, input, ct));
        api.MapGet("/parent/mon-enfant", async (ParentPortalService s, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store, max-age=0";
            return await s.MineAsync(ct);
        }).RequireAuthorization(Permissions.ParentRead);
        var portal = api.MapGroup("/etudiant").RequireAuthorization(Permissions.OwnResultsRead);
        portal.MapGet("/mes-resultats", (StudentPortalService s, CancellationToken ct) => s.MineAsync(ct));
        portal.MapGet("/releve.pdf", async (Guid inscription, StudentPortalService s, IAcademicDocumentService docs, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store, max-age=0";
            http.Response.Headers.Pragma = "no-cache";
            return new InlineFileResult(docs.LmdTranscripts(await s.TranscriptAsync(inscription, ct)), Pdf, "mon-releve.pdf");
        });

        // Enseignants des écoles et universités : seulement les branches et EC qui leur sont attribués.
        var teacher = api.MapGroup("/enseignant").RequireAuthorization();
        teacher.MapGet("/presences", (StudentAttendanceService s, CancellationToken ct) => s.PromotionsAsync(false, ct));
        teacher.MapGet("/presences/{promotionId:guid}", (Guid promotionId, DateOnly? date, StudentAttendanceService s, CancellationToken ct) =>
            s.ReadAsync(promotionId, date, false, ct));
        teacher.MapPut("/presences/{promotionId:guid}", (Guid promotionId, DailyAttendanceInput input, StudentAttendanceService s, CancellationToken ct) =>
            s.SaveAsync(promotionId, input, ct));
        // Consultation indépendante : les rôles de supervision n'obtiennent pas l'accès aux cotes ou dossiers.
        var presence = api.MapGroup("/presences-apprenants").RequireAuthorization();
        presence.MapGet("/promotions", (StudentAttendanceService s, CancellationToken ct) => s.PromotionsAsync(true, ct));
        presence.MapGet("/{promotionId:guid}", (Guid promotionId, DateOnly? date, StudentAttendanceService s, CancellationToken ct) =>
            s.ReadAsync(promotionId, date, true, ct));
        teacher.MapGet("/horaire", (Guid? courseId, WeeklySlotService s, CancellationToken ct) => s.ReadAsync(courseId, ct));
        // Horaire daté : la lecture et la modification sont vérifiées par permission effective dans le service,
        // notamment quand une affectation change pendant l'attente de son verrou.
        teacher.MapGet("/horaire/catalogue", (WeeklySlotService s,CancellationToken ct)=>s.CatalogueAsync(ct));
        teacher.MapGet("/horaire/semaine", (DateOnly semaine, WeeklySlotService s, CancellationToken ct) => s.ReadWeekAsync(semaine,ct));
        teacher.MapGet("/horaire/semaine/export", async (DateOnly semaine, [FromQuery] Guid[] promotionIds, string? format, WeeklySlotService s, ReportService reports,CancellationToken ct)
            => Table(await s.PrintWeekAsync(semaine,promotionIds,ct),format,"horaire-semaine",reports));
        teacher.MapPost("/horaire/semaine", (WeeklyPlanInput input, WeeklySlotService s, CancellationToken ct) => s.PlanWeekAsync(input,ct));
        teacher.MapPost("/horaire/semaine/{id:guid}/annulation", (Guid id, WeeklySlotCancel input, WeeklySlotService s, CancellationToken ct) => s.CancelWeekAsync(id,input,ct));
        teacher.MapGet("/horaire/grille",(WeeklySlotService s,CancellationToken ct)=>s.ReadGridAsync(ct))
            .RequireAuthorization(Permissions.TimetableGridManage);
        teacher.MapPut("/horaire/grille", (TimetableGridInput input, WeeklySlotService s, CancellationToken ct) => s.ReplaceGridAsync(input,ct))
            .RequireAuthorization(Permissions.TimetableGridManage);
        // Espace direction médicale, sans toucher aux registres journaliers ni à la comptabilité existante.
        var leadership = api.MapGroup("/direction-pedagogique").RequireAuthorization();
        leadership.MapGet("/personnel", (LeadershipTeachingService s,CancellationToken ct)=>s.StaffOptionsAsync(ct));
        leadership.MapGet("/presences/personnel/{id:guid}", async (Guid id,DateOnly du,DateOnly au,IAppDbContext db,ICurrentUser current,
            StaffAttendanceService s,LeadershipTeachingService teaching,CancellationToken ct)=>
        {
            await EffectivePermissions.RequireAsync(db,current,Permissions.StaffAttendanceRead,ct);
            if (!(await teaching.StaffOptionsAsync(ct)).Any(t=>t.Id==id)) throw new ForbiddenException("Personnel enseignant non autorisé.");
            return await s.DaysAsync(id,du,au,ct);
        }).RequireAuthorization(Permissions.StaffAttendanceRead);
        leadership.MapGet("/contrats", (LeadershipTeachingService s,CancellationToken ct)=>s.ContractsAsync(ct));
        leadership.MapGet("/remunerations", (LeadershipTeachingService s,CancellationToken ct)=>s.PayrollDraftsAsync(ct));
        leadership.MapGet("/delegations", (LeadershipTeachingService s, CancellationToken ct)=>s.DelegationsAsync(ct));
        leadership.MapPost("/delegations", (DelegationInput input, LeadershipTeachingService s, CancellationToken ct)=>s.RequestDelegationAsync(input,ct))
            .RequireAuthorization(Permissions.MarksEncode);
        leadership.MapPost("/delegations/{id:guid}/decision", (Guid id, LeadershipDecisionInput input, LeadershipTeachingService s,CancellationToken ct)=>s.DecideDelegationAsync(id,input,ct))
            .RequireAuthorization(Permissions.TeacherDelegationApprove);
        leadership.MapGet("/prestations", (LeadershipTeachingService s, CancellationToken ct)=>s.DeliveriesAsync(ct));
        leadership.MapPost("/prestations", (DeliveryInput input, LeadershipTeachingService s,CancellationToken ct)=>s.DeclareDeliveryAsync(input,ct))
            .RequireAuthorization(Permissions.MarksEncode);
        leadership.MapPost("/prestations/{id:guid}/decision", (Guid id,LeadershipDecisionInput input,LeadershipTeachingService s,CancellationToken ct)=>s.DecideDeliveryAsync(id,input,ct))
            .RequireAuthorization(Permissions.TeacherAttendanceValidate);
        leadership.MapPost("/presences/validation", (DailyTeacherValidationInput input,LeadershipTeachingService s,CancellationToken ct)=>s.ValidateDayAsync(input,ct))
            .RequireAuthorization(Permissions.TeacherAttendanceValidate);
        leadership.MapGet("/avancement", (Guid? promotionId,string? section,string? approach,CourseSemester? semester,LeadershipTeachingService s,CancellationToken ct)
            =>s.ProgressAsync(promotionId,section,approach,semester,ct));
        leadership.MapGet("/avancement/export", async (Guid? promotionId,string? section,string? approach,CourseSemester? semester,string? format,LeadershipTeachingService s,ReportService reports,CancellationToken ct)
            =>Table(await s.ExportProgressAsync(promotionId,section,approach,semester,ct),format,"avancement-cours",reports));
        leadership.MapPost("/contrats", (TeacherContractInput input,LeadershipTeachingService s,CancellationToken ct)=>s.ProposeContractAsync(input,ct))
            .RequireAuthorization(Permissions.PayrollManage);
        leadership.MapPost("/contrats/{id:guid}/decision", (Guid id,LeadershipDecisionInput input,LeadershipTeachingService s,CancellationToken ct)=>s.DecideContractAsync(id,input,ct))
            .RequireAuthorization(Permissions.TeacherAttendanceValidate);
        leadership.MapGet("/remunerations/brouillon", (Guid teacherId,DateOnly mois,LeadershipTeachingService s,CancellationToken ct)
            =>s.PayrollPreviewAsync(teacherId,mois,ct));
        leadership.MapPost("/remunerations/brouillon", (TeacherPayrollDraftInput input,LeadershipTeachingService s,CancellationToken ct)=>s.CreatePayrollDraftAsync(input,ct))
            .RequireAuthorization(Permissions.PayrollManage);
        leadership.MapPost("/remunerations/brouillon/{id:guid}/importer", (Guid id,StaffService s,CancellationToken ct)=>s.ImportTeachingDraftAsync(id,ct))
            .RequireAuthorization(Permissions.PayrollManage);
        leadership.MapPost("/remunerations/brouillon/{id:guid}/decision", (Guid id,LeadershipDecisionInput input,LeadershipTeachingService s,CancellationToken ct)=>s.DecidePayrollDraftAsync(id,input,ct))
            .RequireAuthorization(Permissions.TeacherAttendanceValidate);
        teacher.MapPost("/horaire", (WeeklySlotInput input, WeeklySlotService s, CancellationToken ct) => s.AddAsync(input, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        teacher.MapPost("/horaire/{id:guid}/annulation", (Guid id, WeeklySlotCancel input, WeeklySlotService s, CancellationToken ct) => s.CancelAsync(id, input, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        teacher.MapGet("/cours/{courseId:guid}/cahier", (Guid courseId, LessonLogService s, CancellationToken ct) => s.ReadAsync(courseId, ct));
        teacher.MapPost("/cours/{courseId:guid}/cahier", (Guid courseId, LessonLogInput input, LessonLogService s, CancellationToken ct) => s.AddAsync(courseId, input, ct))
            .RequireAuthorization(Permissions.MarksEncode);
        teacher.MapGet("/mes-elements", (CurriculumTeachingService s, CancellationToken ct) => s.MineAsync(ct))
            .RequireAuthorization(Permissions.MarksEncode);
        teacher.MapGet("/branches/{subjectId:guid}/periodes",
            (Guid subjectId, CurriculumTeachingService s, CancellationToken ct) => s.EpstPeriodsAsync(subjectId, ct));
        teacher.MapGet("/branches/{subjectId:guid}/feuille",
            (Guid subjectId, Guid periode, string? code, CurriculumTeachingService s, CancellationToken ct) =>
                s.EpstSheetAsync(subjectId, periode, code, ct));
        teacher.MapPut("/branches/{subjectId:guid}/feuille",
            (Guid subjectId, EpstMarkSheetInput input, CurriculumTeachingService s, CancellationToken ct) =>
                s.SaveEpstSheetAsync(subjectId, input, ct));
        teacher.MapGet("/lmd/promotions/{promotionId:guid}/ecs/{elementId:guid}/notes",
            async (Guid promotionId, Guid elementId, int? session, CurriculumTeachingService t, LmdResultsService s, CancellationToken ct) =>
            {
                await t.EnsureCanEncodeAsync(elementId, ct);
                return await s.SheetAsync(promotionId, elementId, session ?? 1, ct);
            });
        teacher.MapPut("/lmd/promotions/{promotionId:guid}/ecs/{elementId:guid}/notes",
            async (Guid promotionId, Guid elementId, LmdMarkSheetInput input, CurriculumTeachingService t, LmdResultsService s, CancellationToken ct) =>
            {
                await t.EnsureCanEncodeAsync(elementId, ct);
                return await s.SaveMarksAsync(promotionId, elementId, input, ct);
            });
        sheets.MapGet("/feuille", (Guid coursId, string nature, bool? anonyme, DeliberationService s, CancellationToken ct) => s.SheetAsync(coursId, nature, anonyme ?? false, ct));
        sheets.MapPut("/feuille", async (Guid coursId, string nature, List<MarkInput> input, DeliberationService s, CancellationToken ct) =>
            Results.Ok(new { enregistrees = await s.SaveSheetAsync(coursId, nature, input, ct) }));
        sheets.MapGet("/codes/verifier-promotion", (Guid coursId, string code, DeliberationService s, CancellationToken ct) =>
            s.CheckCodeInCourseAsync(coursId, code, ct)).RequireRateLimiting("connexion");
        sheets.MapPost("/cotes-par-code", (MarkByCodeRequest input, DeliberationService s, CancellationToken ct) => s.SaveByCodeAsync(input, ct));
        sheets.MapPost("/cotes/import", (MarkImportRequest input, DeliberationService s, CancellationToken ct) => s.ImportMarksAsync(input, ct));
        g.MapPost("/cotes/transfert", (MarkTransferRequest input, DeliberationService s, CancellationToken ct) => s.TransferMarksAsync(input, ct))
            .RequireAuthorization(Permissions.DeliberationManage, Permissions.AcademicsWrite);
        sheets.MapPost("/remise", (Guid coursId, string nature, DeliberationService s, CancellationToken ct) => s.SubmitAsync(coursId, nature, ct));
        sheets.MapGet("/feuille/export", async (Guid coursId, string nature, bool? echecs, string? format, DeliberationService s, ReportService reports, CancellationToken ct) =>
            Table(await s.SheetTableAsync(coursId, nature, echecs ?? false, ct), format, echecs == true ? "liste-des-echecs" : "releve-des-cotes", reports));

        // Documents officiels.
        g.MapGet("/proces-verbal.pdf", async (Guid promotionId, string periode, DeliberationService s, CancellationToken ct) =>
            new InlineFileResult(await s.MinutesPdfAsync(promotionId, periode, ct), Pdf, "proces-verbal.pdf"));
        g.MapGet("/grille", async (Guid promotionId, string periode, string? format, DeliberationService s, ReportService reports, CancellationToken ct) =>
            Table(await s.GridAsync(promotionId, periode, ct), format, "grille-des-cotes", reports));
        // Export global : un onglet par promotion réellement configurée dans l'année courante.
        // Les codes et identités ne sont visibles qu'aux responsables de la délibération.
        g.MapGet("/grilles.xlsx", async (string periode, DeliberationService s, ISpreadsheetService excel, CancellationToken ct) =>
            Results.File(excel.ExportGrids(await s.GridsAsync(periode, ct)), Xlsx, "grilles-deliberation-toutes-promotions.xlsx"))
            .RequireAuthorization(Permissions.DeliberationManage);

        g.MapGet("/palmares", async (Guid promotionId, string periode, string? format, DeliberationService s, ReportService reports, CancellationToken ct) =>
            Table(await s.RankingAsync(promotionId, periode, ct), format, "palmares", reports));
        g.MapGet("/bulletin.pdf", async (Guid promotionId, string periode, Guid inscriptionId, HttpContext http, IConfiguration config, DeliberationService s, CancellationToken ct) =>
            new InlineFileResult(await s.BulletinPdfAsync(promotionId, periode, inscriptionId, PublicBase(http, config), ct), Pdf, "bulletin-deliberation.pdf"));
        g.MapGet("/bulletin-parent", (Guid promotionId, string periode, Guid inscriptionId, DeliberationService s, CancellationToken ct) => s.ParentBulletinContactAsync(promotionId, periode, inscriptionId, ct))
            .RequireAuthorization(Permissions.DeliberationManage).RequireAuthorization(Permissions.StudentsRead);
        g.MapGet("/bulletin-parent.pdf", async (Guid promotionId, string periode, Guid inscriptionId, DateTime closedAtUtc, HttpContext http, IConfiguration config, DeliberationService s, CancellationToken ct) =>
            new InlineFileResult(await s.ParentBulletinPdfAsync(promotionId, periode, inscriptionId, closedAtUtc, PublicBase(http, config), ct), Pdf, "bulletin-parent.pdf"))
            .RequireAuthorization(Permissions.DeliberationManage).RequireAuthorization(Permissions.StudentsRead);
        g.MapGet("/bulletins.pdf", async (Guid promotionId, string periode, HttpContext http, IConfiguration config, DeliberationService s, CancellationToken ct) =>
            new InlineFileResult(await s.BulletinsPdfAsync(promotionId, periode, PublicBase(http, config), ct), Pdf, "bulletins-deliberation.pdf"));
    }

    private static void MapAcademics(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/scolarite").RequireAuthorization(Permissions.AcademicsRead);
        // Cours, attributions et charges des enseignants (V79 : Gestion des cours, Attribution des cours, Charges).
        g.MapGet("/cours", (Guid promotionId, bool? archives, TeachingService s, CancellationToken ct) => s.CoursesAsync(promotionId, archives ?? false, ct));
        g.MapGet("/cours/numero-suivant", async (Guid promotionId, TeachingService s, CancellationToken ct) => new { numero = await s.NextNumberAsync(promotionId, ct) });
        g.MapPost("/cours", (CourseUpsert input, TeachingService s, CancellationToken ct) => s.UpsertCourseAsync(null, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPut("/cours/{id:guid}", (Guid id, CourseUpsert input, TeachingService s, CancellationToken ct) => s.UpsertCourseAsync(id, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/cours/{id:guid}/archivage", (Guid id, TeachingService s, CancellationToken ct) => s.SetArchivedAsync(id, true, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/cours/{id:guid}/reactivation", (Guid id, TeachingService s, CancellationToken ct) => s.SetArchivedAsync(id, false, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPut("/cours/{id:guid}/attribution", (Guid id, AssignmentRequest input, TeachingService s, CancellationToken ct) => s.AssignAsync(id, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/cours/{id:guid}/retrait-attribution", (Guid id, CourseArchiveRequest input, TeachingService s, CancellationToken ct) => s.UnassignAsync(id, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapGet("/cours/{id:guid}/attributions", (Guid id, TeachingService s, CancellationToken ct) => s.HistoryAsync(id, ct));
        g.MapGet("/enseignants/charges", (TeachingService s, CancellationToken ct) => s.ChargesAsync(ct));
        g.MapGet("/enseignants/{id:guid}/cours", (Guid id, TeachingService s, CancellationToken ct) => s.TeacherCoursesAsync(id, ct));
        g.MapGet("/cours/{id:guid}/evaluations", (Guid id, AcademicService s, CancellationToken ct) => s.AssessmentsAsync(id, ct));
        g.MapPost("/evaluations", (AssessmentUpsert input, AcademicService s, CancellationToken ct) => s.UpsertAssessmentAsync(null, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPut("/evaluations/{id:guid}", (Guid id, AssessmentUpsert input, AcademicService s, CancellationToken ct) => s.UpsertAssessmentAsync(id, input, ct)).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapGet("/evaluations/{id:guid}/notes", (Guid id, AcademicService s, CancellationToken ct) => s.GradeSheetAsync(id, ct));
        g.MapPut("/evaluations/{id:guid}/notes", async (Guid id, List<GradeInput> input, AcademicService s, CancellationToken ct) => Results.Ok(new { modifiees = await s.SaveGradesAsync(id, input, ct) }))
            .RequireAuthorization(Permissions.AcademicsWrite);
        g.MapGet("/resultats", (Guid promotionId, int? periode, AcademicService s, CancellationToken ct) => s.ResultsAsync(promotionId, periode, ct));
        g.MapGet("/bulletin.pdf", async (Guid promotionId, Guid inscriptionId, int? periode, AcademicService s, CancellationToken ct) =>
            new InlineFileResult(await s.ReportCardPdfAsync(promotionId, inscriptionId, periode, ct), Pdf, "bulletin.pdf"));
        g.MapGet("/presences", (Guid promotionId, DateOnly date, AcademicService s, CancellationToken ct) => s.AttendanceSheetAsync(promotionId, date, ct));
        g.MapPut("/presences", async (Guid promotionId, DateOnly date, List<AttendanceInput> input, Guid? dayId, long? revision, AcademicService s, CancellationToken ct) =>
            Results.Ok(new { enregistrees = await s.SaveAttendanceAsync(promotionId, date, input, dayId, revision, ct) })).RequireAuthorization(Permissions.AcademicsWrite);
        g.MapGet("/presences/bilan", (Guid promotionId, DateOnly du, DateOnly au, AcademicService s, CancellationToken ct) => s.AttendanceSummaryAsync(promotionId, du, au, ct));
        // Jours de cours confirmés : seul un jour confirmé et passé, sans appel, devient une absence non signée.
        g.MapGet("/jours-de-cours", (Guid promotionId, DateOnly du, DateOnly au, AcademicService s, CancellationToken ct) => s.CourseDaysAsync(promotionId, du, au, ct));
        g.MapPost("/jours-de-cours", (Guid promotionId, List<DateOnly> dates, AcademicService s, CancellationToken ct) => s.ConfirmCourseDaysAsync(promotionId, dates, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/jours-de-cours/retrait", (Guid promotionId, List<DateOnly> dates, AcademicService s, CancellationToken ct) => s.ReleaseCourseDaysAsync(promotionId, dates, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        g.MapGet("/presences/alertes", (Guid promotionId, DateOnly du, DateOnly au, AcademicService s, CancellationToken ct) => s.AttendanceAlertsAsync(promotionId, du, au, ct));
        g.MapGet("/discipline", (Guid? promotionId, AcademicService s, CancellationToken ct) => s.IncidentsAsync(promotionId, ct));
        g.MapPost("/discipline", (IncidentCreate input, AcademicService s, CancellationToken ct) => s.CreateIncidentAsync(input, ct)).RequireAuthorization(Permissions.AcademicsWrite);

        // Registre disciplinaire : renvois, convocations, réception des parents, annulations et historique.
        g.MapGet("/discipline/registre", (Guid? promotionId, string? mesure, DisciplineService s, CancellationToken ct) => s.RegistryAsync(promotionId, mesure, ct))
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapGet("/discipline/inscriptions/{id:guid}/historique", (Guid id, DisciplineService s, CancellationToken ct) => s.HistoryAsync(id, ct))
            .RequireAuthorization(Permissions.AcademicsRead);
        g.MapPost("/discipline/registre", (DisciplineRequest input, DisciplineService s, CancellationToken ct) => s.RegisterAsync(input, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPut("/discipline/registre/{id:guid}/reception", (Guid id, DisciplineReceptionInput input, DisciplineService s, CancellationToken ct) => s.ReceptionAsync(id, input, ct))
            .RequireAuthorization(Permissions.AcademicsWrite);
        g.MapPost("/discipline/registre/{id:guid}/annulation", (Guid id, DisciplineCancelInput input, DisciplineService s, CancellationToken ct) => s.CancelAsync(id, input, ct))
            .RequireAuthorization(Permissions.DisciplineCancel);
        g.MapGet("/discipline/registre/{id:guid}/convocation", async (Guid id, DisciplineService s, CancellationToken ct) =>
            Results.Content(await s.ConvocationHtmlAsync(id, ct), "text/html", Encoding.UTF8));
        g.MapGet("/discipline/registre/export.csv", async (Guid? promotionId, string? mesure, DisciplineService s, CancellationToken ct) =>
            Results.File(new UTF8Encoding(true).GetBytes(await s.CsvAsync(promotionId, mesure, ct)), "text/csv; charset=utf-8", "discipline.csv"))
            .RequireAuthorization(Permissions.AcademicsRead);
    }

    private static void MapStaff(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/personnel").RequireAuthorization(Permissions.StaffRead);
        // Session native du serveur scolaire. Aucun identifiant d'employé fourni par le téléphone pour sa propre signature.
        var localisation = api.MapGroup("/localisation");
        var zone = localisation.MapGroup("/zone").RequireAuthorization(Permissions.SettingsWrite, Permissions.StaffManage);
        zone.MapGet("", (NativeAttendanceZoneService s, CancellationToken ct) => s.ReadAsync(ct));
        zone.MapPut("", (NativeAttendanceZoneInput input, NativeAttendanceZoneService s, CancellationToken ct) => s.ConfigureAsync(input, ct))
            .RequireRateLimiting("connexion");
        zone.MapPost("/test", (NativeAttendancePositionInput input, NativeAttendanceZoneService s, CancellationToken ct) => s.CheckZoneAsync(input, ct));
        localisation.MapPost("/comptes/{id:guid}", (Guid id, NativeAttendanceLinkInput input, NativeAttendanceZoneService s, CancellationToken ct)
            => s.LinkAsync(id, input, ct)).RequireAuthorization(Permissions.SettingsWrite, Permissions.StaffManage, Permissions.UsersManage)
            .RequireRateLimiting("connexion");
        localisation.MapGet("/moi", (StaffAttendanceService s, CancellationToken ct) => s.OwnStatusAsync(ct));
        localisation.MapPost("/moi/test", (NativeAttendancePositionInput input, NativeAttendanceZoneService s, CancellationToken ct) => s.CheckOwnPositionAsync(input, ct));
        localisation.MapPost("/moi/signature/{kind}", (string kind, NativeAttendancePositionInput input, StaffAttendanceService s, CancellationToken ct)
            => s.MarkOwnAsync(kind, input, ct));

        // Pointage : signatures d'entrée et de sortie, justifications, statut des journées et bilan pour la paie.
        g.MapPost("/{id:guid}/signature/{kind}", (Guid id, string kind, StaffAttendanceService s, CancellationToken ct) => s.MarkAsync(id, kind, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapGet("/{id:guid}/pointage", (Guid id, DateOnly du, DateOnly au, StaffAttendanceService s, CancellationToken ct) => s.DaysAsync(id, du, au, ct));
        g.MapGet("/{id:guid}/justifications", (Guid id, DateOnly du, DateOnly au, StaffAttendanceService s, CancellationToken ct) => s.JustificationsAsync(id, du, au, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapPost("/{id:guid}/justifications", (Guid id, StaffJustifyRequest input, StaffAttendanceService s, CancellationToken ct) => s.JustifyAsync(id, input.Date, input.Reason, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapPost("/justifications/{id:guid}/annulation", (Guid id, StaffCancelRequest input, StaffAttendanceService s, CancellationToken ct) => s.CancelJustificationAsync(id, input.Reason, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapGet("/pointage/bilan", (DateOnly du, DateOnly au, StaffAttendanceService s, CancellationToken ct) => s.BilanAsync(du, au, ct));
        g.MapGet("/pointage/apercu", async (StaffAttendanceService attendance, ScoliaDbContext db, HttpContext http, CancellationToken ct) =>
        {
            await using var snapshot = await db.Database.BeginTransactionAsync(ct);
            var result = await attendance.SnapshotAsync(ct);
            await snapshot.CommitAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            return result;
        });
        g.MapGet("/pointage/historique", async (DateOnly date, StaffAttendanceService attendance, ScoliaDbContext db, HttpContext http, CancellationToken ct) =>
        {
            await using var snapshot = await db.Database.BeginTransactionAsync(ct);
            var result = await attendance.HistoryAsync(date, ct);
            await snapshot.CommitAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            return result;
        }).RequireAuthorization(Permissions.StaffManage);
        g.MapGet("/pointage/jour", (DateOnly date, StaffAttendanceService s, CancellationToken ct) => s.DayOfAllAsync(date, ct));
        g.MapGet("", (StaffService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapPost("", (StaffUpsert input, StaffService s, CancellationToken ct) => s.UpsertAsync(null, input, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapPut("/{id:guid}", (Guid id, StaffUpsert input, StaffService s, CancellationToken ct) => s.UpsertAsync(id, input, ct)).RequireAuthorization(Permissions.StaffManage);
        g.MapPut("/{id:guid}/salaire", (Guid id, StaffSalaryUpdate input, StaffService s, CancellationToken ct) => s.ChangeSalaryAsync(id, input, ct)).RequireAuthorization(Permissions.PayrollManage);
        g.MapGet("/paie/{periode}", (string periode, StaffService s, CancellationToken ct) => s.PayrollAsync(periode, ct)).RequireAuthorization(Permissions.PayrollManage);
        g.MapPost("/paie/{periode}/preparation", async (string periode, StaffService s, CancellationToken ct) => Results.Ok(new { crees = await s.GenerateAsync(periode, ct) })).RequireAuthorization(Permissions.PayrollManage);
        g.MapPut("/paie/bulletins/{id:guid}", (Guid id, PayrollUpdate input, StaffService s, CancellationToken ct) => s.UpdateEntryAsync(id, input, ct)).RequireAuthorization(Permissions.PayrollManage);
        g.MapPost("/paie/bulletins/{id:guid}/paiement", (Guid id, string? mode, StaffService s, CancellationToken ct) => s.PayAsync(id, mode ?? "Especes", ct)).RequireAuthorization(Permissions.PayrollManage);
        api.MapGet("/enseignants", (TeachingService s, CancellationToken ct) => s.AvailableTeachersAsync(ct))
            .RequireAuthorization(Permissions.AcademicsRead);
    }

    private static void MapAdministration(RouteGroupBuilder api)
    {
        var users = api.MapGroup("/utilisateurs").RequireAuthorization(Permissions.UsersManage);
        users.MapGet("", (UserService u, CancellationToken ct) => u.ListAsync(ct));
        users.MapPost("", (UserCreate input, UserService u, CancellationToken ct) => u.CreateAsync(input, ct));
        users.MapPut("/{id:guid}", (Guid id, UserUpdate input, UserService u, CancellationToken ct) => u.UpdateAsync(id, input, ct));
        users.MapPost("/{id:guid}/mot-de-passe", async (Guid id, PasswordReset input, UserService u, CancellationToken ct) => { await u.ResetPasswordAsync(id, input.NewPassword, ct); return Results.NoContent(); });

        // Comptes enseignants (gestion des délibérations) : identifiants et codes provisoires générés par le secrétariat.
        var teachers = api.MapGroup("/comptes-enseignants").RequireAuthorization(Permissions.UsersManage);
        teachers.MapGet("", (TeacherAccountService t, CancellationToken ct) => t.ListAsync(ct));
        teachers.MapPost("", (TeacherAccountRequest input, TeacherAccountService t, CancellationToken ct) => t.IssueAsync(input, ct));
        teachers.MapPost("/nouvel-enseignant", (NewTeacherRequest input, TeacherAccountService t, CancellationToken ct) => t.CreateTeacherAsync(input, ct))
            .RequireAuthorization(Permissions.StaffManage);
        teachers.MapPost("/{id:guid}/code-provisoire", (Guid id, TeacherAccountService t, CancellationToken ct) => t.ResetAsync(id, ct));
        teachers.MapPut("/{id:guid}", (Guid id, TeacherAccountUpdate input, TeacherAccountService t, CancellationToken ct) => t.UpdateAsync(id, input, ct));

        var audit = api.MapGroup("/audit").RequireAuthorization(Permissions.AuditRead);
        audit.MapGet("", (string? q, string? type, DateOnly? du, DateOnly? au, int? page, int? taille, AuditService a, CancellationToken ct) => a.ListAsync(q, type, du, au, page ?? 1, taille ?? 100, ct));
        audit.MapGet("/verification", (AuditService a, CancellationToken ct) => a.VerifyAsync(ct)).RequireAuthorization(Permissions.UsersManage);
        // Export CSV du journal : l'export lui-même est tracé (consulter le journal est une action sensible).
        audit.MapGet("/export", async (string? q, string? type, DateOnly? du, DateOnly? au, AuditService a, IAuditLog log, ScoliaDbContext db, CancellationToken ct) =>
        {
            var csv = await a.ExportCsvAsync(q, type, du, au, ct);
            log.Record("audit.exporte", "Audit", null, "Export du journal d’audit au format CSV.");
            await db.SaveChangesAsync(ct);
            // BOM UTF-8 explicite : sans lui, Excel affiche mal les accents.
            var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"journal-audit-{DateTime.Today:yyyyMMdd}.csv");
        });

        var backups = api.MapGroup("/sauvegardes").RequireAuthorization(Permissions.BackupManage);
        backups.MapGet("", (BackupService b) => b.List());
        backups.MapGet("/parametres", (Scolia.Infrastructure.Backup.BackupScheduleStore schedule) => schedule.Read());
        backups.MapPut("/parametres", async (Scolia.Infrastructure.Backup.BackupSchedule input,
            Scolia.Infrastructure.Backup.BackupScheduleStore schedule, IAuditLog audit, ScoliaDbContext db, CancellationToken ct) =>
        {
            var saved = schedule.Save(input);
            audit.Record("sauvegarde.planification", "Sauvegarde", null,
                $"Automatique {(saved.Enabled ? "active" : "désactivée")} ; locale {saved.LocalIntervalHours} h ; en ligne {saved.CloudIntervalHours} h ; nettoyage manuel après {saved.CleanupAfterDays} jours, {saved.KeepLatest} copies récentes gardées.");
            await db.SaveChangesAsync(ct);
            return saved;
        }).RequireAuthorization(Permissions.SettingsWrite);
        backups.MapPost("", async (BackupService b, IAuditLog log, ScoliaDbContext db, ICurrentUser user,
            Scolia.Infrastructure.Live.LiveHub live, DataRevision revision, CancellationToken ct) =>
        {
            var info = await b.CreateAsync("manuelle", ct);
            log.Record("sauvegarde.creee", "Sauvegarde", info.Name, $"Sauvegarde manuelle {info.Name}.");
            await db.SaveChangesAsync(ct);
            // Les autres postes l'apprennent tout de suite : bannière et notification du téléphone.
            live.Changed(revision.Value, user.DeviceId, user.Device, user.Name, "Sauvegarde manuelle enregistrée et vérifiée.", ["Sauvegarde"]);
            return info;
        });
        backups.MapGet("/{name}", (string name, BackupService b) =>
            name.EndsWith(".scolia-local", StringComparison.Ordinal)
                ? Results.BadRequest(new { message = "Copie locale protégée : choisissez Exporter chiffré pour un fichier portable." })
                : Results.File(b.PathOf(name), "application/vnd.sqlite3", name));
        // Export portable chiffré, réservé à une liaison HTTPS vérifiée ou au serveur lui-même.
        backups.MapPost("/{name}/export-chiffre", async Task<IResult> (
            string name, EncryptedBackupRequest input, BackupService b, HttpContext http,
            IAuditLog log, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (!TrustedBackupTransport(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var data = await b.ExportEncryptedAsync(name, input.Passphrase, ct);
            log.Record("sauvegarde.export-chiffre", "Sauvegarde", name, $"Export protégé de {name}.");
            await db.SaveChangesAsync(ct);
            return Results.File(data, "application/octet-stream", name.Replace(".scolia-local", string.Empty, StringComparison.Ordinal) + ".scolia-enc");
        });
        // Déchiffrement dans une NOUVELLE copie contrôlée : aucune restauration immédiate.
        backups.MapPost("/import-chiffre", async Task<IResult> (
            HttpContext http, BackupService b, IAuditLog log, ScoliaDbContext db, CancellationToken ct) =>
        {
            if (!TrustedBackupTransport(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!http.Request.HasFormContentType)
                throw new DomainException("sauvegardes", "Envoyez un formulaire avec archive et passphrase.");
            var form = await http.Request.ReadFormAsync(ct);
            var upload = form.Files.GetFile("archive");
            if (upload is null || upload.Length is 0 or > BackupProtection.MaximumPlainBytes + 256)
                throw new DomainException("sauvegardes", "Archive absente ou supérieure à 48 Mio.");
            await using var data = new MemoryStream();
            await upload.CopyToAsync(data, ct);
            var info = await b.ImportEncryptedAsync(data.ToArray(), form["passphrase"].ToString(), ct);
            log.Record("sauvegarde.import-chiffre", "Sauvegarde", info.Name,
                $"Archive chiffrée importée sous {info.Name} après vérification d'intégrité.");
            await db.SaveChangesAsync(ct);
            return Results.Ok(info);
        }).DisableAntiforgery();
        backups.MapPost("/{name}/restauration", async Task<IResult> (string name, RestoreBackupRequest input, BackupService b,
            IAuditLog log, ScoliaDbContext db, SchoolLicenseService licenses, Scolia.Api.Cloud.CloudContinuityService cloud, ICurrentUser user, IPasswordService passwords,
            DataRevision revision, HttpContext http, CancellationToken ct) =>
        {
            if (!TrustedBackupTransport(http) && !http.RequestServices.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing"))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!input.Confirm) throw new DomainException("motDePasse", "Confirmez la restauration par le code d'accès actuel.");
            var recovering = licenses.RecoveryPending;
            if (recovering && (!input.OldServerRetired ||
                (!name.Contains("-enligne-", StringComparison.Ordinal) && !name.Contains("-importee-", StringComparison.Ordinal))))
                throw new DomainException("reprise", "Confirmez l'arrêt/retrait de l'ancien serveur et choisissez une archive vérifiée importée ou récupérée en ligne.");
            await b.RestoreAsync(name, recovering,
                Guid.TryParse(licenses.Current.SchoolId, out var ownerSchool) ? ownerSchool : null,
                async () =>
                {
                    var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.Id && u.IsActive, ct);
                    if (account is null || account.SecurityStamp != user.SecurityStamp ||
                        !passwords.Verify(account.PasswordHash, input.Password ?? string.Empty, out _))
                        throw new DomainException("motDePasse", "Confirmez la restauration par le code d'accès actuel.");
                }, ct);
            db.ChangeTracker.Clear();
            // La trace est écrite dans la base restaurée : la chaîne d'audit reprend à partir de son dernier maillon.
            log.Record("sauvegarde.restauree", "Sauvegarde", name, $"Base restaurée depuis {name}. Les anciennes sessions ont été révoquées.");
            await db.SaveChangesAsync(CancellationToken.None);
            revision.Bump();
            if (recovering)
            {
                await cloud.ProtectRecoveredMailboxAsync(CancellationToken.None);
                await licenses.CompleteRecoveryAsync(CancellationToken.None);
            }
            await http.SignOutAsync();
            return Results.NoContent();
        })
            .RequireAuthorization(Permissions.SettingsWrite).RequireRateLimiting("connexion");
        backups.MapGet("/integrite", async (BackupService b, CancellationToken ct) => Results.Ok(new { intacte = await b.CheckLiveDatabaseAsync(ct) }));
        // Vérification d'une copie : contrôle SQLite et empreinte SHA-256. Le nettoyage n'a lieu qu'à la demande.
        backups.MapGet("/{name}/verification", (string name, BackupService b, CancellationToken ct) => b.VerifyAsync(name, ct));
        backups.MapPost("/nettoyage", async (BackupCleanup input, BackupService b, IAuditLog log, ScoliaDbContext db, CancellationToken ct) =>
        {
            var removed = b.Cleanup(input.Garder, input.PlusAnciennesQue);
            log.Record("sauvegarde.nettoyage", "Sauvegarde", null, $"{removed} sauvegarde(s) ancienne(s) supprimée(s) ; {input.Garder} plus récente(s) gardée(s).");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { supprimees = removed });
        });

        // Effacement volontaire : le mot de passe du compte connecté confirme, une sauvegarde précède, le journal garde la trace.
        const string motDePasseRefuse = "Mot de passe incorrect : aucune donnée n'a été effacée.";
        var erase = api.MapGroup("/effacement").RequireAuthorization(Permissions.BackupManage);
        erase.MapPost("/paiements", async (ErasureRequest input, DataErasureService s, BackupService backups, CancellationToken ct) =>
        {
            if (!await s.ConfirmAsync(input.Password, "paiements", ct)) throw new DomainException("motDePasse", motDePasseRefuse);
            await backups.CreateAsync("avant-effacement-paiements", ct);
            return await s.ErasePaymentsAsync(input, ct);
        }).RequireAuthorization(Permissions.PaymentsCancel);
        erase.MapPost("/apprenants", async (ErasureRequest input, DataErasureService s, BackupService backups, CancellationToken ct) =>
        {
            if (!await s.ConfirmAsync(input.Password, "apprenants", ct)) throw new DomainException("motDePasse", motDePasseRefuse);
            await backups.CreateAsync("avant-effacement-apprenants", ct);
            return await s.EraseStudentsAsync(input, ct);
        }).RequireAuthorization(Permissions.StudentsWrite);

        api.MapGet("/import/modele", () => Results.File(LegacyImportService.Template(), Xlsx, "modele-import-scolia.xlsx"))
            .RequireAuthorization(Permissions.SettingsWrite);
        api.MapPost("/import/scolia", async (HttpRequest request, bool? appliquer, LegacyImportService importer, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) throw new DomainException("fichiers", "Envoyez les classeurs Excel à importer.");
            var form = await request.ReadFormAsync(ct);
            if (form.Files.Count == 0) throw new DomainException("fichiers", "Choisissez au moins un classeur SCOLIA (.xlsm ou .xlsx).");
            var streams = new List<(string, Stream)>();
            try
            {
                foreach (var f in form.Files)
                {
                    if (!f.FileName.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase) && !f.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                        throw new DomainException("fichiers", $"{f.FileName} n'est pas un classeur Excel (.xlsm ou .xlsx).");
                    var ms = new MemoryStream();
                    await f.CopyToAsync(ms, ct);
                    ms.Position = 0;
                    streams.Add((f.FileName, ms));
                }
                return await importer.ImportAsync(streams, appliquer == true, ct);
            }
            finally
            {
                foreach (var (_, s) in streams) await s.DisposeAsync();
            }
        }).RequireAuthorization(Permissions.SettingsWrite).DisableAntiforgery();
    }
}

/// <summary>Phrase secrète jamais persistée et non acceptée sur une liaison HTTP distante.</summary>
public sealed record EncryptedBackupRequest(string Passphrase);
public sealed record RestoreBackupRequest(string? Password, bool Confirm = false, bool OldServerRetired = false);

/// <summary>Fichier affiché dans le navigateur (PDF) avec un nom proposé à l'enregistrement.</summary>
public sealed class InlineFileResult(byte[] content, string contentType, string fileName) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.ContentType = contentType;
        httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{fileName}\"";
        httpContext.Response.ContentLength = content.Length;
        await httpContext.Response.Body.WriteAsync(content);
    }
}
