using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using ScoliaPlatform = Scolia.Bureau.Infrastructure.Platform;

namespace Scolia.Mobile;

/// <summary>Écran de SCOLIA sur le téléphone. Le clavier pousse le formulaire vers le haut au lieu de le cacher.</summary>
[Activity(Label = MainActivity.DisplayLabel, Theme = "@style/ScoliaLaunchTheme", Icon = "@mipmap/icon", RoundIcon = "@mipmap/icon_round", MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = SoftInput.AdjustResize)]
public sealed class MainActivity : AvaloniaMainActivity
{
 #if SCOLIA_FLUTTER_EXPERIMENT
    internal const string DisplayLabel = "SCOLIA Flutter Validation";
#else
    internal const string DisplayLabel = "SCOLIA Phone";
#endif
    private static bool launchPresented;
    private StartupScreen? startup;
#if SCOLIA_FLUTTER_UI
    private FlutterActivityHost? flutterHost;
#endif

    // L'état réel du splash, pas une estimation basée sur un délai :
    // la vérification des mises à jour attend que cet écran ait disparu.
    internal bool IsStartupOverlayVisible => startup?.Parent is not null;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        StartupTrace.Mark("activity-enter");
        MobilePlatform.Attach(this);
        AndroidSpeech.Attach(this);
        AndroidCamera.Attach(this);
        AndroidQrScanner.Attach(this);
        AndroidAttendanceLocation.Attach(this);
        // Le fond du thème couvre aussi la préparation d'Avalonia dans base.OnCreate.
        base.OnCreate(savedInstanceState);
        StartupTrace.Mark("activity-base-complete");
#if SCOLIA_FLUTTER_MIGRATION_TEST
        FlutterMigrationProbe.Check(this);
#endif
        // Activer le service AVANT toute attente de synchronisation, d'écran de
        // connexion ou de chargement Avalonia. L'utilisateur peut toucher Accueil
        // immédiatement : l'hébergement reste indépendant de cette activité.
        try { Server.PhoneServer.Get(this).EnsureServingOnResume(); }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or
            Java.Lang.SecurityException or InvalidOperationException or IOException)
        { Android.Util.Log.Warn("SCOLIA-Serveur", $"Démarrage anticipé refusé : {ex.GetType().Name}"); }
        StartupTrace.Mark("host-early-requested");
        // Android 13+ : permission des notifications (encaissements et sauvegardes des autres postes).
        AndroidAlerts.AskPermission(this);
        // Une reprise d'activité déjà prête ne rejoue pas le lancement. Une rotation pendant la préparation le garde.
        if (!launchPresented || ScoliaPlatform.StartupTask is { IsCompletedSuccessfully: false })
        {
            var minimum = launchPresented ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250);
            startup = new StartupScreen(this);
            startup.Ready += () =>
            {
                // Une activité détruite pendant l'attente n'a pas encore présenté l'application.
                launchPresented = true;
                StartupTrace.Mark("usable-first-presentation");
                MobilePlatform.ScheduleAfterPresentation(this);
                AndroidAppUpdates.ShowValidationBar(this, Intent?.GetStringExtra("scolia-validation-update"));
            };
#if SCOLIA_FLUTTER_UI
            startup.Ready += OnNativeStartupReady;
#endif
            AddContentView(startup, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            // App.OnFrameworkInitializationCompleted est exécuté par AndroidApp.OnCreate avant l'activité.
            // Si cet invariant est rompu, afficher une erreur plutôt que retirer le logo prématurément.
            StartupTrace.Mark("native-splash-attached");
            startup.Begin(ScoliaPlatform.StartupTask ?? Task.FromException(new InvalidOperationException("L'initialisation SCOLIA n'est pas disponible.")), minimum);
        }
        else
            AndroidAppUpdates.ShowValidationBar(this, Intent?.GetStringExtra("scolia-validation-update"));
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        // Les états fictifs de mise à jour restent limités au paquet de test.
        if (PackageName != "com.jpservices.scolia.nativevalidation" ||
            intent?.GetStringExtra("scolia-validation-update") is not { } stage) return;
        Intent = intent;
        if (!IsStartupOverlayVisible) AndroidAppUpdates.ShowValidationBar(this, stage);
    }

#if SCOLIA_FLUTTER_UI
    private void OnNativeStartupReady() => flutterHost?.NativeStartupReady();
