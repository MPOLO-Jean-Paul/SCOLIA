using System.Reflection;
using System.Net;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;
using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Security;
using Scolia.Domain.School;

internal static class LeadershipCapture
{
    // Réponses synthétiques en mémoire : aucun serveur réel, accès réseau, identité ou données d'école.
    private sealed class Fixture : HttpMessageHandler
    {
        private readonly Guid course=Guid.NewGuid(),promotion=Guid.NewGuid(),teacher=Guid.NewGuid(),session=Guid.NewGuid();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;
            var week=TimetableRules.Monday(DateOnly.FromDateTime(DateTime.Today));
            object data=path switch
            {
                "/api/enseignant/horaire/semaine"=>new{weekStart=week,weekEnd=week.AddDays(6),grid=TimetableRules.ItmDefault(),rows=new[]{
                    new{id=Guid.NewGuid(),sessionId=session,courseId=course,promotionId=promotion,promotion="INF2",course="Anatomie et physiologie",teacherId=teacher,teacher="Enseignant RECETTE",section="INF",approach="APC",courseSemester=CourseSemester.S1,planningSemester=CourseSemester.S1,weekStart=week,day=1,startMinute=450,endMinute=500,room="Salle 2"},
                    new{id=Guid.NewGuid(),sessionId=Guid.NewGuid(),courseId=Guid.NewGuid(),promotionId=promotion,promotion="INF2",course="Communication en santé",teacherId=teacher,teacher="Enseignant RECETTE",section="INF",approach="APC",courseSemester=CourseSemester.S1,planningSemester=CourseSemester.S1,weekStart=week,day=2,startMinute=500,endMinute=550,room="Salle 3"}}},
                "/api/direction-pedagogique/avancement"=>new[]{
                    new{courseId=course,promotionId=promotion,promotion="INF2",section="INF",approach="APC",course="Anatomie et physiologie",semester=CourseSemester.S1,officialMinutes=5400m,scheduledMinutes=1500,declaredMinutes=1200,validatedMinutes=1000,plannedPercent=27.78m,validatedPercent=18.52m,plannedRemaining=3900m,plannedExcess=0m,validatedRemaining=4400m,validatedExcess=0m},
                    new{courseId=Guid.NewGuid(),promotionId=promotion,promotion="INF2",section="INF",approach="APC",course="Communication en santé",semester=CourseSemester.S1,officialMinutes=1800m,scheduledMinutes=600,declaredMinutes=500,validatedMinutes=450,plannedPercent=33.33m,validatedPercent=25m,plannedRemaining=1200m,plannedExcess=0m,validatedRemaining=1350m,validatedExcess=0m}},
                "/api/enseignant/horaire/grille"=>TimetableRules.ItmDefault(),
                _=>Array.Empty<object>()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(data,options:Json.Options)});
        }
    }
    public static void Run(string output,bool dark)
    {
        Application.Current!.DataTemplates.Add(new ViewLocator());
        foreach(var (width,height,mobile) in new[]{(320,640,true),(390,844,true),(1440,900,false)})
        {
            Preferences.MobileLayout=mobile;
            Platform.IsMobile=mobile;
            PlatformTheme.Apply(mobile);
            using var api=new ScoliaClient(new Uri("https://fixture.invalid/"));
            var field=typeof(ScoliaClient).GetField("http",BindingFlags.NonPublic|BindingFlags.Instance)!;
            ((HttpClient)field.GetValue(api)!).Dispose();
            field.SetValue(api,new HttpClient(new Fixture()){BaseAddress=api.Server});
            var shell=new ShellViewModel(api,new Preferences{Animations=false,Tips=false,Theme=dark?"dark":"light"});
            shell.ApplyInstallationStatus(configured:true);
            void RoleAs(Role role)
            {
                typeof(ShellViewModel).GetField("session",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(shell,
                    new SessionDto(Guid.NewGuid(),"recette","Responsable RECETTE",role.ToString(),Permissions.Label(role),
                        Permissions.For(role,institutionType:InstitutionProfiles.ItmIm).ToArray(),false,
                        "Institut de recette synthétique","RECETTE","2026-2027","FC","243",InstitutionType:InstitutionProfiles.ItmIm,SchoolId:Guid.NewGuid()));
                shell.RebuildRibbon();
            }
            RoleAs(Role.Proviseur);
            var window=new MainWindow{DataContext=shell,Width=width,Height=height,MinWidth=0,MinHeight=0};
            window.Show();
            Take("proviseur",new LeadershipHomePage(shell));
            Take("horaire",new LeadershipWeekPage(shell));
            Take("avancement",new LeadershipProgressPage(shell));
            RoleAs(Role.Prefet);Take("prefet",new LeadershipHomePage(shell));
            RoleAs(Role.Secretariat);Take("grille",new LeadershipGridPage(shell));
            window.Close();
            void Take(string name,PageViewModel page)
            {
                Wait(shell.Open(()=>page));
                for(var i=0;i<12;i++){Dispatcher.UIThread.RunJobs();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Thread.Sleep(30);}
                var view=window.GetVisualDescendants().OfType<UserControl>().FirstOrDefault(v=>ReferenceEquals(v.DataContext,page)&&v.IsEffectivelyVisible&&v is LeadershipHomeView or LeadershipListView);
                if(view is null)throw new InvalidOperationException("Écran natif absent : "+name);
                var cards=view.GetVisualDescendants().OfType<Button>().Where(b=>b.DataContext is LeadershipCard card&&ReferenceEquals(b.Command,card.Command)&&b.IsEffectivelyVisible&&b.Bounds.Width>0&&b.Bounds.Height>0).ToList();
                if(name is "proviseur" or "prefet")
                {
                    if(cards.Count==0)throw new InvalidOperationException("Aucune carte métier active.");
                    foreach(var card in cards)
                        if(card.Bounds.Height<43.5||card.Bounds.Width>view.Bounds.Width+1)
                            throw new InvalidOperationException($"Carte non accessible : {((LeadershipCard)card.DataContext!).Title}, {card.Bounds.Width}×{card.Bounds.Height}, vue {view.Bounds.Width}.");
                }
                if(page is LeadershipListPage p&&p.Rows.Count==0)throw new InvalidOperationException("Fixture métier non chargée.");
                var measuredWidth=(int)Math.Round(window.Bounds.Width);var measuredHeight=(int)Math.Round(window.Bounds.Height);
                using var frame=new RenderTargetBitmap(new PixelSize(measuredWidth,measuredHeight),new Vector(96,96));
                frame.Render(window);frame.Save(Path.Combine(output,$"direction-{name}-{measuredWidth}x{measuredHeight}-{(dark?"sombre":"clair")}.png"));
                Console.WriteLine($"OK {name} {measuredWidth}x{measuredHeight}");
            }
        }
    }
    private static void Wait(Task task)
    {
        var limit=DateTime.UtcNow.AddSeconds(30);
        while(!task.IsCompleted)
        {if(DateTime.UtcNow>limit)throw new TimeoutException("Capture direction.");Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
        task.GetAwaiter().GetResult();
    }
}
