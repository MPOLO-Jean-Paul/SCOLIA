using System.Diagnostics;

namespace Scolia.Mobile;

/// <summary>Chronologie monotone, sans identité, adresse, secret ni donnée d'établissement.</summary>
internal static class StartupTrace
{
    private static readonly Stopwatch ProcessWatch = Stopwatch.StartNew();
    internal static void Mark(string phase)
        => Android.Util.Log.Info("SCOLIA-Startup", $"{phase} elapsed-ms={ProcessWatch.ElapsedMilliseconds}");
}
