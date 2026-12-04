namespace Scolia.Mobile;

internal static class AndroidUpdateProfile
{
#if SCOLIA_OWNER
    internal const string Package = "com.jpservices.scolia.owner";
    internal const string Product = "SCOLIA Console";
    internal const string Api = "https://api.github.com/repos/MPOLO-Jean-Paul/SCOLIA/releases?per_page=50";
    internal static string Version => JPServices.Owner.OwnerInfo.Version;
    internal const string BrowserLabel = "Plus tard";
#else
    internal const string Package = "com.jpservices.scolia";
    internal const string Product = "SCOLIA Pro";
    internal const string Api = "https://api.github.com/repos/MPOLO-Jean-Paul/SCOLIA/releases?per_page=50";
    internal static string Version => Scolia.Bureau.Infrastructure.AboutInfo.Version;
    internal const string BrowserLabel = "Navigateur";
#endif
}
