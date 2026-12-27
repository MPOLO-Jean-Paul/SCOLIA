using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Préférence d'accompagnement locale, et non journal des clics : seule la clé hachée de la portée est enregistrée.</summary>
public sealed class GuidanceState(string path)
{
    private readonly object gate = new();
    private HashSet<string>? hidden;
    public static GuidanceState Local { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "guide-v1.json"));

    public static string? Scope(SessionDto? session, Uri server)
    {
        if (session is null || session.Id == Guid.Empty || session.MustChangePassword) return null;
        var school = session.SchoolId is { } id && id != Guid.Empty ? id.ToString("D") : server.AbsoluteUri;
        var scope = JsonSerializer.Serialize(new[] { "1", school, session.Id.ToString("D"), session.CurrentYear ?? "", session.Role });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    public bool IsHidden(string? scope)
    {
        if (scope is null) return true;
        lock (gate) return Read().Contains(scope);
    }

    public void SetHidden(string scope, bool value)
    {
        lock (gate)
        {
            var values = Read();
            if (value && values.Count >= 256 && !values.Contains(scope)) values.Remove(values.First());
            if (value) values.Add(scope); else values.Remove(scope);
            try
            {
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(values));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Le choix reste valable pour cette session même si la préférence locale ne peut pas être conservée.
                System.Diagnostics.Trace.WriteLine("SCOLIA : préférence de guide non enregistrée.");
            }
        }
    }

    private HashSet<string> Read()
    {
        if (hidden is not null) return hidden;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length < 32768)
                hidden = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return hidden ??= new HashSet<string>(StringComparer.Ordinal);
    }
}
