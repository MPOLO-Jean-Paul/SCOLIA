using System.Xml.Linq;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>
/// Non-régression visuelle : les transitions restent courtes et ne changent
/// ni les positions des commandes ni les parcours d'authentification.
/// </summary>
public sealed class PremiumMotionViewsTests
{
    private static XDocument Load(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        var project = Path.Combine(dir?.FullName
            ?? throw new DirectoryNotFoundException("Scolia.sln introuvable."),
            "src", "Scolia.Bureau");
        return XDocument.Load(Path.Combine(project, relative));
    }

    private static XElement Style(string file, string selector) =>
        Assert.Single(Load(file).Descendants(), node =>
            node.Name.LocalName == "Style" &&
            node.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Selector" &&
                attribute.Value == selector));

    private static XElement Transition(XElement style, string property) =>
        Assert.Single(style.Descendants(), node =>
            node.Name.LocalName.EndsWith("Transition", StringComparison.Ordinal) &&
            node.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Property" &&
                attribute.Value == property));

    [Fact]
    public void Les_boutons_et_champs_communs_animent_couleurs_sans_recalcul_de_taille()
    {
        var theme = "Themes/Controls.axaml";
        var button = Style(theme, "Button");
        var opacity = Transition(button, "Opacity");
        Assert.Equal("0:0:0.14", opacity.Attribute("Duration")?.Value);
        // Un BrushTransition général ferait tomber le contraste des boutons
        // à moins de 4,5:1 pendant le basculement clair/sombre.
        Assert.DoesNotContain(button.Descendants(), node =>
            node.Name.LocalName == "BrushTransition" &&
            node.Attribute("Property")?.Value == "Background");
        Assert.DoesNotContain(button.Descendants(), n =>
            n.Name.LocalName.EndsWith("Transition", StringComparison.Ordinal) &&
            n.Attribute("Property")?.Value is "Width" or "Height" or "Margin");
        var field = Transition(Style(theme, "TextBox"), "BorderBrush");
        Assert.Equal("0:0:0.12", field.Attribute("Duration")?.Value);
    }

    [Fact]
    public void La_barre_mobile_indique_immediatement_l_onglet_selectionne()
    {
        var phone = "Themes/Phone.axaml";
        Assert.Contains(Style(phone, "Border.tabicon.selected").Elements(), node =>
            node.Attribute("Property")?.Value == "Background" &&
            node.Attribute("Value")?.Value == "{DynamicResource AccentSoftBrush}");
        Assert.DoesNotContain(Style(phone, "Border.tabicon").Elements(), node =>
            node.Attribute("Property")?.Value == "Transitions");
        Assert.DoesNotContain(Style(phone, "Button.phonetab").Elements(), node =>
            node.Attribute("Property")?.Value == "Transitions");
    }

    [Fact]
    public void Les_raccourcis_de_recherche_affichent_leur_nom_sans_coupure_sur_telephone()
    {
        Assert.Contains(Load("Views/Phone/SearchView.axaml").Descendants(), node => node.Name.LocalName == "SearchResultsView");
        var shortcut = Assert.Single(Load("Views/SearchResultsView.axaml").Descendants(), node =>
            node.Name.LocalName == "TextBlock" &&
            node.Attribute("Text")?.Value == "{Binding Label}");
        Assert.Equal("Wrap", shortcut.Attribute("TextWrapping")?.Value);
        Assert.Null(shortcut.Attribute("MaxLines"));
        Assert.Null(shortcut.Attribute("TextTrimming"));
    }

    [Fact]
    public void Les_intitules_de_mois_de_rattrapage_restent_dans_la_liste_et_pas_dans_la_barre_fixe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        var source = File.ReadAllText(Path.Combine(dir?.FullName
            ?? throw new DirectoryNotFoundException(), "src", "Scolia.Bureau",
            "ViewModels", "Cashier.cs"));
        Assert.Contains("if (Phone)", source, StringComparison.Ordinal);
        Assert.Contains("sélectionné", source, StringComparison.Ordinal);
        Assert.Contains("SelectedMonthsSummary()", source, StringComparison.Ordinal);
    }
}
