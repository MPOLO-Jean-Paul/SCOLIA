using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Application.Abstractions;
using Scolia.Infrastructure.Persistence;
using Scolia.Domain.Common;
using Scolia.Domain.Staff;

namespace Scolia.Tests;

/// <summary>Règles du pointage des enseignants : seuil de retard, statut des journées et conversion hebdomadaire.</summary>
public sealed class StaffAttendanceRulesTests
{
    private static readonly DateOnly Monday = new(2026, 10, 19);

    [Fact]
    public void Entry_at_exactly_eight_is_on_time_but_a_second_later_is_late()
    {
        Assert.False(StaffAttendanceRules.IsLate(new TimeOnly(7, 59, 59)));
        Assert.False(StaffAttendanceRules.IsLate(new TimeOnly(8, 0, 0)));
        Assert.True(StaffAttendanceRules.IsLate(new TimeOnly(8, 0, 1)));
    }

    [Fact]
    public void Two_signatures_close_the_day_as_present_or_late()
    {
        var today = Monday.AddDays(7);
        Assert.Equal(StaffDayStatus.Present, StaffAttendanceRules.DayStatus(Monday, today, true, true, true, false, false));
        Assert.Equal(StaffDayStatus.PresentEnRetard, StaffAttendanceRules.DayStatus(Monday, today, true, true, true, true, false));
    }

    [Fact]
    public void Missing_signatures_stay_pending_today_and_become_absent_on_a_past_working_day()
    {
        var today = Monday;
        Assert.Equal(StaffDayStatus.EnAttente, StaffAttendanceRules.DayStatus(today, today, true, false, false, false, false));
        Assert.Equal(StaffDayStatus.Absent, StaffAttendanceRules.DayStatus(Monday.AddDays(-1), today, true, false, false, false, false));
        Assert.Equal(StaffDayStatus.Justifiee, StaffAttendanceRules.DayStatus(Monday.AddDays(-1), today, true, false, false, false, true));
        Assert.Equal(StaffDayStatus.SansObjet, StaffAttendanceRules.DayStatus(Monday.AddDays(-1), today, false, false, false, false, false));
        Assert.Equal(StaffDayStatus.SansObjet, StaffAttendanceRules.DayStatus(Monday.AddDays(2), today, true, false, false, false, false));
    }

    [Fact]
    public void Three_lates_in_one_week_make_one_absence_dated_on_the_third()
    {
        var lates = new[] { Monday, Monday.AddDays(1), Monday.AddDays(3) };
        var conversions = StaffAttendanceRules.Conversions(lates);
        var only = Assert.Single(conversions);
        Assert.Equal(Monday.AddDays(3), only.Date);
        Assert.Equal(Monday, only.WeekStart);
    }

    [Fact]
    public void Six_lates_make_two_absences_and_leftovers_are_not_carried_over()
    {
        var sixLates = Enumerable.Range(0, 6).Select(i => Monday.AddDays(i)).ToList();
        Assert.Equal(2, StaffAttendanceRules.Conversions(sixLates).Count);
        var fourLates = sixLates.Take(4).ToList();
        Assert.Single(StaffAttendanceRules.Conversions(fourLates));
    }

    [Fact]
    public void Lates_from_two_weeks_are_never_mixed_and_monday_starts_the_week()
    {
        var split = new[] { Monday.AddDays(5), Monday.AddDays(6), Monday.AddDays(7) };
        Assert.Empty(StaffAttendanceRules.Conversions(split.Take(2).Concat([Monday.AddDays(8)])));
        Assert.Equal(Monday, StaffAttendanceRules.WeekStart(Monday.AddDays(6)));
    }

    [Fact]
    public void Justification_reason_needs_five_to_two_thousand_characters()
    {
        Assert.Throws<DomainException>(() => StaffAttendanceRules.Reason("abcd"));
        Assert.Equal("Certificat médical", StaffAttendanceRules.Reason("  Certificat médical "));
    }
}

