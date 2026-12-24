using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.Net;
using Android.OS;

namespace Scolia.Mobile.Server;

/// <summary>
/// Service de premier plan du téléphone serveur : tant qu'il tourne, Android garde SCOLIA en vie même écran éteint
/// ou application quittée, et la notification rappelle que les autres postes en dépendent. Le Wi-Fi reste éveillé
/// et reçoit les recherches des autres postes.
/// </summary>
// Le serveur maintient volontairement une connexion réseau vers des appareils
// autorisés : connectedDevice est le type Android prévu pour cette activité.
// android:stopWithTask est false par défaut. .NET Android ne propose pas cette
// propriété dans ServiceAttribute ; la recette contrôle le manifeste APK et
// l'accès HTTP après retrait effectif de la tâche.
[Service(Name = "com.jpservices.scolia.ServeurScolia", Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class ServeurScolia : Service
{
    private const string Channel = "serveur";
    private const int NotificationId = 5080;
    private const string ServiceClass = "com.jpservices.scolia.ServeurScolia";

    private static int active;
    private static int generation;
    internal static int Generation => System.Threading.Volatile.Read(ref generation);
    private static WeakReference<ServeurScolia>? activeInstance;
    private string currentStatus = "Démarrage de l'API scolaire…";

    /// <summary>
    /// L'état affiché correspond au diagnostic réel, pas à la seule présence du service.
    /// </summary>
    internal static void UpdateServerNotification(string status)
    {
        if (activeInstance?.TryGetTarget(out var service) != true || !IsActive) return;
        if (string.Equals(service.currentStatus, status, StringComparison.Ordinal)) return;
        service.currentStatus = status;
        try
        {
            if (service.GetSystemService(NotificationService) is NotificationManager manager)
                manager.Notify(NotificationId, service.BuildNotification());
        }
        catch (Java.Lang.Exception ex)
        { Android.Util.Log.Warn("SCOLIA-Serveur", $"Actualisation notification : {ex.GetType().Name}"); }
    }

    /// <summary>
    /// Le passage vers l'écran d'accueil Android déclenche un vrai test réseau
    /// après que l'activité est passée en arrière-plan, sans arrêter l'hébergement.
    /// </summary>
    internal static void CheckAfterInterfacePaused()
    {
        if (activeInstance?.TryGetTarget(out var service) == true)
            _ = service.VerifyAfterPauseAsync();
    }

    private async Task VerifyAfterPauseAsync()
    {
        // Android peut suspendre le dispatcher associé à l'interface.
        // Le délai de contrôle ne dépend jamais du contexte de l'activité.
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        if (IsActive) await VerifyServerAsync().ConfigureAwait(false);
    }
    /// <summary>Le service a effectivement été promu au premier plan Android.</summary>
    public static bool IsActive => System.Threading.Volatile.Read(ref active) != 0;

    /// <summary>Diagnostic du propre service dans les informations système.
    /// Android conserve cette API pour les interfaces de gestion de leurs propres services.</summary>
    internal static bool IsReportedForeground(Context context)
    {
        if (!IsActive) return false;
        try
        {
            if (context.GetSystemService(ActivityService) is not ActivityManager manager) return false;
#pragma warning disable CA1422 // Depuis API 26 : toujours autorisée pour les propres services, pour ce diagnostic.
            var running = manager.GetRunningServices(100);
#pragma warning restore CA1422
            return running?.Any(item => item.Service is { } component && component.PackageName == context.PackageName &&
                component.ClassName == ServiceClass && item.Foreground) == true;
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
        { return false; }
    }

    private readonly object resourcesGate = new();
    private PowerManager.WakeLock? awake;
    private WifiManager.WifiLock? wifi;
    private WifiManager.MulticastLock? multicast;
    // Ce contrôle vit dans le service, pas dans l'Activity. Il continue donc
    // lorsque l'écran s'éteint et ne recrée jamais inutilement une base.
    private System.Threading.Timer? serverWatchdog;
    private ConnectivityManager? connectivity;
    private ConnectivityManager.NetworkCallback? networkObserver;
    private ConnectivityManager.NetworkCallback? wifiObserver;

    public static void Begin(Context context)
    {
        var intent = new Intent(context, typeof(ServeurScolia));
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
        else context.StartService(intent);
    }

    public static void End(Context context) => context.StopService(new Intent(context, typeof(ServeurScolia)));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // Une invitation ou un changement de poste peut avoir désactivé l'hébergement
        // pendant qu'Android préparait le service. Ne jamais conserver un serveur
        // sur un appareil désormais client.
        if (Scolia.Bureau.Infrastructure.ConnectionStore.Load()?.Mode !=
            Scolia.Bureau.Infrastructure.ConnectionSettings.Local)
        {
            StopSelfResult(startId);
            return StartCommandResult.NotSticky;
        }

        var notification = BuildNotification();
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(NotificationId, notification, ForegroundService.TypeConnectedDevice);
            else StartForeground(NotificationId, notification);
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or Java.Lang.SecurityException or InvalidOperationException)
        {
            // Android 12+ peut refuser un lancement de premier plan trop tardif,
            // notamment depuis un contexte déjà en arrière-plan. Ne jamais
            // laisser croire qu'une notification active héberge les données.
            Android.Util.Log.Error("SCOLIA", $"Service serveur refusé par Android : {ex.Message}");
            PhoneServer.Get(ApplicationContext ?? this).ForegroundUnavailable(
                "Android n'a pas autorisé le service d'hébergement. Rouvrez SCOLIA et autorisez son activité en arrière-plan.");
            StopSelfResult(startId);
            return StartCommandResult.NotSticky;
        }
        // Une invocation redondante du service (retour d'activité) réaffirme
        // sa promotion sans invalider les tests en cours de la même instance.
        if (activeInstance?.TryGetTarget(out var previous) != true || !ReferenceEquals(previous, this))
            System.Threading.Interlocked.Increment(ref generation);
        System.Threading.Interlocked.Exchange(ref active, 1);
        activeInstance = new WeakReference<ServeurScolia>(this);
        Hold();
        // Si Android recrée le service après une récupération mémoire, rétablir aussi
        // le serveur de données. Une notification seule ne rendrait pas SCOLIA accessible.
        // Aucune tentative si ce téléphone est configuré comme simple client.
        try
        {
            if (Scolia.Bureau.Infrastructure.ConnectionStore.Load()?.Mode ==
                Scolia.Bureau.Infrastructure.ConnectionSettings.Local)
            {
                Scolia.Mobile.Security.AndroidSecrets.Initialize();
                PhoneServer.Get(ApplicationContext ?? this).RestoreAfterServiceRestart();
            }
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("SCOLIA", $"Serveur non restauré : {ex.Message}");
        }
        // Si une erreur locale coupe l'API alors que l'écran est éteint,
        // une vérification légère du serveur tente de la restaurer. La vérification
        // ne démarre ni Activity ni nouveau service de premier plan.
        serverWatchdog ??= new System.Threading.Timer(_ => _ = VerifyServerAsync(),
            null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45));
        // La liaison locale reste ouverte même quand la connexion Wi-Fi/4G change.
        // Le callback réseau vit dans le service, pas dans la fenêtre Android.
        RegisterNetworkObserver();
        // La reprise reste soumise au système Android et à l'alimentation de l'appareil.
        return StartCommandResult.Sticky;
    }

    /// <summary>
    /// Retirer la fenêtre de l'écran des applications récentes ne demande pas l'arrêt
    /// du serveur de l'établissement. Android garde le service au premier plan et
    /// sa notification ; l'utilisateur peut arrêter le serveur en changeant de mode
    /// ou en arrêtant explicitement le service système.
    /// </summary>
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        Android.Util.Log.Info("SCOLIA", "Interface retirée : le serveur reste hébergé en service de premier plan.");
        // Ne pas relancer un nouveau service depuis l'arrière-plan : celui-ci
        // reste promu et contrôle l'API après retrait effectif de la tâche.
        _ = VerifyAfterPauseAsync();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        var ownsHost = activeInstance?.TryGetTarget(out var registered) == true && ReferenceEquals(registered, this);
        if (ownsHost)
        {
            System.Threading.Interlocked.Exchange(ref active, 0);
            System.Threading.Interlocked.Increment(ref generation);
            activeInstance = null;
        }
        serverWatchdog?.Dispose();
        serverWatchdog = null;
        if (connectivity is not null)
            foreach (var observer in new[] { networkObserver, wifiObserver })
                if (observer is not null)
                    try { connectivity.UnregisterNetworkCallback(observer); }
                    catch (Exception ex) when (ex is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException)
                    { Android.Util.Log.Warn("SCOLIA", $"Observateur réseau retiré : {ex.GetType().Name}"); }
        networkObserver = null;
        wifiObserver = null;
        connectivity = null;
        Release();
        if (ownsHost)
            PhoneServer.Get(ApplicationContext ?? this).ForegroundUnavailable(
                "Service d'hébergement arrêté par Android ou par un changement de mode.");
        base.OnDestroy();
    }

    private async Task VerifyServerAsync()
    {
        try
        {
            if (!IsActive || activeInstance?.TryGetTarget(out var current) != true ||
                !ReferenceEquals(current, this)) return;
            // Android peut relâcher certaines ressources après de longues périodes
            // de veille ; le service récupère celles que le système autorise encore.
            Hold();
            await PhoneServer.Get(ApplicationContext ?? this).VerifyAndRecoverInBackgroundAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Android.Util.Log.Warn("SCOLIA", $"Contrôle d'hébergement différé : {ex.GetType().Name}"); }
    }

    private void RegisterNetworkObserver()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(24) ||
            GetSystemService(ConnectivityService) is not ConnectivityManager manager) return;
        connectivity = manager;
        // Le réseau par défaut peut être la 4G alors qu'un réseau local Wi-Fi
        // existe : ne pas déduire la présence du LAN du seul réseau par défaut.
        if (networkObserver is null)
            try
            {
                var observer = new HostNetworkCallback(this);
                manager.RegisterDefaultNetworkCallback(observer);
                networkObserver = observer;
            }
            catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
            { Android.Util.Log.Warn("SCOLIA", $"Observation du réseau par défaut indisponible : {ex.GetType().Name}"); }
        if (wifiObserver is null)
            try
            {
                var observer = new HostNetworkCallback(this);
                using var builder = new NetworkRequest.Builder();
                builder.AddTransportType(TransportType.Wifi);
                using var request = builder.Build()!;
                manager.RegisterNetworkCallback(request, observer);
                wifiObserver = observer;
            }
            catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
            { Android.Util.Log.Warn("SCOLIA", $"Observation Wi-Fi indisponible : {ex.GetType().Name}"); }
    }

    /// <summary>Une connexion disponible provoque une vérification sans redémarrer Kestrel à tort.</summary>
    private sealed class HostNetworkCallback(ServeurScolia host) : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Android.Net.Network network)
        {
            if (!IsActive) return;
            // Le retour du réseau ne redémarre pas Kestrel et n'interrompt pas
            // une connexion WSS qui fonctionne encore.
            Scolia.Bureau.Infrastructure.RemoteConnection.NotifyNetworkAvailable();
            _ = host.VerifyServerAsync();
        }

        public override void OnLost(Android.Net.Network network) => _ = host.VerifyServerAsync();

        public override void OnLinkPropertiesChanged(Android.Net.Network network, LinkProperties linkProperties)
            => _ = host.VerifyServerAsync();
    }

    private Notification BuildNotification()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && GetSystemService(NotificationService) is NotificationManager manager)
            manager.CreateNotificationChannel(new NotificationChannel(Channel, "Serveur de l'établissement", NotificationImportance.Low)
            {
                Description = "SCOLIA est actif : les autres postes de l'établissement travaillent sur ce téléphone.",
            });
        var open = PackageManager?.GetLaunchIntentForPackage(PackageName ?? string.Empty);
        var tap = open is null ? null : PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, Channel) : new Notification.Builder(this);
        var powerLine = AndroidBackground.ReadState(ApplicationContext ?? this).Ready
            ? "Restrictions Android connues non détectées ; accès depuis un autre appareil à vérifier."
            : "Vérifiez Batterie / arrière-plan dans Android.";
        builder.SetContentTitle("SCOLIA · serveur de l'établissement")
            .SetContentText(currentStatus)
            .SetStyle(new Notification.BigTextStyle().BigText($"{currentStatus}\n{powerLine}"))
            .SetSmallIcon(Resource.Mipmap.icon)
            .SetOngoing(true);
        if (tap is not null) builder.SetContentIntent(tap);
        // La permission batterie n'apparaît pas dans Autorisations Android.
        // Cette action ouvre le vrai écran système, sans accorder de droit.
        using var batteryIntent = new Intent(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings);
        batteryIntent.AddFlags(ActivityFlags.NewTask);
        var battery = PendingIntent.GetActivity(this, NotificationId + 1, batteryIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        if (battery is not null)
        {
            using var icon = Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Mipmap.icon);
            builder.AddAction(new Notification.Action.Builder(icon, "Batterie", battery).Build()!);
        }
        return builder.Build()!;
    }

    private void Hold()
    {
        lock (resourcesGate)
        {
            // Un callback réseau tardif ne doit pas reprendre les verrous
            // après la destruction de ce service.
            if (!IsActive || activeInstance?.TryGetTarget(out var instance) != true ||
                !ReferenceEquals(instance, this)) return;
            HoldResources();
        }
    }

    private void HoldResources()
    {
        // Une exception Wi-Fi dépendant du matériel ne doit ni tuer le service,
        // ni empêcher les autres verrous (CPU et découverte) d'être conservés.
        TryHold("CPU", () =>
        {
            if (awake is null && GetSystemService(PowerService) is PowerManager power)
            {
                awake = power.NewWakeLock(WakeLockFlags.Partial, "scolia:serveur");
                awake?.SetReferenceCounted(false);
            }
            if (awake?.IsHeld != true) awake?.Acquire();
        });
        TryHold("Wi-Fi", () =>
        {
            if (GetSystemService(WifiService) is not WifiManager manager) return;
            if (wifi is null)
            {
                // Sur Android 34+, FullHighPerf est converti en FullLowLatency ;
                // aucun de ces verrous ne garantit le Wi-Fi écran éteint.
#pragma warning disable CA1422 // FullHighPerf reste requis sur les anciennes versions d'Android.
                wifi = manager.CreateWifiLock(
                    OperatingSystem.IsAndroidVersionAtLeast(34)
                        ? Android.Net.WifiMode.FullLowLatency
                        : Android.Net.WifiMode.FullHighPerf,
                    "scolia:serveur");
#pragma warning restore CA1422
                wifi?.SetReferenceCounted(false);
            }
            if (wifi?.IsHeld != true) wifi?.Acquire();
        });
        TryHold("découverte", () =>
        {
            if (GetSystemService(WifiService) is not WifiManager manager) return;
            if (multicast is null)
            {
                multicast = manager.CreateMulticastLock("scolia:decouverte");
                multicast?.SetReferenceCounted(false);
            }
            if (multicast?.IsHeld != true) multicast?.Acquire();
        });
    }

    private static void TryHold(string resource, Action acquire)
    {
        try { acquire(); }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
        { Android.Util.Log.Warn("SCOLIA-Serveur", $"Verrou {resource} indisponible : {ex.GetType().Name}"); }
    }

    private void Release()
    {
        lock (resourcesGate)
        {
            if (awake?.IsHeld == true) awake.Release();
            if (wifi?.IsHeld == true) wifi.Release();
            if (multicast?.IsHeld == true) multicast.Release();
            awake?.Dispose();
            wifi?.Dispose();
            multicast?.Dispose();
            awake = null;
            wifi = null;
            multicast = null;
        }
    }
}
