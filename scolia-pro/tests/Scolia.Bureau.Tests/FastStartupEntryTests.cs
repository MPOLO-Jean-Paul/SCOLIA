using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

[Collection("Plateforme")]
public sealed class FastStartupEntryTests
{
    [Fact]
    public async Task ChooserIsUsableBeforeTheNetworkDiscoveryAnswers()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences());
        var replies = new TaskCompletionSource<IReadOnlyList<DiscoveredServer>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = shell.PresentMobileChooser(() => replies.Task);
        Assert.True(shell.ChoosingServer);
        Assert.True(shell.ShowConnection);
        Assert.False(shell.Connection.Searching);
        Assert.False(shell.IsLoggedIn);
        Assert.False(discovery.IsCompleted);
        replies.SetResult([]);
        await discovery;
        Assert.Contains("Aucun établissement détecté", shell.Connection.Message, StringComparison.Ordinal);
        Assert.True(shell.ShowConnection);
    }

    [Fact]
    public async Task ADelayedDiscoveryNeverOverwritesANewPairingMessage()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences());
        var replies = new TaskCompletionSource<IReadOnlyList<DiscoveredServer>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = shell.PresentMobileChooser(() => replies.Task);
        shell.ReturnToPairingChooser("Message de jumelage à conserver.");
        replies.SetResult([]);
        await discovery;
        Assert.Equal("Message de jumelage à conserver.", shell.Connection.Message);
        Assert.False(shell.IsLoggedIn);
    }
    [Fact]
    public async Task OldServerProbeCannotMarkANewlySelectedAuthorityOffline()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            using var api = new ScoliaClient(new Uri($"http://127.0.0.1:{port}/"));
            var pending = api.IsRunningAsync(TimeSpan.FromSeconds(4));
            using var connection = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            api.Retarget(new Uri("http://127.0.0.1:1/"));
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(api.IsOnline); // Le nouvel hôte n'a pas encore été sondé.
            Assert.Equal(1, api.Server.Port);
        }
        finally { listener.Stop(); }
    }
    [Fact]
    public async Task MobileEntryCreatesOnlyTheNeededFormAndKeepsVisitedModelsWithoutAuthenticating()
    {
        var previous = Platform.IsMobile;
        try
        {
            Platform.IsMobile = true;
            using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
            var shell = new ShellViewModel(api, new Preferences());
            Assert.Null(shell.SetupEntryContent);
            Assert.Null(shell.LoginEntryContent);
            Assert.Null(shell.ConnectionEntryContent);
            shell.ApplyInstallationStatus(configured: true);
            Assert.Same(shell.Login, shell.LoginEntryContent);
            Assert.Null(shell.SetupEntryContent);
            await shell.PresentMobileChooser(() => Task.FromResult<IReadOnlyList<DiscoveredServer>>([]));
            Assert.Same(shell.Connection, shell.ConnectionEntryContent);
            Assert.Same(shell.Login, shell.LoginEntryContent);
            Assert.Null(shell.SetupEntryContent);
            Assert.False(shell.IsLoggedIn);
        }
        finally { Platform.IsMobile = previous; }
    }
}
