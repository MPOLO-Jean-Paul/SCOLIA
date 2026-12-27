using System.Text;
using Scolia.Bureau.Api;
using Scolia.Transport;

namespace Scolia.Bureau.Tests;

public sealed class NativeControlDirectoryTests
{
    private const string Manifest = """{"schema":"scolia.native.control/v1","channel":"recette","authority":"external-linux","transport":"scolia-wss-v1","relays":["wss://relay.jp-services.org/","wss://scolia-pro-relay.onrender.com/"],"status":"directory-only"}""";
    private static RemoteLink Paired() => RemoteLink.Parse(RemoteLink.Create(RemoteLink.CloudflareRelay).Invitation());
    [Fact]
    public void Only_existing_approved_pairing_matches_the_recipe_directory()
    {
        var link = Paired();
        var previous = link.Invitation();
        Assert.True(NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(Manifest), link));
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
    public void Altered_descriptors_never_supply_authority(string oldValue, string newValue)
    {
        Assert.False(NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(Manifest.Replace(oldValue, newValue)), Paired()));
    }
    [Fact]
    public void Native_client_keeps_the_same_virtual_server_and_session()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:5090/"));
        Assert.False(api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes(Manifest)));
        var link = Paired();
        api.UseRemote(link);
        var server = api.Server;
        var online = api.IsOnline;
        Assert.True(api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes(Manifest)));
        Assert.False(api.MatchesNativeControlRecipe(Encoding.UTF8.GetBytes("{}")));
        Assert.Equal(server, api.Server);
        Assert.Equal(online, api.IsOnline);
        Assert.True(api.IsLongDistance);
    }

    [Fact]
    public void Local_or_other_school_custom_pairing_never_retargets()
    {
        var link = RemoteLink.Parse(RemoteLink.Create("ws://127.0.0.1:5090/").Invitation());
        Assert.False(NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(Manifest), link));
        Assert.False(NativeControlDirectory.Matches(Encoding.UTF8.GetBytes(Manifest.Replace("{", "{\"status\":\"directory-only\",")), Paired()));
        Assert.False(NativeControlDirectory.Matches(new byte[2049], Paired()));
    }
}
