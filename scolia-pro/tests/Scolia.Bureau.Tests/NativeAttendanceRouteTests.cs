using System.Net.Http;
using Scolia.Bureau.Api;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class NativeAttendanceRouteTests
{
    [Theory]
    [InlineData("api/localisation/zone")]
    [InlineData("api/localisation/zone/test")]
    [InlineData("api/localisation/moi/test")]
    [InlineData("api/localisation/moi/signature/Entree")]
    [InlineData("api/localisation/moi/signature/Sortie")]
    public void Native_location_writes_are_never_queued_for_another_day(string path)
    {
        Assert.False(ScoliaClient.Queueable(HttpMethod.Post, path));
        Assert.False(ScoliaClient.Queueable(HttpMethod.Put, path));
    }
}
