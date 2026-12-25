using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.Deliberation;
using Scolia.Domain.School;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class ItmProgramTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public async Task Both_approaches_have_independent_promotion_ids_and_preserve_the_legacy_code()
    {
        var admin = await app.InstalledAdmin();
        static object Input(string code, string name, string? approach = null, string? sectionCode = null) => new
        {
            code, name, itmApproach = approach, itmSectionCode = sectionCode, level = 9,
            monthlyFee = 1000m, oneTimeFees = Array.Empty<object>(), isActive = true,
        };
        var legacy = await admin.Post("/api/etablissement/promotions", Input("LEG9", "Classe historique")).Ok();
        Assert.Equal("LEG9", legacy.GetProperty("code").GetString());
        var first = await admin.Post("/api/etablissement/promotions", Input("AEA9", "Classe", "APC", "AE")).Ok();
        var second = await admin.Post("/api/etablissement/promotions", Input("AEO9", "Classe", "APO", "AE")).Ok();
        var id = first.GetProperty("id").GetGuid();
        var secondId = second.GetProperty("id").GetGuid();
        Assert.NotEqual(id, second.GetProperty("id").GetGuid());
        Assert.Equal("Classe (APC)", first.GetProperty("name").GetString());
        Assert.Equal("Classe (APO)", second.GetProperty("name").GetString());
        await admin.Put($"/api/etablissement/promotions/{id}", Input("AEA9", "Classe", "APC", "AE")).Ok();
        // An old client omits the approach: it may update the name/frais, not erase the method/section.
        var edit = await admin.Put($"/api/etablissement/promotions/{id}", Input("AEA9", "Classe")).Ok();
        Assert.Equal("APC", edit.GetProperty("itmApproach").GetString());
        Assert.EndsWith("(APC)", edit.GetProperty("name").GetString());
        Assert.Equal(System.Net.HttpStatusCode.BadRequest,
            (await admin.Put($"/api/etablissement/promotions/{id}", Input("AEA9", "Classe", "APO", "AE")).Fail()).Item1);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        Assert.Null((await db.Promotions.SingleAsync(x => x.Code == "LEG9")).ItmApproach);
        Assert.Empty(await db.Courses.Where(x => x.PromotionId == id || x.PromotionId == secondId).ToListAsync());
        Assert.Single(await db.Sections.Where(x => x.Code == "AE").ToListAsync());
    }

    [Theory]
    [InlineData("INF", 1, 18, 1020)]
    [InlineData("INF", 2, 16, 995)]
    [InlineData("INF", 3, 14, 960)]
    [InlineData("ACC", 3, 14, 924)]
    [InlineData("ACC", 4, 6, 180)]
    public void Supplied_APO_program_exact_hours_and_weights(string section, int level, int count, int total)
    {
        var program = Assert.IsType<ItmProgram>(ItmPrograms.Find(section, level, "APO"));
        Assert.Equal(count, program.Courses.Count);
        Assert.Equal((decimal)total, program.Courses.Sum(x => x.Hours));
        Assert.All(program.Courses, x =>
        {
            Assert.Equal(x.Hours, x.MaxScore);
            Assert.Equal(x.Hours / 10m, x.Coefficient);
        });
        Assert.Null(ItmPrograms.Find(section, level, "APC"));
        Assert.Null(ItmPrograms.Find("INF", 4, "APO"));
        Assert.Null(ItmPrograms.Find("TLM", 1, "APO"));
    }

    [Fact]
    public async Task Saving_matching_program_twice_seeds_once_preserves_ids_and_never_seeds_APC()
    {
        var admin = await app.InstalledAdmin();
        static object Input(string code, string approach) => new
        {
            code, name = "Première Infirmière", itmSectionCode = "INF", itmApproach = approach, level = 1,
            isActive = true, monthlyFee = 1000m, oneTimeFees = Array.Empty<object>(),
        };
        var apo = await admin.Post("/api/etablissement/promotions", Input("INO1", "APO")).Ok();
        var apoId = apo.GetProperty("id").GetGuid();
        var apc = await admin.Post("/api/etablissement/promotions", Input("INA1", "APC")).Ok();
        var apcId = apc.GetProperty("id").GetGuid();
        Guid[] firstIds;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var courses = await db.Courses.Where(x => x.PromotionId == apoId).OrderBy(x => x.Number).ToArrayAsync();
            Assert.Equal(18, courses.Length);
            Assert.Equal(1020m, courses.Sum(x => x.MaxScore));
            Assert.Equal(15m, courses[0].MaxScore);
            Assert.Equal(1.5m, courses[0].Coefficient);
            Assert.Equal(30m, courses[1].MaxScore);
            Assert.Equal(3m, courses[1].Coefficient);
            var technique = Assert.Single(courses, x => x.MaxScore == 150m);
            Assert.Equal(15m, technique.Coefficient);
            var stage = Assert.Single(courses, x => x.ProgramType == "Stage");
            Assert.Equal(240m, stage.MaxScore);
            Assert.Equal(24m, stage.Coefficient);
            Assert.Empty(await db.Courses.Where(x => x.PromotionId == apcId).ToListAsync());
            firstIds = courses.Select(x => x.Id).ToArray();
        }
        await admin.Put($"/api/etablissement/promotions/{apoId}", Input("INO1", "APO")).Ok();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            Assert.Equal(firstIds, await db.Courses.Where(x => x.PromotionId == apoId).OrderBy(x => x.Number).Select(x => x.Id).ToArrayAsync());
            Assert.Contains("2026-2027", (await db.Promotions.SingleAsync(x => x.Id == apoId)).ItmProgramReference!);
        }
        var accStage = Assert.Single(ItmPrograms.Find("ACC", 3, "APO")!.Courses, x => x.Type == "Stage");
        Assert.Equal(504m, accStage.MaxScore);
        Assert.Equal(50.4m, accStage.Coefficient);
    }

    [Fact]
    public async Task Later_classification_seeds_empty_promotion_but_never_overwrites_manual_courses()
    {
        var admin = await app.InstalledAdmin();
        static object Input(string code, string? approach = null) => new
        {
            code, name = "Classe historique", itmSectionCode = approach is null ? null : "INF",
            itmApproach = approach, level = 1, monthlyFee = 1000m, oneTimeFees = Array.Empty<object>(), isActive = true
        };
        var manual = await admin.Post("/api/etablissement/promotions", Input("MAN1")).Ok();
        var manualId = manual.GetProperty("id").GetGuid();
        var course = await admin.Post("/api/scolarite/cours", new
        {
            promotionId = manualId, number = 1, name = "Cours historique", coefficient = 2m, hours = 30m, maxScore = 20m, semester = "Annuel"
        }).Ok();
        var courseId = course.GetProperty("id").GetGuid();
        var empty = await admin.Post("/api/etablissement/promotions", Input("VID1")).Ok();
        var emptyId = empty.GetProperty("id").GetGuid();
        await admin.Put($"/api/etablissement/promotions/{manualId}", Input("MAN1", "APO")).Ok();
        await admin.Put($"/api/etablissement/promotions/{emptyId}", Input("VID1", "APO")).Ok();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        Assert.Equal(courseId, (await db.Courses.SingleAsync(x => x.PromotionId == manualId)).Id);
        Assert.Null((await db.Promotions.SingleAsync(x => x.Id == manualId)).ItmProgramReference);
        Assert.Equal(18, await db.Courses.CountAsync(x => x.PromotionId == emptyId));
    }

    [Fact]
    public void Renewal_cannot_infer_a_different_approach_from_another_code()
    {
        var apo = new Promotion { Code = "INO1", Level = 1, ItmSectionCode = "INF", ItmApproach = "APO" };
        var apc = new Promotion { Code = "INA2", Level = 2, ItmSectionCode = "INF", ItmApproach = "APC" };
        var apoNext = new Promotion { Code = "INO2", Level = 2, ItmSectionCode = "INF", ItmApproach = "APO" };
        Assert.False(ItmConfiguration.CompatibleDestination(apo, apc));
        Assert.True(ItmConfiguration.CompatibleDestination(apo, apoNext));
        Assert.False(ItmConfiguration.CanCreateDestination(apo, apc.Code));
        Assert.True(ItmConfiguration.CanCreateDestination(apo, apoNext.Code));
        Assert.True(ItmConfiguration.CanCreateDestination(apo, apo.Code));
        Assert.False(ItmConfiguration.CompatibleDestination(apo, new Promotion()));
    }

    [Fact]
    public void Verified_template_can_only_materialize_its_exact_promotion_and_no_duplicate_numbers_or_names()
    {
        var promotion = new Promotion { AcademicYearId = Guid.NewGuid(), ItmSectionCode = "INF", Level = 1, ItmApproach = "APO" };
        var row = new ItmProgramCourse(1, "Cours synthétique", 2m, 30m, 20m, CourseSemester.Annuel, "Synthétique");
        var fixture = new ItmProgram("INF", 1, "APO", "Document de test", "fixture", [row]);
        var result = Assert.Single(ItmPrograms.Build(promotion, fixture));
        Assert.Equal(promotion.Id, result.PromotionId);
        Assert.Equal(promotion.AcademicYearId, result.AcademicYearId);
        Assert.Equal(30m, result.Hours);
        Assert.Equal(2m, result.Coefficient);
        Assert.Equal(20m, result.MaxScore);
        Assert.Equal("Synthétique", result.ProgramType);
        Assert.Throws<DomainException>(() => ItmPrograms.Build(promotion, fixture with { Approach = "APC" }));
        Assert.Throws<DomainException>(() => ItmPrograms.Build(promotion, fixture with { SectionCode = "TLM" }));
        Assert.Throws<DomainException>(() => ItmPrograms.Build(promotion, fixture with { Level = 2 }));
        Assert.Throws<DomainException>(() => ItmPrograms.Build(promotion, fixture with { Courses = [row, row] }));
        Assert.Null(ItmPrograms.Find("AE", 9, "APO"));
        Assert.NotEqual(ItmConfiguration.SuggestedCode("ACC", 1, "APC"), ItmConfiguration.SuggestedCode("ACC", 1, "APO"));
        Assert.NotEqual("ACC1", ItmConfiguration.SuggestedCode("ACC", 1, "APC"));
    }
}
