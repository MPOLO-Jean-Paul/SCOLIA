using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Domain.School;
using Scolia.Domain.Academics;
using Scolia.Domain.Staff;
using Scolia.Application.Abstractions;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class LeadershipRolesTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public void Composite_permissions_are_exact_and_only_itm_iem()
    {
        Assert.Equal(8, (int)Role.Proviseur);
        Assert.Equal(9, (int)Role.Prefet);
        Assert.Equal(7, (int)Role.Parent);
        var expectedProviseur = new[] { Permissions.MarksEncode, Permissions.LeadershipScheduleRead,
            Permissions.LeadershipScheduleManage, Permissions.CourseProgressRead, Permissions.StudentAttendanceRead,
            Permissions.StaffAttendanceRead, Permissions.TeacherDelegationApprove };
        var expectedPrefet = new[] { Permissions.MarksEncode, Permissions.LeadershipScheduleRead, Permissions.CourseProgressRead,
            Permissions.StudentAttendanceRead, Permissions.StaffAttendanceRead, Permissions.TeacherAttendanceValidate,
            Permissions.PilotageRead, Permissions.PrefectFinanceRead };
        foreach (var type in new[] { InstitutionProfiles.ItmIm, InstitutionProfiles.ItmIem })
        foreach (var mode in Enum.GetValues<SchoolManagementMode>())
        {
            Assert.Equal(expectedProviseur.Order(), Permissions.For(Role.Proviseur, mode, type).Order());
            Assert.Equal(expectedPrefet.Order(), Permissions.For(Role.Prefet, mode, type).Order());
            Assert.Contains(Role.Proviseur, Permissions.AssignableFor(type));
            Assert.Contains(Role.Prefet, Permissions.AssignableFor(type));
        }
        foreach (var type in new string?[] { null, "", InstitutionProfiles.SuperieurLmd, InstitutionProfiles.Secondaire,
            InstitutionProfiles.Primaire, InstitutionProfiles.ComplexeScolaire, InstitutionProfiles.Maternelle, "Introuvable" })
        foreach (var role in new[] { Role.Proviseur, Role.Prefet })
        {
            Assert.Empty(Permissions.For(role, institutionType: type));
            Assert.False(Permissions.IsAssignable(role, type));
        }
        var malicious = new AppUser { Role = Role.Prefet, StaffMemberId = Guid.NewGuid(), JuryAccess = true };
        Assert.DoesNotContain(Permissions.JuryEncode, Permissions.For(malicious, institutionType: InstitutionProfiles.ItmIm));
        malicious.StaffMemberId = null;
        Assert.Empty(Permissions.For(malicious, institutionType: InstitutionProfiles.ItmIm));
    }

    private static async Task<string> StaffAsync(HttpClient admin, string first)
    {
        var staff = await admin.Post("/api/comptes-enseignants/nouvel-enseignant", new
        {
            lastName = "Recette", firstName = first, gender = "F", createAccount = false,
        }).Ok();
        return staff.GetProperty("staffMemberId").GetString()!;
    }

    [Fact]
    public async Task Itm_roles_keep_one_linked_account_and_no_broad_access_or_jury()
    {
        var admin = await app.InstalledAdmin();
        var provStaff = await StaffAsync(admin, "Direction Synthétique A");
        var prefStaff = await StaffAsync(admin, "Direction Synthétique B");
        var missing = await admin.Post("/api/utilisateurs", new { userName = "sans-fiche", displayName = "Sans fiche", role = "Proviseur", password = "Provisoire2026!" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, missing.Item1);
        var prov = await admin.Post("/api/utilisateurs", new { userName = "prov-recette", displayName = "Proviseur Test", role = "Proviseur", password = "Provisoire2026!", staffMemberId = provStaff, juryAccess = true }).Ok();
        var pref = await admin.Post("/api/utilisateurs", new { userName = "pref-recette", displayName = "Préfet Test", role = "Prefet", password = "Provisoire2026!", staffMemberId = prefStaff, juryAccess = true }).Ok();
        Assert.False(prov.GetProperty("juryAccess").GetBoolean());
        Assert.False(pref.GetProperty("juryAccess").GetBoolean());
        var duplicate = await admin.Post("/api/comptes-enseignants", new { staffMemberId = provStaff }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, duplicate.Item1);
        var roster = await admin.GetAsync("/api/comptes-enseignants").Ok();
        Assert.Equal("Proviseur", roster.EnumerateArray().Single(x => x.GetProperty("staffMemberId").GetString() == provStaff).GetProperty("role").GetString());
        var p1 = await app.FirstLogin("prov-recette", "Provisoire2026!", "Proviseur2026!");
        var p2 = await app.FirstLogin("pref-recette", "Provisoire2026!", "Prefet2026!");
        foreach (var client in new[] { p1, p2 })
        {
            Assert.Empty((await client.GetAsync("/api/deliberation/mes-cours").Ok()).EnumerateArray());
            foreach (var area in new[] { "/api/utilisateurs", "/api/paiements", "/api/personnel", "/api/sauvegardes",
                "/api/rapports/aujourdhui", "/api/apprenants", "/api/deliberation/codes" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(area)).StatusCode);
            var rejected = await client.Post("/api/utilisateurs",new { userName = "usurpe" }).Fail();
            Assert.Equal(HttpStatusCode.Forbidden,rejected.Item1);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await p1.GetAsync("/api/pilotage/synthese")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await p2.GetAsync("/api/pilotage/synthese")).StatusCode);

        // Changement de rôle : l'ancien cookie est révoqué et aucun droit de direction ne subsiste.
        var id = prov.GetProperty("id").GetString();
        await admin.Put($"/api/utilisateurs/{id}", new { displayName = "Proviseur Test", role = "Enseignant", isActive = true, staffMemberId = provStaff, juryAccess = false }).Ok();
        Assert.Equal(HttpStatusCode.Unauthorized,(await p1.GetAsync("/api/deliberation/mes-cours")).StatusCode);
        var teacher = await app.Login("prov-recette","Proviseur2026!");
        var state=await teacher.GetAsync("/api/session").Ok();
        Assert.Equal(new[]{Permissions.MarksEncode},state.GetProperty("permissions").EnumerateArray().Select(v=>v.GetString()).ToArray());
    }

    [Fact]
    public async Task University_rejects_new_leadership_and_revokes_existing_cookie()
    {
        var admin = await app.InstalledAdmin();
        var staff = await StaffAsync(admin,"Enseignant C");
        await admin.Post("/api/utilisateurs",new { userName = "prov-before", displayName = "Test",role="Proviseur",
            password="Provisoire2026!",staffMemberId=staff }).Ok();
        var current=await app.FirstLogin("prov-before","Provisoire2026!","Proviseur2026!");
        using (var scope=app.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            await db.Schools.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.InstitutionType,InstitutionProfiles.SuperieurLmd));
        }
        Assert.Equal(HttpStatusCode.Unauthorized,(await current.GetAsync("/api/deliberation/mes-cours")).StatusCode);
        var fresh=await app.Client().Post("/api/session",new { userName="prov-before",password="Proviseur2026!" }).Fail();
        Assert.NotEqual(HttpStatusCode.OK,fresh.Item1);
        var denied=await admin.Post("/api/utilisateurs",new { userName="pref-lmd",displayName="Préfet LMD",role="Prefet",password="Provisoire2026!",staffMemberId=staff }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest,denied.Item1);
    }

    [Fact]
    public async Task Approved_teacher_draft_import_is_idempotent_no_debit_and_old_payroll_cannot_duplicate()
    {
        var admin=await app.InstalledAdmin();
        var teacher=Guid.Parse(await StaffAsync(admin,"Recette Paie"));
        var prefStaff=await StaffAsync(admin,"Recette Prefet");
        await admin.Post("/api/utilisateurs",new {userName="pref-paie",displayName="Préfet",role="Prefet",password="Provisoire2026!",staffMemberId=prefStaff}).Ok();
        var prefect=await app.FirstLogin("pref-paie","Provisoire2026!","Prefet2026!");
        var prior=DateOnly.FromDateTime(DateTime.Today.AddMonths(-1));
        var month=new DateOnly(prior.Year,prior.Month,1);
        using(var scope=app.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var member=await db.Staff.SingleAsync(x=>x.Id==teacher);
            member.HireDate=month;
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Record("tests.paie","Personnel",teacher.ToString(),"Date synthétique pour recette du contrat.");
            await db.SaveChangesAsync();
        }
        var contract=(await admin.Post("/api/direction-pedagogique/contrats",new{teacherId=teacher,kind="FullTime",currency="CDF",
            amount=10000,rateUnit="None",effectiveFrom=month}).Ok()).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden,(await admin.Post($"/api/direction-pedagogique/contrats/{contract}/decision",new{outcome="Approved",reason="Contrôle synthétique"}).Fail()).Status);
        var own=(await admin.Post("/api/direction-pedagogique/contrats",new{teacherId=prefStaff,kind="FullTime",currency="CDF",amount=10000,
            rateUnit="None",effectiveFrom=DateOnly.FromDateTime(DateTime.Today)}).Ok()).GetProperty("id").GetString();
        var review=await prefect.GetAsync("/api/direction-pedagogique/contrats").Ok();
        Assert.True(review.EnumerateArray().Single(x=>x.GetProperty("id").GetString()==contract).GetProperty("canDecide").GetBoolean());
        Assert.False(review.EnumerateArray().Single(x=>x.GetProperty("id").GetString()==own).GetProperty("canDecide").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,(await prefect.Post($"/api/direction-pedagogique/contrats/{own}/decision",new{outcome="Approved",reason="Tentative personnelle"}).Fail()).Status);
        var staff=await prefect.GetAsync("/api/direction-pedagogique/personnel").Ok();
        Assert.False(staff.EnumerateArray().Single(x=>x.GetProperty("id").GetString()==prefStaff).GetProperty("canValidate").GetBoolean());
        Assert.True(staff.EnumerateArray().Single(x=>x.GetProperty("id").GetGuid()==teacher).GetProperty("canValidate").GetBoolean());
        await prefect.Post($"/api/direction-pedagogique/contrats/{contract}/decision",new{outcome="Approved",reason="Contrôle synthétique"}).Ok();
        var draft=(await admin.Post("/api/direction-pedagogique/remunerations/brouillon",new{teacherId=teacher,month,adjustment=0,reason="Mois de recette clôturé"}).Ok()).GetProperty("id").GetString();
        var import=$"/api/direction-pedagogique/remunerations/brouillon/{draft}/importer";
        Assert.Equal(HttpStatusCode.Conflict,(await admin.Post(import,new{}).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await prefect.Post(import,new{}).Fail()).Status);
        await admin.Post($"/api/personnel/paie/{month:yyyy-MM}/preparation",new{}).Ok();
        using(var scope=app.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            Assert.False(await db.Payroll.AnyAsync(x=>x.StaffMemberId==teacher));
        }
        await prefect.Post($"/api/direction-pedagogique/remunerations/brouillon/{draft}/decision",new{outcome="Approved",reason="Montant de recette contrôlé"}).Ok();
        var first=await admin.Post(import,new{}).Ok();var second=await admin.Post(import,new{}).Ok();
        Assert.Equal(first.GetProperty("id").GetString(),second.GetProperty("id").GetString());
        Assert.Equal(10000m,first.GetProperty("net").GetDecimal());
        Assert.Equal("Valide",first.GetProperty("status").GetString());
        var id=first.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Conflict,(await admin.Put($"/api/personnel/paie/bulletins/{id}",new{allowances=100m,deductions=0m,advances=0m,note="tentative"}).Fail()).Status);
        using(var scope=app.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            Assert.Single(await db.Payroll.Where(x=>x.StaffMemberId==teacher).ToListAsync());
            Assert.False(await db.Expenses.AnyAsync());
        }
    }
}
