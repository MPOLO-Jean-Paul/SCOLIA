using System.Net;
using System.Text.Json;

namespace Scolia.Tests;

/// <summary>Cours, attributions et charges des enseignants (règles de la version 79).</summary>
public sealed class TeachingApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    private const string Cours = "/api/scolarite/cours";
    private const string Charges = "/api/scolarite/enseignants/charges";

    public void Dispose() => app.Dispose();

    private static async Task<string> PromotionAsync(HttpClient admin)
    {
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première année", level = 1, isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        return promotion.GetProperty("id").GetString()!;
    }

    private static async Task<string> TeacherAsync(HttpClient admin, string name, DateOnly hireDate)
    {
        var staff = await admin.Post("/api/personnel", new
        {
            lastName = name, middleName = "", firstName = "Jean", gender = "M", function = "Enseignant", phone = "0812345678", email = (string?)null,
            hireDate, exitDate = (DateOnly?)null, baseSalary = 300000m, isActive = true,
        }).Ok();
        return staff.GetProperty("id").GetString()!;
    }

    private static async Task<string> CourseAsync(HttpClient admin, string promotionId, int number, string name, decimal hours)
    {
        var course = await admin.Post(Cours, new { promotionId, number, name, coefficient = 2m, hours, maxScore = 20m }).Ok();
        return course.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Lesson_log_is_scoped_to_assignment_and_replay_is_idempotent()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var staffMemberId = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        var otherId = await CourseAsync(admin, promotionId, 2, "Physiologie", 20m);
        await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = staffMemberId, confirmReplace = false }).Ok();
        await admin.Post("/api/utilisateurs", new { userName = "prof.cahier", displayName = "Professeur test", role = "Enseignant", password = "Provisoire1", staffMemberId }).Ok();
        var teacher = await app.FirstLogin("prof.cahier", "Provisoire1", "Test2026!");
        var path = $"/api/enseignant/cours/{courseId}/cahier";
        var otherPath = $"/api/enseignant/cours/{otherId}/cahier";
        var date = DateOnly.FromDateTime(DateTime.Today);
        var requestId = Guid.NewGuid();
        var input = new { requestId, date, minutes = 90, topic = "Introduction à l'anatomie" };
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Post(otherPath, input).Fail()).Status);
        await teacher.Post(path, input).Ok();
        await teacher.Post(path, input).Ok();
        var result = await admin.GetAsync(path).Ok();
        Assert.Equal(90, result.GetProperty("completedMinutes").GetInt32());
        Assert.Single(result.GetProperty("sessions").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.Post(path, new { requestId, date, minutes = 60, topic = "Autre" }).Fail()).Status);
        await admin.Post($"{Cours}/{courseId}/retrait-attribution", new { reason = "Réorganisation" }).Ok();
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Post(path, input).Fail()).Status);
        Assert.Single((await admin.GetAsync(path).Ok()).GetProperty("sessions").EnumerateArray());
    }

    [Fact]
    public async Task Timetable_guards_promotions_teachers_and_active_assignments()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await PromotionAsync(admin);
        var a = await CourseAsync(admin, promotion, 1, "Anatomie", 30m);
        var b = await CourseAsync(admin, promotion, 2, "Physiologie", 30m);
        var t1 = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        var t2 = await TeacherAsync(admin, "MUKENDI", new DateOnly(2026, 1, 1));
        await admin.Put($"{Cours}/{a}/attribution", new { teacherId = t1, confirmReplace = false }).Ok();
        await admin.Put($"{Cours}/{b}/attribution", new { teacherId = t2, confirmReplace = false }).Ok();
        const string path = "/api/enseignant/horaire";
        var slot = await admin.Post(path, new { courseId = a, day = 1, startMinute = 480, endMinute = 540 }).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(path, new { courseId = b, day = 1, startMinute = 510, endMinute = 570 }).Fail()).Status);
        await admin.Post(path, new { courseId = b, day = 1, startMinute = 540, endMinute = 600 }).Ok();
        var p2 = (await admin.Post("/api/etablissement/promotions", new { code = "INF2", name = "Deuxième année", level = 2, isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>() }).Ok()).GetProperty("id").GetString()!;
        var c = await CourseAsync(admin, p2, 1, "Chimie", 10m);
        await admin.Put($"{Cours}/{c}/attribution", new { teacherId = t1, confirmReplace = false }).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(path, new { courseId = c, day = 1, startMinute = 500, endMinute = 520 }).Fail()).Status);
        await admin.Post("/api/utilisateurs", new { userName = "prof.horaire", displayName = "Professeur test", role = "Enseignant", password = "Provisoire1", staffMemberId = t1 }).Ok();
        var teacher = await app.FirstLogin("prof.horaire", "Provisoire1", "Test2026!");
        Assert.Equal(a, Assert.Single((await teacher.GetAsync(path).Ok()).EnumerateArray()).GetProperty("courseId").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Post(path, new { courseId = a, day = 2, startMinute = 480, endMinute = 540 }).Fail()).Status);
        var slotId = slot.GetProperty("id").GetString();
        await admin.Post($"{path}/{slotId}/annulation", new { reason = "Réorganisation" }).Ok();
        Assert.Empty((await teacher.GetAsync(path).Ok()).EnumerateArray());
        await admin.Post(path, new { courseId = c, day = 1, startMinute = 480, endMinute = 540 }).Ok();
        await admin.Post($"{Cours}/{c}/retrait-attribution", new { reason = "Réorganisation" }).Ok();
        Assert.Empty((await teacher.GetAsync(path).Ok()).EnumerateArray());
    }

    [Fact]
    public async Task Course_numbers_names_and_hours_follow_the_v79_rules()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);

        var anatomy = await admin.Post(Cours, new { promotionId, number = 1, name = "Anatomie", coefficient = 4m, hours = 30.5m, maxScore = 20m }).Ok();
        Assert.Equal(30.5m, anatomy.GetProperty("hours").GetDecimal());
        Assert.Equal("INF1", anatomy.GetProperty("promotionCode").GetString());

        // Numéro déjà pris, nom identique à casse et accents près, volume nul, plus de deux décimales.
        var (sameNumber, _) = await admin.Post(Cours, new { promotionId, number = 1, name = "Physiologie", coefficient = 2m, hours = 10m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, sameNumber);
        var (sameName, _) = await admin.Post(Cours, new { promotionId, number = 2, name = "  ANATOMIE ", coefficient = 2m, hours = 10m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, sameName);
        var (noHours, _) = await admin.Post(Cours, new { promotionId, number = 2, name = "Physiologie", coefficient = 2m, hours = 0m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, noHours);
        var (tooPrecise, _) = await admin.Post(Cours, new { promotionId, number = 2, name = "Physiologie", coefficient = 2m, hours = 1.234m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, tooPrecise);

        var next = await admin.GetAsync($"{Cours}/numero-suivant?promotionId={promotionId}").Ok();
        Assert.Equal(2, next.GetProperty("numero").GetInt32());
    }

    [Fact]
    public async Task Assignment_keeps_one_active_teacher_and_a_history()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var first = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        var second = await TeacherAsync(admin, "MUKENDI", new DateOnly(2026, 1, 1));

        var assigned = await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = first, confirmReplace = false }).Ok();
        Assert.Equal("DUPONT Jean", assigned.GetProperty("teacherName").GetString());

        // Réattribuer sans confirmation est refusé ; avec confirmation, l'ancien enseignant reste dans l'historique.
        var (noConfirm, _) = await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = second, confirmReplace = false }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, noConfirm);
        var replaced = await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = second, confirmReplace = true }).Ok();
        Assert.Equal("MUKENDI Jean", replaced.GetProperty("teacherName").GetString());

        var history = (await admin.GetAsync($"{Cours}/{courseId}/attributions").Ok()).EnumerateArray().ToList();
        Assert.Equal(2, history.Count);
        Assert.Equal(1, history.Count(h => h.GetProperty("isCurrent").GetBoolean()));
        Assert.Contains(history, h => h.GetProperty("endReason").GetString() == "Réattribué");

        // Retirer l'attribution rend le cours disponible et garde la trace.
        var unassigned = await admin.Post($"{Cours}/{courseId}/retrait-attribution", new { reason = "Congé de l'enseignant" }).Ok();
        Assert.Equal(JsonValueKind.Null, unassigned.GetProperty("teacherName").ValueKind);
        var afterUnassign = (await admin.GetAsync($"{Cours}/{courseId}/attributions").Ok()).EnumerateArray().ToList();
        Assert.Equal(2, afterUnassign.Count);
        Assert.Equal(0, afterUnassign.Count(h => h.GetProperty("isCurrent").GetBoolean()));
    }

    [Fact]
    public async Task Archiving_needs_no_active_assignment_and_archived_courses_leave_the_charges()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var teacher = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        await CourseAsync(admin, promotionId, 2, "Physiologie", 45m);
        await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = teacher, confirmReplace = false }).Ok();

        var (assigned, _) = await admin.Post($"{Cours}/{courseId}/archivage", new { }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, assigned);

        var before = await admin.GetAsync(Charges).Ok();
        Assert.Equal(30m, before.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "DUPONT Jean").GetProperty("hours").GetDecimal());

        await admin.Post($"{Cours}/{courseId}/retrait-attribution", new { reason = "Réorganisation" }).Ok();
        await admin.Post($"{Cours}/{courseId}/archivage", new { }).Ok();
        var visible = await admin.GetAsync($"{Cours}?promotionId={promotionId}").Ok();
        Assert.Single(visible.EnumerateArray());
        var withArchived = await admin.GetAsync($"{Cours}?promotionId={promotionId}&archives=true").Ok();
        Assert.Equal(2, withArchived.GetArrayLength());

        // Le numéro d'un cours archivé reste réservé ; la réactivation revérifie le nom.
        var (reuse, _) = await admin.Post(Cours, new { promotionId, number = 1, name = "Nouveau", coefficient = 2m, hours = 10m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, reuse);

        var after = await admin.GetAsync(Charges).Ok();
        Assert.Equal(0m, after.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "DUPONT Jean").GetProperty("hours").GetDecimal());
    }

    private static async Task<string> EnrollAsync(HttpClient admin, string promotionId)
    {
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "MUKENDI", middleName = "TEST", firstName = "Aline",
                birthPlace = "Lubumbashi", birthDate = new DateOnly(2007, 3, 14),
                gender = "F", guardianPhone = "0812345678", guardianName = "Parent" },
            promotionId, confirmDuplicate = false,
        }).Ok();
        return student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task A_promotion_from_another_school_year_cannot_receive_a_current_course()
    {
        var admin = await app.InstalledAdmin();
        var oldPromotion = await PromotionAsync(admin);
        var first = int.Parse(Http.Year(DateOnly.FromDateTime(DateTime.Today))[..4], System.Globalization.CultureInfo.InvariantCulture);
        await admin.Post("/api/etablissement/annees", new
        {
            label = $"{first + 1}-{first + 2}", startMonth = 9, monthCount = 10, dueDay = 6,
            copyPromotionsFromCurrent = false, makeCurrent = true,
        }).Ok();
        var (status, _) = await admin.Post(Cours, new { promotionId = oldPromotion, number = 1,
            name = "Cours invalide", coefficient = 2m, hours = 20m, maxScore = 20m }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, status);
        var currentPromotion = await PromotionAsync(admin);
        Assert.NotEmpty(await CourseAsync(admin, currentPromotion, 1, "Cours valide", 20m));
    }

    [Fact]
    public async Task An_anonymous_zero_mark_survives_withdrawing_the_teacher_and_prevents_archiving()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var enrollmentId = await EnrollAsync(admin, promotionId);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var staffMemberId = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = staffMemberId, confirmReplace = false }).Ok();
        await admin.Post("/api/utilisateurs", new { userName = "prof.test", displayName = "Professeur test",
            role = "Enseignant", password = "Provisoire1", staffMemberId }).Ok();
        await admin.Post("/api/deliberation/codes/attribution", new { promotionId }).Ok();
        var code = (await admin.GetAsync($"/api/deliberation/codes?promotionId={promotionId}").Ok())[0].GetProperty("code").GetString();
        var teacher = await app.FirstLogin("prof.test", "Provisoire1", "Test2026!");
        await teacher.Post("/api/deliberation/cotes-par-code", new { code, courseId, kind = "S1", value = 0m }).Ok();
        await admin.Post($"{Cours}/{courseId}/retrait-attribution", new { reason = "Réorganisation" }).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post($"{Cours}/{courseId}/archivage", new { }).Fail()).Status);
        var sheet = await admin.GetAsync($"/api/deliberation/feuille?coursId={courseId}&nature=S1").Ok();
        var row = Assert.Single(sheet.GetProperty("rows").EnumerateArray());
        Assert.Equal(enrollmentId, row.GetProperty("enrollmentId").GetString());
        Assert.Equal(0m, row.GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task Traditional_evaluation_grades_prevent_course_archiving()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var enrollmentId = await EnrollAsync(admin, promotionId);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var assessment = await admin.Post("/api/scolarite/evaluations", new
        {
            courseId, title = "Interrogation", kind = "Interrogation", term = 1,
            date = DateOnly.FromDateTime(DateTime.Today), maxScore = 20m, weight = 1m,
        }).Ok();
        var id = assessment.GetProperty("id").GetString();
        await admin.Put($"/api/scolarite/evaluations/{id}/notes", new[] { new { enrollmentId, score = 12m, comment = "Test" } }).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post($"{Cours}/{courseId}/archivage", new { }).Fail()).Status);
        var sheet = await admin.GetAsync($"/api/scolarite/evaluations/{id}/notes").Ok();
        var row = Assert.Single(sheet.GetProperty("rows").EnumerateArray());
        Assert.Equal(enrollmentId, row.GetProperty("enrollmentId").GetString());
        Assert.Equal(12m, row.GetProperty("score").GetDecimal());
    }

    [Fact]
    public async Task Teacher_charge_adds_full_course_hours_and_lists_teachers_without_courses()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var anatomy = await CourseAsync(admin, promotionId, 1, "Anatomie", 30.5m);
        var physiology = await CourseAsync(admin, promotionId, 2, "Physiologie", 45m);
        var teacher = await TeacherAsync(admin, "DUPONT", new DateOnly(2026, 1, 1));
        var idle = await TeacherAsync(admin, "MUKENDI", new DateOnly(2026, 1, 1));
        await admin.Put($"{Cours}/{anatomy}/attribution", new { teacherId = teacher, confirmReplace = false }).Ok();
        await admin.Put($"{Cours}/{physiology}/attribution", new { teacherId = teacher, confirmReplace = false }).Ok();

        var charges = (await admin.GetAsync(Charges).Ok()).EnumerateArray().ToList();
        var dupont = charges.Single(t => t.GetProperty("name").GetString() == "DUPONT Jean");
        Assert.Equal(2, dupont.GetProperty("courses").GetInt32());
        Assert.Equal(75.5m, dupont.GetProperty("hours").GetDecimal());
        var mukendi = charges.Single(t => t.GetProperty("teacherId").GetString() == idle);
        Assert.Equal(0m, mukendi.GetProperty("hours").GetDecimal());

        var detail = (await admin.GetAsync($"/api/scolarite/enseignants/{teacher}/cours").Ok()).EnumerateArray().ToList();
        Assert.Equal(2, detail.Count);
    }

    [Fact]
    public async Task Teacher_outside_the_school_year_cannot_be_assigned()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        var courseId = await CourseAsync(admin, promotionId, 1, "Anatomie", 30m);
        var future = await TeacherAsync(admin, "FUTUR", DateOnly.FromDateTime(DateTime.Today.AddYears(3)));
        var (status, _) = await admin.Put($"{Cours}/{courseId}/attribution", new { teacherId = future, confirmReplace = false }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Weight_and_maxima_are_distinct_and_bounded()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = await PromotionAsync(admin);
        // Maxima de 1 à 2000 points (ITMCD) ; pondération à deux décimales au plus (22,5 admis).
        foreach (var (coefficient, maxScore) in new[] { (2m, 2001m), (2m, 0.5m), (1.234m, 20m), (0m, 20m) })
        {
            var (status, _) = await admin.Post(Cours, new { promotionId, number = 1, name = "Anatomie", coefficient, hours = 30m, maxScore }).Fail();
            Assert.Equal(HttpStatusCode.BadRequest, status);
        }
        var course = await admin.Post(Cours, new { promotionId, number = 1, name = "Épreuve d'intégration", coefficient = 22.5m, hours = 1m, maxScore = 225m, semester = "JuryEpreuve" }).Ok();
        Assert.Equal(22.5m, course.GetProperty("coefficient").GetDecimal());
        Assert.Equal(225m, course.GetProperty("maxScore").GetDecimal());
        Assert.Equal("JuryEpreuve", course.GetProperty("semester").GetString());
    }
}
