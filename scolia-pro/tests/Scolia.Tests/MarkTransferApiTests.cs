using System.Net;
using System.Text.Json;
using Scolia.Application.Dtos;

namespace Scolia.Tests;

/// <summary>Import atomique de transferts anonymes multi-cours, sur une base SQLite temporaire.</summary>
public sealed class MarkTransferApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    private const string D = "/api/deliberation";
    public void Dispose() => app.Dispose();

    private sealed record Scenario(HttpClient Admin, HttpClient Teacher, Guid TeacherId, string Year,
        MarkTransferRow A, MarkTransferRow B, MarkTransferRow C, Guid UnassignedCourse, string StaffId);

    private static async Task<Guid> PromotionAsync(HttpClient admin, string name, int level)
    {
        var response = await admin.Post("/api/etablissement/promotions", new
        {
            code = name, name = "Promotion " + name, level, isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        return response.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> EnrollmentAsync(HttpClient admin, Guid promotionId, string name)
    {
        var student = await admin.Post("/api/apprenants", new
        {
            promotionId, enrolledOn = DateOnly.FromDateTime(DateTime.Today), confirmDuplicate = false,
            identity = new { lastName = name, middleName = "TEST", firstName = "Prénom", gender = "F",
                birthPlace = "Lubumbashi", birthDate = new DateOnly(2007, 3, 14), guardianPhone = "0812345678", guardianName = "Parent" },
        }).Ok();
        return student.GetProperty("enrollments")[0].GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CourseAsync(HttpClient admin, Guid promotionId, int number, decimal max)
    {
        var course = await admin.Post("/api/scolarite/cours", new
        {
            promotionId, number, name = $"Cours {number}", coefficient = 1m, hours = 30m, maxScore = max, semester = "S1",
        }).Ok();
        return course.GetProperty("id").GetGuid();
    }

    private async Task<Scenario> SetupAsync()
    {
        var admin = await app.InstalledAdmin();
        var p1 = await PromotionAsync(admin, "INF1", 1);
        var p2 = await PromotionAsync(admin, "INF2", 2);
        var e1 = await EnrollmentAsync(admin, p1, "ALPHA");
        var e2 = await EnrollmentAsync(admin, p1, "BETA");
        var e3 = await EnrollmentAsync(admin, p2, "GAMMA");
        var c1 = await CourseAsync(admin, p1, 1, 100m);
        var c2 = await CourseAsync(admin, p2, 2, 20m);
        var unassigned = await CourseAsync(admin, p1, 3, 100m);
        var staff = await admin.Post("/api/personnel", new
        {
            lastName = "PROFESSEUR", middleName = "", firstName = "Test", gender = "M", function = "Enseignant",
            phone = "0812345678", email = (string?)null, hireDate = new DateOnly(2020, 1, 1), exitDate = (DateOnly?)null,
            baseSalary = 300000m, isActive = true,
        }).Ok();
        var staffId = staff.GetProperty("id").GetString()!;
        foreach (var c in new[] { c1, c2 })
            await admin.Put($"/api/scolarite/cours/{c}/attribution", new { teacherId = staffId, confirmReplace = false }).Ok();
        var account = await admin.Post("/api/utilisateurs", new
        {
            userName = "prof.transfert", displayName = "Professeur Test", role = "Enseignant", password = "Provisoire1", staffMemberId = staffId,
        }).Ok();
        var teacher = await app.FirstLogin("prof.transfert", "Provisoire1", "Transfert2026");
        await admin.Put($"{D}/reglages", new { encodingS1Open = true, encodingS2Open = true, supportEnabled = true, passPercent = 60m }).Ok();
        await admin.Post($"{D}/codes/attribution", new { }).Ok();
        var codes = (await admin.GetAsync($"{D}/codes").Ok()).EnumerateArray()
            .ToDictionary(r => r.GetProperty("enrollmentId").GetGuid(), r => r.GetProperty("code").GetString()!);
        return new Scenario(admin, teacher, account.GetProperty("id").GetGuid(), Http.Year(DateOnly.FromDateTime(DateTime.Now)),
            new MarkTransferRow(p1, c1, e1, codes[e1], "S1", 0m, 100m, "INF1", "Cours 1"),
            new MarkTransferRow(p1, c1, e2, codes[e2], "S1", 75m, 100m, "INF1", "Cours 1"),
            new MarkTransferRow(p2, c2, e3, codes[e3], "S1", 18.5m, 20m, "INF2", "Cours 2"),
            unassigned, staffId);
    }

    private static Task<JsonElement> TransferAsync(Scenario setup, bool apply, params MarkTransferRow[] rows) =>
        setup.Admin.Post($"{D}/cotes/transfert", new MarkTransferRequest(1, setup.Year, setup.TeacherId, rows, apply)).Ok();

    private static async Task<JsonElement> ValueAsync(Scenario setup, MarkTransferRow row)
    {
        var sheet = await setup.Admin.GetAsync($"{D}/feuille?coursId={row.CourseId}&nature={row.Kind}").Ok();
        return sheet.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("enrollmentId").GetGuid() == row.EnrollmentId).GetProperty("value");
    }

    [Fact]
    public async Task Apercu_et_application_multi_promotions_preservent_zero_appui_et_rejeu_identique()
    {
        var x = await SetupAsync();
        var appui = x.A with { Kind = "Appui", MaxScore = 10m, Value = 7.25m };
        var preview = await TransferAsync(x, false, x.A, x.B, x.C, appui);
        Assert.False(preview.GetProperty("applied").GetBoolean());
        Assert.Equal(4, preview.GetProperty("ready").GetInt32());
        Assert.Equal(0, preview.GetProperty("saved").GetInt32());
        Assert.Equal(0, preview.GetProperty("problems").GetInt32());
        Assert.Equal(new[] { 2, 3, 4, 5 }, preview.GetProperty("lines").EnumerateArray().Select(r => r.GetProperty("line").GetInt32()).ToArray());
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.A)).ValueKind);
        var result = await TransferAsync(x, true, x.A, x.B, x.C, appui);
        Assert.True(result.GetProperty("applied").GetBoolean());
        Assert.Equal(4, result.GetProperty("saved").GetInt32());
        foreach (var row in new[] { x.A, x.B, x.C, appui })
            Assert.Equal(row.Value, (await ValueAsync(x, row)).GetDecimal());

        var replay = await TransferAsync(x, true, x.A, x.B, x.C, appui);
        Assert.Equal(0, replay.GetProperty("saved").GetInt32());
        Assert.Equal(4, replay.GetProperty("unchanged").GetInt32());
        Assert.All(replay.GetProperty("lines").EnumerateArray(), row =>
            Assert.Equal("Inchangée", row.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Transfert_refuse_doublon_identite_invalide_bareme_et_cours_non_attribue_sans_ecrire_une_ligne_valide()
    {
        var x = await SetupAsync();
        var duplicate = await TransferAsync(x, true, x.A, x.A, x.C);
        Assert.False(duplicate.GetProperty("applied").GetBoolean());
        Assert.Equal(2, duplicate.GetProperty("problems").GetInt32());
        var invalid = await TransferAsync(x, true,
            x.A,
            x.B with { Code = x.A.Code },
            x.C with { MaxScore = 100m },
            x.B with { CourseId = x.UnassignedCourse },
            x.A with { Kind = "Appui", MaxScore = 10m, Value = 11m },
            x.C with { Kind = "S2", PromotionId = x.A.PromotionId });
        Assert.False(invalid.GetProperty("applied").GetBoolean());
        Assert.Equal(5, invalid.GetProperty("problems").GetInt32());
        Assert.Equal(0, invalid.GetProperty("saved").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.A)).ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.C)).ValueKind);

        // Un ancien code est rejeté même s'il appartenait bien à cette inscription.
        await x.Admin.Put($"{D}/codes/{x.B.EnrollmentId}", new
        {
            confirmFraud = true, expectedCode = x.B.Code, reason = "Fraude constatée", password = "Scolia2026!",
        }).Ok();
        var stale = await TransferAsync(x, true, x.B, x.C);
        Assert.Equal(1, stale.GetProperty("problems").GetInt32());
        Assert.Equal(0, stale.GetProperty("saved").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.C)).ValueKind);
    }

    [Fact]
    public async Task Conflit_reglages_cloture_et_remise_ne_servent_jamais_a_ecraser_ou_ajouter_des_cotes()
    {
        var x = await SetupAsync();
        await TransferAsync(x, true, x.A, x.B);
        var conflict = await TransferAsync(x, true, x.A with { Value = 99m }, x.C);
        Assert.False(conflict.GetProperty("applied").GetBoolean());
        Assert.Equal(0, conflict.GetProperty("saved").GetInt32());
        Assert.Equal(0m, (await ValueAsync(x, x.A)).GetDecimal());
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.C)).ValueKind);

        // Même après remise, répéter des valeurs identiques ne modifie rien. Une nouvelle inscription ne
        // doit en revanche pas permettre d'ajouter une cote à une feuille remise.
        await x.Teacher.Post($"{D}/remise?coursId={x.A.CourseId}&nature=S1", new { }).Ok();
        var late = await EnrollmentAsync(x.Admin, x.A.PromotionId, "NOUVEAU");
        await x.Admin.Post($"{D}/codes/attribution", new { }).Ok();
        var code = (await x.Admin.GetAsync($"{D}/codes").Ok()).EnumerateArray()
            .Single(r => r.GetProperty("enrollmentId").GetGuid() == late).GetProperty("code").GetString()!;
        var lateRow = x.A with { EnrollmentId = late, Code = code, Value = 20m };
        var submitted = await TransferAsync(x, true, x.A, lateRow, x.C);
        Assert.Equal("Feuille remise", submitted.GetProperty("lines")[1].GetProperty("status").GetString());
        Assert.Equal(0, submitted.GetProperty("saved").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.C)).ValueKind);

        await x.Admin.Put($"{D}/reglages", new { encodingS1Open = false, encodingS2Open = true, supportEnabled = true, passPercent = 60m }).Ok();
        var closedEncoding = await TransferAsync(x, true, x.C);
        Assert.Equal("Encodage fermé", closedEncoding.GetProperty("lines")[0].GetProperty("status").GetString());
        await x.Admin.Put($"{D}/reglages", new { encodingS1Open = true, encodingS2Open = true, supportEnabled = true, passPercent = 60m }).Ok();
        await x.Admin.Post($"{D}/cloture", new { promotionId = x.C.PromotionId, period = "S1", password = "Scolia2026!", president = "Dr TEST", members = "", notes = "", incompleteReason = "Clôture exceptionnelle du jury pour tester le verrouillage des cotes" }).Ok();
        var locked = await TransferAsync(x, true, x.C);
        Assert.Equal("Délibération clôturée", locked.GetProperty("lines")[0].GetProperty("status").GetString());
        Assert.Equal(0, locked.GetProperty("saved").GetInt32());
    }

    [Fact]
    public async Task Seul_le_secretariat_autorise_peut_importer_et_le_compte_enseignant_doit_rester_valide()
    {
        var x = await SetupAsync();
        var request = new MarkTransferRequest(1, x.Year, x.TeacherId, [x.A], true);
        Assert.Equal(HttpStatusCode.Forbidden, (await x.Teacher.Post($"{D}/cotes/transfert", request)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.Post($"{D}/cotes/transfert", request with { AcademicYear = "1990-1991" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.Post($"{D}/cotes/transfert", request with { TeacherId = Guid.NewGuid() })).StatusCode);
        // Une cellule absente ne vaut pas zéro : Value est obligatoire au niveau JSON.
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.Post($"{D}/cotes/transfert", new
        {
            schemaVersion = 1, academicYear = x.Year, teacherId = x.TeacherId, apply = true,
            rows = new[] { new { x.A.PromotionId, x.A.CourseId, x.A.EnrollmentId, x.A.Code, x.A.Kind, x.A.MaxScore, x.A.Promotion, x.A.Course } },
        })).StatusCode);
        await x.Admin.Put($"/api/utilisateurs/{x.TeacherId}", new
        {
            displayName = "Professeur Test", role = "Enseignant", isActive = false, staffMemberId = x.StaffId,
        }).Ok();
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.Post($"{D}/cotes/transfert", request)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(x, x.A)).ValueKind);
    }
}
