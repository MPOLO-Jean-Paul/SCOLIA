using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using AndroidX.Work;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AndroidUri = Android.Net.Uri;
#if SCOLIA_OWNER
using Resource = JPServices.Owner.Android.Resource;
#endif

namespace Scolia.Mobile;

/// <summary>
/// Mise à jour des APK SCOLIA publiés sur GitHub Releases. Le contrôle peut être différé par Android.
/// Aucun téléchargement sans consentement : l'utilisateur approuve le téléchargement (taille affichée),
/// puis Android demande son autorisation pour installer la mise à jour.
/// </summary>
public static class AndroidAppUpdates
{
    private const string LatestRelease = AndroidUpdateProfile.Api;
    private const string ReleasesPath = "/MPOLO-Jean-Paul/SCOLIA/releases/download/";
    private const string Store = "scolia-updates";
    private const string ReleaseKey = "release";
    private const string LastCheckKey = "last-check-utc";
    private const string DownloadIdKey = "download-id";
    private const string FileNameKey = "file-name";
    private const string DigestKey = "sha256";
    private const string DownloadVersionKey = "download-version";
    private const string DownloadStartedAtKey = "download-started-at";
    private const string LastStatusKey = "last-check-result";
    private const string NotifiedKey = "notified-version";
    private const string Channel = "scolia-mises-a-jour";
    private const string InstallChannel = "scolia-installation";
    private const int NotificationId = 39124;
    private const int InstallNotificationId = 39125;
    private const int DownloadSuccessStatus = UpdateCompletionPolicy.Successful;
    private const int DownloadFailureStatus = UpdateCompletionPolicy.Failed;
    private const long MaxApkBytes = 350L * 1024 * 1024;
    // Le contrôle en ouvrant SCOLIA doit voir une publication récente ; WorkManager
    // reste à 6 h pour économiser la batterie hors de l'application.
    // Les ouvertures contrôlent une publication fraîche sans attendre quinze minutes.
    // WorkManager conserve un intervalle de six heures pour la batterie.
    private const long CheckSeconds = 2 * 60;
    private const string DeferredVersionKey = "deferred-version";
    private const string DeferredUntilKey = "deferred-until";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly SemaphoreSlim CheckGate = new(1, 1);
    private static readonly SemaphoreSlim VerificationGate = new(1, 1);
    private static string? promptedVersion;
    private static bool waitingForInstallPermission;
    private static bool installDialogOpen;
    private static WeakReference<Activity>? foregroundActivity;
    private static CancellationTokenSource? foregroundDownloadWatch;
    private static WeakReference<UpdateBar>? updateBar;
    private static long progressDownloadId, progressExpectedBytes;
    private static string? lastDownloadMessage;

    internal sealed record Release(string Version, string DownloadUrl, string Sha256, long Size);

    private static ISharedPreferences Preferences(Context context) =>
        context.GetSharedPreferences(Store, FileCreationMode.Private)!;

    private static bool IsOfficialPackage(Context context) =>
        string.Equals(context.PackageName, AndroidUpdateProfile.Package, StringComparison.Ordinal);

    public static void Schedule(Context context)
    {
        if (!IsOfficialPackage(context)) return;
        var constraints = new Constraints.Builder()
            .SetRequiredNetworkType(NetworkType.Connected)!.Build();
        var periodic = new PeriodicWorkRequest.Builder(
                typeof(AndroidAppUpdateWorker), 6, Java.Util.Concurrent.TimeUnit.Hours!)
            .SetConstraints(constraints)!.Build();
        WorkManager.GetInstance(context).EnqueueUniquePeriodicWork(
            "scolia-apk-updates", ExistingPeriodicWorkPolicy.Keep!, periodic);
    }

    public static void OnResume(Activity activity)
    {
        if (!IsOfficialPackage(activity)) return;
        foregroundActivity = new WeakReference<Activity>(activity);
        // Le broadcast Android est utile, mais n'est pas la seule source de vérité :
        // en cas de signal perdu, un contrôle léger du statut déclenche la fenêtre Installer.
        if (Preferences(activity).GetLong(DownloadIdKey, 0) > 0)
            StartForegroundDownloadWatch(activity);
        _ = ResumeAsync(activity);
    }

    public static void OnPause(Activity activity)
    {
        CloseDownloadProgress();
        if (foregroundActivity?.TryGetTarget(out var shown) == true && ReferenceEquals(shown, activity))
        {
            foregroundActivity = null;
            StopForegroundDownloadWatch();
        }
        // Un dialogue disparu avec l'activité ne doit jamais bloquer
        // les prochaines propositions de téléchargement ou d'installation.
        installDialogOpen = false;
        promptedVersion = null;
    }

    private static bool IsForeground(Activity activity) =>
        foregroundActivity?.TryGetTarget(out var shown) == true
        && ReferenceEquals(shown, activity)
        && !activity.IsFinishing && !activity.IsDestroyed;

