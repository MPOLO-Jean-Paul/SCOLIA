using System.Text;
using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Transport;

namespace Scolia.Bureau.Tests;

public sealed class NativeControlDirectoryTests
{
    private const string Manifest = """{"payload":"eyJzY2hlbWEiOiJzY29saWEubmF0aXZlLmNvbnRyb2wvdjEiLCJjaGFubmVsIjoicmVjZXR0ZSIsImF1dGhvcml0eSI6ImV4dGVybmFsLWxpbnV4IiwidHJhbnNwb3J0Ijoic2NvbGlhLXdzcy12MSIsInJlbGF5cyI6WyJ3c3M6Ly9yZWxheS5qcC1zZXJ2aWNlcy5vcmcvIiwid3NzOi8vc2NvbGlhLXByby1yZWxheS5vbnJlbmRlci5jb20vIl0sInN0YXR1cyI6ImRpcmVjdG9yeS1vbmx5IiwiaXNzdWVkQXQiOiIyMDI2LTEyLTI3VDA2OjU4OjAwWiIsImV4cGlyZXNBdCI6IjIwMjYtMTItMjlUMDY6NTg6MDBaIn0=","signature":"MEQCIEh6n9/99pqL/D3EL5iuUuT0/HszYOuL7PWMLJvw4UlxAiAPJICbeKjl59BsqyW08JZgz6SFVJH5vFW/BmvS2B822g=="}""";
    private static readonly DateTimeOffset During = DateTimeOffset.Parse("2026-12-27T07:00:00Z");
    private static RemoteLink Paired() => RemoteLink.Parse(RemoteLink.Create(RemoteLink.CloudflareRelay).Invitation());
    private static bool Verify(string manifest, RemoteLink link, DateTimeOffset? now = null) =>
        NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(manifest), link, now ?? During);

    [Fact]
    public void Only_existing_approved_pairing_matches_signed_recipe_directory()
    {
        var link = Paired(); var previous = link.Invitation();
        Assert.True(Verify(Manifest, link));
        Assert.Equal(previous, link.Invitation());
        Assert.Equal(RemoteLink.CloudflareRelay, link.Relay);
        Assert.False(link.CanHost);
    }

    [Theory]
    [InlineData("wss://relay.jp-services.org/", "wss://other.example/")]
    [InlineData("wss://relay.jp-services.org/", "https://relay.jp-services.org/")]
    [InlineData("wss://relay.jp-services.org/", "wss://relay.jp-services.org/other")]
    [InlineData("directory-only", "school-online")]
    [InlineData("recette", "production")]
    public void Altered_payload_never_passes_signature(string oldValue, string newValue)
    {
        using var envelope = JsonDocument.Parse(Manifest);
        var p = envelope.RootElement;
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(p.GetProperty("payload").GetString()!));
        var altered = JsonSerializer.Serialize(new { payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.Replace(oldValue, newValue))),
            signature = p.GetProperty("signature").GetString() });
        Assert.False(Verify(altered, Paired()));
    }

    [Fact]
    public void Expired_future_or_unsigned_directory_is_rejected()
    {
        Assert.False(Verify(Manifest, Paired(), DateTimeOffset.Parse("2026-12-29T06:58:00Z")));
        Assert.False(Verify(Manifest, Paired(), DateTimeOffset.Parse("2026-12-27T06:00:00Z")));
        Assert.False(Verify(Manifest.Replace("signature", "other"), Paired()));
        Assert.False(Verify(Manifest.Replace("{", "{\"signature\":\"ignored\","), Paired()));
        Assert.False(NativeControlDirectory.Matches(new byte[2049], Paired(), During));
    }

    [Fact]
    public void Native_client_does_not_change_server_session_or_online_state()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:5090/"));
        Assert.False(api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes(Manifest)));
        var link = Paired(); api.UseRemote(link);
        var server = api.Server; var online = api.IsOnline;
        var expected = NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(Manifest), link);
        Assert.Equal(expected, api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes(Manifest)));
        Assert.False(api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes("{}")));
        Assert.Equal(server, api.Server); Assert.Equal(online, api.IsOnline); Assert.True(api.IsLongDistance);
    }

    [Fact]
    public void Local_or_other_school_custom_pairing_never_retargets()
    {
        var link = RemoteLink.Parse(RemoteLink.Create("ws://127.0.0.1:5090/").Invitation());
        Assert.False(Verify(Manifest, link));
    }
}
