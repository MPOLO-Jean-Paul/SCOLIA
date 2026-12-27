using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class HostPowerStateTests
{
    [Theory]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, false, false, true, false)]
    [InlineData(null, false, false, false, false)]
    [InlineData(true, null, false, false, false)]
    [InlineData(true, false, null, false, false)]
    [InlineData(true, false, false, null, false)]
    public void Battery_exemption_alone_is_not_proof_of_availability(
        bool? exempt, bool? restricted, bool? standby, bool? data, bool expected)
    {
        var state = new HostPowerState(exempt, restricted, standby, false, data, "Wi-Fi");
        Assert.Equal(expected, state.Ready);
    }

    [Theory]
    [InlineData(false, false, false, false, true, false, true)]
    [InlineData(true, true, false, false, false, true, true)]
    [InlineData(true, false, true, false, false, false, true)]
    [InlineData(true, false, true, false, false, true, false)]
    [InlineData(true, false, false, false, true, false, false)]
    [InlineData(false, false, false, true, true, false, false)]
    public void Do_not_restart_Kestrel_for_a_failed_probe_under_OS_restriction(
        bool exempt, bool restricted, bool standby, bool visible, bool idle, bool interactive, bool expected)
    {
        var state = new HostPowerState(exempt, restricted, standby, false, false, "Wi-Fi");
        Assert.Equal(expected, state.DeferRecovery(visible, idle, interactive));
    }
}
