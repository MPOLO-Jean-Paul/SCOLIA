namespace Scolia.Domain.Common;

/// <summary>Origine HTTPS déclarée par l’établissement pour son portail SCOLIA.</summary>
public static class SchoolPortal
{
    public const string NativeApiOrigin = "https://scolia-pro-web-mpolo-jean-pauls-projects.vercel.app/";

    public static Uri? ReadOrigin(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var origin) &&
        origin.Scheme == Uri.UriSchemeHttps && origin.IsDefaultPort &&
        !origin.IsLoopback && origin.HostNameType == UriHostNameType.Dns &&
        origin.IdnHost.Contains('.', StringComparison.Ordinal) &&
        origin.UserInfo.Length == 0 && origin.AbsolutePath == "/" &&
        origin.Query.Length == 0 && origin.Fragment.Length == 0
            ? origin : null;
}
