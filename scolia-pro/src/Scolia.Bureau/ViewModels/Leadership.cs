using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Security;

namespace Scolia.Bureau.ViewModels;

/// <summary>Les droits de direction restent indépendants des attributions d'enseignement.</summary>
public sealed class LeadershipHomePage : PageViewModel
{
    public override string Title => Shell.Session?.RoleLabel ?? "Direction pédagogique";
    public override string Subtitle => "Organisation de l'enseignement, suivi et espace personnel";
    public override MaterialIconKind Glyph => MaterialIconKind.AccountSchool;
    public ObservableCollection<LeadershipCard> Cards { get; } = [];
    private const string Base = "api/direction-pedagogique/";
    public LeadershipHomePage(ShellViewModel shell) : base(shell)
    {
        Add("Mes cours","Encodage anonyme, mes affectations et export de mes cotes",MaterialIconKind.BookOpenVariant,()=>Shell.Open(()=>new TeacherHomePage(Shell)));
        var proviseur=Shell.Session?.Role=="Proviseur";
        Add("Horaire de cours",proviseur?"Planifier les créneaux et fusionner les promotions":"Consulter l'horaire et les promotions",MaterialIconKind.CalendarRange,()=>Shell.Open(()=>new LeadershipWeekPage(Shell)));
        Add("État d'avancement","Charge officielle, minutes alignées et prestations validées",MaterialIconKind.ChartBar,()=>Shell.Open(()=>new LeadershipProgressPage(Shell)));
        Add("Délégations",proviseur?"Examiner et approuver les demandes de remplacement":"Consulter les délégations et leurs décisions",MaterialIconKind.AccountSchool,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"delegations")));
        Add("Prestations",proviseur?"Suivre les déclarations des séances":"Examiner et valider les prestations déclarées",MaterialIconKind.ClockCheckOutline,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"prestations")));
        Add("Présences des enseignants",proviseur?"Consulter les signatures et les délégations":"Consulter les traces et valider les journées",MaterialIconKind.ClockCheckOutline,StaffDays);
        if(Shell.Can(Permissions.StudentAttendanceRead))
            Add("Présences des apprenants","Consulter les registres journaliers de toutes les promotions, sans modifier les statuts",MaterialIconKind.AccountCheck,
                ()=>Shell.Open(()=>new TeacherAttendancePage(Shell,supervisor:true)));
        if(Shell.Can(Permissions.TeacherAttendanceValidate))
        {
            Add("Pilotage financier","Consulter paiements, encaissements, retards et exports par promotion et par mois",MaterialIconKind.ChartBar,()=>Shell.Open(()=>new PromoterDashboardPage(Shell)));
            Add("Contrats des enseignants","Examiner les paramètres et versions contractuels",MaterialIconKind.FileDocumentOutline,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"contrats")));
            Add("Rémunérations","Valider les brouillons mensuels, sans paiement automatique",MaterialIconKind.FileDocumentOutline,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"remunerations")));
        }
    }
    private void Add(string label,string detail,MaterialIconKind icon,Func<Task> action)
        => Cards.Add(new(label,detail,icon,new AsyncCommand(()=>Shell.Run(action))));
    private async Task StaffDays()
    {
        var people=await Shell.Api.GetFreshAsync<List<LeadershipPerson>>(Base+"personnel");
        var form=new FormViewModel("Présences des enseignants","Sélectionnez l'enseignant et la journée.",async f=>
        {
            var id=Guid.Parse(f.ChoiceValue("teacher")!);var date=f.Day("date")!.Value;
            await Shell.Open(()=>new LeadershipStaffDayPage(Shell,id,date,people.First(p=>p.Id==id).Name,people.First(p=>p.Id==id).CanValidate));
            return true;
        });
        form.AddChoice("teacher","Enseignant",people.Select(p=>new ChoiceItem(p.Id.ToString(),p.Name)).ToList(),required:true);
        form.AddDay("date","Journée",DateOnly.FromDateTime(DateTime.Today),true);
        await Shell.Ask(form);
    }
}
public sealed record LeadershipCard(string Title,string Detail,MaterialIconKind Icon,ICommand Command);
internal sealed record LeadershipPerson(Guid Id,string Name,bool CanValidate=false);
internal sealed record LeadershipPlanRow(Guid Id,Guid SessionId,Guid CourseId,Guid PromotionId,string Promotion,string Course,Guid TeacherId,string Teacher,
    string? Section,string? Approach,CourseSemester CourseSemester,CourseSemester? PlanningSemester,DateOnly? WeekStart,int Day,int StartMinute,int EndMinute,string? Room);
