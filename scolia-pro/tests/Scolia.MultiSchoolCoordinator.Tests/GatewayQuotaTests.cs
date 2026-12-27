using System.Net;
using Scolia.MultiSchoolGateway;

namespace Scolia.MultiSchoolCoordinator.Tests;

public sealed class GatewayQuotaTests
{
    [Fact]
    public async Task Unknown_route_is_generic_and_limits_global_source_and_identity()
    {
        using var gateway = new GatewayAuth([], limits: new(GlobalPerMinute: 3, SourcePerMinute: 2, IdentityPerMinute: 1));
        var code = "00000000000000000000";
        var source = IPAddress.Loopback;
        var second = IPAddress.Parse("127.0.0.2");
        var first = await gateway.LoginAsync(new(code, "account", "test123456"), source);
        Assert.Equal(GatewayStatus.Unauthorized, first.Status);
        Assert.Null(first.Session);
        Assert.Equal(GatewayStatus.Throttled, (await gateway.LoginAsync(new(code, "account", "test123456"), source)).Status);
        Assert.Equal(GatewayStatus.Unauthorized, (await gateway.LoginAsync(new(code, "other", "test123456"), source)).Status);
        Assert.Equal(GatewayStatus.Throttled, (await gateway.LoginAsync(new(code, "third", "test123456"), source)).Status);
        Assert.Equal(GatewayStatus.Unauthorized, (await gateway.LoginAsync(new(code, "third", "test123456"), second)).Status);
        Assert.Equal(GatewayStatus.Throttled, (await gateway.LoginAsync(new(code, "fourth", "test123456"), second)).Status);
        Assert.Equal(GatewayStatus.Throttled, (await gateway.LoginAsync(new(code, "third", "test123456"), IPAddress.Parse("192.0.2.1"))).Status);
    }

    [Fact]
    public void Gateway_never_accepts_remote_or_ambiguous_targets()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new GatewayAuth([new("AAAAAAAAAAAAAAAAAAAA", id, new Uri("https://example.test/"))]));
        Assert.Throws<ArgumentException>(() => new GatewayAuth([
            new("AAAAAAAAAAAAAAAAAAAA", id, new Uri("http://127.0.0.1:5100/")),
            new("BBBBBBBBBBBBBBBBBBBB", Guid.NewGuid(), new Uri("http://127.0.0.1:5100/"))
        ]));
    }
}
