using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Mobile;

internal static class AndroidAttendanceLocation
{
    private const int PermissionRequestStart = 4821;
    private const int PermissionRequestEnd = 4920;
    private static int permissionRequest = PermissionRequestStart;
    private static TaskCompletionSource<bool>? permission;
    private static Activity? permissionOwner;

    internal static void Attach(Activity activity)
    {
        if (permissionOwner is not null && !ReferenceEquals(activity, permissionOwner))
        {
            permission?.TrySetResult(false);
            permission = null;
            permissionOwner = null;
        }
        var screen = new WeakReference<Activity>(activity);
        Platform.LocateForAttendanceAsync = (maximumError, cancellationToken) => screen.TryGetTarget(out var owner) && !owner.IsDestroyed && !owner.IsFinishing
            ? LocateAsync(owner, maximumError, cancellationToken)
            : Task.FromException<StaffLocationFix>(new InvalidOperationException("Rouvrez le pointage sur le téléphone."));
    }

    internal static bool CompletePermission(Activity activity, int code)
    {
        if (code is < PermissionRequestStart or > PermissionRequestEnd) return false;
        if (code != permissionRequest) return true;
        if (!ReferenceEquals(permissionOwner, activity)) return true;
        var callback = permission;
        permission = null;
        permissionOwner = null;
        callback?.TrySetResult(activity.CheckSelfPermission(Manifest.Permission.AccessFineLocation) == Permission.Granted);
        return true;
    }

    private static async Task<StaffLocationFix> LocateAsync(Activity activity, double maximumError, CancellationToken cancellationToken)
    {
        if (activity.CheckSelfPermission(Manifest.Permission.AccessFineLocation) != Permission.Granted)
        {
            if (permission is not null)
                throw new InvalidOperationException("Terminez la demande de localisation Android.");
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            permission = pending;
            permissionOwner = activity;
            permissionRequest = permissionRequest == PermissionRequestEnd ? PermissionRequestStart : permissionRequest + 1;
            try
            {
                activity.RequestPermissions([Manifest.Permission.AccessFineLocation, Manifest.Permission.AccessCoarseLocation], permissionRequest);
            }
            catch (Java.Lang.RuntimeException)
            {
                permission = null;
                permissionOwner = null;
                throw new InvalidOperationException("Android n’a pas ouvert la demande de localisation.");
            }
            try
            {
                if (!await pending.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken))
                    throw new InvalidOperationException("Autorisez la localisation précise (et non approximative) dans les autorisations de SCOLIA.");
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("La demande de localisation Android a expiré. Réessayez.");
            }
            finally
            {
                if (ReferenceEquals(permission, pending))
                {
                    permission = null;
                    permissionOwner = null;
                }
            }
        }

        if (activity.GetSystemService(Context.LocationService) is not LocationManager manager ||
            !manager.IsProviderEnabled(LocationManager.GpsProvider))
            throw new InvalidOperationException("Activez la localisation précise sur le téléphone.");
        var started = SystemClock.ElapsedRealtimeNanos();
        using var listener = new FixListener(started, maximumError);
        try
        {
            manager.RequestLocationUpdates(LocationManager.GpsProvider, 0L, 0f, listener, Looper.MainLooper);
            return await listener.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Position GPS précise indisponible après 45 secondes. Approchez-vous d’une fenêtre ou réessayez à ciel ouvert ; vérifiez que la localisation précise est activée et que l’économie de batterie n’interrompt pas la mesure.");
        }
        catch (Java.Lang.SecurityException)
        {
            throw new InvalidOperationException("Autorisez la localisation précise pour le pointage.");
        }
        finally
        {
            try { manager.RemoveUpdates(listener); }
            catch (Java.Lang.SecurityException) { /* The permission may have been revoked during the reading. */ }
            catch (Java.Lang.IllegalArgumentException) { /* The provider may have been removed during the reading. */ }
        }
    }

    private sealed class FixListener(long started, double maximumError) : Java.Lang.Object, ILocationListener
    {
        private readonly TaskCompletionSource<StaffLocationFix> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<StaffLocationFix> Task => completion.Task;

        public void OnLocationChanged(Location location)
        {
#pragma warning disable CS0618 // Propriété exposée par le binding .NET Android.
            var simulated = location.IsFromMockProvider;
#pragma warning restore CS0618
            if (simulated || !location.HasAccuracy || !double.IsFinite(location.Accuracy) || location.Accuracy <= 0 ||
                !double.IsFinite(location.Latitude) || !double.IsFinite(location.Longitude) ||
                Math.Abs(location.Latitude) > 90 || Math.Abs(location.Longitude) > 180 ||
                location.ElapsedRealtimeNanos < started || location.Accuracy > maximumError) return;
            completion.TrySetResult(new StaffLocationFix(location.Latitude, location.Longitude, location.Accuracy, location.Time));
        }

        public void OnProviderDisabled(string provider) =>
            completion.TrySetException(new InvalidOperationException("La localisation du téléphone a été désactivée."));
        public void OnProviderEnabled(string provider) { }
        public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }
    }
}
