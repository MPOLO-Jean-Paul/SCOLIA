using System.Net;
using System.Globalization;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Text.Json;
using Scolia.Transport;

namespace Scolia.Bureau.Api;

/// <summary>Répertoire facultatif, non autoritaire. Aucun secret, identifiant scolaire
/// ou cookie n'est transmis. L'échec du répertoire ne bloque jamais le relais jumelé.</summary>
public static class NativeControlDirectory
{
    public const string RecipeEndpoint = "https://scolia-native-control-recette-fl0evqfbx.vercel.app/native/v1/discovery.json";
    private static readonly string[] Official = [RemoteLink.CloudflareRelay, RemoteLink.RenderRelay];
    private const int Limit = 2048;
    // Ephemeral recipe signing key; private key is never stored in source or Vercel.
    private const string RecipePublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEk9ALnU4kVNuxDiAk9A3l8M8CkVv0E6rSljolkEurphOA2ksJf7t4H8KoOtTfmZtEmILUiToPVzJ6Q2Zwaa4i1w==";

    public static bool Matches(ReadOnlyMemory<byte> body, RemoteLink pairedLink, DateTimeOffset? utcNow = null)
    {
        if (body.Length is 0 or > Limit) return false;
        try
        {
            pairedLink = pairedLink.Validate();
            using var envelope = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 2 });
            var e = envelope.RootElement;
            if (e.ValueKind != JsonValueKind.Object || e.EnumerateObject().Count() != 2 ||
                e.EnumerateObject().Count(p => p.NameEquals("payload")) != 1 ||
                e.EnumerateObject().Count(p => p.NameEquals("signature")) != 1 ||
                e.GetProperty("payload").ValueKind != JsonValueKind.String ||
                e.GetProperty("signature").ValueKind != JsonValueKind.String) return false;
            var payload = Convert.FromBase64String(e.GetProperty("payload").GetString()!);
            var signature = Convert.FromBase64String(e.GetProperty("signature").GetString()!);
            if (payload.Length is 0 or > 1024 || signature.Length is < 64 or > 80) return false;
            using var verifier = ECDsa.Create();
            var publicKey = Convert.FromBase64String(RecipePublicKey);
            verifier.ImportSubjectPublicKeyInfo(publicKey, out var consumed);
            if (consumed != publicKey.Length || !verifier.VerifyData(payload, signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return false;
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            // Strict schema also rejects duplicate members and forwarded identity data.
            string[] keys = ["schema", "channel", "authority", "transport", "relays", "status", "issuedAt", "expiresAt"];
            var properties = root.EnumerateObject().ToArray();
            if (properties.Length != keys.Length || keys.Any(key => properties.Count(p => p.NameEquals(key)) != 1))
                return false;
            static bool Is(JsonElement root, string key, string value) =>
                root.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() == value;
            if (!Is(root, "schema", "scolia.native.control/v1") || !Is(root, "channel", "recette") ||
                !Is(root, "authority", "external-linux") || !Is(root, "transport", "scolia-wss-v1") ||
                !Is(root, "status", "directory-only")) return false;
            var now = utcNow ?? DateTimeOffset.UtcNow;
            static bool Timestamp(JsonElement root, string key, out DateTimeOffset stamp)
            {
                stamp = default;
                return root.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParseExact(p.GetString(), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out stamp);
            }
            if (!Timestamp(root, "issuedAt", out var issued) || !Timestamp(root, "expiresAt", out var expires) ||
                issued > now.AddMinutes(2) || expires <= now || expires <= issued ||
                expires - issued > TimeSpan.FromHours(48)) return false;
            var relays = root.GetProperty("relays");
            if (relays.ValueKind != JsonValueKind.Array || relays.GetArrayLength() != Official.Length) return false;
            // Do not accept new relay names, arbitrary hosts, path changes or even a reordered list.
            var declared = relays.EnumerateArray().ToArray();
            if (declared.Any(r => r.ValueKind != JsonValueKind.String) ||
                !declared.Select(r => r.GetString()).SequenceEqual(Official, StringComparer.Ordinal)) return false;
            // Existing invitation remains the source of trust; Vercel can neither add routes nor
            // modify stored pairing. Unknown / managed custom routes are deliberately not supported.
            return Official.Contains(pairedLink.Relay, StringComparer.Ordinal) &&
                (pairedLink.EffectiveBackupRelay is null ||
                 Official.Contains(pairedLink.EffectiveBackupRelay, StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or CryptographicException) { return false; }
    }

    public static async Task<bool> CheckRecipeAsync(RemoteLink pairedLink, CancellationToken ct = default)
    {
        using var handler = new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(2), AutomaticDecompression = DecompressionMethods.None };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        using var request = new HttpRequestMessage(HttpMethod.Get, RecipeEndpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode ||
                response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength is > Limit) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[Limit + 1]; var total = 0;
            while (total < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(total), deadline.Token);
                if (count == 0) return Matches(buffer.AsMemory(0, total), pairedLink);
                total += count;
            }
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { return false; }
    }
}
