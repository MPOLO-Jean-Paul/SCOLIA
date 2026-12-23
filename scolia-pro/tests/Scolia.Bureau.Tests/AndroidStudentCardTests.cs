using System.Xml.Linq;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class AndroidStudentCardTests
{
    [Fact]
    public void La_liste_android_affiche_des_fiches_cliquables_sans_grille_horizontale()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable");
        var xml = XDocument.Load(Path.Combine(root, "src", "Scolia.Bureau", "Views", "StudentsView.axaml"));
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "Button"
            && element.Attributes().Any(a => a.Name.LocalName == "Command"
                && a.Value.Contains("OpenStudentOnPhone", StringComparison.Ordinal))
            && element.Attributes().Any(a => a.Name.LocalName == "CommandParameter"));
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "DataGrid"
            && element.Attributes().Any(a => a.Name.LocalName == "IsVisible"
                && a.Value.Contains("NotPhone", StringComparison.Ordinal)));
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "ItemsControl"
            && element.Attributes().Any(a => a.Name.LocalName == "IsVisible"
                && a.Value.Contains("Phone", StringComparison.Ordinal)));
    }

    [Fact]
    public void Filtres_mobiles_pliables_laissent_la_liste_visible_et_accessible()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable");
        var xml = XDocument.Load(Path.Combine(root, "src", "Scolia.Bureau", "Views", "StudentsView.axaml"));
        var filters = Assert.Single(xml.Descendants(), e => e.Name.LocalName == "Expander" && (string?)e.Attribute("Header") == "Filtrer les apprenants");
        Assert.NotEqual("True", (string?)filters.Attribute("IsExpanded"));
        Assert.Contains(filters.Descendants(), e => (string?)e.Attribute("AutomationProperties.Name") == "Filtrer par promotion");
        Assert.Contains(filters.Descendants(), e => (string?)e.Attribute("AutomationProperties.Name") == "Mois d’inscription");
        Assert.Contains(filters.Descendants(), e => (string?)e.Attribute("Command") == "{Binding ClearFilters}");
        Assert.DoesNotContain(filters.Descendants(), e => (string?)e.Attribute("ItemsSource") == "{Binding Items}");
    }

    [Fact]
    public void Etat_du_code_annuel_clair_sans_ligne_vide()
    {
        var row = new StudentRow(Guid.NewGuid(), "", "Apprenant fictif", "F", "INF1", "Actif", Avalonia.Media.Brushes.Green,
            "—", "0 FC", "À jour", Avalonia.Media.Brushes.Green);
        Assert.False(row.HasCodeCaption);
        var missing = row with { ShowMissingCode = true };
        Assert.True(missing.HasCodeCaption);
        Assert.Equal("Code anonyme : non attribué", missing.CodeCaption);
        var assigned = missing with { Matricule = "A12B3C" };
        Assert.True(assigned.HasCodeCaption);
        Assert.Equal("Code anonyme : A12B3C", assigned.CodeCaption);
    }

    [Fact]
    public void Le_dossier_peut_s_ouvrir_au_toucher()
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        var page = new StudentsPage(shell);
        Assert.NotNull(page.OpenStudentOnPhone);
    }
}
