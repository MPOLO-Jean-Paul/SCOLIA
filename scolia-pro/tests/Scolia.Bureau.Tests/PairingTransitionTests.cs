using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class PairingTransitionTests
{
    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    public async Task Une_invitation_refusee_ne_change_jamais_la_connexion(int status)
    {
        var switched = false;
        var error = await Assert.ThrowsAsync<ApiException>(() =>
            PairingFlow.ValidateBeforeSwitchAsync(
                () => Task.FromException<ScoliaClient.PairedDevice>(new ApiException("Invitation refusée", status)),
                linked => { switched = true; return Task.FromResult(linked.SchoolName); }));
        Assert.Equal(status, error.Status);
        Assert.False(switched);
    }

    [Fact]
    public async Task La_connexion_change_une_seule_fois_apres_acceptation_du_ticket()
    {
        var grant = new ScoliaClient.PairedDevice(Guid.NewGuid(), "secret-fictif", DateTime.MaxValue, "École de test");
        var accepted = false;
        var switches = 0;
        var result = await PairingFlow.ValidateBeforeSwitchAsync(
            () => { accepted = true; return Task.FromResult(grant); },
            linked => { Assert.True(accepted); Assert.Same(grant, linked); switches++; return Task.FromResult(linked.SchoolName); });
        Assert.Equal("École de test", result);
        Assert.Equal(1, switches);
    }
}
