using System.Reflection;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class GuidanceTests
{
    private static readonly Uri Server = new("http://127.0.0.1:1/");
    private static SessionDto Session(string role, params string[] permissions) =>
        new(Guid.NewGuid(), "fixture", "Compte fictif", role, role, permissions, false,
            "École fictive", null, "2026-2027", "FC", "+243", PermissionPolicyVersion: 2, SchoolId: Guid.NewGuid());

    private static void SetSession(ShellViewModel shell, SessionDto session)
    {
        typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
        shell.RebuildRibbon();
    }

    [Fact]
    public void Le_masquage_local_est_persistant_et_isole_par_ecole_compte_annee()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "guide.json");
        try
        {
            var s = Session("Secretary", Perm.SettingsWrite);
            var state = new GuidanceState(path);
            var scope = GuidanceState.Scope(s, Server)!;
            Assert.False(state.IsHidden(scope));
            state.SetHidden(scope, true);
            Assert.True(new GuidanceState(path).IsHidden(scope));
            Assert.Equal(scope, GuidanceState.Scope(s, new Uri("https://another.invalid/")));
            Assert.False(state.IsHidden(GuidanceState.Scope(s with { SchoolId = Guid.NewGuid() }, Server)));
            Assert.False(state.IsHidden(GuidanceState.Scope(s with { Id = Guid.NewGuid() }, Server)));
            Assert.False(state.IsHidden(GuidanceState.Scope(s with { CurrentYear = "2027-2028" }, Server)));
            Assert.Null(GuidanceState.Scope(s with { MustChangePassword = true }, Server));
            Assert.DoesNotContain(s.DisplayName, File.ReadAllText(path));
            state.SetHidden(scope, false);
            Assert.False(new GuidanceState(path).IsHidden(scope));
        }
        finally
        {
            var folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Secretary", new string[] { Perm.SettingsWrite, Perm.StudentsRead, Perm.StudentsWrite, Perm.UsersManage, Perm.AcademicsRead, Perm.StaffManage, Perm.BackupManage })]
    [InlineData("Teacher", new string[] { Perm.MarksEncode })]
    [InlineData("Accountant", new string[] { Perm.PaymentsRead, Perm.PaymentsCreate })]
    [InlineData("Promoter", new string[] { Perm.PilotageRead })]
    public void Les_etapes_sont_locales_et_limitees_aux_destinations_autorisees(string role, string[] permissions)
    {
        using var api = new ScoliaClient(Server);
        var shell = new ShellViewModel(api, new Preferences());
        SetSession(shell, Session(role, permissions));
        var routes = shell.Navigation.SelectMany(group => group.Items).ToArray();
        var plan = GuidancePlan.Build(routes, shell.Can);
        Assert.NotEmpty(plan);
        Assert.Equal(plan.Count, plan.Select(item => item.Route.PageType).Distinct().Count());
        Assert.All(plan, item =>
        {
            Assert.Contains(item.Route, routes);
            if (item.Advice.Permission is { } permission) Assert.True(shell.Can(permission));
            Assert.NotEqual(typeof(EraseDataPage), item.Route.PageType);
        });
        Assert.Single(routes, route => route.PageType == typeof(GuidedUsePage));
        Assert.Single(shell.PhoneMenuBlocks.Where(block => block.Title == "AIDE").SelectMany(block => block.NavigationGroups).SelectMany(group => group.Items),
            route => route.PageType == typeof(GuidedUsePage));
        var page = new GuidedUsePage(shell);
        Assert.Equal(plan.Count, page.Steps.Count);
        switch (role)
        {
            case "Secretary":
                Assert.Contains(plan, item => item.Advice.Title == "Préparer l’établissement");
                Assert.Contains(plan, item => item.Route.PageType == typeof(StudentsPage));
                break;
            case "Teacher":
                Assert.Contains(plan, item => item.Route.PageType == typeof(MarksPage));
                Assert.DoesNotContain(plan, item => item.Route.PageType == typeof(StudentsPage));
                break;
            case "Accountant":
                Assert.Contains(plan, item => item.Route.PageType == typeof(CashierPage));
                Assert.DoesNotContain(plan, item => item.Route.PageType == typeof(MarksPage));
                Assert.Equal(typeof(ReceiptsPage), GuidancePlan.Next("CashierPage", routes, shell.Can)?.Route.PageType);
                break;
            case "Promoter":
                Assert.Contains(plan, item => item.Route.PageType == typeof(PromoterDashboardPage));
                Assert.DoesNotContain(plan, item => item.Route.PageType == typeof(CashierPage));
                break;
        }
    }

    [Fact]
    public async Task Changement_de_session_invalide_l_ancien_guide_et_ses_commandes()
    {
        using var api = new ScoliaClient(Server);
        var shell = new ShellViewModel(api, new Preferences());
        SetSession(shell, Session("Secretary", Perm.SettingsWrite, Perm.StudentsRead, Perm.StudentsWrite));
        var guide = new GuidedUsePage(shell);
        var old = Assert.Single(guide.Steps.Where(step => step.Title == "Dossiers des apprenants"));
        typeof(ShellViewModel).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, guide);
        SetSession(shell, Session("Parent", Perm.ParentRead));
        await old.Open.ExecuteAsync();
        Assert.Same(guide, shell.Current);
        Assert.Empty(guide.Steps);
        Assert.DoesNotContain(shell.Navigation.SelectMany(group => group.Items), route => route.PageType == typeof(GuidedUsePage));
    }

    [Fact]
    public void Aucun_conseil_sur_les_ecrans_sensibles_ou_avant_connexion()
    {
        using var api = new ScoliaClient(Server);
        var shell = new ShellViewModel(api, new Preferences());
        Assert.False(new HomePage(shell).Guidance.Visible);
        Assert.Empty(GuidancePlan.Hint(nameof(EraseDataPage)));
        Assert.Empty(GuidancePlan.Hint(nameof(ReceiptDetailPage)));
        Assert.Contains("confirmation", GuidancePlan.Hint(nameof(CashierPage)), StringComparison.OrdinalIgnoreCase);
    }
}
