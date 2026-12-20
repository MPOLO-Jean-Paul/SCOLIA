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
    private const int PermissionRequest = 4821;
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
        Platform.LocateForAttendanceAsync = (maximumError, cancellationToken) => screen.TryGetTarget(out var owner) && !owner.IsDestroyed
            ? LocateAsync(owner, maximumError, cancellationToken)
            : Task.FromException<StaffLocationFix>(new InvalidOperationException("Rouvrez le pointage sur le téléphone."));
    }

    internal static bool CompletePermission(Activity activity, int code)
    {
        if (code != PermissionRequest) return false;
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
            try
            {
                activity.RequestPermissions([Manifest.Permission.AccessFineLocation, Manifest.Permission.AccessCoarseLocation], PermissionRequest);
            }
            catch (Java.Lang.RuntimeException)
            {
                permission = null;
                permissionOwner = null;
                throw new InvalidOperationException("Android n’a pas ouvert la demande de localisation.");
            }
            if (!await pending.Task.WaitAsync(cancellationToken))
                throw new InvalidOperationException("Autorisez la localisation précise pour le pointage.");
        }

        if (activity.GetSystemService(Context.LocationService) is not LocationManager manager ||
            !manager.IsProviderEnabled(LocationManager.GpsProvider))
            throw new InvalidOperationException("Activez la localisation précise sur le téléphone.");
        var started = SystemClock.ElapsedRealtimeNanos();
        using var listener = new FixListener(started, maximumError);
        try
        {
            manager.RequestLocationUpdates(LocationManager.GpsProvider, 0L, 0f, listener, Looper.MainLooper);
            return await listener.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Position précise indisponible. Réessayez à ciel ouvert.");
        }
        catch (Java.Lang.SecurityException)
        {
            throw new InvalidOperationException("Autorisez la localisation précise pour le pointage.");
        }
        finally
        {
            manager.RemoveUpdates(listener);
        }
    }

    private sealed class FixListener(long started, double maximumError) : Java.Lang.Object, ILocationListener
    {
        private readonly TaskCompletionSource<StaffLocationFix> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<StaffLocationFix> Task => completion.Task;

        public void OnLocationChanged(Location location)
        {
#pragma warning disable CS0618 // Android 30 et antérieurs.
            var simulated = OperatingSystem.IsAndroidVersionAtLeast(31) ? location.IsMock : location.IsFromMockProvider;
#pragma warning restore CS0618
            if (simulated || !location.HasAccuracy || location.Accuracy <= 0 ||
                location.ElapsedRealtimeNanos < started || location.Accuracy > maximumError) return;
            completion.TrySetResult(new StaffLocationFix(location.Latitude, location.Longitude, location.Accuracy, location.Time));
        }

        public void OnProviderDisabled(string provider) =>
            completion.TrySetException(new InvalidOperationException("La localisation du téléphone a été désactivée."));
        public void OnProviderEnabled(string provider) { }
        public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }
    }
}
