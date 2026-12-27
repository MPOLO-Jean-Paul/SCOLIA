using System.Reflection;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Domain.School;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class ItmCatalogMenuTests
{
    private static void Role(ShellViewModel shell, string role, string institution, params string[] permissions)
    {
        var session = new SessionDto(Guid.NewGuid(), role, role, role, role, permissions, false, "École synthétique", "IT", "2026-2027", "FC", "243",
            InstitutionType: institution, PermissionPolicyVersion: 2);
        typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
        shell.RebuildRibbon();
    }

    [Fact]
    public void Etablissement_est_un_bloc_de_premier_niveau_et_import_reste_reserve_au_secretariat_ITM()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        Role(shell, "Secretariat", InstitutionProfiles.ItmIm, Perm.SettingsWrite, Perm.AcademicsWrite, Perm.UsersManage);
        var block = Assert.Single(shell.PhoneMenuBlocks, b => b.Title == "ÉTABLISSEMENT");
        Assert.Equal(new[] { "Établissement", "Comptes et droits" }, block.NavigationGroups.Select(g => g.Title));
        Assert.Contains(block.NavigationGroups.SelectMany(g => g.Items), i => i.PageType == typeof(SchoolSettingsPage));
        Assert.Single(block.NavigationGroups.SelectMany(g => g.Items), i => i.PageType == typeof(ItmCatalogImportPage));
        Assert.Contains(block.NavigationGroups.SelectMany(g => g.SupplementalCommands), c => c.Label == "Nouvelle promotion");
        var school = new SchoolSettingsPage(shell);
        Assert.True(school.HasSchoolSections);
        Assert.False(school.HasPosteSections);
        Assert.True(school.CanImportCatalog);
        var device = new SettingsPage(shell, deviceOnly: true);
        Assert.False(device.HasSchoolSections); Assert.True(device.HasPosteSections); Assert.False(device.CanImportCatalog);
        var finder = new PhoneSettingsSearchVm(shell) { Query = "programme officiel" };
        Assert.Single(finder.Results, r => r.Title == "Importer automatiquement les cours");
        Role(shell, "Comptabilite", InstitutionProfiles.ItmIm, Perm.PaymentsRead);
        Assert.DoesNotContain(shell.PhoneMenuBlocks, b => b.Title == "ÉTABLISSEMENT");
        Role(shell, "Secretariat", InstitutionProfiles.Primaire, Perm.SettingsWrite, Perm.AcademicsWrite);
        Assert.False(ItmCatalogImportPage.CanAccess(shell));
        Assert.DoesNotContain(shell.Navigation.SelectMany(g => g.Items), i => i.PageType == typeof(ItmCatalogImportPage));
    }

    [Fact]
    public void Les_cartes_de_menu_ouvrent_uniquement_les_rubriques_autorisees_et_reviennent_sans_fermer_le_menu()
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        Role(shell, "Secretariat", InstitutionProfiles.ItmIm, Perm.SettingsWrite, Perm.AcademicsWrite,
            Perm.UsersManage, Perm.StudentsRead, Perm.StudentsWrite);
        shell.PhoneMenuOpen = true;
        var school = Assert.Single(shell.PhoneMenuBlocks, b => b.DisplayTitle == "Établissement");
        Assert.True(shell.PhoneMenuAtRoot);
        Assert.Contains("Importer automatiquement les cours", school.Summary);
        school.Open.Execute(null);
        Assert.Same(school, shell.ActivePhoneMenuBlock);
        Assert.False(shell.PhoneMenuAtRoot);
        Assert.True(shell.PhoneMenuOpen);
        Assert.Equal(new[] { "Établissement", "Comptes et droits" }, school.NavigationGroups.Select(g => g.Title));
        var schoolGroup = school.NavigationGroups[0];
        schoolGroup.Toggle.Execute(null);
        Assert.True(schoolGroup.IsExpanded);
        Assert.Contains(schoolGroup.Items, i => i.PageType == typeof(ItmCatalogImportPage));
        Assert.True(shell.TryBackPhoneMenu());
        Assert.True(shell.PhoneMenuAtRoot);
        Assert.True(shell.PhoneMenuOpen);
        Assert.False(schoolGroup.IsExpanded);
        var aid = Assert.Single(shell.PhoneMenuBlocks, b => b.DisplayTitle == "Aide");
        aid.Open.Execute(null);
        Assert.Same(aid, shell.ActivePhoneMenuBlock);
        shell.SettingsSearch.Activate.Execute(null);
        Assert.True(shell.PhoneMenuAtRoot);
        Assert.True(shell.SettingsSearch.IsOpen);
        shell.SettingsSearch.Query = "programme officiel";
        Assert.Single(shell.SettingsSearch.Results, r => r.Title == "Importer automatiquement les cours");
        Assert.True(shell.TryBackPhoneMenu());
        Assert.False(shell.SettingsSearch.IsOpen);
        Assert.True(shell.TryBackPhoneMenu());
        Assert.False(shell.PhoneMenuOpen);
        Role(shell, "Comptabilite", InstitutionProfiles.ItmIm, Perm.PaymentsRead);
        shell.PhoneMenuOpen = true;
        Assert.DoesNotContain(shell.PhoneMenuBlocks, b => b.DisplayTitle == "Établissement");
        Assert.DoesNotContain(shell.PhoneMenuBlocks, b => b.Summary.Contains("Importer automatiquement les cours", StringComparison.Ordinal));
        school.Open.Execute(null); // ancienne carte : aucun sous-menu désormais interdit
        Assert.True(shell.PhoneMenuAtRoot);
        foreach (var block in shell.PhoneMenuBlocks)
        {
            Assert.NotEmpty(block.Summary);
            block.Open.Execute(null);
            Assert.Same(block, shell.ActivePhoneMenuBlock);
            Assert.True(shell.ReturnToPhoneMenuRoot());
        }
    }

    [Fact]
    public void Les_choix_anciens_ne_sont_pas_devines_et_la_classification_connue_reste_fixe()
    {
        var p = new PromotionDto(Guid.NewGuid(), Guid.NewGuid(), "OLD1", "Classe", Guid.NewGuid(), "Ancienne option", 1, null,
            true, null, 1000, 10000, 0, []);
        var draft = new ItmCatalogDraftVm(p, () => { });
        Assert.Null(draft.Section); Assert.Null(draft.Approach); Assert.False(draft.IsComplete);
        draft.Section = draft.Sections.Single(s => s.Value == "INF");
        draft.Approach = draft.Approaches.Single(s => s.Value == "APO");
        Assert.True(draft.IsComplete); Assert.Equal(p.Id, draft.Selection.PromotionId);
        var classified = new ItmCatalogDraftVm(p with { ItmSectionCode = "INF", ItmApproach = "APC" }, () => { });
        Assert.False(classified.CanEditSection); Assert.False(classified.CanEditApproach);
        Assert.Equal("APC", classified.Selection.Approach);
        Assert.False(ScoliaClient.Queueable(HttpMethod.Post, "api/etablissement/programmes-itm/importer"));
    }
}