/// <summary>Pointage par l'API : signatures, sortie hors activité, justifications et bilan.</summary>
public sealed class StaffAttendanceApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    private static async Task<string> TeacherAsync(HttpClient admin, string name, DateOnly hireDate, DateOnly? exitDate = null)
    {
        var staff = await admin.Post("/api/personnel", new
        {
            lastName = name, middleName = "", firstName = "Anne", gender = "F", function = "Enseignante", phone = "0812345678", email = (string?)null,
            hireDate, exitDate, baseSalary = 300000m, isActive = true,
        }).Ok();
        return staff.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Exit_needs_an_entry_and_each_mark_is_signed_once()
    {
        var admin = await app.InstalledAdmin();
        var teacher = await TeacherAsync(admin, "KABONGO", new DateOnly(2026, 1, 1));

        var (noEntry, _) = await admin.Post($"/api/personnel/{teacher}/signature/Sortie", new { }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, noEntry);

        var entry = await admin.Post($"/api/personnel/{teacher}/signature/Entree", new { }).Ok();
        var localNow = DateTime.Now.TimeOfDay;
        Assert.Equal(localNow > new TimeSpan(8, 0, 0), entry.GetProperty("isLate").GetBoolean());

        var (again, _) = await admin.Post($"/api/personnel/{teacher}/signature/Entree", new { }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, again);
        await admin.Post($"/api/personnel/{teacher}/signature/Sortie", new { }).Ok();
        var (twice, _) = await admin.Post($"/api/personnel/{teacher}/signature/Sortie", new { }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, twice);
    }

    [Fact]
    public async Task The_register_has_a_dated_copy_without_salary_or_contact_fields()
    {
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/personnel/pointage/apercu")).StatusCode);
        using var admin = await app.InstalledAdmin();
        var teacher = await TeacherAsync(admin, "MBUYI", DateOnly.FromDateTime(DateTime.Today.AddDays(-60)));
        var snapshot = await admin.GetAsync("/api/personnel/pointage/apercu").Ok();
        var row = Assert.Single(snapshot.GetProperty("members").EnumerateArray());
        Assert.Equal(teacher, row.GetProperty("id").GetString());
        Assert.Equal(snapshot.GetProperty("date").GetString(), row.GetProperty("day").GetProperty("date").GetString());
        Assert.Equal(teacher, Assert.Single(snapshot.GetProperty("currentMonth").EnumerateArray())
            .GetProperty("staffMemberId").GetString());
        Assert.Single(snapshot.GetProperty("previousMonth").EnumerateArray());
        Assert.DoesNotContain("baseSalary", snapshot.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("0812345678", snapshot.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_third_late_day_is_counted_even_when_the_first_two_are_outside_the_view()
    {
        using var admin = await app.InstalledAdmin();
        var staff = Guid.Parse(await TeacherAsync(admin, "BOLINGO", new DateOnly(2024, 1, 1)));
        // Mardi et mercredi en avril, jeudi en mai, dans la même semaine.
        var last = new DateOnly(2025, 5, 1);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            for (var offset = -2; offset <= 0; offset++)
            {
                db.StaffMarks.Add(new StaffAttendanceMark { StaffMemberId = staff, Date = last.AddDays(offset),
                    Kind = StaffMark.Entree, Time = new TimeOnly(8, 1), IsLate = true, AccountName = "Recette" });
                db.StaffMarks.Add(new StaffAttendanceMark { StaffMemberId = staff, Date = last.AddDays(offset),
                    Kind = StaffMark.Sortie, Time = new TimeOnly(15, 0), AccountName = "Recette" });
            }
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Record(
                "recette.pointage", "Personnel", staff.ToString(), "Trois journées fictives signées en retard.");
            await db.SaveChangesAsync();
        }
        var result = await admin.GetAsync($"/api/personnel/{staff}/pointage?du=2025-05-01&au=2025-05-01").Ok();
        var day = Assert.Single(result.EnumerateArray());
        Assert.True(day.GetProperty("conversion").GetBoolean());
        var summary = Assert.Single((await admin.GetAsync("/api/personnel/pointage/bilan?du=2025-05-01&au=2025-05-01").Ok()).EnumerateArray());
        Assert.Equal(1, summary.GetProperty("conversions").GetInt32());
        Assert.Equal(1, summary.GetProperty("deductible").GetInt32());
        var (notConverted, _) = await admin.Post($"/api/personnel/{staff}/justifications", new { date = last.AddDays(-1), reason = "Motif de recette" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, notConverted);
        await admin.Post($"/api/personnel/{staff}/justifications", new { date = last, reason = "Retard justifié" }).Ok();
        var justified = Assert.Single((await admin.GetAsync($"/api/personnel/{staff}/pointage?du=2025-05-01&au=2025-05-01").Ok()).EnumerateArray());
        Assert.True(justified.GetProperty("conversionJustified").GetBoolean());
        var after = Assert.Single((await admin.GetAsync("/api/personnel/pointage/bilan?du=2025-05-01&au=2025-05-01").Ok()).EnumerateArray());
        Assert.Equal(0, after.GetProperty("deductible").GetInt32());
    }

    [Fact]
    public async Task A_school_portal_origin_is_returned_only_to_a_signed_in_account()
    {
        app.Settings["Scolia:WebPortal:Origin"] = "https://portail.ecole.example/";
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/etablissement/portail-web")).StatusCode);
        using var admin = await app.InstalledAdmin();
        var portal = await admin.GetAsync("/api/etablissement/portail-web").Ok();
        Assert.Equal("https://portail.ecole.example/", portal.GetProperty("origin").GetString());
    }

    [Fact]
    public async Task A_member_outside_the_activity_period_cannot_sign()
    {
        var admin = await app.InstalledAdmin();
        var left = await TeacherAsync(admin, "ANCIEN", new DateOnly(2025, 1, 1), DateOnly.FromDateTime(DateTime.Today.AddDays(-1)));
        var (status, _) = await admin.Post($"/api/personnel/{left}/signature/Entree", new { }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Past_working_day_without_signature_is_absent_until_justified_then_cancelled()
    {
        var admin = await app.InstalledAdmin();
        var teacher = await TeacherAsync(admin, "MBUYI", new DateOnly(2026, 1, 1));
        var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-7));
        var today = DateOnly.FromDateTime(DateTime.Today);

        // Un jour ouvrable passé sans signature devient absent ; un week-end ne crée aucune absence.
        var days = (await admin.GetAsync($"/api/personnel/{teacher}/pointage?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}").Ok()).EnumerateArray().ToList();
        var lastWorking = Enumerable.Range(1, 7).Select(i => DateOnly.FromDateTime(DateTime.Today.AddDays(-i)))
            .First(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        var workingRow = days.Single(d => d.GetProperty("date").GetString() == lastWorking.ToString("yyyy-MM-dd"));
        Assert.Equal("Absent", workingRow.GetProperty("status").GetString());
        // Le jour même reste en attente, seulement s'il est un jour ouvrable.
        var todayStatus = days.Single(d => d.GetProperty("date").GetString() == today.ToString("yyyy-MM-dd")).GetProperty("status").GetString();
        Assert.Equal(StaffAttendanceRules.IsWorkingDay(today) ? "En attente" : "—", todayStatus);

        // Tout le personnel en une requête : la même journée que la requête membre par membre.
        var all = (await admin.GetAsync($"/api/personnel/pointage/jour?date={lastWorking:yyyy-MM-dd}").Ok()).EnumerateArray().ToList();
        var mine = all.Single(d => d.GetProperty("staffId").GetString() == teacher.ToString());
        Assert.Equal("Absent", mine.GetProperty("day").GetProperty("status").GetString());
        Assert.Equal(lastWorking.ToString("yyyy-MM-dd"), mine.GetProperty("day").GetProperty("date").GetString());

        // Justifier, puis annuler : le motif initial reste dans le registre.
        var justification = await admin.Post($"/api/personnel/{teacher}/justifications", new { date = lastWorking, reason = "Consultation médicale" }).Ok();
        var (twice, _) = await admin.Post($"/api/personnel/{teacher}/justifications", new { date = lastWorking, reason = "Autre motif" }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, twice);
        var (future, _) = await admin.Post($"/api/personnel/{teacher}/justifications", new { date = today.AddDays(2), reason = "Journée future" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, future);

        var justified = (await admin.GetAsync($"/api/personnel/{teacher}/pointage?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}").Ok()).EnumerateArray()
            .Single(d => d.GetProperty("date").GetString() == lastWorking.ToString("yyyy-MM-dd"));
        Assert.Equal("Absence justifiée", justified.GetProperty("status").GetString());

        var weekend = Enumerable.Range(1, 7).Select(i => today.AddDays(-i)).First(d => !StaffAttendanceRules.IsWorkingDay(d));
        var (nonWorking, _) = await admin.Post($"/api/personnel/{teacher}/justifications", new { date = weekend, reason = "Jour non ouvrable" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, nonWorking);
        var (pending, _) = await admin.Post($"/api/personnel/{teacher}/justifications", new { date = today, reason = "Jour en cours" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, pending);
        var cancelled = await admin.Post($"/api/personnel/justifications/{justification.GetProperty("id").GetString()}/annulation", new { reason = "Justificatif non reçu" }).Ok();
        Assert.Equal("Justificatif non reçu", cancelled.GetProperty("cancelReason").GetString());
        var history = Assert.Single((await admin.GetAsync($"/api/personnel/{teacher}/justifications?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}").Ok()).EnumerateArray());
        Assert.Equal("Consultation médicale", history.GetProperty("reason").GetString());
        Assert.Equal("Justificatif non reçu", history.GetProperty("cancelReason").GetString());
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/personnel/{teacher}/justifications?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}")).StatusCode);
        await admin.Post("/api/utilisateurs", new { userName = "comptatest", displayName = "Comptabilité recette", role = "Comptabilite", password = "Provisoire1" }).Ok();
        using var accountant = await app.Login("comptatest", "Provisoire1");
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync($"/api/personnel/{teacher}/justifications?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}")).StatusCode);

        var bilan = (await admin.GetAsync($"/api/personnel/pointage/bilan?du={from:yyyy-MM-dd}&au={today:yyyy-MM-dd}").Ok()).EnumerateArray()
            .Single(b => b.GetProperty("name").GetString() == "MBUYI Anne");
        Assert.True(bilan.GetProperty("absent").GetInt32() >= 1);
        Assert.True(bilan.GetProperty("deductible").GetInt32() >= 1);
    }
}
