using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Provider;
using Scolia.Bureau.Infrastructure;
using AndroidUri = Android.Net.Uri;

namespace Scolia.Mobile;

/// <summary>
/// Téléphone serveur : SCOLIA doit continuer à répondre aux autres postes écran éteint, application réduite.
/// Le service au premier plan et le verrou CPU limitent la suspension ; il faut en plus qu'Android ne le freine
/// pas pour économiser la batterie. Certaines marques ajoutent leur propre gestionnaire : SCOLIA indique où le régler.
/// </summary>
public static class AndroidBackground
{
    private static bool askedThisLaunch;

    /// <summary>Vrai quand Android laisse SCOLIA hors des économies de batterie.</summary>
    public static bool IsAllowed(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(23)) return true;
        try
        {
            return context.GetSystemService(Context.PowerService) is PowerManager power
                && power.IsIgnoringBatteryOptimizations(context.PackageName);
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
        { return false; }
    }

    /// <summary>État réel des restrictions Android. L'autorisation batterie
    /// n'est pas une permission visible avec le micro et la localisation.</summary>
    public static HostPowerState ReadState(Context context)
    {
        bool? exempt = null, restricted = null, standbyRestricted = null, saver = null, dataRestricted = null;
        var network = "non vérifié";
        try
        {
            if (context.GetSystemService(Context.PowerService) is PowerManager power)
            {
                exempt = !OperatingSystem.IsAndroidVersionAtLeast(23) || power.IsIgnoringBatteryOptimizations(context.PackageName);
                saver = power.IsPowerSaveMode;
                standbyRestricted = OperatingSystem.IsAndroidVersionAtLeast(34)
                    ? power.IsLowPowerStandbyEnabled && !power.IsExemptFromLowPowerStandby
                    : OperatingSystem.IsAndroidVersionAtLeast(33) && power.IsLowPowerStandbyEnabled;
            }
            restricted = !OperatingSystem.IsAndroidVersionAtLeast(28) ? false :
                context.GetSystemService(Context.ActivityService) is ActivityManager manager ? manager.IsBackgroundRestricted : null;
            if (context.GetSystemService(Context.ConnectivityService) is ConnectivityManager connectivity)
            {
                dataRestricted = OperatingSystem.IsAndroidVersionAtLeast(24) &&
                    connectivity.RestrictBackgroundStatus == RestrictBackgroundStatus.Enabled;
                var active = connectivity.ActiveNetwork;
                var capabilities = active is null ? null : connectivity.GetNetworkCapabilities(active);
                network = capabilities is null ? "aucun réseau par défaut" :
                    capabilities.HasTransport(TransportType.Vpn) ? "VPN" :
                    capabilities.HasTransport(TransportType.Wifi) ? "Wi-Fi" :
                    capabilities.HasTransport(TransportType.Cellular) ? "mobile" : "autre";
            }
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
        { Android.Util.Log.Warn("SCOLIA-Serveur", $"Diagnostic batterie incomplet : {ex.GetType().Name}"); }
        return new HostPowerState(exempt, restricted, standbyRestricted, saver, dataRestricted, network);
    }

    public static bool IsDeviceIdle(Context context) => OperatingSystem.IsAndroidVersionAtLeast(23) &&
        context.GetSystemService(Context.PowerService) is PowerManager power && power.IsDeviceIdleMode;

    public static bool IsInteractive(Context context) =>
        context.GetSystemService(Context.PowerService) is PowerManager power && power.IsInteractive;

    /// <summary>Fenêtre explicite du système, seulement pour un serveur choisi par l'utilisateur.</summary>
    public static void Ask(Context context)
    {
        if (ConnectionStore.Load()?.Mode != ConnectionSettings.Local) return;
        if (IsAllowed(context)) OpenBatteryList(context);
        else RequestExemption(context);
    }

    private static bool RequestExemption(Context context) =>
        TryOpen(context, Settings.ActionRequestIgnoreBatteryOptimizations, package: true) ||
        TryOpenBatteryList(context);

    /// <summary>Une seule demande par lancement, et seulement sur le téléphone serveur.</summary>
    public static void AskOnceIfServer(Context context)
    {
        if (ConnectionStore.Load()?.Mode != ConnectionSettings.Local) return;
        AskOnce(context);
    }

    /// <summary>Le téléphone devient serveur : la demande vient tout de suite, une fois par lancement.</summary>
    public static void AskOnce(Context context)
    {
        if (askedThisLaunch || IsAllowed(context)) return;
        // Une surcouche peut refuser la fenêtre. Ne pas mémoriser un échec
        // comme une autorisation accordée ni masquer les raccourcis manuels.
        askedThisLaunch = RequestExemption(context);
    }

    /// <summary>Page de SCOLIA dans les réglages : batterie, démarrage automatique, notifications.</summary>
    public static void OpenSettings(Context context) =>
        _ = TryOpen(context, Settings.ActionApplicationDetailsSettings, package: true) ||
            TryOpen(context, Settings.ActionSettings);

    public static void OpenBatteryList(Context context) => _ = TryOpenBatteryList(context);

    private static bool TryOpenBatteryList(Context context) =>
        TryOpen(context, Settings.ActionIgnoreBatteryOptimizationSettings) ||
        TryOpen(context, Settings.ActionApplicationDetailsSettings, package: true) ||
        TryOpen(context, Settings.ActionSettings);

    private static bool TryOpen(Context context, string action, bool package = false)
    {
        try
        {
            using var intent = package
                ? new Intent(action, AndroidUri.Parse($"package:{context.PackageName}"))
                : new Intent(action);
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
            return true;
        }
        catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
        {
            Android.Util.Log.Warn("SCOLIA-Serveur", $"Réglage Android indisponible : {ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>Le réglage à vérifier selon la marque, là où Android seul ne suffit pas.</summary>
    public static string HintFor(string? manufacturer) => (manufacturer ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "tecno" or "infinix" or "itel" =>
            "Sur TECNO/Infinix/itel : le réglage batterie est distinct de la page Autorisations. Choisissez SCOLIA dans Optimisation de la batterie (Toutes les applis si nécessaire), puis Sans restriction. Vérifiez aussi le démarrage automatique (Phone Master selon modèle), l'économie d'énergie et le partage Wi-Fi. Évitez « Forcer l'arrêt » ou l'arrêt depuis les services actifs.",
        "xiaomi" or "redmi" or "poco" =>
            "Sur Xiaomi/Redmi/Poco : choisissez « Aucune restriction » pour SCOLIA dans Économiseur de batterie et autorisez le démarrage automatique. Le réglage est distinct des autorisations du micro et de la localisation.",
        "huawei" or "honor" =>
            "Sur ce téléphone, ouvrez aussi Batterie, Lancement d'applications : SCOLIA en gestion manuelle, tout autorisé.",
        "samsung" =>
            "Sur ce téléphone, mettez aussi SCOLIA dans « Applications jamais en veille », dans Batterie.",
        "oppo" or "realme" or "oneplus" or "vivo" =>
            "Sur ce téléphone, autorisez aussi le démarrage automatique et l'activité en arrière-plan de SCOLIA, dans Batterie.",
        _ => string.Empty,
    };
}
