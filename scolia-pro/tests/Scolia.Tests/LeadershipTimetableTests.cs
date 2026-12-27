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

    private static async Task<string> Promotion(HttpClient admin,string code,string section,string name)
        =>(await admin.Post("/api/etablissement/promotions",new {code,name,level=4,itmSectionCode=section,itmApproach="APC",isActive=true,monthlyFee=5000m,oneTimeFees=Array.Empty<object>()}).Ok()).GetProperty("id").GetString()!;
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
        var p1=await Promotion(admin,"INA4","INF","Quatrième infirmière");var p2=await Promotion(admin,"ACA4","ACC","Quatrième accoucheuse");var p3=await Promotion(admin,"TLA4","TLM","Quatrième laboratoire");
        var c1=await Assigned(admin,p1,teacherId,1,"Anatomie");
        var c2=await Assigned(admin,p2,teacherId,1,"Anatomie");
        var c3=await Assigned(admin,p3,otherId,1,"Chimie");
        var c4=await Assigned(admin,p1,otherId,2,"Physiologie et surveillance clinique en soins infirmiers");
        var c5=await Assigned(admin,p2,teacherId,2,"Communication en santé et éducation thérapeutique");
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
        Assert.Equal(HttpStatusCode.Forbidden,(await prov.GetAsync("/api/enseignant/horaire/grille")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await pref.GetAsync("/api/enseignant/horaire/grille")).StatusCode);
        var grid=await admin.GetAsync("/api/enseignant/horaire/grille").Ok();
        Assert.True(grid.GetArrayLength()>40);
        Assert.Equal(HttpStatusCode.Conflict,(await admin.Put("/api/enseignant/horaire/grille",new {blocks=new[]{new{day=1,startMinute=500,endMinute=550,kind="Teaching"}}}).Fail()).Status);
        var extra1=await prov.Post(Plan,Input("Salle 2",2,500,550,c4)).Ok();
        var extraId1=extra1.GetProperty("rows").EnumerateArray().Single(x=>x.GetProperty("courseId").GetString()==c4).GetProperty("id").GetString();
        var extra2=await prov.Post(Plan,Input("Salle 3",3,615,665,c5)).Ok();
        var extraId2=extra2.GetProperty("rows").EnumerateArray().Single(x=>x.GetProperty("courseId").GetString()==c5).GetProperty("id").GetString();
        var pdf=await pref.GetAsync($"{Plan}/export?semaine={week:yyyy-MM-dd}&promotionIds={p1}&promotionIds={p2}&format=pdf");
        Assert.Equal(HttpStatusCode.OK,pdf.StatusCode);
        Assert.Equal("application/pdf",pdf.Content.Headers.ContentType!.MediaType);
        var bytes=await pdf.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length>1000&&System.Text.Encoding.ASCII.GetString(bytes,0,4)=="%PDF");
        // Le modèle hebdomadaire de recette avec des intitulés longs tient en une seule feuille A4.
        var raw=System.Text.Encoding.Latin1.GetString(bytes);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(raw,@"/Type\s*/Page(?!s)"));
        if(Environment.GetEnvironmentVariable("SCOLIA_TIMETABLE_PDF_FIXTURE_DIR") is { Length:>0 } folder)
        {Directory.CreateDirectory(folder);await File.WriteAllBytesAsync(Path.Combine(folder,"horaire-itm-recette.pdf"),bytes);}
        var excel=await pref.GetAsync($"{Plan}/export?semaine={week:yyyy-MM-dd}&promotionIds={p1}&promotionIds={p2}&format=xlsx");
        Assert.Equal(HttpStatusCode.OK,excel.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",excel.Content.Headers.ContentType!.MediaType);

        Assert.Equal(HttpStatusCode.Forbidden,(await pref.Post(Plan,Input("Salle 2",1,500,550,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await teacher.Post(Plan,Input("Salle 2",1,500,550,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Conflict,(await prov.Post(Plan,Input("Salle 1",1,450,500,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.Conflict,(await prov.Post(Plan,Input("Salle 2",1,450,500,c4)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",1,600,615,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",6,730,780,c3)).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest,(await prov.Post(Plan,Input("Salle 2",1,500,550,c1,c3)).Fail()).Status);
        await prov.Post($"{Plan}/{extraId1}/annulation",new{reason="Fin de recette"}).Ok();
        await prov.Post($"{Plan}/{extraId2}/annulation",new{reason="Fin de recette"}).Ok();
        var id=rows[0].GetProperty("id").GetString();
        await prov.Post($"{Plan}/{id}/annulation",new {reason="Réorganisation autorisée"}).Ok();
        Assert.Empty((await pref.GetAsync($"{Plan}?semaine={week:yyyy-MM-dd}").Ok()).GetProperty("rows").EnumerateArray());
    }
    [Fact]
    public async Task Delegated_fused_session_is_credited_once_to_teacher_and_once_per_promotion()
    {
        var admin=await app.InstalledAdmin();
        var titular=await Staff(admin,"Titulaire");
        var substitute=await Staff(admin,"Remplaçant");
        var provId=await Staff(admin,"Proviseur");
        var prefId=await Staff(admin,"Prefet");
        var p1=await Promotion(admin,"INA4","INF","Quatrième infirmière");
        var p2=await Promotion(admin,"ACA4","ACC","Quatrième accoucheuse");
        var c1=await Assigned(admin,p1,titular,1,"Anatomie");var c2=await Assigned(admin,p2,titular,1,"Anatomie");
        foreach(var x in new[]{(Login:"titulaire",Role:"Enseignant",Staff:titular),(Login:"remplacement",Role:"Enseignant",Staff:substitute),(Login:"prov",Role:"Proviseur",Staff:provId),(Login:"prefet",Role:"Prefet",Staff:prefId)})
            await admin.Post("/api/utilisateurs",new{userName=x.Login,displayName=x.Login,role=x.Role,staffMemberId=x.Staff,password="Provisoire2026!"}).Ok();
        var original=await app.FirstLogin("titulaire","Provisoire2026!","Titulaire2026!");
        var delegateTeacher=await app.FirstLogin("remplacement","Provisoire2026!","Remplacant2026!");
        var prov=await app.FirstLogin("prov","Provisoire2026!","Proviseur2026!");
        var pref=await app.FirstLogin("prefet","Provisoire2026!","Prefet2026!");
        var date=DateOnly.FromDateTime(DateTime.Today);
        var day=(int)date.DayOfWeek;if(day==0)day=7;
        var week=TimetableRules.Monday(date);
        // Grille isolée de recette, même si le jour du test est un dimanche.
        await admin.Put("/api/enseignant/horaire/grille",new{blocks=new[]{new{day,startMinute=450,endMinute=500,kind="Teaching"}}}).Ok();
        var plan=await prov.Post(Plan,new{weekStart=week,day,startMinute=450,endMinute=500,room="Salle essai",semester="S1",courseIds=new[]{c1,c2}}).Ok();
        var slot=plan.GetProperty("rows")[0];var session=slot.GetProperty("sessionId").GetString();var slotId=slot.GetProperty("id").GetString();
        const string root="/api/direction-pedagogique";
        var delegation=(await original.Post(root+"/delegations",new{sessionId=session,delegateTeacherId=substitute,reason="Remplacement de recette"}).Ok()).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden,(await pref.Post(root+$"/delegations/{delegation}/decision",new{outcome="Approved",reason="Tentative"}).Fail()).Status);
        await prov.Post(root+$"/delegations/{delegation}/decision",new{outcome="Approved",reason="Remplacement contrôlé"}).Ok();
        var mine=await delegateTeacher.GetAsync($"{Plan}?semaine={week:yyyy-MM-dd}").Ok();
        Assert.Equal(2,mine.GetProperty("rows").GetArrayLength());
        await pref.Post(root+"/presences/validation",new{teacherId=titular,date,outcome="Delegated",reason="Délégation approuvée",delegationId=delegation}).Ok();
        Assert.Equal(HttpStatusCode.Forbidden,(await original.Post(root+"/prestations",new{sessionId=session,actualMinutes=45,topic="Matière synthétique"}).Fail()).Status);
        var delivery=(await delegateTeacher.Post(root+"/prestations",new{sessionId=session,actualMinutes=45,topic="Matière synthétique"}).Ok()).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Conflict,(await delegateTeacher.Post(root+"/prestations",new{sessionId=session,actualMinutes=45,topic="Doublon"}).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden,(await prov.Post(root+$"/prestations/{delivery}/decision",new{outcome="Approved",reason="Tentative"}).Fail()).Status);
        await pref.Post(root+$"/prestations/{delivery}/decision",new{outcome="Approved",reason="Prestation revue"}).Ok();
        var progress=await pref.GetAsync(root+"/avancement").Ok();
        Assert.Equal(2,progress.GetArrayLength());
        Assert.All(progress.EnumerateArray(),r=>{Assert.Equal(50,r.GetProperty("scheduledMinutes").GetInt32());Assert.Equal(45,r.GetProperty("validatedMinutes").GetInt32());});
        var contract=(await admin.Post(root+"/contrats",new{teacherId=substitute,kind="PartTime",currency="CDF",amount=6000,rateUnit="Hour",effectiveFrom=date}).Ok()).GetProperty("id").GetString();
        await pref.Post(root+$"/contrats/{contract}/decision",new{outcome="Approved",reason="Contrat de recette"}).Ok();
        var month=new DateOnly(date.Year,date.Month,1);
        var credit=await admin.GetAsync(root+$"/remunerations/brouillon?teacherId={substitute}&mois={month:yyyy-MM-dd}").Ok();
        var item=Assert.Single(credit.EnumerateArray());
        Assert.Equal(1,item.GetProperty("validatedSessions").GetInt32());
        Assert.Equal(45,item.GetProperty("validatedMinutes").GetInt32());
        Assert.Equal(4500m,item.GetProperty("draftAmount").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict,(await prov.Post($"{Plan}/{slotId}/annulation",new{reason="Tentative d'effacement"}).Fail()).Status);
        var p3=await Promotion(admin,"TLA4","TLM","Quatrième laboratoire");
        var ownCourse=await Assigned(admin,p3,provId,1,"Hygiène de laboratoire");
        var ownPlan=await prov.Post(Plan,new{weekStart=week,day,startMinute=450,endMinute=500,room="Salle direction",semester="S1",courseIds=new[]{ownCourse}}).Ok();
        var ownSession=ownPlan.GetProperty("rows").EnumerateArray().Single(r=>r.GetProperty("courseId").GetString()==ownCourse).GetProperty("sessionId").GetString();
        var ownDelegation=(await prov.Post(root+"/delegations",new{sessionId=ownSession,delegateTeacherId=prefId,reason="Demande propre de recette"}).Ok()).GetProperty("id").GetString();
        var requests=await prov.GetAsync(root+"/delegations").Ok();
        Assert.False(requests.EnumerateArray().Single(x=>x.GetProperty("id").GetString()==ownDelegation).GetProperty("canDecide").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,(await prov.Post(root+$"/delegations/{ownDelegation}/decision",new{outcome="Approved",reason="Tentative personnelle"}).Fail()).Status);
    }
}
