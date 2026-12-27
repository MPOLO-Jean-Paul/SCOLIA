namespace Scolia.Infrastructure.Documents;

/// <summary>Images fournies par le responsable de l'établissement, communes aux deux moteurs d'impression.</summary>
public static class RdcBulletinEmblems
{
    private static readonly Lazy<byte[]> FlagImage = new(() => Read("rdc-drapeau.jpg"));
    private static readonly Lazy<byte[]> ArmsImage = new(() => Read("rdc-armoiries.jpg"));
    public static byte[] Flag => FlagImage.Value;
    public static byte[] Arms => ArmsImage.Value;

    private static byte[] Read(string name)
    {
        var assembly = typeof(RdcBulletinEmblems).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name, StringComparison.Ordinal));
        using var source = assembly.GetManifestResourceStream(resource)!;
        using var target = new MemoryStream();
        source.CopyTo(target);
        return target.ToArray();
    }
}
