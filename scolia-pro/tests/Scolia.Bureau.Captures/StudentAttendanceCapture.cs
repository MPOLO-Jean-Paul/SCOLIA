using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

internal static class StudentAttendanceCapture
{
    public static void Run(string output,bool dark)
    {
        Application.Current!.DataTemplates.Add(new ViewLocator());
        Preferences.MobileLayout=true;
        PlatformTheme.Apply(true);
        Platform.IsMobile=true;
        var school=Guid.NewGuid();var year=Guid.NewGuid();var promotion=Guid.NewGuid();
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        var names=new[]{"ALPHA RECETTE Marie","BETA RECETTE David","GAMMA RECETTE Anne","DELTA RECETTE Joseph"};
        var roster=new DailyAttendanceSheetDto(school,year,promotion,today,null,0,new string('A',64),false,true,true,
            names.Select((n,i)=>new DailyAttendanceRowDto(Guid.NewGuid().ToString("D"),n,i==0?"Present":null,false)).ToArray());
        var reply=new DailyAttendancePromotionsDto(school,year,today,[new(promotion,"INF1 (APC)","Première infirmière")]);
        var directory=Path.Combine(Path.GetTempPath(),"scolia-capture-presences",Guid.NewGuid().ToString("N"));
        try
        {
            // No network at all: load the actual native page from the encrypted fixture snapshots.
            var server=new Uri("https://fixture.invalid/");
            using var api=new ScoliaClient(server);
            var cache=new OfflineStore(server,directory){User="prof-recette"};
            cache.SavePage("api/enseignant/presences",JsonSerializer.Serialize(reply,Json.Options));
            cache.SavePage($"api/enseignant/presences/{promotion:D}",JsonSerializer.Serialize(roster,Json.Options));
            api.Offline=cache;
            typeof(ScoliaClient).GetField("online",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(api,false);
            var prefs=new Preferences {Animations=false,Tips=false,Theme=dark?"dark":"light"};
            var shell=new ShellViewModel(api,prefs);
            shell.ApplyInstallationStatus(configured:true);
            typeof(ShellViewModel).GetField("session",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(shell,
                new SessionDto(Guid.NewGuid(),"prof-recette","Professeur RECETTE","Enseignant","Enseignant",[Perm.MarksEncode],false,
                    "Établissement de démonstration","DEMO","2026-2027","FC","243",SchoolId:school));
            var page=new TeacherAttendancePage(shell);
            Wait(page.LoadAsync());
            page.Promotion=page.Promotions.Single();
            for(var i=0;i<150 && page.Rows.Count!=4;i++){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
            if(page.Rows.Count!=4||!page.CanEdit)throw new InvalidOperationException("Le registre réel n'a pas chargé la copie synthétique.");
            page.Rows[1].Mark("Absent");page.Rows[2].Mark("Retard");
            Wait(shell.Open(()=>page));
            var window=new MainWindow{DataContext=shell,Width=390,Height=844,MinWidth=0,MinHeight=0};
            window.Show();
            foreach(var (width,height) in new[]{(320,640),(390,844),(412,892)})
            {
                window.Width=width;window.Height=height;
                for(var i=0;i<10;i++){Dispatcher.UIThread.RunJobs();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Thread.Sleep(30);}
                var view=window.GetVisualDescendants().OfType<TeacherAttendanceView>().FirstOrDefault();
                if(view is null)throw new InvalidOperationException("L'écran de présence n'est pas affiché.");
                var buttons=view.GetVisualDescendants().OfType<Button>().Where(x=>x.Classes.Contains("attendancestatus")&&x.IsEffectivelyVisible).ToList();
                if(buttons.Count==0||buttons.Any(b=>b.Bounds.Width<44||b.Bounds.Height<43.5))throw new InvalidOperationException("Cibles tactiles insuffisantes.");
                var selected=buttons.Where(b=>b.Classes.Contains("chosen")).ToList();
                if(selected.Count!=3||selected.Any(b=>b.Content is not string c||!c.StartsWith("✓ ",StringComparison.Ordinal)))
                    throw new InvalidOperationException("Le pointage sélectionné doit avoir un libellé et une coche.");
                foreach(var (state,color) in new[]{("present","#186446"),("absent","#A42635"),("late","#865000")})
                {
                    var button=selected.Single(b=>b.Classes.Contains(state));
                    if(button.Background is not ISolidColorBrush brush||brush.Color!=Color.Parse(color))
                        throw new InvalidOperationException("La couleur sémantique du statut n'est pas appliquée : "+state);
                }
                using var frame=new RenderTargetBitmap(new PixelSize(width,height),new Vector(96,96));
                frame.Render(window);
                frame.Save(Path.Combine(output,$"appel-sortie-{width}x{height}-{(dark?"sombre":"clair")}.png"));
                Console.WriteLine($"OK {width}×{height}: registre de sortie natif, {buttons.Count} choix accessibles.");
            }
            window.Close();
        }
        finally{if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }

    private static void Wait(Task task)
    {
        var limit=DateTime.UtcNow.AddSeconds(20);
        while(!task.IsCompleted){if(DateTime.UtcNow>limit)throw new TimeoutException("Capture du registre.");Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
        task.GetAwaiter().GetResult();
    }
}