internal sealed record LeadershipPlan(DateOnly WeekStart,DateOnly WeekEnd,IReadOnlyList<TimetableBlock> Grid,IReadOnlyList<LeadershipPlanRow> Rows);
internal sealed record LeadershipCourse(Guid CourseId,Guid PromotionId,string Promotion,string Course,Guid TeacherId,string Teacher,string? Section,string? Approach,CourseSemester Semester);
public sealed record LeadershipDisplayRow(string Title,string Detail,string Status);
public abstract class LeadershipListPage(ShellViewModel shell) : PageViewModel(shell)
{
    public ObservableCollection<LeadershipDisplayRow> Rows { get; }=[];
    public virtual string Hint=>"";
    public bool HasHint=>!string.IsNullOrWhiteSpace(Hint);
    public bool IsEmpty=>Rows.Count==0;
    protected void Replace(IEnumerable<LeadershipDisplayRow> rows) { Rows.Clear();foreach(var row in rows) Rows.Add(row);Raise(nameof(IsEmpty)); }
    protected static string Time(int n)=>$"{n/60:00}h{n%60:00}";
    protected static string Minutes(decimal n)=>$"{decimal.Floor(n/60):0} h {n%60:00.##} min";
    protected static readonly string[] Days=["","Lundi","Mardi","Mercredi","Jeudi","Vendredi","Samedi","Dimanche"];
}
public sealed class LeadershipWeekPage : LeadershipListPage
{
    private const string Base="api/enseignant/horaire/";
    private DateOnly week=TimetableRules.Monday(DateOnly.FromDateTime(DateTime.Today));
    private LeadershipPlan? plan;
    public LeadershipWeekPage(ShellViewModel shell) : base(shell)
    {
        Action("Choisir la semaine",MaterialIconKind.CalendarRange,SelectWeek,primary:true);
        if(Shell.Can(Permissions.LeadershipScheduleManage)||Shell.Can(Permissions.AcademicsWrite))
        {
            Action("Planifier un cours",MaterialIconKind.Plus,Plan);
            Action("Annuler une séance",MaterialIconKind.Close,Cancel);
        }
        Action("Aperçu / PDF",MaterialIconKind.FilePdfBox,()=>Export("pdf"));
        Action("Exporter Excel",MaterialIconKind.FileExcel,()=>Export("xlsx"));
        ActionRefresh();
    }
    public override string Title=>"Horaire hebdomadaire";
    public override string Subtitle=>$"Du {week:dd/MM/yyyy} au {week.AddDays(plan?.Grid.Count>0?plan.Grid.Max(b=>b.Day)-1:5):dd/MM/yyyy} · temps réel";
    public override string Hint=>Shell.Can(Permissions.LeadershipScheduleManage)||Shell.Can(Permissions.AcademicsWrite)
        ?"Choisissez la semaine avec le calendrier. Le menu « ⋯ » regroupe la planification et les exports."
        :"Choisissez la semaine avec le calendrier. Le menu « ⋯ » permet de consulter et exporter l'horaire.";
    public override async Task LoadAsync()
    {
        plan=await Shell.Api.GetFreshAsync<LeadershipPlan>(Base+"semaine?semaine="+week.ToString("yyyy-MM-dd"));
        Replace(plan.Rows.GroupBy(r=>r.SessionId).OrderBy(g=>g.First().Day).ThenBy(g=>g.First().StartMinute).Select(g=>
        {
            var r=g.First();return new LeadershipDisplayRow($"{Days[r.Day]} · {Time(r.StartMinute)}–{Time(r.EndMinute)} · {r.Course}",
                $"{r.Teacher} · {string.Join(" + ",g.Select(x=>x.Promotion))} · {r.Room}",
                r.WeekStart is null?"Ancien créneau récurrent":Minutes(r.EndMinute-r.StartMinute));
        }));
        Raise(nameof(Subtitle));
    }
    private async Task SelectWeek()
    {
        var form=new FormViewModel("Semaine","Choisissez une date, le lundi est sélectionné automatiquement.",async f=>
        {week=TimetableRules.Monday(f.Day("date")!.Value);return true;});
        form.AddDay("date","Date",week,true);if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Plan()
    {
        if(plan is null) return;
        var courses=await Shell.Api.GetFreshAsync<List<LeadershipCourse>>(Base+"catalogue");
        var options=courses.Select(c=>new ChoiceItem(c.CourseId.ToString(),$"{c.Course} · {c.Promotion} · {c.Teacher}")).ToList();
        var blocks=plan.Grid.Where(b=>b.Kind==TimetableGridKind.Teaching).ToList();
        var form=new FormViewModel("Planifier une séance","Le cours doit être attribué. Une fusion conserve l'enseignant et le système de formation.",async f=>
        {
            var selected=new List<Guid>{Guid.Parse(f.ChoiceValue("course")!)};
            for(int i=1;i<=5;i++)if(Guid.TryParse(f.ChoiceValue("joint"+i),out var id))selected.Add(id);
            var block=blocks[int.Parse(f.ChoiceValue("block")!)];
            await Shell.Api.SendAsync(HttpMethod.Post,Base+"semaine",new { WeekStart=week,block.Day,block.StartMinute,block.EndMinute,
                Room=f.Text("room"),Semester=Enum.Parse<CourseSemester>(f.ChoiceValue("semester")!),CourseIds=selected });
            return true;
        });
        form.AddChoice("course","Cours / promotion",options,required:true);
        form.AddChoice("semester","Semestre",[new("S1","Premier semestre"),new("S2","Deuxième semestre"),new("Annuel","Annuel")],required:true);
        form.AddChoice("block","Créneau",blocks.Select((b,i)=>new ChoiceItem(i.ToString(),$"{Days[b.Day]} · {Time(b.StartMinute)}–{Time(b.EndMinute)}")).ToList(),required:true);
        form.Add("room","Salle",required:true);
        form.AddHeader("Fusion de promotions (facultatif)","Choisissez uniquement les cours compatibles proposés.");
        for(int i=1;i<=5;i++)form.AddChoice("joint"+i,"Promotion supplémentaire "+i,[]);
        form.Changed=field=>{
            if(field.Key!="course")return;
            var c=courses.FirstOrDefault(x=>x.CourseId.ToString()==form.ChoiceValue("course"));
            List<ChoiceItem> matching=c is null?[]:courses.Where(x=>x.CourseId!=c.CourseId&&x.TeacherId==c.TeacherId&&x.Course==c.Course&&x.Semester==c.Semester&&x.Approach==c.Approach)
                .Select(x=>new ChoiceItem(x.CourseId.ToString(),x.Promotion)).Prepend(new ChoiceItem("","Aucune")).ToList();
            for(int i=1;i<=5;i++){var opt=form.Find("joint"+i);opt.Options=matching;opt.Choice=null;}
        };
        if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Cancel()
    {
        if(plan is null)return;
        var rows=plan.Rows.Where(r=>r.WeekStart!=null).GroupBy(r=>r.SessionId).Select(g=>g.First()).ToList();
        var form=new FormViewModel("Annuler une séance","Toutes les promotions fusionnées seront concernées ; motif obligatoire.",async f=>
        {await Shell.Api.SendAsync(HttpMethod.Post,Base+"semaine/"+f.ChoiceValue("session")+"/annulation",new{Reason=f.Text("reason")});return true;}){Danger=true};
        form.AddChoice("session","Séance",rows.Select(r=>new ChoiceItem(r.Id.ToString(),$"{Days[r.Day]} {Time(r.StartMinute)} · {r.Course} · {r.Teacher}")).ToList(),required:true);
        form.Add("reason","Motif",required:true);if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Export(string format)
    {
        if(plan is null)return;
        var courses=await Shell.Api.GetFreshAsync<List<LeadershipCourse>>(Base+"catalogue");
        var promos=courses.DistinctBy(c=>c.PromotionId).Select(c=>new ChoiceItem(c.PromotionId.ToString(),c.Promotion)).ToList();
        string? path=null;
        var form=new FormViewModel("Exporter l'horaire","Sélectionnez les promotions à imprimer ensemble.",f=>
        {
            var ids=Enumerable.Range(0,6).Select(i=>f.ChoiceValue("p"+i)).Where(v=>Guid.TryParse(v,out _)).Distinct();
            path=Base+"semaine/export?semaine="+week.ToString("yyyy-MM-dd")+"&format="+format+string.Concat(ids.Select(id=>"&promotionIds="+id));return Task.FromResult(true);
        });
        for(int i=0;i<6;i++)form.AddChoice("p"+i,i==0?"Promotion":"Autre promotion",promos,required:i==0);
        if(await Shell.Ask(form)&&path is not null)await Shell.Download(path,"horaire-"+week.ToString("yyyy-MM-dd")+"."+format);
    }
}
internal sealed record LeadershipProgress(Guid CourseId,Guid PromotionId,string Promotion,string? Section,string? Approach,string Course,CourseSemester Semester,
 decimal OfficialMinutes,int ScheduledMinutes,int DeclaredMinutes,int ValidatedMinutes,decimal? PlannedPercent,decimal? ValidatedPercent,
 decimal PlannedRemaining,decimal PlannedExcess,decimal ValidatedRemaining,decimal ValidatedExcess);
public sealed class LeadershipProgressPage : LeadershipListPage
{
    private const string Base="api/direction-pedagogique/avancement";
    private string? section,approach;
    private Guid? promotion;
    private CourseSemester? semester;
    private string Filter=>ScoliaClient.Query(("promotionId",promotion),("section",section),("approach",approach),("semester",semester));
    public LeadershipProgressPage(ShellViewModel shell):base(shell)
    {
        Action("Filtrer",MaterialIconKind.FilterVariant,Filters,primary:true);
        Action("PDF",MaterialIconKind.FilePdfBox,()=>Export("pdf"));
        Action("Excel",MaterialIconKind.FileExcel,()=>Export("xlsx"));ActionRefresh();
    }
    public override string Title=>"État d'avancement";
    public override string Subtitle=>string.Join(" · ",new[]{"Charge officielle et temps réel",section,approach,semester?.ToString()}.Where(x=>!string.IsNullOrWhiteSpace(x)));
    public override string Hint=>"Le filtre s'applique aussi aux deux exports. Planifié et presté validé sont distincts.";
    private Task Export(string format)=>Shell.Download(Base+"/export"+ScoliaClient.Query(("promotionId",promotion),("section",section),("approach",approach),("semester",semester),("format",format)),"avancement."+format);
    private async Task Filters()
    {
        var all=await Shell.Api.GetFreshAsync<List<LeadershipProgress>>(Base);
        List<ChoiceItem> Options(IEnumerable<string?> values)=>values.Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().Order().Select(v=>new ChoiceItem(v!,v!)).Prepend(new("","Toutes")).ToList();
        var form=new FormViewModel("Filtrer le rapport","Les filtres s'appliquent à l'écran et aux exports PDF/Excel.",f=>
        {
            section=f.ChoiceValue("section") is {Length:>0} value?value:null;
            approach=f.ChoiceValue("approach") is {Length:>0} a?a:null;
            promotion=Guid.TryParse(f.ChoiceValue("promotion"),out var p)?p:null;
            semester=Enum.TryParse<CourseSemester>(f.ChoiceValue("semester"),out var term)?term:null;
            return Task.FromResult(true);
        });
        form.AddChoice("section","Section",Options(all.Select(x=>x.Section)),section);
        form.AddChoice("approach","Système de formation",Options(all.Select(x=>x.Approach)),approach);
        form.AddChoice("promotion","Promotion",all.DistinctBy(x=>x.PromotionId).OrderBy(x=>x.Promotion).Select(x=>new ChoiceItem(x.PromotionId.ToString(),x.Promotion+" · "+x.Approach)).Prepend(new("","Toutes")).ToList(),promotion?.ToString());
        form.AddChoice("semester","Semestre",[new("","Tous"),new("S1","Premier semestre"),new("S2","Deuxième semestre"),new("Annuel","Annuel")],semester?.ToString());
        if(await Shell.Ask(form))await ReloadAsync();
    }
    public override async Task LoadAsync()
    {
        var rows=await Shell.Api.GetFreshAsync<List<LeadershipProgress>>(Base+Filter);
        static string Percent(decimal? value)=>value is { } n?n.ToString("0.##",CultureInfo.GetCultureInfo("fr-FR"))+" %":"—";
        Replace(rows.Select(r=>new LeadershipDisplayRow($"{r.Promotion} · {r.Approach} · {r.Semester} · {r.Course}",
            $"Charge : {Minutes(r.OfficialMinutes)}\nPlanifié : {Minutes(r.ScheduledMinutes)} ({Percent(r.PlannedPercent)})\nValidé : {Minutes(r.ValidatedMinutes)} ({Percent(r.ValidatedPercent)})",
            $"Solde planifié : {Minutes(r.PlannedRemaining)} · validé : {Minutes(r.ValidatedRemaining)}"+(r.PlannedExcess>0||r.ValidatedExcess>0?$"\nDépassement planifié : {Minutes(r.PlannedExcess)} · validé : {Minutes(r.ValidatedExcess)}":""))));
        Raise(nameof(Subtitle));
    }
}
public sealed class LeadershipGridPage : LeadershipListPage
{
    private const string Path="api/enseignant/horaire/grille";
    private List<TimetableBlock> blocks=[];
    private int day=1;
    public LeadershipGridPage(ShellViewModel shell):base(shell)
    {
        Action("Ajouter une plage",MaterialIconKind.Plus,()=>Edit(null),primary:true);
        Action("Choisir le jour",MaterialIconKind.CalendarRange,ChooseDay);
        Action("Modifier une plage",MaterialIconKind.Pencil,ChooseEdit);
        Action("Supprimer une plage",MaterialIconKind.Close,Remove);
        Action("Appliquer la grille",MaterialIconKind.Check,Save);
        Action("Modèle ITM",MaterialIconKind.CalendarRange,Reset);
        ActionRefresh();
    }
    public override string Title=>"Grille des horaires";
    public override string Subtitle=>$"{(day==0?"Tous les jours":Days[day])} · créneaux, récréations et sortie";
    public override string Hint=>"Changez de jour pour vérifier les plages. Le menu « ⋯ » permet d'appliquer toute la grille après vos modifications.";
    public override async Task LoadAsync(){blocks=await Shell.Api.GetFreshAsync<List<TimetableBlock>>(Path);Show();}
    private string Label(TimetableBlock p)=>$"{Days[p.Day]} · {Time(p.StartMinute)}–{Time(p.EndMinute)}";
    private static string Type(TimetableGridKind k)=>k switch{TimetableGridKind.Teaching=>"Cours",TimetableGridKind.Break=>"Récréation",_=>"Sortie / fermeture"};
    private void Show(){Replace(blocks.Where(b=>day==0||b.Day==day).OrderBy(b=>b.Day).ThenBy(b=>b.StartMinute).Select(b=>new LeadershipDisplayRow(Label(b),Type(b.Kind),Minutes(b.EndMinute-b.StartMinute))));Raise(nameof(Subtitle));}
    private List<ChoiceItem> Choices()=>blocks.Select((b,i)=>(b,i)).Where(x=>day==0||x.b.Day==day).Select(x=>new ChoiceItem(x.i.ToString(),Label(x.b)+" · "+Type(x.b.Kind))).ToList();
    private async Task ChooseDay()
    {
        var form=new FormViewModel("Jour de la semaine","La modification et l'enregistrement concernent la grille entière.",f=>
        {day=int.Parse(f.ChoiceValue("day")!);Show();return Task.FromResult(true);});
        form.AddChoice("day","Jour",Enumerable.Range(1,7).Select(d=>new ChoiceItem(d.ToString(),Days[d])).Prepend(new("0","Tous les jours")).ToList(),day.ToString(),true);
        await Shell.Ask(form);
    }
    private async Task ChooseEdit()
    {
        int? index=null;
        var form=new FormViewModel("Modifier une plage","Choisissez le créneau à modifier.",f=>{index=int.Parse(f.ChoiceValue("block")!);return Task.FromResult(true);});
        form.AddChoice("block","Plage",Choices(),required:true);
        if(await Shell.Ask(form)&&index is { } i)await Edit(i);
    }
    private async Task Edit(int? index)
    {
        var block=index is { } i?blocks[i]:new TimetableBlock(day==0?1:day,450,500,TimetableGridKind.Teaching);
        var form=new FormViewModel(index is null?"Nouvelle plage":"Modifier une plage","Les heures sont des minutes réelles et ne peuvent pas se chevaucher.",f=>
        {
            if(!TimeOnly.TryParseExact(f.Text("from"),"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var from)
              ||!TimeOnly.TryParseExact(f.Text("to"),"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var to))
            {f.Fail("Saisissez les heures au format HH:mm, par exemple 07:30.");return Task.FromResult(false);}
            var value=new TimetableBlock(int.Parse(f.ChoiceValue("day")!),from.Hour*60+from.Minute,to.Hour*60+to.Minute,Enum.Parse<TimetableGridKind>(f.ChoiceValue("kind")!));
            if(value.EndMinute<=value.StartMinute||blocks.Where((_,n)=>n!=index).Any(b=>b.Day==value.Day&&b.StartMinute<value.EndMinute&&value.StartMinute<b.EndMinute))
            {f.Fail("La plage chevauche un créneau existant ou son heure de fin est invalide.");return Task.FromResult(false);}
            if(index is { } pos)blocks[pos]=value;else blocks.Add(value);Show();return Task.FromResult(true);
        });
        form.AddChoice("day","Jour",Enumerable.Range(1,7).Select(d=>new ChoiceItem(d.ToString(),Days[d])).ToList(),block.Day.ToString(),true);
        form.AddChoice("kind","Type",[new("Teaching","Cours"),new("Break","Récréation"),new("Closed","Fermeture / sortie")],block.Kind.ToString(),true);
        form.Add("from","Début (HH:mm)",value:$"{block.StartMinute/60:00}:{block.StartMinute%60:00}",required:true);
        form.Add("to","Fin (HH:mm)",value:$"{block.EndMinute/60:00}:{block.EndMinute%60:00}",required:true);
        await Shell.Ask(form);
    }
    private async Task Remove()
    {
        var form=new FormViewModel("Retirer une plage","La grille n'est pas encore enregistrée.",f=>{blocks.RemoveAt(int.Parse(f.ChoiceValue("block")!));Show();return Task.FromResult(true);}){Danger=true};
        form.AddChoice("block","Plage",Choices(),required:true);await Shell.Ask(form);
    }
    private async Task Reset()
    {
        if(await Shell.Ask(new FormViewModel("Modèle officiel ITM","Remplacer le brouillon local par les créneaux de 50 minutes, pauses et sortie samedi ?",_=>Task.FromResult(true)))){blocks=TimetableRules.ItmDefault().ToList();Show();}
    }
    private async Task Save()
    {
        TimetableRules.ValidateGrid(blocks);
        if(await Shell.Ask(new FormViewModel("Appliquer la grille","Le serveur refuse un changement incompatible avec des séances planifiées.",async _=>
        {await Shell.Api.SendAsync(HttpMethod.Put,Path,new{Blocks=blocks});return true;})))await ReloadAsync();
    }
}
internal sealed record LeadershipDelegation(Guid Id,Guid SessionId,DateOnly Date,Guid OriginalTeacherId,Guid DelegateTeacherId,string Reason,TeachingDecision? Decision,bool CanDecide=false);
internal sealed record LeadershipDelivery(Guid Id,Guid SessionId,Guid TeacherId,DateOnly Date,int Minutes,string Topic,TeachingDecision? Decision,bool CanDecide=false);
internal sealed record LeadershipContract(Guid Id,Guid TeacherId,int Revision,TeacherContractKind Kind,string Currency,decimal Amount,TeacherRateUnit RateUnit,DateOnly EffectiveFrom,DateOnly? EffectiveTo,Guid? SupersedesId,TeachingDecision? Decision,bool CanDecide=false);
internal sealed record LeadershipPayroll(Guid Id,Guid TeacherId,DateOnly Month,string Currency,decimal Total,TeachingDecision? Decision,bool CanDecide=false);
public sealed class LeadershipReviewPage : LeadershipListPage
{
    private const string Base="api/direction-pedagogique/";
    private readonly string kind;
    private readonly List<ChoiceItem> pending=[];
    private readonly List<ChoiceItem> approved=[];
    public LeadershipReviewPage(ShellViewModel shell,string kind):base(shell)
    {
        this.kind=kind;
        if(Shell.Session?.Role==(kind=="delegations"?"Proviseur":"Prefet")&&Shell.Can(kind=="delegations"?Permissions.TeacherDelegationApprove:Permissions.TeacherAttendanceValidate))
            Action("Examiner une demande",MaterialIconKind.Check,Decide,primary:true);
        if(Shell.Can(Permissions.PayrollManage))
        {
            if(kind=="contrats")Action("Proposer un contrat",MaterialIconKind.Plus,Propose,primary:true);
            if(kind=="remunerations"){Action("Préparer un brouillon",MaterialIconKind.Plus,Prepare,primary:true);Action("Importer dans la paie",MaterialIconKind.Check,Import);}
        }
        ActionRefresh();
    }
    public override string Title=>kind switch{"delegations"=>"Délégations","prestations"=>"Prestations","contrats"=>"Contrats des enseignants",_=>"Rémunérations"};
    public override string Subtitle=>"Les décisions sont conservées dans l'historique et ne déclenchent pas de paiement.";
    public override async Task LoadAsync()
    {
        var staff=await Shell.Api.GetFreshAsync<List<LeadershipPerson>>(Base+"personnel");
        string Name(Guid id)=>staff.FirstOrDefault(p=>p.Id==id)?.Name??"Enseignant";
        pending.Clear();approved.Clear();
        var result=new List<LeadershipDisplayRow>();
        void Row(Guid id,string title,string detail,TeachingDecision? d,bool canDecide)
        {var state=d switch{TeachingDecision.Approved=>"Approuvé",TeachingDecision.Rejected=>"Refusé",_=>"En attente"};result.Add(new(title,detail,state));if(d is null&&canDecide)pending.Add(new(id.ToString(),title));else if(d==TeachingDecision.Approved)approved.Add(new(id.ToString(),title));}
        string Kind(TeacherContractKind k)=>k==TeacherContractKind.FullTime?"Temps plein":"Temps partiel";
        string Unit(TeacherRateUnit u)=>u switch{TeacherRateUnit.Hour=>"par heure réelle",TeacherRateUnit.Session=>"par séance validée",_=>"par mois"};
        string Amount(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("fr-FR"));
        switch(kind)
        {
            case "delegations":
                foreach(var r in await Shell.Api.GetFreshAsync<List<LeadershipDelegation>>(Base+kind))Row(r.Id,$"{r.Date:dd/MM} · {Name(r.OriginalTeacherId)} → {Name(r.DelegateTeacherId)}",r.Reason,r.Decision,r.CanDecide);break;
            case "prestations":
                foreach(var r in await Shell.Api.GetFreshAsync<List<LeadershipDelivery>>(Base+kind))Row(r.Id,$"{r.Date:dd/MM} · {Name(r.TeacherId)} · {Minutes(r.Minutes)}",r.Topic,r.Decision,r.CanDecide);break;
            case "contrats":
                foreach(var r in await Shell.Api.GetFreshAsync<List<LeadershipContract>>(Base+kind))Row(r.Id,Name(r.TeacherId)+" · Version "+r.Revision,$"{Kind(r.Kind)} · {Amount(r.Amount)} {r.Currency} {Unit(r.RateUnit)} · {r.EffectiveFrom:dd/MM/yyyy}",r.Decision,r.CanDecide);break;
            default:
                foreach(var r in await Shell.Api.GetFreshAsync<List<LeadershipPayroll>>(Base+kind))Row(r.Id,$"{Name(r.TeacherId)} · {r.Month:MM/yyyy}",$"Brouillon {Amount(r.Total)} {r.Currency}",r.Decision,r.CanDecide);break;
        }
        Replace(result);
    }
    private async Task Propose()
    {
        var persons=await Shell.Api.GetFreshAsync<List<LeadershipPerson>>(Base+"personnel");
        var contracts=await Shell.Api.GetFreshAsync<List<LeadershipContract>>(Base+"contrats");
        var form=new FormViewModel("Proposer un contrat","Aucune retenue ni proratisation automatique. Le préfet valide la version.",async f=>
        {
            var teacher=Guid.Parse(f.ChoiceValue("teacher")!);
            var kind=Enum.Parse<TeacherContractKind>(f.ChoiceValue("kind")!);
            var old=contracts.Where(c=>c.TeacherId==teacher&&c.Decision==TeachingDecision.Approved).OrderByDescending(c=>c.Revision).FirstOrDefault();
            await Shell.Api.SendAsync(HttpMethod.Post,Base+"contrats",new{TeacherId=teacher,Kind=kind,Currency=f.Text("currency").ToUpperInvariant(),Amount=f.Amount("amount"),
                RateUnit=kind==TeacherContractKind.FullTime?TeacherRateUnit.None:Enum.TryParse<TeacherRateUnit>(f.ChoiceValue("unit"),out var rateUnit)?rateUnit:TeacherRateUnit.None,
                EffectiveFrom=f.Day("from")!.Value,EffectiveTo=f.Day("to"),SupersedesId=old?.Id});return true;
        });
        form.AddChoice("teacher","Enseignant",persons.Select(p=>new ChoiceItem(p.Id.ToString(),p.Name)).ToList(),required:true);
        form.AddChoice("kind","Contrat",[new("FullTime","Temps plein · montant mensuel"),new("PartTime","Temps partiel · prestations validées")],required:true);
        form.Add("currency","Devise (CDF, USD)",value:"CDF",required:true);
        form.Add("amount","Montant mensuel ou tarif unitaire",FieldKind.Amount,required:true);
        var unit=form.AddChoice("unit","Unité du temps partiel",[new("Hour","Heure de 60 minutes réelles"),new("Session","Séance validée")],required:false);
        form.AddDay("from","Date de prise d'effet",DateOnly.FromDateTime(DateTime.Today),true);form.AddDay("to","Date de fin (facultative)",null);
        form.Changed=field=>{if(field.Key=="kind")unit.Visible=form.ChoiceValue("kind")=="PartTime";};
        unit.Visible=false;if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Prepare()
    {
        var persons=await Shell.Api.GetFreshAsync<List<LeadershipPerson>>(Base+"personnel");
        Guid teacher=Guid.Empty;DateOnly month=default;
        var choose=new FormViewModel("Choisir le mois","Le mois doit être terminé.",f=>{teacher=Guid.Parse(f.ChoiceValue("teacher")!);var date=f.Day("month")!.Value;month=new(date.Year,date.Month,1);return Task.FromResult(true);});
        choose.AddChoice("teacher","Enseignant",persons.Select(p=>new ChoiceItem(p.Id.ToString(),p.Name)).ToList(),required:true);
        choose.AddDay("month","Mois",DateOnly.FromDateTime(DateTime.Today.AddMonths(-1)),true);
        if(!await Shell.Ask(choose))return;
        var preview=await Shell.Api.GetFreshAsync<List<LeadershipContractPreview>>(Base+"remunerations/brouillon"+ScoliaClient.Query(("teacherId",teacher),("mois",month)));
        var form=new FormViewModel("Préparer le brouillon","Le préfet examine le brouillon séparément ; aucun paiement.",async f=>
        {await Shell.Api.SendAsync(HttpMethod.Post,Base+"remunerations/brouillon",new{TeacherId=teacher,Month=month,Adjustment=f.Amount("adjustment"),Reason=f.Text("reason")});return true;});
        form.Message=string.Join(Environment.NewLine,preview.Select(r=>$"Version {r.Revision} · {r.ValidatedSessions} séance(s) · {Minutes(r.ValidatedMinutes)} · {r.DraftAmount:0.##} {r.Currency}"+(r.RequiresManualReview?" · montant mensuel à préciser":"")));
        form.Add("adjustment","Montant d'ajustement explicite (temps plein seulement)",FieldKind.Amount,value:"0",required:true);
        form.Add("reason","Motif",required:true);if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Import()
    {
        var form=new FormViewModel("Importer la rémunération","Création d'un bulletin de paie validé. Aucun débit ; un bulletin antérieur est laissé intact.",async f=>
        {await Shell.Api.SendAsync(HttpMethod.Post,Base+"remunerations/brouillon/"+f.ChoiceValue("id")+"/importer");return true;});
        form.AddChoice("id","Brouillon approuvé",approved,required:true);
        if(await Shell.Ask(form))await ReloadAsync();
    }
    private async Task Decide()
    {
        if(pending.Count==0){await Shell.Ask(new FormViewModel("Aucune demande éligible","Il n'y a aucune demande en attente que votre rôle puisse valider. Votre propre dossier requiert un autre responsable.",_=>Task.FromResult(true)));return;}
        var form=new FormViewModel("Décision", "La décision est définitive pour cette demande. Indiquez un motif.",async f=>
        {
            var path=Base+kind+(kind=="remunerations"?"/brouillon":"")+"/"+f.ChoiceValue("id")+"/decision";
            await Shell.Api.SendAsync(HttpMethod.Post,path,new{Outcome=Enum.Parse<TeachingDecision>(f.ChoiceValue("outcome")!),Reason=f.Text("reason")});return true;
        });
        form.AddChoice("id","Demande",pending,required:true);
        form.AddChoice("outcome","Décision",[new("Approved","Approuver"),new("Rejected","Refuser")],required:true);form.Add("reason","Motif",required:true);
        if(await Shell.Ask(form))await ReloadAsync();
    }
}
public sealed class LeadershipStaffDayPage : LeadershipListPage
{
    private readonly Guid id;private readonly DateOnly date;private readonly string name;
    private const string Base="api/direction-pedagogique/";
    public LeadershipStaffDayPage(ShellViewModel shell,Guid id,DateOnly date,string name,bool canValidate=false):base(shell)
    {
        this.id=id;this.date=date;this.name=name;
        if(canValidate&&Shell.Session?.Role=="Prefet"&&Shell.Can(Permissions.TeacherAttendanceValidate))Action("Valider",MaterialIconKind.Check,Validate,primary:true);
        ActionRefresh();
    }
    public override string Title=>"Présences des enseignants";
    public override string Subtitle=>$"{name} · {date:dd/MM/yyyy}";
    public override async Task LoadAsync()
    {
        var rows=await Shell.Api.GetFreshAsync<List<StaffDayDto>>(Base+"presences/personnel/"+id+ScoliaClient.Query(("du",date),("au",date)));
        Replace(rows.Select(r=>new LeadershipDisplayRow(r.Status,$"Entrée : {r.Entry??"—"} · Sortie : {r.Exit??"—"}",r.Late?"Retard":"")));
    }
    private async Task Validate()
    {
        var delegations=await Shell.Api.GetFreshAsync<List<LeadershipDelegation>>(Base+"delegations");
        var form=new FormViewModel("Validation de présence","La présence signée, l'absence et la délégation sont vérifiées par le serveur.",async f=>
        {
            await Shell.Api.SendAsync(HttpMethod.Post,Base+"presences/validation",new{TeacherId=id,Date=date,Outcome=Enum.Parse<TeacherDayOutcome>(f.ChoiceValue("outcome")!),
                Reason=f.Text("reason"),DelegationId=Guid.TryParse(f.ChoiceValue("delegation"),out var d)?d:(Guid?)null});return true;
        });
        form.AddChoice("outcome","Résultat",[new("Present","Présence"),new("Absent","Absence"),new("Delegated","Délégation approuvée")],required:true);
        form.AddChoice("delegation","Délégation (si applicable)",delegations.Where(d=>d.Date==date&&d.OriginalTeacherId==id&&d.Decision==TeachingDecision.Approved)
            .Select(d=>new ChoiceItem(d.Id.ToString(),d.Reason)).ToList());
        form.Add("reason","Motif",required:true);if(await Shell.Ask(form))await ReloadAsync();
    }
}

internal sealed record LeadershipContractPreview(Guid ContractId,int Revision,TeacherContractKind Kind,string Currency,TeacherRateUnit RateUnit,decimal Rate,int ValidatedSessions,int ValidatedMinutes,decimal DraftAmount,bool RequiresManualReview);
internal static class LeadershipTeacherActions
{
    public static async Task Declare(ShellViewModel shell,bool delegation)
    {
        var now=DateOnly.FromDateTime(DateTime.Today);
        var week=TimetableRules.Monday(now);
        DateOnly selected=week;
        var choose=new FormViewModel("Sélectionner la semaine","La séance doit être planifiée.",f=>{selected=TimetableRules.Monday(f.Day("date")!.Value);return Task.FromResult(true);});
        choose.AddDay("date","Date",now,true);if(!await shell.Ask(choose))return;
        var plan=await shell.Api.GetFreshAsync<LeadershipPlan>("api/enseignant/horaire/semaine?semaine="+selected.ToString("yyyy-MM-dd"));
        var rows=plan.Rows.Where(r=>r.WeekStart!=null).DistinctBy(r=>r.SessionId).ToList();
        var form=new FormViewModel(delegation?"Demander une délégation":"Déclarer une prestation","L'attribution et les dates sont vérifiées par le serveur.",async f=>
        {
            var id=Guid.Parse(f.ChoiceValue("session")!);
            if(delegation)await shell.Api.SendAsync(HttpMethod.Post,"api/direction-pedagogique/delegations",new{SessionId=id,DelegateTeacherId=Guid.Parse(f.ChoiceValue("person")!),Reason=f.Text("reason")});
            else if(int.TryParse(f.Text("minutes"),out var actual))await shell.Api.SendAsync(HttpMethod.Post,"api/direction-pedagogique/prestations",new{SessionId=id,ActualMinutes=actual,Topic=f.Text("topic")});
            else {formFail(f);return false;}
            return true;
        });
        static void formFail(FormViewModel f)=>f.Fail("Le temps réel doit être indiqué en minutes entières.");
        form.AddChoice("session","Séance",rows.Select(r=>new ChoiceItem(r.SessionId.ToString(),$"{r.WeekStart!.Value.AddDays(r.Day-1):dd/MM} · {r.StartMinute/60:00}h{r.StartMinute%60:00} · {r.Course}")).ToList(),required:true);
        if(delegation)
        {
            var people=await shell.Api.GetFreshAsync<List<LeadershipPerson>>("api/direction-pedagogique/personnel");
            form.AddChoice("person","Remplaçant",people.Select(p=>new ChoiceItem(p.Id.ToString(),p.Name)).ToList(),required:true);form.Add("reason","Motif",required:true);
        }
        else {form.Add("minutes","Minutes réellement prestées",value:"50",required:true);form.Add("topic","Matière effectivement abordée",required:true);}
        await shell.Ask(form);
    }
}
