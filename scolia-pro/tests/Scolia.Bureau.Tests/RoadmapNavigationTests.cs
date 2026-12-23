using System.Reflection;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class RoadmapNavigationTests
{
    private static void SetRole(ShellViewModel shell, string role, params string[] permissions)
    {
        var session = new SessionDto(Guid.NewGuid(), role, role, role, role, permissions, false,
            "École de recette", "Recette", "2026-2027", "FC", "+243", PermissionPolicyVersion: 2);
        typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
        shell.RebuildRibbon();
    }

    [Fact]
    public void Enseignant_itm_retrouve_son_cahier_et_horaire_sans_doublon_de_cotes()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        SetRole(shell, "Enseignant", Perm.MarksEncode);
        Assert.Single(shell.Navigation.SelectMany(g => g.Items), i => i.PageType == typeof(MarksPage));
        var finder = new PhoneSettingsSearchVm(shell) { Query = "cahier de matières" };
        Assert.Single(finder.Results, x => x.Title == "Mes cours et cotes");
        finder.Query = "mon emploi du temps";
        Assert.Single(finder.Results, x => x.Title == "Mon emploi du temps");
        finder.Query = "inventaire du matériel";
        Assert.Empty(finder.Results);
    }

    [Fact]
    public void Secretariat_retrouve_les_actions_contextuelles_et_inventaire()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        SetRole(shell, "Secrétaire", Perm.StudentsRead, Perm.UsersManage, Perm.AcademicsRead, Perm.PaymentsRead);
        var finder = new PhoneSettingsSearchVm(shell) { Query = "accès parental" };
        Assert.Single(finder.Results, r => r.Title == shell.StudentTerms.PluralTitle);
        finder.Query = "documents officiels";
        Assert.Empty(finder.Results); // lecture seule ne permet pas d'émettre un document
        finder.Query = "cahier de matières";
        Assert.Single(finder.Results, r => r.Title == "Attribution des cours");
        finder.Query = "inventaire du matériel";
        Assert.Single(finder.Results, r => r.Title == "Inventaire du matériel");
        Assert.DoesNotContain(shell.PhoneTools.SelectMany(g => g.Commands), c => c.Label == "Journal des reçus");
        Assert.Single(shell.Navigation.SelectMany(g => g.Items), i => i.PageType == typeof(ReceiptsPage));
        Assert.Contains(RibbonCatalog.Build(shell).SelectMany(t => t.Groups).SelectMany(g => g.Commands),
            c => c.Label == "Journal des reçus");
    }

    [Fact]
    public void Parent_ne_retrouve_pas_les_modules_reserves_et_une_ancienne_action_est_invalidee()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        SetRole(shell, "Secrétaire", Perm.StudentsRead, Perm.UsersManage, Perm.PaymentsRead);
        var finder = new PhoneSettingsSearchVm(shell) { Query = "accès parental" };
        var old = Assert.Single(finder.Results, r => r.Title == shell.StudentTerms.PluralTitle);
        SetRole(shell, "Parent", Perm.ParentRead);
        var previousPage = shell.Current;
        old.Open.Execute(null);
        Assert.Same(previousPage, shell.Current);
        finder.Query = "mon enfant";
        Assert.Single(finder.Results, r => r.Title == "Mon enfant");
        foreach (var query in new[] { "inventaire du matériel", "cahier de matières", "accès parental", "accès client" })
        {
            finder.Query = query;
            Assert.Empty(finder.Results);
        }
    }
}
