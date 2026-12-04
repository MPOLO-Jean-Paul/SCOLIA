using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scolia.Updates;

public sealed record OfficialUpdate(Version Version, Uri Url, string Sha256, long Size);

/// <summary>Canal et fichier exacts : la console ne reçoit jamais un paquet scolaire ou de prévisualisation.</summary>
public static class OfficialUpdateFeed
{
    public static OfficialUpdate? Select(JsonElement root, string channel, string prefix, bool android, Version installed, long maximumBytes = 400L * 1024 * 1024)
    {
        if (root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            throw new InvalidOperationException("La réponse du service de mise à jour est invalide.");
        var entries = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
        OfficialUpdate? best = null;
        var incomplete = false;
        foreach (var entry in entries)
        {
            if (entry.ValueKind != JsonValueKind.Object
                || entry.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
                || entry.TryGetProperty("prerelease", out var preview) && preview.ValueKind == JsonValueKind.True
                || !entry.TryGetProperty("tag_name", out var tagValue) || tagValue.ValueKind != JsonValueKind.String) continue;
            var tag = tagValue.GetString() ?? "";
            if (!tag.StartsWith(channel, StringComparison.Ordinal)
                || !Version.TryParse(tag[channel.Length..], out var version)
                || version.Build < 0 || version.Revision >= 0 || version <= installed) continue;
            var name = prefix + version + (android ? "_Android.apk" : "_Windows_x64.exe");
            var path = "/MPOLO-Jean-Paul/SCOLIA/releases/download/" + tag + "/" + name;
            if (!entry.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) { incomplete = true; continue; }
            var found = false;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object
                    || !asset.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString() != name
                    || !asset.TryGetProperty("browser_download_url", out var u) || u.ValueKind != JsonValueKind.String
                    || !Uri.TryCreate(u.GetString(), UriKind.Absolute, out var url)
                    || url.Scheme != "https" || !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0
                    || url.AbsolutePath != path
                    || !asset.TryGetProperty("digest", out var h) || h.ValueKind != JsonValueKind.String
                    || h.GetString() is not { } hash || !Regex.IsMatch(hash, "^sha256:[a-fA-F0-9]{64}$")
                    || !asset.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out var size)
                    || size < 1024 * 1024 || size > maximumBytes) continue;
                found = true;
                if (best is null || version > best.Version) best = new(version, url, hash[7..], size);
            }
            if (!found) incomplete = true;
        }
        if (best is null && incomplete) throw new InvalidOperationException("La nouvelle version ne contient pas encore de fichier officiel vérifiable. Réessayez dans quelques instants.");
        return best;
    }
}
