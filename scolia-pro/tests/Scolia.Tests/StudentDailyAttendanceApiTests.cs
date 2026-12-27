using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class StudentDailyAttendanceApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    private const string Teacher = "/api/enseignant/presences";
    public void Dispose() => app.Dispose();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
    private static async Task<Guid> Promotion(HttpClient admin,string code,int level) =>
        (await admin.Post("/api/etablissement/promotions",new {code,name=code,level,isActive=true,monthlyFee=55000m,oneTimeFees=Array.Empty<object>()}).Ok()).GetProperty("id").GetGuid();

    private static async Task<Guid> Student(HttpClient admin,Guid promotion,string name) =>
        (await admin.Post("/api/apprenants",new
        {
            identity=new { lastName=name,middleName="FICTIF",firstName="Recette",birthPlace="Lubumbashi",
                birthDate=new DateOnly(2007,3,14),gender="F",guardianPhone="0812345678",guardianName="Parent fictif" },
            promotionId=promotion,enrolledOn=Today.AddDays(-10),confirmDuplicate=false,
        }).Ok()).GetProperty("enrollments")[0].GetProperty("id").GetGuid();

    private async Task<(HttpClient Client,Guid Course)> Assign(HttpClient admin,Guid promotion,int number,string name,string role="Enseignant")
    {
        var staff=(await admin.Post("/api/personnel",new {lastName=name,middleName="",firstName="Recette",gender="M",function="Enseignant",
            hireDate=Today.AddDays(-30),baseSalary=0m,isActive=true}).Ok()).GetProperty("id").GetGuid();
        var course=(await admin.Post("/api/scolarite/cours",new {promotionId=promotion,number,name=$"Cours fictif {number}",coefficient=1m,hours=30m,maxScore=20m}).Ok()).GetProperty("id").GetGuid();
        await admin.Put($"/api/scolarite/cours/{course:D}/attribution",new {teacherId=staff,confirmReplace=false}).Ok();
        await admin.Post("/api/utilisateurs",new {userName=name,displayName=name,role,password="Provisoire1",staffMemberId=staff}).Ok();
        return (await app.FirstLogin(name,"Provisoire1","Recette2026!"),course);
    }

    private static DailyAttendanceSheet Sheet(JsonElement result) => result.Deserialize<DailyAttendanceSheet>(Http.Json)!;
    private static DailyAttendanceInput Write(DailyAttendanceSheet sheet,bool finalize,params DailyAttendanceChange[] changes) =>
        new(Guid.NewGuid(),sheet.SchoolId,sheet.AcademicYearId,sheet.Date,sheet.DayId,sheet.Revision,sheet.RosterFingerprint,finalize,changes);

    [Fact]
    public async Task Single_daily_register_blocks_wrong_promotions_duplicate_deposits_and_concurrent_finalization()
    {
        using var admin=await app.InstalledAdmin();
        var p=await Promotion(admin,"REC1",1);
        var p2=await Promotion(admin,"REC2",2);
        var firstId=await Student(admin,p,"ALPHA");
        await Student(admin,p,"BETA");
        await Student(admin,p2,"SECRET");
        var (a,courseA)=await Assign(admin,p,1,"prof.alpha");
        var (b,_)=await Assign(admin,p,2,"prof.beta");
        using var teacherA=a; using var teacherB=b;
        var path=$"{Teacher}/{p:D}";
        var otherPath=$"{Teacher}/{p2:D}";
        using var anonymous=app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await teacherA.GetAsync(otherPath)).StatusCode);
        Assert.Equal(p,Assert.Single((await teacherA.GetAsync(Teacher).Ok()).GetProperty("promotions").EnumerateArray()).GetProperty("id").GetGuid());
        var raw=await teacherA.GetAsync(path).Ok();
        Assert.DoesNotContain(firstId.ToString("D"), raw.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("enrollmentId",raw.GetRawText(),StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("matricule",raw.GetRawText(),StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET",raw.GetRawText(),StringComparison.OrdinalIgnoreCase);
        var sheetA=Sheet(raw);
        var sheetB=Sheet(await teacherB.GetAsync(path).Ok());
        Assert.Equal(2,sheetA.Rows.Count);
        Assert.All(sheetA.Rows,r=>Assert.Null(r.Status));
        Assert.Equal(sheetA.Rows[0].RowToken,sheetB.Rows[0].RowToken);

        var draft=Write(sheetA,false,new DailyAttendanceChange(sheetA.Rows[0].RowToken,"Present"));
        var receipt=await teacherA.Put(path,draft).Ok();
        Assert.False(receipt.GetProperty("finalized").GetBoolean());
        Assert.Equal(1,receipt.GetProperty("revision").GetInt64());
        var replay=await teacherA.Put(path,draft).Ok();
        Assert.Equal(receipt.GetRawText(),replay.GetRawText());
        Assert.Equal(HttpStatusCode.Conflict,(await teacherA.Put(path,draft with { Finalize=true }).Fail()).Status);
        Assert.Equal(HttpStatusCode.Conflict,(await teacherB.Put(path,Write(sheetB,true,new DailyAttendanceChange(sheetB.Rows[1].RowToken,"Absent"))).Fail()).Status);
        var fresh=Sheet(await teacherB.GetAsync(path).Ok());
        Assert.Equal("Present",fresh.Rows[0].Status);
        Assert.Null(fresh.Rows[1].Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await teacherB.Put(path,Write(fresh,true)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await teacherB.Put(path,Write(fresh,false,new DailyAttendanceChange(firstId.ToString("D"),"Absent"))).Fail()).Status);
        var final=Write(fresh,true,new DailyAttendanceChange(fresh.Rows[1].RowToken,"Retard"));
        var finalAck=await teacherB.Put(path,final).Ok();
        Assert.True(finalAck.GetProperty("finalized").GetBoolean());
        Assert.Equal(2,finalAck.GetProperty("revision").GetInt64());
        var finalSheet=Sheet(await teacherA.GetAsync(path).Ok());
        Assert.True(finalSheet.Finalized);
        Assert.False(finalSheet.CanWrite);
        Assert.Equal(HttpStatusCode.Conflict,(await teacherA.Put(path,Write(finalSheet,false,new DailyAttendanceChange(finalSheet.Rows[0].RowToken,"Absent"))).Fail()).Status);

        var adminPath=$"/api/scolarite/presences?promotionId={p:D}&date={Today:yyyy-MM-dd}";
        Assert.Equal(HttpStatusCode.Forbidden,(await teacherA.GetAsync(adminPath)).StatusCode);
        var own=await admin.GetAsync($"/api/presences-apprenants/{p:D}").Ok();
        Assert.True(own.GetProperty("finalized").GetBoolean());
        Assert.False(own.GetProperty("canWrite").GetBoolean());
        var adminUpdate=new[] {new {enrollmentId=firstId,status="Absent",note=(string?)null}};
        Assert.Equal(HttpStatusCode.Conflict,(await admin.Put(adminPath,adminUpdate).Fail()).Status);
        await admin.Put(adminPath+$"&dayId={finalSheet.DayId:D}&revision={finalSheet.Revision}",adminUpdate).Ok();
        var corrected=Sheet(await teacherA.GetAsync(path).Ok());
        Assert.Equal("Absent",corrected.Rows[0].Status);
        Assert.Equal(3,corrected.Revision);

        await admin.Post("/api/utilisateurs",new {userName="caisse.recette",displayName="Comptable fictif",role="Comptabilite",password="Provisoire1"}).Ok();
        using var accountant=await app.FirstLogin("caisse.recette","Provisoire1","Recette2026!");
        await admin.Post("/api/utilisateurs",new {userName="promoteur.recette",displayName="Promoteur fictif",role="Promoteur",password="Provisoire1"}).Ok();
        using var promoter=await app.FirstLogin("promoteur.recette","Provisoire1","Recette2026!");
        foreach(var denied in new[]{accountant,promoter})
        {
            Assert.Equal(HttpStatusCode.Forbidden,(await denied.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await denied.GetAsync($"/api/presences-apprenants/{p:D}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await denied.Put(path,draft)).StatusCode);
        }
        await admin.Post($"/api/scolarite/cours/{courseA:D}/retrait-attribution",new {reason="Fin d'attribution"}).Ok();
        Assert.Equal(HttpStatusCode.Forbidden,(await teacherA.GetAsync(path)).StatusCode);
        await using var scope=app.Services.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        Assert.Equal(1,await db.CourseDays.CountAsync(c=>c.PromotionId==p && c.Date==Today));
        Assert.Equal(2,await db.Attendance.CountAsync(r=>r.Date==Today));
        Assert.Equal(2,await db.StudentAttendanceOperations.CountAsync());
        Assert.Contains(db.AuditEntries,x=>x.Action=="presences.apprenants.correction");
    }

    [Fact]
    public async Task Past_teacher_draft_does_not_impute_absence_and_cannot_be_confirmed_incomplete()
    {
        using var admin=await app.InstalledAdmin();
        var p=await Promotion(admin,"REC1",1);
        await Student(admin,p,"ALPHA");
        var missing=await Student(admin,p,"BETA");
        var (a,course)=await Assign(admin,p,1,"prof.recette");
        using var teacher=a;
        await using(var scope=app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            await db.CourseAssignments.Where(x=>x.CourseId==course).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.StartedOn,Today.AddDays(-5)));
        }
        var date=Today.AddDays(-1);
        var path=$"{Teacher}/{p:D}";
        var sheet=Sheet(await teacher.GetAsync(path+$"?date={date:yyyy-MM-dd}").Ok());
        await teacher.Put(path,Write(sheet,false,new DailyAttendanceChange(sheet.Rows[0].RowToken,"Present"))).Ok();
        var legacy=await admin.GetAsync($"/api/scolarite/presences?promotionId={p:D}&date={date:yyyy-MM-dd}").Ok();
        Assert.False(legacy.GetProperty("courseDay").GetBoolean());
        Assert.True(legacy.GetProperty("teacherRegister").GetBoolean());
        var row=legacy.GetProperty("rows").EnumerateArray().Single(r=>r.GetProperty("enrollmentId").GetGuid()==missing);
        Assert.Equal(JsonValueKind.Null,row.GetProperty("status").ValueKind);
        var summary=(await admin.GetAsync($"/api/scolarite/presences/bilan?promotionId={p:D}&du={date:yyyy-MM-dd}&au={date:yyyy-MM-dd}").Ok()).EnumerateArray()
            .Single(r=>r.GetProperty("enrollmentId").GetGuid()==missing);
        Assert.Equal(0,summary.GetProperty("absent").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest,(await admin.Post($"/api/scolarite/jours-de-cours?promotionId={p:D}",new[]{date}).Fail()).Status);
    }

    [Fact]
    public async Task Leadership_supervision_is_read_only_but_their_own_teaching_assignment_can_register()
    {
        using var admin=await app.InstalledAdmin();
        var own=await Promotion(admin,"REC1",1);
        var other=await Promotion(admin,"REC2",2);
        await Student(admin,own,"ALPHA");
        await Student(admin,other,"BETA");
        var (p,_)=await Assign(admin,own,1,"proviseur.recette","Proviseur");
        var (f,_)=await Assign(admin,own,2,"prefet.recette","Prefet");
        using var proviseur=p;using var prefect=f;
        foreach(var leader in new[]{proviseur,prefect})
        {
            var all=await leader.GetAsync("/api/presences-apprenants/promotions").Ok();
            Assert.Equal(2,all.GetProperty("promotions").GetArrayLength());
            var oversight=Sheet(await leader.GetAsync($"/api/presences-apprenants/{other:D}").Ok());
            Assert.False(oversight.CanWrite);
            Assert.Single(oversight.Rows);
            var request=Write(oversight,true,new DailyAttendanceChange(oversight.Rows[0].RowToken,"Present"));
            // Aucun pointage en supervision, ni par le détour du registre réservé à son enseignement.
            Assert.False((await leader.Put($"/api/presences-apprenants/{other:D}",request)).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await leader.Put($"{Teacher}/{other:D}",request)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await leader.GetAsync($"{Teacher}/{other:D}")).StatusCode);
            Assert.Equal(own,Assert.Single((await leader.GetAsync(Teacher).Ok()).GetProperty("promotions").EnumerateArray()).GetProperty("id").GetGuid());
        }
        var assigned=Sheet(await proviseur.GetAsync($"{Teacher}/{own:D}").Ok());
        Assert.True(assigned.CanWrite);
        await proviseur.Put($"{Teacher}/{own:D}",Write(assigned,true,new DailyAttendanceChange(assigned.Rows[0].RowToken,"Present"))).Ok();
        var read=Sheet(await prefect.GetAsync($"/api/presences-apprenants/{own:D}").Ok());
        Assert.True(read.Finalized);Assert.False(read.CanWrite);Assert.Equal("Present",Assert.Single(read.Rows).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await prefect.GetAsync("/api/scolarite/presences?promotionId="+own+"&date="+Today.ToString("yyyy-MM-dd"))).StatusCode);
    }
}
