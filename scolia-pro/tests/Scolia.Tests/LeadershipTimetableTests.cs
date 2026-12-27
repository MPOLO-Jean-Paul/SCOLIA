using System.Net;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.Deliberation;
using Scolia.Domain.School;
namespace Scolia.Tests;

public sealed class LeadershipTimetableTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose()=>app.Dispose();
    private const string Plan="/api/enseignant/horaire/semaine";
    private const string Course="/api/scolarite/cours";

    [Fact]
    public void Reference_grid_contains_real_minutes_and_excludes_breaks_and_saturday_exit()
    {
        var grid=TimetableRules.ItmDefault();
        TimetableRules.ValidateGrid(grid);
        Assert.Equal(8*50,grid.Where(x=>x.Day==1&&x.Kind==TimetableGridKind.Teaching).Sum(x=>x.EndMinute-x.StartMinute));
        Assert.Equal(5*50,grid.Where(x=>x.Day==6&&x.Kind==TimetableGridKind.Teaching).Sum(x=>x.EndMinute-x.StartMinute));
        Assert.True(TimetableRules.IsTeachingBlock(grid,1,450,500));
        Assert.False(TimetableRules.IsTeachingBlock(grid,1,600,615));
        Assert.False(TimetableRules.IsTeachingBlock(grid,6,730,780));
        Assert.Throws<DomainException>(()=>TimetableRules.ValidateGrid([new(1,450,500,TimetableGridKind.Teaching),new(1,490,510,TimetableGridKind.Break)]));
        Assert.Throws<DomainException>(()=>TimetableRules.RequireTerm(InstitutionProfiles.ItmIm,CourseSemester.S1,CourseSemester.S2));
        TimetableRules.RequireTerm(InstitutionProfiles.ItmIm,CourseSemester.S2,CourseSemester.Annuel);
    }

    [Fact]
    public void Coverage_and_compensation_use_real_minutes_and_unique_physical_sessions()
    {
        var coverage=new CourseCoverage(30*60,100,90,50);
        Assert.Equal(100*100m/1800,coverage.PlannedPercent);
        Assert.Equal(50*100m/1800,coverage.ValidatedPercent);
        Assert.Equal(1700m,coverage.PlannedRemaining);
        Assert.Equal(1750m,coverage.ValidatedRemaining);
        Assert.Null(new CourseCoverage(0,50,0,0).PlannedPercent);
        Assert.Equal(50m,new CourseCoverage(30,80,0,0).PlannedExcess);
        var date=new DateOnly(2026,12,1);
        var contract=new TeacherContractVersion { Kind=TeacherContractKind.PartTime, RateUnit=TeacherRateUnit.Hour, Currency="CDF",
            Amount=6000m, EffectiveFrom=date };
        var session=new ApprovedTeachingCredit(Guid.NewGuid(),date,50);
        var next=new ApprovedTeachingCredit(Guid.NewGuid(),date.AddDays(1),50);
        Assert.Equal(10000m,LeadershipTeachingRules.PartTimeDraft(contract,[session,next]));
        Assert.Throws<DomainException>(()=>LeadershipTeachingRules.PartTimeDraft(contract,[session,session]));
        contract.RateUnit=TeacherRateUnit.Session;
        Assert.Equal(12000m,LeadershipTeachingRules.PartTimeDraft(contract,[session,next]));
        contract.Kind=TeacherContractKind.FullTime;
        Assert.Throws<DomainException>(()=>LeadershipTeachingRules.ValidateContract(contract));
        contract.RateUnit=TeacherRateUnit.None;
        LeadershipTeachingRules.ValidateContract(contract);
    }

    private static async Task<string> Promotion(HttpClient admin,string code)
        =>(await admin.Post("/api/etablissement/promotions",new {code,name="Promotion "+code,level=1,isActive=true,monthlyFee=5000m,oneTimeFees=Array.Empty<object>()}).Ok()).GetProperty("id").GetString()!;
    private static async Task<string> Staff(HttpClient admin,string first)
        =>(await admin.Post("/api/comptes-enseignants/nouvel-enseignant",new {lastName="Test",firstName=first,gender="M",createAccount=false}).Ok()).GetProperty("staffMemberId").GetString()!;
    private static async Task<string> Assigned(HttpClient admin,string promotion,string teacher,int number,string name)
    {
        var id=(await admin.Post(Course,new {promotionId=promotion,number,name,coefficient=2m,hours=30m,maxScore=20m}).Ok()).GetProperty("id").GetString()!;
        await admin.Put($"{Course}/{id}/attribution",new {teacherId=teacher,confirmReplace=false}).Ok();
        return id;
    }

    [Fact]
    public async Task Proviseur_plans_merged_courses_prefect_reads_and_conflicts_are_enforced()
    {
        var admin=await app.InstalledAdmin();
        var provId=await Staff(admin,"Proviseur");
        var prefId=await Staff(admin,"Prefet");
        var teacherId=await Staff(admin,"Enseignant");
        var otherId=await Staff(admin,"Autre");
        var p1=await Promotion(admin,"INF1");var p2=await Promotion(admin,"ACC1");var p3=await Promotion(admin,"LAB1");
        var c1=await Assigned(admin,p1,teacherId,1,"Anatomie");
        var c2=await Assigned(admin,p2,teacherId,1,"Anatomie");
        var c3=await Assigned(admin,p3,otherId,1,"Chimie");
        var c4=await Assigned(admin,p1,otherId,2,"Physiologie");
        foreach(var x in new[]{(Login:"prov-plan",Role:"Proviseur",Staff:provId),(Login:"pref-plan",Role:"Prefet",Staff:prefId),(Login:"ens-plan",Role:"Enseignant",Staff:teacherId)})
            await admin.Post("/api/utilisateurs",new {userName=x.Login,displayName=x.Login,role=x.Role,staffMemberId=x.Staff,password="Provisoire1"}).Ok();
        var prov=await app.FirstLogin("prov-plan","Provisoire1","Proviseur2026!");
        var pref=await app.FirstLogin("pref-plan","Provisoire1","Prefet2026!");
        var teacher=await app.FirstLogin("ens-plan","Provisoire1","Enseignant2026!");
        var week=TimetableRules.Monday(DateOnly.FromDateTime(DateTime.Today)).AddDays(7);
        object Input(string room,int day,int start,int end,params string[] courses)=>new {weekStart=week,day,startMinute=start,endMinute=end,room,semester="S1",courseIds=courses};
        var res=await prov.Post(Plan,Input("Salle 1",1,450,500,c1,c2)).Ok();
        var rows=res.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(2,rows.Count);
        Assert.Single(rows.Select(x=>x.GetProperty("sessionId").GetString()).Distinct());
        Assert.All(rows,x=>Assert.Equal(50,x.GetProperty("endMinute").GetInt32()-x.GetProperty("startMinute").GetInt32()));
        Assert.Equal(2,(await pref.GetAsync($"{Plan}?semaine={week:yyyy-MM-dd}").Ok()).GetProperty("rows").GetArrayLength());
        Assert.Equal(2,(await teacher.GetAsync($"{Plan}?semaine={week:yyyy-MM-dd}").Ok()).GetProperty("rows").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden,(await pref.Post(Plan,Input("Salle 2",1,500,550,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await teacher.Post(Plan,Input("Salle 2",1,500,550,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Conflict,(await prov.Post(Plan,Input("Salle 1",1,450,500,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Conflict,(await prov.Post(Plan,Input("Salle 2",1,450,500,c4)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",1,600,615,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",6,730,780,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",1,500,550,c1,c3)).Fail()).Status);
        var id=rows[0].GetProperty("id").GetString();
        await prov.Post($"{Plan}/{id}/annulation",new {reason="Réorganisation autorisée"}).Ok();
        Assert.Empty((await pref.GetAsync($"{Plan}?semaine={week:yyyy-MM-dd}").Ok()).GetProperty("rows").EnumerateArray());
    }
}
