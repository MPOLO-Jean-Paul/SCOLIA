using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class BulletinNavigationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bulletins_et_exports_est_l_action_principale_avant_la_cloture(bool phone)
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = phone };
        var page = new DeliberationPage(shell);
        Assert.Equal("Bulletins et exports", page.PrimaryAction?.Label);
        Assert.Contains(page.RowActions, action => action.Label == "Bulletin (PDF)" && action.MenuOnly);
        Assert.False(page.CanExport);
        Assert.Contains("Actualisez", page.DocumentsHint);
    }
}
