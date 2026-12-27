using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Domain.Academics;
using Scolia.Application.Abstractions;
using Scolia.Domain.Deliberation;
using Scolia.Domain.School;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class ItmCatalogImportTests : IDisposable
{
    private readonly ScoliaApp app = new();
    private const string Endpoint = "/api/etablissement/programmes-itm/";
    public void Dispose() => app.Dispose();

    private static Task<JsonElement> Promotion(HttpClient admin, string code, int level, Guid? section = null) =>
        admin.Post("/api/etablissement/promotions", new { code, name = "Classe historique", level, sectionId = section,
            monthlyFee = 1000m, oneTimeFees = Array.Empty<object>(), isActive = true }).Ok();

    private static async Task<Guid> AddCourse(HttpClient admin, Guid promotion, ItmProgramCourse row, string? name = null)
    {
        var result = await admin.Post("/api/scolarite/cours", new { promotionId = promotion, row.Number, name = name ?? row.Name,
            row.Coefficient, row.Hours, row.MaxScore, semester = row.Semester.ToString() }).Ok();
        return result.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Legacy_promotion_imports_only_missing_courses_and_preserves_history()
    {
        using var admin = await app.InstalledAdmin();
        var section = (await admin.Post("/api/etablissement/sections", new { code = "OLD", name = "Ancienne option", isActive = true }).Ok()).GetProperty("id").GetGuid();
        var legacy = await Promotion(admin, "OLD1", 1, section);
        var id = legacy.GetProperty("id").GetGuid();
        var other = (await Promotion(admin, "NEW1", 1)).GetProperty("id").GetGuid();
        var noProgram = (await Promotion(admin, "SM09", 9)).GetProperty("id").GetGuid();
        var program = ItmPrograms.Find("INF", 1, "APO")!;
        var matching = await AddCourse(admin, id, program.Courses[0]);
        var conflict = await AddCourse(admin, id, program.Courses[1], "Cours historique différent");
        var enrolled = (await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "TEST", middleName = "ESSAI", firstName = "Modèle", birthDate = new DateOnly(2007, 1, 2),
                birthPlace = "Test", gender = "F", guardianPhone = "0812345678" }, promotionId = id, confirmDuplicate = false
        }).Ok()).GetProperty("id").GetGuid();
        Guid enrollmentId; string matricule; Guid[] fees;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var enrollment = await db.Enrollments.SingleAsync(e => e.StudentId == enrolled);
            enrollmentId = enrollment.Id;
            matricule = (await db.Students.SingleAsync(s => s.Id == enrolled)).Matricule;
            fees = await db.FeeItems.Where(f => f.PromotionId == id).OrderBy(f => f.Id).Select(f => f.Id).ToArrayAsync();
        }

        ItmCatalogSelection[] selected = [new(id, "INF", "APO"), new(other, "INF", "APC"), new(noProgram, "SM", "APO")];
        var plan = await admin.Post(Endpoint + "apercu", new ItmCatalogRequest(selected)).Ok();
        Assert.Equal(3, plan.GetProperty("classifications").GetInt32());
        Assert.Equal(program.Courses.Count - 2, plan.GetProperty("newCourses").GetInt32());
        Assert.Equal(1, plan.GetProperty("existing").GetInt32());
        Assert.Equal(1, plan.GetProperty("conflicts").GetInt32());
        var token = plan.GetProperty("token").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(Endpoint + "importer", new ItmCatalogRequest(selected, "wrong")).Fail()).Status);
        await admin.Post(Endpoint + "importer", new ItmCatalogRequest(selected, token)).Ok();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var p = await db.Promotions.SingleAsync(p => p.Id == id);
            Assert.Equal("OLD1", p.Code); Assert.Equal(section, p.SectionId); Assert.Equal("INF", p.ItmSectionCode);
            Assert.Equal("APO", p.ItmApproach); Assert.EndsWith("(APO)", p.Name); Assert.Null(p.ItmProgramReference);
            Assert.Equal("APC", (await db.Promotions.SingleAsync(p => p.Id == other)).ItmApproach);
            Assert.Equal("SM", (await db.Promotions.SingleAsync(p => p.Id == noProgram)).ItmSectionCode);
            Assert.Empty(await db.Courses.Where(c => c.PromotionId == other || c.PromotionId == noProgram).ToListAsync());
            var rows = await db.Courses.Where(c => c.PromotionId == id).OrderBy(c => c.Number).ToArrayAsync();
            Assert.Equal(program.Courses.Count, rows.Length);
            Assert.Equal(matching, rows[0].Id); Assert.Equal(conflict, rows[1].Id);
            Assert.Equal("Cours historique différent", rows[1].Name);
            foreach (var row in program.Courses.Skip(2))
            {
                var saved = rows.Single(c => c.Number == row.Number);
                Assert.Equal(row.Name, saved.Name); Assert.Equal(row.Hours, saved.Hours); Assert.Equal(row.Coefficient, saved.Coefficient);
                Assert.Equal(row.MaxScore, saved.MaxScore); Assert.Equal(row.Semester, saved.Semester); Assert.Equal(row.Type, saved.ProgramType);
            }
            Assert.Equal(id, (await db.Enrollments.SingleAsync(e => e.Id == enrollmentId)).PromotionId);
            Assert.Equal(matricule, (await db.Students.SingleAsync(s => s.Id == enrolled)).Matricule);
            Assert.Equal(fees, await db.FeeItems.Where(f => f.PromotionId == id).OrderBy(f => f.Id).Select(f => f.Id).ToArrayAsync());
        }
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(Endpoint + "importer", new ItmCatalogRequest(selected, token)).Fail()).Status);
        var rerun = await admin.Post(Endpoint + "apercu", new ItmCatalogRequest(selected)).Ok();
        Assert.Equal(0, rerun.GetProperty("newCourses").GetInt32()); Assert.Equal(0, rerun.GetProperty("classifications").GetInt32());
        await admin.Put($"/api/etablissement/promotions/{id}", new
        {
            code = "OLD1", name = "Classe historique", sectionId = section, level = 1, monthlyFee = 1000m,
            isActive = true, oneTimeFees = Array.Empty<object>(), itmSectionCode = "INF", itmApproach = "APO",
        }).Ok();
        using var scope2 = app.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        Assert.Equal(section, (await db2.Promotions.SingleAsync(p => p.Id == id)).SectionId);
        Assert.Equal(program.Courses.Count, await db2.Courses.CountAsync(c => c.PromotionId == id));
    }

    [Fact]
    public async Task Preview_rechecks_new_courses_and_protects_deliberation_and_permissions()
    {
        using var admin = await app.InstalledAdmin();
        var p = await Promotion(admin, "OLD2", 1);
        var id = p.GetProperty("id").GetGuid();
        ItmCatalogSelection[] selected = [new(id, "INF", "APO")];
        var plan = await admin.Post(Endpoint + "apercu", new ItmCatalogRequest(selected)).Ok();
        var token = plan.GetProperty("token").GetString();
        var first = ItmPrograms.Find("INF", 1, "APO")!.Courses[0];
        await AddCourse(admin, id, first, "Nouveau conflit");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(Endpoint + "importer", new ItmCatalogRequest(selected, token)).Fail()).Status);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            db.DeliberationSessions.Add(new DeliberationSession { PromotionId = id, AcademicYearId = p.GetProperty("academicYearId").GetGuid(), Status = SessionStatus.Ouverte });
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            audit.RecordAs("test-catalogue", "TestSeed", "DeliberationSession", id.ToString(), "Session de délibération synthétique ouverte.");
            await db.SaveChangesAsync();
        }
        var blocked = await admin.Post(Endpoint + "apercu", new ItmCatalogRequest(selected)).Ok();
        Assert.Equal(0, blocked.GetProperty("newCourses").GetInt32());
        Assert.Equal(0, blocked.GetProperty("classifications").GetInt32());
        Assert.True(blocked.GetProperty("promotions")[0].GetProperty("isBlocked").GetBoolean());
        await admin.Post(Endpoint + "importer", new ItmCatalogRequest(selected, blocked.GetProperty("token").GetString())).Ok();
        using var scope2 = app.Services.CreateScope();
        var database = scope2.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        Assert.Null((await database.Promotions.SingleAsync(x => x.Id == id)).ItmApproach);
        Assert.Single(await database.Courses.Where(x => x.PromotionId == id).ToListAsync());
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Post(Endpoint + "apercu", new ItmCatalogRequest(selected))).StatusCode);
        await admin.Post("/api/utilisateurs", new { userName = "catalog.comptable", displayName = "Comptable recette", role = "Comptabilite", password = "Provisoire1" }).Ok();
        using var cashier = await app.FirstLogin("catalog.comptable", "Provisoire1", "MonCode2026!");
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.Post(Endpoint + "importer", new ItmCatalogRequest(selected, token))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.Post(Endpoint + "apercu", new ItmCatalogRequest(selected))).StatusCode);
    }
}