#endif

    protected override void OnResume()
    {
        StartupTrace.Mark("activity-resume-enter");
        base.OnResume();
        AndroidAlerts.SetForeground(true);
        ScoliaPlatform.NotifyPresentationChanged(true);
#if SCOLIA_FLUTTER_UI
        flutterHost ??= new FlutterActivityHost(this);
#endif
        startup?.SetActive(true);
        // La recherche du serveur sur le Wi-Fi a besoin de recevoir les réponses en diffusion.
        MobilePlatform.HoldMulticast(true);
        Security.AndroidBiometrics.Attach(this);
        AndroidSpeech.Attach(this);
        AndroidCamera.Attach(this);
        // Le retour au premier plan est un moment autorisé pour rétablir un service
        // Android interrompu. On n'attend pas la connexion du secrétariat ni
        // l'ouverture d'une page : les autres appareils dépendent de ce serveur.
        // Aucune action pour un appareil configuré comme client.
        try { Server.PhoneServer.Get(this).EnsureServingOnResume(); }
        catch (Exception ex) when (ex is Java.Lang.SecurityException or InvalidOperationException
            or System.IO.IOException or UnauthorizedAccessException)
        { Android.Util.Log.Warn("SCOLIA", $"Reprise du serveur différée : {ex.Message}"); }
        StartupTrace.Mark("host-resume-requested");
        // Après la reprise, réactualiser les indicateurs de disponibilité affichés
        // sur la page Réseau : ne pas montrer un état capturé avant la réparation.
        ScoliaPlatform.NotifyAppResumed();
        // Vérifier la disponibilité d'une nouvelle version et reprendre un téléchargement Android terminé.
        AndroidAppUpdates.OnResume(this);
        // Téléphone serveur encore freiné par les économies de batterie : Android le demande, une fois par lancement.
        try { AndroidBackground.AskOnceIfServer(this); }
        catch (Exception ex) { Android.Util.Log.Warn("SCOLIA", $"Demande batterie impossible : {ex.GetType().Name}"); }
        // Une erreur de WorkManager ne doit pas empêcher de revenir sur l'écran SCOLIA.
        // Au premier lancement, Ready le fait après le vrai dessin. Une reprise
        // d'écran déjà présenté programme le travail hors du thread d'interface.
        if (!IsStartupOverlayVisible) MobilePlatform.ScheduleAfterPresentation(this);
        StartupTrace.Mark("activity-resume-return");
#if SCOLIA_FLUTTER_UI
        flutterHost?.Resume();
#endif
    }

    protected override void OnPause()
    {
 #if SCOLIA_FLUTTER_UI
        flutterHost?.Pause();
#endif
        AndroidAppUpdates.OnPause(this);
        AndroidAlerts.SetForeground(false);
        ScoliaPlatform.NotifyPresentationChanged(false);
        startup?.SetActive(false);
        MobilePlatform.HoldMulticast(false);
        // Vérifier la connexion depuis le service, deux secondes APRÈS la disparition
        // de l'interface. La notification seule ne valide pas l'accessibilité du serveur.
        Server.ServeurScolia.CheckAfterInterfacePaused();
        // Ne jamais arrêter PhoneServer ni ServeurScolia ici : OnPause est déclenché
        // quand on affiche le bureau Android, le VPN, une notification ou un dialogue.
        Security.AndroidBiometrics.Detach(this);
        base.OnPause();
    }

    /// <summary>Accord du micro pour la recherche à la voix dans le téléphone, sans Internet.</summary>
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        if (AndroidSpeech.CompletePermission(requestCode, grantResults)) return;
        if (AndroidAttendanceLocation.CompletePermission(this, requestCode)) return;
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
    }

    /// <summary>Le texte dicté revient ici, puis part dans le champ de recherche.</summary>
    protected override void OnActivityResult(int requestCode, Result resultCode, Android.Content.Intent? data)
    {
        if (AndroidSpeech.Complete(requestCode, resultCode, data)) return;
        if (AndroidCamera.Complete(requestCode, resultCode, data)) return;
        base.OnActivityResult(requestCode, resultCode, data);
    }

    protected override void OnDestroy()
    {
 #if SCOLIA_FLUTTER_UI
        flutterHost?.Dispose();
        flutterHost = null;
#endif
#if SCOLIA_FLUTTER_UI
        if (startup is not null) startup.Ready -= OnNativeStartupReady;
#endif
        startup?.Close();
        startup = null;
        base.OnDestroy();
    }
}