    private static void StopForegroundDownloadWatch()
    {
        var previous = foregroundDownloadWatch;
        foregroundDownloadWatch = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    private static void StartForegroundDownloadWatch(Activity activity)
    {
        StopForegroundDownloadWatch();
        var source = new CancellationTokenSource();
        foregroundDownloadWatch = source;
        _ = WatchDownloadAsync(activity, source.Token);
    }

    private static int? DownloadStatus(Context context, long id)
        => ReadDownloadProgress(context, id)?.Status;

    private static UpdateDownloadProgress? ReadDownloadProgress(Context context, long id)
    {
        var manager = context.GetSystemService(Context.DownloadService) as DownloadManager;
        if (manager is null) return null;
        using var cursor = manager.InvokeQuery(new DownloadManager.Query().SetFilterById(id));
        if (cursor is null || !cursor.MoveToFirst()) return null;
        int status = cursor.GetColumnIndex(DownloadManager.ColumnStatus);
        int reason = cursor.GetColumnIndex(DownloadManager.ColumnReason);
        int received = cursor.GetColumnIndex(DownloadManager.ColumnBytesDownloadedSoFar);
        int total = cursor.GetColumnIndex(DownloadManager.ColumnTotalSizeBytes);
        return new UpdateDownloadProgress(status < 0 ? null : cursor.GetInt(status),
            reason < 0 ? 0 : cursor.GetInt(reason), received < 0 ? 0 : cursor.GetLong(received),
            total < 0 ? -1 : cursor.GetLong(total));
    }

    // Actif uniquement pendant le téléchargement et uniquement lorsque SCOLIA
    // est visible. Une fois terminé, vérification SHA-256 puis boîte de dialogue.
    private static async Task WatchDownloadAsync(Activity activity, CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested && IsForeground(activity))
            {
                var id = Preferences(activity).GetLong(DownloadIdKey, 0);
                if (id <= 0) return;
                var progress = ReadDownloadProgress(activity, id);
                var status = progress?.Status;
                if (progress is not null)
                    RefreshDownloadProgress(activity, id, progress);
                if (UpdateCompletionPolicy.NeedsForegroundCheck(
                    IsForeground(activity), id, status))
                {
                    await CheckDownloadSafelyAsync(activity);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), cancellation);
            }
        }
        catch (System.OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Suivi du téléchargement différé : {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// Notification reçue au MOMENT précis où Android finit le téléchargement.
    /// Si SCOLIA est visible, vérifier l'APK et afficher « Installer » immédiatement.
    /// En arrière-plan, Android interdit d'ouvrir arbitrairement une activité :
    /// une notification persistante ramène l'utilisateur à la même proposition.
    /// </summary>
    public static void DownloadCompleted(Context context, long downloadId)
    {
        if (downloadId <= 0 || Preferences(context).GetLong(DownloadIdKey, 0) != downloadId) return;
        // DownloadManager notifie aussi les échecs. Seul STATUS_SUCCESSFUL
        // peut déclencher l'installation ; hors premier plan, notification.
        var status = DownloadStatus(context, downloadId);
        Activity? screen = null;
        if (foregroundActivity?.TryGetTarget(out var visible) == true && IsForeground(visible))
            screen = visible;
        var action = UpdateCompletionPolicy.Decide(status, screen is not null);
        switch (action)
        {
            case UpdateCompletionAction.DownloadFailed:
                Report(context, "Échec du téléchargement de la mise à jour.");
                if (screen is not null) _ = CheckDownloadSafelyAsync(screen);
                break;
            case UpdateCompletionAction.PresentInstall:
                Report(context, "Téléchargement terminé. Vérification de l'APK avant installation.");
                if (screen is not null) _ = CheckDownloadSafelyAsync(screen);
                break;
            case UpdateCompletionAction.NotifyReady:
                Report(context, "Téléchargement terminé. Installation proposée à la reprise de SCOLIA.");
                NotifyInstallReady(context);
                break;
        }
    }

    private static async Task CheckDownloadSafelyAsync(Activity activity)
    {
        try { await CheckDownloadAsync(activity); }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Ouverture de l'installation différée : {ex}");
            Report(activity, "L'installation est disponible depuis la notification ou au prochain retour dans SCOLIA.");
            NotifyInstallReady(activity);
        }
    }

    /// <summary>Etat lisible de la vérification, même si Android a désactivé les notifications.</summary>
    public static string LastStatus(Context context) =>
        Preferences(context).GetString(LastStatusKey, null) ??
        "Aucune recherche effectuée. Ouvrez Mon compte puis Rechercher les mises à jour.";

    private static void Report(Context context, string message)
    {
        Preferences(context).Edit()!.PutString(LastStatusKey,
            $"{DateTime.Now:HH:mm} · {message}")!.Apply();
        Android.Util.Log.Info("SCOLIA-MAJ", message);
    }

    /// <summary>Commande visible « Vérifier les mises à jour » : interroge GitHub sans cache.</summary>
    public static async Task CheckNowAsync(Activity activity)
    {
        if (!IsOfficialPackage(activity)) return;
        try
        {
            // Toujours consulter GitHub, MEME si une ancienne version attend
            // deja son installation. L'APK courant reste disponible jusqu'a ce
            // que l'utilisateur approuve le telechargement de sa remplaçante.
            bool found = await CheckLatestAsync(activity, showDialog: true,
                forceRefresh: true, manual: true);
            var prefs = Preferences(activity);
            var latest = Deserialize(prefs.GetString(ReleaseKey, null));
            var pending = prefs.GetString(DownloadVersionKey, null);
            bool superseded = latest is not null && !string.IsNullOrEmpty(pending)
                && UpdateCompletionPolicy.IsNewerThanPending(latest.Version, pending);
            bool awaiting = await CheckDownloadAsync(activity, showInstallDialog: !superseded);
            if (!found && !awaiting)
                activity.RunOnUiThread(() => PresentBar(activity, "SCOLIA est à jour",
                    "Aucune version Android plus récente n’est disponible."));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
            or TaskCanceledException or Java.Lang.Exception or InvalidOperationException)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Contrôle manuel impossible : {ex.GetType().Name}");
            Report(activity, $"Recherche impossible : {ex.Message}");
            // Une coupure Internet ne doit pas masquer l'installation d'un APK
            // deja disponible et verifie localement.
            try
            {
                if (await CheckDownloadAsync(activity))
                {
                    Report(activity, "Recherche réseau indisponible ; APK déjà téléchargé toujours installable.");
                    return;
                }
            }
            catch (Exception pendingError) when (pendingError is IOException or Java.Lang.Exception
                or InvalidOperationException or UnauthorizedAccessException)
            {
                Android.Util.Log.Warn("SCOLIA-MAJ", $"Vérification locale différée : {pendingError.GetType().Name}");
            }
            activity.RunOnUiThread(() => PresentBar(activity, "Vérification indisponible",
                "Vérifiez Internet, puis réessayez. Les données de SCOLIA sont conservées.",
                "Réessayer", () => _ = CheckNowAsync(activity)));
        }
    }

    private static async Task ResumeAsync(Activity activity)
    {
        try
        {
            // Ne pas afficher les alertes pendant l'écran de lancement natif.
            // L'utilisateur ne les voyait pas lorsque le splash couvrait l'activité.
#if !SCOLIA_OWNER
            if (Scolia.Bureau.Infrastructure.Platform.StartupTask is { } startup)
            {
                try { await startup; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Android.Util.Log.Warn("SCOLIA-MAJ", $"Interface non prête : {ex.GetType().Name}");
                    return;
                }
            }
            // Le splash attend encore le dessin de la première page, l'animation du
            // logo, les points et leur fondu après StartupTask. Un délai fixe de
            // 700 ms pouvait donc encore afficher la fenêtre derrière cet écran.
            if (activity is MainActivity main)
            {
                while (main.IsStartupOverlayVisible && IsForeground(activity))
                    await Task.Delay(140);
            }
            else await Task.Delay(250);
#else
            await Task.Delay(250);
#endif
            if (!IsForeground(activity)) return;
            // Après l'autorisation « Installer des applications inconnues », reprendre
            // l'installation déjà consentie sans obliger à rechercher l'APK.
            if (waitingForInstallPermission)
            {
                waitingForInstallPermission = false;
                if (!OperatingSystem.IsAndroidVersionAtLeast(26)
                    || activity.PackageManager?.CanRequestPackageInstalls() == true)
                {
                    var prefs = Preferences(activity);
                    var path = UpdatePath(activity, prefs.GetString(FileNameKey, null) ?? "");
                    var digest = prefs.GetString(DigestKey, "") ?? "";
                    if (path is not null && File.Exists(path)
                        && Regex.IsMatch(digest, "^[a-fA-F0-9]{64}$")
                        && await Task.Run(() => VerifyDownloadedApk(activity, path, digest)))
                    {
                        if (IsForeground(activity)) OpenSystemInstaller(activity, path);
                        else NotifyInstallReady(activity);
                        return;
                    }
                }
                NotifyInstallReady(activity);
                return;
            }
            // Une installation déjà prête est affichée immédiatement, sans
            // attendre les délais d'Internet. Mais la recherche ne s'arrête
            // JAMAIS là : on consulte aussi GitHub lorsque l'APK est en attente.
            bool pending = await CheckDownloadAsync(activity);
            var activeId = Preferences(activity).GetLong(DownloadIdKey, 0);
            var activeStatus = activeId > 0 ? DownloadStatus(activity, activeId) : null;
            if (activeId > 0 && activeStatus is not DownloadSuccessStatus and not DownloadFailureStatus
                && Deserialize(Preferences(activity).GetString(ReleaseKey, null)) is { } downloading
                && downloading.Version == Preferences(activity).GetString(DownloadVersionKey, null))
                ShowDownloadProgress(activity, downloading);
            try { await CheckLatestAsync(activity, showDialog: !pending); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or
                JsonException or TaskCanceledException or Java.Lang.Exception or InvalidOperationException)
            {
                Android.Util.Log.Warn("SCOLIA-MAJ", $"Consultation GitHub reportée : {ex.GetType().Name}");
                Report(activity, "Vérification réseau reportée, mise à jour déjà téléchargée conservée.");
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException
            or TaskCanceledException or Java.Lang.Exception or InvalidOperationException)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Vérification reportée : {ex.GetType().Name} {ex.Message}");
            Report(activity, $"Connexion au service de mises à jour impossible ({ex.GetType().Name}).");
        }
    }

    /// <summary>Peut être appelée par l'interface ou le worker. Ne télécharge jamais un APK seule.</summary>
    internal static async Task<bool> CheckLatestAsync(Context context, bool showDialog,
        bool forceRefresh = false, bool manual = false)
    {
        // Pour une demande explicite, attendre le contrôle en cours au lieu
        // d'abandonner silencieusement pendant qu'un worker réseau travaille.
        if (manual) await CheckGate.WaitAsync();
        else if (!await CheckGate.WaitAsync(0)) return false;
        try
        {
            var prefs = Preferences(context);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!forceRefresh && now - prefs.GetLong(LastCheckKey, 0) < CheckSeconds)
            {
                var cached = Deserialize(prefs.GetString(ReleaseKey, null));
                if (cached is null || !IsNewer(context, cached.Version))
                {
                    ClearAvailableNotification(context);
                    return false;
                }
                HandleKnownRelease(context, cached, showDialog, manual);
                return true;
            }

            var release = await ReadReleaseAsync(context);
            // Ne pas saturer GitHub à chaque reprise d'activité ; en cas d'erreur réseau on réessaie.
            prefs.Edit()!.PutLong(LastCheckKey, now)!.Apply();
            if (release is null)
            {
                prefs.Edit()!.Remove(ReleaseKey)!.Apply();
                ClearAvailableNotification(context);
                Report(context, "Aucune version plus récente trouvée sur GitHub.");
                return false;
            }

            prefs.Edit()!.PutString(ReleaseKey, JsonSerializer.Serialize(release))!.Apply();
            HandleKnownRelease(context, release, showDialog, manual);
            return true;
        }
        finally { CheckGate.Release(); }
    }

    /// <summary>
    /// Ne pas re-proposer le telechargement d'une version deja presente dans
    /// DownloadManager. Continuer de consulter GitHub et signaler toute version
    /// qui devient superieure a celle qui attend l'installation.
    /// </summary>
    private static void HandleKnownRelease(Context context, Release release,
        bool showDialog, bool manual)
    {
        var prefs = Preferences(context);
        var pending = prefs.GetString(DownloadVersionKey, null);
        if (!UpdateCompletionPolicy.IsNewerThanPending(release.Version, pending))
        {
            var id = prefs.GetLong(DownloadIdKey, 0);
            var progress = id > 0 ? ReadDownloadProgress(context, id) : null;
            var action = UpdateCompletionPolicy.PendingAction(progress?.Status,
                prefs.GetLong(DownloadStartedAtKey, 0), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (action == PendingUpdateAction.OfferDownload)
            {
                if (id > 0) (context.GetSystemService(Context.DownloadService) as DownloadManager)?.Remove(id);
                ResetPending(context);
                Report(context, progress?.Message ?? "Ancien téléchargement introuvable. Vous pouvez le relancer.");
                if (showDialog && context is Activity retry) OfferUpdate(retry, release, manual);
                else NotifyOnce(context, release);
                return;
            }
            Report(context, $"Version {release.Version} · {progress!.Message}");
            if (action == PendingUpdateAction.Install && context is not Activity)
                NotifyInstallReady(context);
            else if (manual && context is Activity progressScreen && action == PendingUpdateAction.ShowProgress)
                ShowDownloadProgress(progressScreen, release);
            return;
        }
        Report(context, pending is null
            ? $"Version {release.Version} disponible sur GitHub."
            : $"Version {release.Version} plus récente que l'APK {pending} en attente.");
        if (showDialog && context is Activity screen) OfferUpdate(screen, release, manual);
        else NotifyOnce(context, release);
    }

    private static async Task<Release?> ReadReleaseAsync(Context context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("SCOLIA-Pro-Android/1.2");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
#if SCOLIA_OWNER
        var item = Scolia.Updates.OfficialUpdateFeed.Select(root, "scolia-owner-v", "SCOLIA_Console_", true, new Version(AndroidUpdateProfile.Version));
        return item is null ? null : new Release(item.Version.ToString(), item.Url.AbsoluteUri, item.Sha256, item.Size);
#else
        if (!root.TryGetProperty("tag_name", out var tagValue))
            throw new InvalidOperationException("La publication officielle n'indique pas sa version.");
        var tag = tagValue.GetString() ?? "";
        var version = Regex.Match(tag, @"(?<!\d)(\d+)\.(\d+)\.(\d+)(?!\d)");
        if (!version.Success)
            throw new InvalidOperationException("La version GitHub officielle est invalide.");
        if (!IsNewer(context, version.Value)) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("La nouvelle publication ne contient aucun APK vérifiable.");

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!Regex.IsMatch(name, @"^SCOLIA_Pro_\d+\.\d+\.\d+_Android\.apk$")) continue;
            var digest = asset.TryGetProperty("digest", out var hashValue) ? hashValue.GetString() ?? "" : "";
            if (!Regex.IsMatch(digest, @"^sha256:[a-fA-F0-9]{64}$")) continue; // refuser un fichier invérifiable
            long size = asset.GetProperty("size").GetInt64();
            if (size < 1024 * 1024 || size > MaxApkBytes) continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!TrustedDownload(url)) continue;
            return new Release(version.Value, url, digest[7..].ToUpperInvariant(), size);
        }
        // Une release existe mais l'APK ou son empreinte n'est pas encore validé.
        // Un faux message « déjà à jour » masquerait cette anomalie.
        throw new InvalidOperationException($"La version {version.Value} n'a pas d'APK Android vérifiable.");
