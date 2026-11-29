using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var endpoint = new Uri(args.Length > 0 ? args[0] : "wss://relay.jp-services.org/");
if (endpoint.Scheme != "wss" || endpoint.AbsolutePath != "/" || endpoint.Query.Length != 0 || endpoint.UserInfo.Length != 0)
    throw new ArgumentException("Adresse WSS racine requise.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var ct = deadline.Token;
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
var healthAddress = new UriBuilder(endpoint) { Scheme = "https", Path = "/health" }.Uri;
using var health = await http.GetAsync(healthAddress, ct);
health.EnsureSuccessStatusCode();
using var status = JsonDocument.Parse(await health.Content.ReadAsStringAsync(ct));
if (status.RootElement.GetProperty("service").GetString() != "SCOLIA relais" || status.RootElement.GetProperty("protocol").GetInt32() != 1)
    throw new InvalidOperationException("Le domaine ne répond pas avec le protocole SCOLIA attendu.");
if (args.Length > 1 && (!status.RootElement.TryGetProperty("version", out var version) || version.GetString() != args[1]))
    throw new InvalidOperationException("La version du relais déployé ne correspond pas à la version publiée.");

var hostToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var clientToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
var room = Hash(hostToken);
var epoch = RandomNumberGenerator.GetBytes(32);
var key = RandomNumberGenerator.GetBytes(32);
var requestId = RandomNumberGenerator.GetBytes(16);
using var host = new ClientWebSocket();
host.Options.SetRequestHeader("X-Scolia-Host", hostToken);
host.Options.SetRequestHeader("X-Scolia-Pair", Hash(clientToken));
host.Options.SetRequestHeader("X-Scolia-Epoch", Convert.ToBase64String(epoch));
using var client = new ClientWebSocket();
client.Options.SetRequestHeader("X-Scolia-Client", clientToken);
try
{
    await host.ConnectAsync(new Uri(endpoint, "v1/host/" + room), ct);
    if (!(await Receive(host)).AsSpan().SequenceEqual(epoch)) throw new InvalidOperationException("Époque du serveur incorrecte.");
    await client.ConnectAsync(new Uri(endpoint, "v1/client/" + room), ct);
    if (!(await Receive(client)).AsSpan().SequenceEqual(epoch)) throw new InvalidOperationException("Époque de l’appareil incorrecte.");
    var request = Encrypt("SCOLIA · vérification du domaine officiel");
    await client.SendAsync(request.AsMemory(), WebSocketMessageType.Binary, true, ct);
    var forwarded = await Receive(host);
    if (!request.AsSpan().SequenceEqual(forwarded) || Decrypt(forwarded) != "SCOLIA · vérification du domaine officiel")
        throw new InvalidOperationException("La requête chiffrée a été modifiée.");
    var response = Encrypt("SCOLIA · réponse chiffrée vérifiée");
    await host.SendAsync(response.AsMemory(), WebSocketMessageType.Binary, true, ct);
    var returned = await Receive(client);
    if (!response.AsSpan().SequenceEqual(returned) || Decrypt(returned) != "SCOLIA · réponse chiffrée vérifiée")
        throw new InvalidOperationException("La réponse chiffrée a été modifiée.");
    Console.WriteLine(JsonSerializer.Serialize(new { endpoint = endpoint.AbsoluteUri, tls = "verified", protocol = 1,
        provider = status.RootElement.GetProperty("provider").GetString(),
        version = status.RootElement.TryGetProperty("version", out var actual) ? actual.GetString() : null,
        hostUpgrade = "101", clientUpgrade = "101", encryptedRoundTrip = true, schoolDataUsed = false }));
}
finally
{
    // Salle et clés éphémères : aucune donnée d’école et aucun identifiant réel.
    client.Abort(); host.Abort(); CryptographicOperations.ZeroMemory(key);
}

byte[] Encrypt(string text)
{
    var plain = Encoding.UTF8.GetBytes(text);
    var frame = new byte[16 + 12 + plain.Length + 16];
    requestId.CopyTo(frame, 0);
    RandomNumberGenerator.Fill(frame.AsSpan(16, 12));
    using var aes = new AesGcm(key, 16);
    aes.Encrypt(frame.AsSpan(16, 12), plain, frame.AsSpan(28, plain.Length), frame.AsSpan(28 + plain.Length, 16), epoch);
    return frame;
}

string Decrypt(byte[] frame)
{
    if (frame.Length < 44 || !frame.AsSpan(0, 16).SequenceEqual(requestId)) throw new InvalidOperationException("Trame de test incorrecte.");
    var plain = new byte[frame.Length - 44];
    using var aes = new AesGcm(key, 16);
    aes.Decrypt(frame.AsSpan(16, 12), frame.AsSpan(28, plain.Length), frame.AsSpan(frame.Length - 16), plain, epoch);
    return Encoding.UTF8.GetString(plain);
}

async Task<byte[]> Receive(ClientWebSocket socket)
{
    using var body = new MemoryStream();
    var buffer = new byte[4096];
    while (true)
    {
        var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
        if (part.MessageType != WebSocketMessageType.Binary) throw new InvalidOperationException("Réponse binaire attendue.");
        body.Write(buffer, 0, part.Count);
        if (body.Length > 4096) throw new InvalidOperationException("Trame de test trop grande.");
        if (part.EndOfMessage) return body.ToArray();
    }
}
