using System.Reflection;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class RoleHomeTests
{
    private static ShellViewModel WithSession(ScoliaClient api, string role, params string[] perms)
    {
        var shell = new ShellViewModel(api, new Preferences());
        var session = new SessionDto(Guid.NewGuid(), "fixture", "Compte de recette", role, role, perms, false,
            "Ecole fictive", null, "2026–2027", "FC", "+243", PermissionPolicyVersion: 2);
        typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(shell, session);
        return shell;
    }

    [Fact]
    public void Comptable_a_des_raccourcis_financiers_sans_dossier_ni_cotes()
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var shell = WithSession(api, "Accountant", Perm.PaymentsRead, Perm.PaymentsCreate, Perm.ReportsRead);
        var page = new HomePage(shell);
        Assert.Equal(new[] { "Encaisser", "Caisse" }, page.QuickActions.Select(x => x.ShortTitle));
        Assert.Contains(page.Tools, x => x.Title == "Dépenses");
        Assert.DoesNotContain(page.Tools, x => x.ShortTitle == "Inscrire" || x.Title == "Réception des cotes");
    }

    [Fact]
    public void Secretariat_retrouve_encaissement_inscription_et_reception_des_cotes()
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var shell = WithSession(api, "Secretary", Perm.PaymentsRead, Perm.PaymentsCreate, Perm.ReportsRead,
            Perm.StudentsRead, Perm.StudentsWrite, Perm.AcademicsRead);
        var page = new HomePage(shell);
        Assert.Equal(new[] { "Encaisser", "Inscrire" }, page.QuickActions.Select(x => x.ShortTitle));
        Assert.Contains(page.Tools, x => x.Title == "Réception des cotes");
    }

    [Theory]
    [InlineData("Teacher", Perm.MarksEncode)]
    [InlineData("Parent", Perm.ParentRead)]
    [InlineData("Promoter", Perm.PilotageRead)]
    public void Accueil_administratif_ne_propose_pas_de_raccourcis_non_autorises(string role, string perm)
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var shell = WithSession(api, role, perm);
        Assert.Empty(new HomePage(shell).Tools);
    }

    [Fact]
    public async Task Portail_parent_refuse_un_compte_non_parent_avant_tout_appel_serveur()
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var page = new ParentPortalPage(WithSession(api, "Teacher", Perm.MarksEncode));
        await page.LoadAsync();
        Assert.False(page.HasSummary);
        Assert.Empty(page.Results);
        Assert.Empty(page.Attendance);
        Assert.Contains("réservé", page.Information);
    }
}