#endif
    }

    private static bool TrustedDownload(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith(ReleasesPath, StringComparison.Ordinal)
        && uri.AbsolutePath.EndsWith(".apk", StringComparison.Ordinal);

    private static bool IsNewer(Context context, string candidate)
    {
        var installedName = context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.VersionName;
        // La distribution Android 1.2.91 a conservé par erreur « 1.2.90 » comme
        // versionName. L'assembly contient le bon numéro : ne jamais proposer
        // la même mise à jour en boucle lorsque le code installé est déjà récent.
        return UpdateCompletionPolicy.IsReleaseNewer(
            candidate, installedName, AndroidUpdateProfile.Version);
    }

    private static Release? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var release = JsonSerializer.Deserialize<Release>(json);
            return release is not null && TrustedDownload(release.DownloadUrl)
                && Regex.IsMatch(release.Sha256, "^[a-fA-F0-9]{64}$")
                && release.Size is > 1048576 and < MaxApkBytes ? release : null;
        }
        catch (JsonException) { return null; }
    }

    private static void OfferUpdate(Activity activity, Release release, bool manual = false)
    {
        if (activity.IsFinishing || activity.IsDestroyed) return;
        var prefs = Preferences(activity);
        if (!manual && prefs.GetString(DeferredVersionKey, null) == release.Version &&
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() < prefs.GetLong(DeferredUntilKey, 0))
        {
            // « Plus tard » masque le dialogue pendant 12 h, pas la recherche
            // ni l'indicateur de mise à jour dans Android.
            NotifyOnce(activity, release);
            return;
        }
        if (!manual && promptedVersion == release.Version) return;
        activity.RunOnUiThread(() =>
        {
            if (activity.IsFinishing || activity.IsDestroyed)
            {
                NotifyOnce(activity, release);
                return;
            }
            if (!manual && promptedVersion == release.Version) return;
            promptedVersion = release.Version;
            var mb = release.Size / (1024.0 * 1024.0);
            void Defer()
            {
                promptedVersion = null;
                prefs.Edit()!.PutString(DeferredVersionKey, release.Version)!
                    .PutLong(DeferredUntilKey, DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds())!.Apply();
                NotifyOnce(activity, release);
            }
            PresentBar(activity, $"SCOLIA {release.Version} disponible", $"Mise à jour officielle · {mb:F1} Mo",
                "Télécharger", () =>
                {
                    promptedVersion = null;
                    prefs.Edit()!.Remove(DeferredVersionKey)!.Remove(DeferredUntilKey)!.Apply();
                    StartDownload(activity, release);
                }, "Plus tard", Defer, onDismiss: Defer);
        });
    }

    private static void CloseDownloadProgress()
    {
        var previous = updateBar;
        updateBar = null;
        progressDownloadId = progressExpectedBytes = 0;
        if (previous?.TryGetTarget(out var bar) != true) return;
        try { bar.Close(); }
        catch (Java.Lang.Exception) { /* L'activité peut déjà être fermée. */ }
    }

    private static UpdateBar PresentBar(Activity activity, string title, string message,
        string? primary = null, Action? onPrimary = null, string? secondary = null, Action? onSecondary = null,
        string? third = null, Action? onThird = null, Action? onDismiss = null)
    {
        CloseDownloadProgress();
        var bar = UpdateBar.Show(activity, title, message, primary, onPrimary, secondary, onSecondary, third, onThird, onDismiss);
        updateBar = new WeakReference<UpdateBar>(bar);
        return bar;
    }

    // Scénarios visuels de l'émulateur : jamais activables sur le paquet distribué aux écoles.
    internal static void ShowValidationBar(Activity activity, string? stage)
    {
        if (activity.PackageName != "com.jpservices.scolia.nativevalidation" || stage is null) return;
        switch (stage)
        {
            case "available":
                PresentBar(activity, "SCOLIA · mise à jour disponible", "Version de validation · 124 Mo",
                    "Télécharger", () => ShowValidationBar(activity, "downloading"), "Plus tard", () => { });
                break;
            case "downloading":
                PresentBar(activity, "Téléchargement de SCOLIA", "41 Mo sur 124 Mo · Android continue en arrière-plan",
                    "Masquer", () => { }, "Navigateur", () => { }, "Relancer", () => { })
                    .SetProgress("41 Mo sur 124 Mo · Android continue en arrière-plan", 33);
                break;
            case "ready":
                PresentBar(activity, "SCOLIA prêt à installer", "Téléchargement terminé · APK vérifié",
                    "Installer", () => { }, "Plus tard", () => { });
                break;
        }
    }

    private static void ShowDownloadProgress(Activity activity, Release release)
    {
        activity.RunOnUiThread(() =>
        {
            if (!IsForeground(activity)) return;
            var id = Preferences(activity).GetLong(DownloadIdKey, 0);
            var progress = ReadDownloadProgress(activity, id) ?? new UpdateDownloadProgress(1, 0, 0, release.Size);
            if (progress.TotalBytes <= 0) progress = progress with { TotalBytes = release.Size };
            var bar = PresentBar(activity, $"Téléchargement SCOLIA {release.Version}", progress.Message,
                "Masquer", () => { }, AndroidUpdateProfile.BrowserLabel, () => OpenBrowserDownload(activity, release),
                "Relancer", () => StartDownload(activity, release));
            bar.SetProgress(progress.Message, progress.Percent);
            progressDownloadId = id;
            progressExpectedBytes = release.Size;
        });
    }

    private static void RefreshDownloadProgress(Activity activity, long id, UpdateDownloadProgress progress)
    {
        var message = progress.Message;
        if (message != lastDownloadMessage)
        {
            lastDownloadMessage = message;
            Report(activity, message);
        }
        activity.RunOnUiThread(() =>
        {
            if (id != progressDownloadId || updateBar?.TryGetTarget(out var bar) != true) return;
            var visible = progress.TotalBytes <= 0 && progressExpectedBytes > 0
                ? progress with { TotalBytes = progressExpectedBytes } : progress;
            bar.SetProgress(visible.Message, visible.Percent);
        });
    }

    private static void ShowDownloadFailure(Activity activity, Release release, string message)
    {
        activity.RunOnUiThread(() =>
        {
            if (activity.IsFinishing || activity.IsDestroyed) return;
            CloseDownloadProgress();
            promptedVersion = release.Version;
            PresentBar(activity, "Téléchargement interrompu", message,
                "Relancer", () => { promptedVersion = null; StartDownload(activity, release); },
                AndroidUpdateProfile.BrowserLabel, () => { promptedVersion = null; OpenBrowserDownload(activity, release); },
                onDismiss: () => promptedVersion = null);
        });
    }

    private static void ShowDownloadProblem(Activity activity, string message)
    {
        Report(activity, message);
        var release = Deserialize(Preferences(activity).GetString(ReleaseKey, null));
        if (release is not null) { ShowDownloadFailure(activity, release, message); return; }
        activity.RunOnUiThread(() =>
        {
            if (activity.IsFinishing || activity.IsDestroyed) return;
            CloseDownloadProgress();
            PresentBar(activity, "Téléchargement interrompu", message,
                "Réessayer", () => _ = CheckNowAsync(activity));
        });
    }

    private static string FreshDownloadAddress(Release release)
        => new UriBuilder(release.DownloadUrl) { Query = "scolia_update=" + Guid.NewGuid().ToString("N") }.Uri.AbsoluteUri;

    private static void OpenBrowserDownload(Activity activity, Release release)
    {
#if SCOLIA_OWNER
        CloseDownloadProgress();
        return;
#else
        if (!TrustedDownload(release.DownloadUrl)) return;
        try
        {
            var id = Preferences(activity).GetLong(DownloadIdKey, 0);
            if (id > 0 && DownloadStatus(activity, id) == DownloadSuccessStatus)
            {
                _ = CheckDownloadSafelyAsync(activity);
                return;
            }
            // Seul le lien HTTPS officiel est transmis. Android garde la vérification
            // obligatoire du certificat lors de l'installation choisie dans le navigateur.
            activity.StartActivity(new Intent(Intent.ActionView, AndroidUri.Parse(FreshDownloadAddress(release))));
            if (id > 0) (activity.GetSystemService(Context.DownloadService) as DownloadManager)?.Remove(id);
            ResetPending(activity);
            CloseDownloadProgress();
            Report(activity, $"Téléchargement officiel {release.Version} ouvert dans le navigateur.");
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException)
        {
            Report(activity, "Impossible d'ouvrir le navigateur de téléchargement.");
            PresentBar(activity, "Navigateur indisponible", "Android n’a pas pu ouvrir le lien officiel. Réessayez le téléchargement dans SCOLIA.",
                "Réessayer", () => StartDownload(activity, release));
        }
#endif
    }

    // Chaque tentative reçoit sa propre destination : un ancien téléchargement Android
    // peut encore libérer son fichier sans écraser ni supprimer celui de la nouvelle tentative.
    private static string UpdateFileName(string version) => $"SCOLIA-MiseAJour-{version}-{Guid.NewGuid():N}.apk";

    private static string? UpdatePath(Context context, string filename)
    {
        if (!Regex.IsMatch(filename, @"^SCOLIA-MiseAJour-\d+\.\d+\.\d+(?:-[a-f0-9]{32})?\.apk$")) return null;
        var folder = context.GetExternalFilesDir(Android.OS.Environment.DirectoryDownloads)?.AbsolutePath;
        return folder is null ? null : Path.Combine(folder, filename);
    }

    private static void StartDownload(Activity activity, Release release)
    {
        try
        {
            if (!TrustedDownload(release.DownloadUrl)) throw new InvalidOperationException("Lien officiel invalide.");
            var prefs = Preferences(activity);
            var previousId = prefs.GetLong(DownloadIdKey, 0);
            if (prefs.GetString(DownloadVersionKey, null) == release.Version && previousId > 0
                && DownloadStatus(activity, previousId) == DownloadSuccessStatus)
            {
                _ = CheckDownloadSafelyAsync(activity);
                return;
            }
            var filename = UpdateFileName(release.Version);
            var path = UpdatePath(activity, filename)
                ?? throw new IOException("Dossier de téléchargement Android introuvable.");
            if (File.Exists(path)) File.Delete(path);
            var downloadManager = (DownloadManager?)activity.GetSystemService(Context.DownloadService)
                ?? throw new IOException("Le gestionnaire de téléchargement n'est pas disponible.");
            var request = new DownloadManager.Request(AndroidUri.Parse(FreshDownloadAddress(release)));
            request.AddRequestHeader("User-Agent", "SCOLIA-Pro-Android/" + AndroidUpdateProfile.Version);
            request.AddRequestHeader("Cache-Control", "no-cache");
            request.SetTitle($"{AndroidUpdateProfile.Product} {release.Version}");
            request.SetDescription("Mise à jour officielle — installation après vérification");
            request.SetMimeType("application/vnd.android.package-archive");
            request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
            request.SetAllowedOverMetered(true);
            request.SetDestinationInExternalFilesDir(activity, Android.OS.Environment.DirectoryDownloads, filename);
            var id = downloadManager.Enqueue(request);
            var previousFile = UpdatePath(activity, prefs.GetString(FileNameKey, "") ?? "");
            prefs.Edit()!
                .PutLong(DownloadIdKey, id)!
                .PutString(FileNameKey, filename)!
                .PutString(DigestKey, release.Sha256)!
                .PutString(DownloadVersionKey, release.Version)!
                .PutLong(DownloadStartedAtKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds())!
                .Apply();
            // Remplacer un ancien APK uniquement apres le consentement explicite
            // et l'enregistrement du nouveau téléchargement. Ne pas accumuler
            // d'anciens APK ni conserver une notification d'installation obsolète.
            if (previousId > 0 && previousId != id)
                downloadManager.Remove(previousId);
            if (previousFile is not null && previousFile != path)
            {
                try { if (File.Exists(previousFile)) File.Delete(previousFile); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Le gestionnaire Android peut encore libérer le fichier. */ }
            }
            (activity.GetSystemService(Context.NotificationService) as NotificationManager)?
                .Cancel(InstallNotificationId);
            ClearAvailableNotification(activity);
            // Ne pas dépendre exclusivement du broadcast DOWNLOAD_COMPLETE.
            if (IsForeground(activity)) StartForegroundDownloadWatch(activity);
            Report(activity, $"Téléchargement de la mise à jour {release.Version} lancé.");
            ShowDownloadProgress(activity, release);
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Report(activity, $"Téléchargement impossible : {ex.Message}");
            ShowDownloadFailure(activity, release, "Android n'a pas pu démarrer le téléchargement. Vérifiez la connexion et l'espace libre, puis réessayez.");
        }
    }

    private static async Task<bool> CheckDownloadAsync(Activity activity, bool showInstallDialog = true)
    {
        var pref = Preferences(activity);
        var id = pref.GetLong(DownloadIdKey, 0);
        if (id <= 0) return false;
        var pendingVersion = pref.GetString(DownloadVersionKey, null);
        var installedVersion = activity.PackageManager?.GetPackageInfo(activity.PackageName!, 0)?.VersionName;
        if (UpdateCompletionPolicy.AlreadyInstalled(pendingVersion, installedVersion,
            AndroidUpdateProfile.Version))
        {
            var cachedFile = UpdatePath(activity, pref.GetString(FileNameKey, "") ?? "");
            if (cachedFile is not null)
            {
                try { if (File.Exists(cachedFile)) File.Delete(cachedFile); }
                catch (IOException) { /* Un cache supprimable au prochain nettoyage. */ }
            }
            ResetPending(activity);
            ClearAvailableNotification(activity);
            pref.Edit()!.Remove(DeferredVersionKey)!.Remove(DeferredUntilKey)!.Apply();
            Report(activity, "Mise à jour déjà installée. Cache de téléchargement nettoyé.");
            return false;
        }
        var downloadManager = activity.GetSystemService(Context.DownloadService) as DownloadManager;
        if (downloadManager is null) return false;
        var progress = ReadDownloadProgress(activity, id);
        var state = progress?.Status;
        if (state is null)
        {
            activity.RunOnUiThread(CloseDownloadProgress);
            ResetPending(activity);
            return false;
        }
        var status = state.Value;
        if (status == DownloadFailureStatus)
        {
            var message = progress!.Message;
            downloadManager.Remove(id);
            ResetPending(activity);
            ShowDownloadProblem(activity, message);
            return false;
        }
        if (status != DownloadSuccessStatus)
        {
            long started = pref.GetLong(DownloadStartedAtKey, 0);
            // Le reseau mobile peut etre interrompu plusieurs jours. Ne pas
            // detruire le téléchargement apres six heures : Android sait le
            // reprendre et la recherche de nouvelles versions continue quand meme.
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (UpdateCompletionPolicy.IsStalePendingDownload(started, now))
            {
                downloadManager.Remove(id);
                activity.RunOnUiThread(CloseDownloadProgress);
                ResetPending(activity);
                Report(activity, "Un ancien téléchargement interrompu a été nettoyé.");
                return false;
            }
            return true;
        }

        if (!await VerificationGate.WaitAsync(0)) return true;
        try
        {
            var file = pref.GetString(FileNameKey, null) ?? "";
            var path = UpdatePath(activity, file);
            var hash = pref.GetString(DigestKey, "") ?? "";
            var version = pref.GetString(DownloadVersionKey, "") ?? "";
            if (path is null || !File.Exists(path) || !Regex.IsMatch(hash, "^[a-fA-F0-9]{64}$"))
            {
                downloadManager.Remove(id);
                ResetPending(activity);
                ShowDownloadProblem(activity, "Le fichier de mise à jour n'est plus disponible sur le téléphone. Relancez son téléchargement.");
                return false;
            }
            var valid = await Task.Run(() => VerifyDownloadedApk(activity, path, hash));
            if (!valid)
            {
                try { File.Delete(path); } catch (IOException) { }
                downloadManager.Remove(id);
                ResetPending(activity);
                ShowDownloadProblem(activity, "La vérification du fichier APK a échoué, ou sa version est déjà dépassée. L'installation est bloquée ; vous pouvez retélécharger le fichier officiel.");
                return false;
            }
            if (!IsForeground(activity) || !showInstallDialog)
            {
                NotifyInstallReady(activity);
                return true;
            }
            if (installDialogOpen) return true;
            // Marquer AVANT RunOnUiThread : broadcast et surveillance ne doivent
            // pas programmer plusieurs fenêtres « Installer » simultanément.
            installDialogOpen = true;
            activity.RunOnUiThread(() =>
            {
                CloseDownloadProgress();
                if (!IsForeground(activity))
                {
                    installDialogOpen = false;
                    NotifyInstallReady(activity);
                    return;
                }
                try
                {
                    Report(activity, $"{AndroidUpdateProfile.Product} {version} est vérifié et prêt à installer.");
                    PresentBar(activity, $"SCOLIA {version} prêt à installer", "Téléchargement terminé · APK vérifié",
                        "Installer", () => { installDialogOpen = false; OpenSystemInstaller(activity, path); },
                        "Plus tard", () => { installDialogOpen = false; NotifyInstallReady(activity); },
                        onDismiss: () => { installDialogOpen = false; NotifyInstallReady(activity); });
                }
                catch (Java.Lang.Exception ex)
                {
                    installDialogOpen = false;
                    Android.Util.Log.Warn("SCOLIA-MAJ", $"Boîte d'installation reportée : {ex.Message}");
                    NotifyInstallReady(activity);
                }
            });
            return true;
        }
        finally { VerificationGate.Release(); }
    }

    private static bool VerifyDownloadedApk(Context context, string path, string digest)
    {
        try
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 1024 * 1024 || fs.Length > MaxApkBytes) return false;
            var actual = Convert.ToHexString(SHA256.HashData(fs));
            if (!actual.Equals(digest, StringComparison.OrdinalIgnoreCase)) return false;
            var packageManager = context.PackageManager;
            var archive = packageManager?.GetPackageArchiveInfo(path, 0);
            var current = packageManager?.GetPackageInfo(context.PackageName!, 0);
            if (archive?.PackageName != context.PackageName || current is null) return false;
            long candidateCode = OperatingSystem.IsAndroidVersionAtLeast(28) ? archive.LongVersionCode : archive.VersionCode;
            long currentCode = OperatingSystem.IsAndroidVersionAtLeast(28) ? current.LongVersionCode : current.VersionCode;
            return candidateCode > currentCode; // Android vérifie également que le certificat de signature reste identique.
        }
        catch (Exception ex) when (ex is IOException or Java.Lang.Exception or UnauthorizedAccessException)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Vérification APK : {ex.GetType().Name}");
            return false;
        }
    }

    private static void OpenSystemInstaller(Activity activity, string path)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26) &&
                activity.PackageManager?.CanRequestPackageInstalls() == false)
            {
                waitingForInstallPermission = true;
                var permission = new Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
                    AndroidUri.Parse($"package:{activity.PackageName}"));
                activity.StartActivity(permission);
                return;
            }
            waitingForInstallPermission = false;
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(activity,
                $"{activity.PackageName}.fichiers", new Java.IO.File(path));
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "application/vnd.android.package-archive");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            activity.StartActivity(intent); // confirmation explicite Android, jamais installation invisible
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException or Java.Lang.IllegalArgumentException)
        {
            Toast.MakeText(activity, $"Android n'a pas pu ouvrir l'installateur : {ex.Message}", ToastLength.Long)?.Show();
        }
    }

    private static void ResetPending(Context ctx)
    {
        Preferences(ctx).Edit()!.Remove(DownloadIdKey)!.Remove(FileNameKey)!
            .Remove(DigestKey)!.Remove(DownloadVersionKey)!
            .Remove(DownloadStartedAtKey)!.Apply();
        installDialogOpen = false;
        (ctx.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(InstallNotificationId);
    }

    /// <summary>Message Android utilisable même quand l'activité SCOLIA n'est plus affichée.</summary>
    private static void NotifyInstallReady(Context context)
    {
        var version = Preferences(context).GetString(DownloadVersionKey, null);
        if (string.IsNullOrWhiteSpace(version)) return;
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            manager.CreateNotificationChannel(new NotificationChannel(
                InstallChannel, "Installation des mises à jour SCOLIA", NotificationImportance.High));
        var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? "");
        if (open is null) return;
        open.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        var action = PendingIntent.GetActivity(context, 1, open,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(context, InstallChannel)
            : new Notification.Builder(context);
        builder.SetSmallIcon(Resource.Mipmap.icon)
            .SetContentTitle($"{AndroidUpdateProfile.Product} {version} — téléchargement terminé")
            .SetContentText("Touchez pour vérifier l'APK et afficher le bouton Installer.")
            .SetContentIntent(action)
            .SetOnlyAlertOnce(true)
            .SetOngoing(true)
            .SetAutoCancel(false);
        manager.Notify(InstallNotificationId, builder.Build());
    }

    private static void ClearAvailableNotification(Context context)
    {
        (context.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(NotificationId);
        Preferences(context).Edit()!.Remove(NotifiedKey)!.Apply();
    }

    private static void NotifyOnce(Context context, Release release)
    {
        // Une notification supprimée par l'utilisateur peut réapparaître au
        // prochain contrôle planifié, jusqu'à installation effective. Pas
        // d'alerte sonore à chaque passage : SetOnlyAlertOnce.
        var prefs = Preferences(context);
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            manager.CreateNotificationChannel(new NotificationChannel(
                Channel, "Mises à jour " + AndroidUpdateProfile.Product, NotificationImportance.Default));
        var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? "");
        if (open is null) return;
        open.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        var action = PendingIntent.GetActivity(context, 0, open,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(context, Channel) : new Notification.Builder(context);
        builder.SetSmallIcon(Resource.Mipmap.icon)
            .SetContentTitle($"{AndroidUpdateProfile.Product} {release.Version} disponible")
            .SetContentText("Touchez pour télécharger la mise à jour depuis SCOLIA.")
            .SetContentIntent(action)
            .SetOnlyAlertOnce(true)
            .SetAutoCancel(false);
        manager.Notify(NotificationId, builder.Build());
        prefs.Edit()!.PutString(NotifiedKey, release.Version)!.Apply();
    }
}

/// <summary>Vérifie les mises à jour à intervalles espacés lorsque le réseau est disponible.</summary>
#if SCOLIA_OWNER
[Android.Runtime.Register("com/jpservices/scolia/owner/AppUpdateWorker")]
#else
[Android.Runtime.Register("com/jpservices/scolia/AppUpdateWorker")]
#endif
public sealed class AndroidAppUpdateWorker : Worker
{
    public AndroidAppUpdateWorker(Context context, WorkerParameters parameters) : base(context, parameters) { }

    public override Result DoWork()
    {
        try
        {
            AndroidAppUpdates.CheckLatestAsync(ApplicationContext, showDialog: false)
                .GetAwaiter().GetResult();
            return Result.InvokeSuccess();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        { return Result.InvokeRetry(); }
        catch (Exception ex) when (ex is Java.Lang.Exception or JsonException or InvalidOperationException)
        {
            Android.Util.Log.Warn("SCOLIA-MAJ", $"Mises à jour différées : {ex.Message}");
            return Result.InvokeFailure();
        }
    }
}
