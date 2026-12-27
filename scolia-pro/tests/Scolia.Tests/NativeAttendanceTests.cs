using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class NativeAttendanceTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    private static object Fix(double latitude = -11.42, double longitude = 27.31, double accuracy = 3, long? time = null)
        => new { latitude, longitude, accuracy, measuredAt = time ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };

    private static async Task<Guid> CreateStaffAsync(HttpClient admin, string name)
    {
        var staff = await admin.Post("/api/personnel", new
        {
            lastName = name, firstName = "Recette", middleName = "", gender = "F", function = "Personnel",
            hireDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-30)), baseSalary = 1000, isActive = true,
        }).Ok();
        return staff.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task School_zone_and_native_teacher_signature_share_the_existing_staff_register()
    {
        using var admin = await app.InstalledAdmin();
        var staffId = await CreateStaffAsync(admin, "TEST-ENSEIGNANT");
        var otherId = await CreateStaffAsync(admin, "TEST-AUTRE");
        await admin.Post("/api/utilisateurs", new { userName = "geo.teacher", displayName = "Prof Recette", role = "Enseignant",
            password = "Provisoire1", staffMemberId = staffId }).Ok();
        using var teacher = await app.FirstLogin("geo.teacher", "Provisoire1", "MonCode2026!");
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/localisation/moi")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetAsync("/api/localisation/zone")).StatusCode);
        var before = await teacher.GetAsync("/api/localisation/moi").Ok();
        Assert.Equal("TEST-ENSEIGNANT Recette", before.GetProperty("staffName").GetString());
        var school = before.GetProperty("schoolId").GetGuid();
        Assert.Equal(System.Text.Json.JsonValueKind.Null, before.GetProperty("zoneVersion").ValueKind);
        var configure = new { schoolId = school, expectedVersion = (Guid?)null, radiusMeters = 30,
            fix = Fix(), currentPassword = "Scolia2026!" };
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Put("/api/localisation/zone", configure)).StatusCode);
        var invalid = await admin.Put("/api/localisation/zone", new { schoolId = Guid.NewGuid(), radiusMeters = 30,
            fix = Fix(), currentPassword = "Scolia2026!" });
        Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);
        var zone = await admin.Put("/api/localisation/zone", configure).Ok();
        var version = zone.GetProperty("version").GetGuid();
        Assert.Equal(30, zone.GetProperty("radiusMeters").GetInt32());
        var own = await teacher.GetAsync("/api/localisation/moi").Ok();
        Assert.Equal(version, own.GetProperty("zoneVersion").GetGuid());
        Assert.DoesNotContain("latitude", own.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", own.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TEST-AUTRE", own.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var old = new { schoolId = school, zoneVersion = version, fix = Fix(time: DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds()) };
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.Post("/api/localisation/moi/signature/Entree", old)).StatusCode);
        var far = new { schoolId = school, zoneVersion = version, fix = Fix(latitude: -11.5) };
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.Post("/api/localisation/moi/signature/Entree", far)).StatusCode);
        var inaccurate = new { schoolId = school, zoneVersion = version, fix = Fix(accuracy: 25) };
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.Post("/api/localisation/moi/signature/Entree", inaccurate)).StatusCode);
        var replaced = new { schoolId = school, zoneVersion = Guid.NewGuid(), fix = Fix() };
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.Post("/api/localisation/moi/signature/Entree", replaced)).StatusCode);
        var wrongSchool = new { schoolId = Guid.NewGuid(), zoneVersion = version, fix = Fix() };
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Post("/api/localisation/moi/signature/Entree", wrongSchool)).StatusCode);

        var measured = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // A forged staff ID in the request is ignored: identity is derived exclusively from the authenticated account.
        var valid = new { schoolId = school, zoneVersion = version, fix = Fix(time: measured), staffMemberId = otherId };
        await teacher.Post("/api/localisation/moi/test", valid).Ok();
        await teacher.Post("/api/localisation/moi/signature/Entree", valid).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.Post("/api/localisation/moi/signature/Entree", valid)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.Post("/api/localisation/moi/signature/Sortie", valid)).StatusCode);
        var status = await teacher.GetAsync("/api/localisation/moi").Ok();
        Assert.Equal(System.Text.Json.JsonValueKind.String, status.GetProperty("today").GetProperty("entry").ValueKind);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var mark = Assert.Single(db.StaffMarks);
        Assert.Equal(staffId, mark.StaffMemberId);
        Assert.Equal(measured, mark.LocationMeasuredAt);
        Assert.Contains(db.AuditEntries, x => x.Action == "pointage.signature-gps");
    }

    [Fact]
    public async Task Other_workers_link_explicitly_and_wrong_password_or_unlinked_account_cannot_sign()
    {
        using var admin = await app.InstalledAdmin();
        var staff = await CreateStaffAsync(admin, "TEST-COMPTABLE");
        var account = await admin.Post("/api/utilisateurs", new { userName = "geo.comptable", displayName = "Comptable Recette",
            role = "Comptabilite", password = "Provisoire1" }).Ok();
        var id = account.GetProperty("id").GetGuid();
        using var worker = await app.FirstLogin("geo.comptable", "Provisoire1", "MonCode2026!");
        var current = await worker.GetAsync("/api/localisation/moi").Ok();
        var school = current.GetProperty("schoolId").GetGuid();
        Assert.Equal(System.Text.Json.JsonValueKind.Null, current.GetProperty("staffName").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.Post("/api/localisation/moi/signature/Entree",
            new { schoolId = school, zoneVersion = Guid.NewGuid(), fix = Fix() })).StatusCode);
        var refused = await admin.Put("/api/localisation/zone", new { schoolId = school, radiusMeters = 30,
            fix = Fix(), currentPassword = "Incorrect!" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var validLink = new { schoolId = school, staffMemberId = staff, currentPassword = "Scolia2026!" };
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.Post($"/api/localisation/comptes/{id}", validLink)).StatusCode);
        await admin.Post($"/api/localisation/comptes/{id}", validLink).Ok();
        Assert.Equal(HttpStatusCode.Unauthorized, (await worker.GetAsync("/api/localisation/moi")).StatusCode);
        using var relogged = await app.Login("geo.comptable", "MonCode2026!");
        Assert.Equal("TEST-COMPTABLE Recette", (await relogged.GetAsync("/api/localisation/moi").Ok()).GetProperty("staffName").GetString());
        // A normal account edit must not silently remove the link created inside Localisation.
        await admin.Put($"/api/utilisateurs/{id}", new { displayName = "Comptable", role = "Comptabilite", isActive = true }).Ok();
        Assert.Equal("TEST-COMPTABLE Recette", (await relogged.GetAsync("/api/localisation/moi").Ok()).GetProperty("staffName").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await relogged.GetAsync("/api/localisation/zone")).StatusCode);
    }
    [Fact]
    public async Task Secretary_can_replace_zone_and_read_confirmed_traces_without_employee_coordinates()
    {
        using var admin = await app.InstalledAdmin();
        var staff = await CreateStaffAsync(admin, "TEST-GPS");
        var manual = await CreateStaffAsync(admin, "TEST-MANUEL");
        await admin.Post("/api/utilisateurs", new { userName = "geo.trace", displayName = "Prof Trace", role = "Enseignant",
            password = "Provisoire1", staffMemberId = staff }).Ok();
        using var teacher = await app.FirstLogin("geo.trace", "Provisoire1", "MonCode2026!");
        var school = (await admin.GetAsync("/api/localisation/zone").Ok()).GetProperty("schoolId").GetGuid();
        var original = await admin.Put("/api/localisation/zone", new { schoolId = school, expectedVersion = (Guid?)null,
            radiusMeters = 30, fix = Fix(), currentPassword = "Scolia2026!" }).Ok();
        var first = original.GetProperty("version").GetGuid();
        var changed = await admin.Put("/api/localisation/zone", new { schoolId = school, expectedVersion = first,
            radiusMeters = 50, fix = Fix(latitude: -11.42001), currentPassword = "Scolia2026!" }).Ok();
        var second = changed.GetProperty("version").GetGuid();
        Assert.NotEqual(first, second);
        Assert.Equal(50, changed.GetProperty("radiusMeters").GetInt32());
        Assert.Equal(second, (await admin.GetAsync("/api/localisation/zone").Ok()).GetProperty("version").GetGuid());
        var stale = new { schoolId = school, zoneVersion = first, fix = Fix() };
        Assert.Equal(HttpStatusCode.Conflict, (await teacher.Post("/api/localisation/moi/signature/Entree", stale)).StatusCode);
        await teacher.Post("/api/localisation/moi/signature/Entree", new { schoolId = school, zoneVersion = second, fix = Fix() }).Ok();
        await admin.Post($"/api/personnel/{manual}/signature/Entree", new { }).Ok();
        var today = (await teacher.GetAsync("/api/localisation/moi").Ok()).GetProperty("today").GetProperty("date").GetString();
        var path = $"/api/personnel/pointage/historique?date={today}";
        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetAsync(path)).StatusCode);
        var history = await admin.GetAsync(path).Ok();
        Assert.Equal(school, history.GetProperty("schoolId").GetGuid());
        Assert.Equal(today, history.GetProperty("date").GetString());
        var rows = history.GetProperty("members").EnumerateArray().ToArray();
        Assert.Equal("GPS", rows.Single(r => r.GetProperty("id").GetGuid() == staff).GetProperty("day").GetProperty("entrySource").GetString());
        Assert.Equal("Manuel", rows.Single(r => r.GetProperty("id").GetGuid() == manual).GetProperty("day").GetProperty("entrySource").GetString());
        Assert.Contains(rows, row => row.GetProperty("day").GetProperty("entry").ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.DoesNotContain("latitude", history.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", history.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("locationMeasuredAt", history.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("baseSalary", history.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var own = await teacher.GetAsync("/api/localisation/moi").Ok();
        Assert.DoesNotContain("TEST-MANUEL", own.GetRawText(), StringComparison.Ordinal);
    }

}
