using System.Xml.Linq;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>Le cadre de travail mobile doit garder la même grille que le contenu, sans régression de navigation.</summary>
public sealed class NativeChromeLayoutTests
{
    private static string Source(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable."),
            "src", "Scolia.Bureau", relative);
    }

    private static string? Attr(XElement node, string key) =>
        node.Attributes().FirstOrDefault(a => a.Name.LocalName == key)?.Value;

    private static XElement Named(XDocument document, string name) =>
        Assert.Single(document.Descendants(), e => Attr(e, "Name") == name);

    private static string? StyleValue(XDocument document, string selector, string property) =>
        Attr(Assert.Single(Assert.Single(document.Descendants(), e => Attr(e, "Selector") == selector)
            .Elements(), e => Attr(e, "Property") == property), "Value");

    [Fact]
    public void Le_logo_et_le_titre_sont_alignes_au_contenu_avec_un_vrai_retrait()
    {
        var frame = XDocument.Load(Source("Views/PhoneFrame.axaml"));
        var styles = XDocument.Load(Source("Themes/PhonePremium.axaml"));
        Assert.Equal("4,2,4,6", StyleValue(styles, "LayoutTransformControl.phone Border.phonebar", "Padding"));
        Assert.Equal("12,4,12,0", Attr(Named(frame, "PhoneHeaderGrid"), "Margin"));
        Assert.Equal("0,4,0,0", StyleValue(styles, "LayoutTransformControl.phone TextBlock#PhonePageHeading", "Margin"));
        Assert.Equal("16,14,16,24", StyleValue(styles, "LayoutTransformControl.phone TransitioningContentControl#PhoneHost", "Margin"));
        var brand = Named(frame, "PhoneBrandMark");
        Assert.Equal("40", Attr(brand, "Width"));
        Assert.Equal("40", Attr(brand, "Height"));
        Assert.Equal("Center", Attr(brand, "VerticalAlignment"));
        Assert.Equal("{Binding !CanGoBack}", Attr(brand, "IsVisible"));
        var image = Assert.Single(brand.Elements());
        Assert.Equal("{DynamicResource ScoliaMark}", Attr(image, "Source"));
        Assert.Equal("28", Attr(image, "Width"));
        Assert.Equal("28", Attr(image, "Height"));
        Assert.Equal("Uniform", Attr(image, "Stretch"));
        Assert.Equal("True", Attr(image, "UseLayoutRounding"));
        var context = Assert.Single(Named(frame, "PhoneContextLine").Elements());
        Assert.Equal("0,4,0,8", Attr(context, "Margin"));
        // Seul le logo, qui n'est pas un bouton, est compacté ; les actions restent tactiles.
        Assert.Equal("48", StyleValue(styles, "LayoutTransformControl.phone Button.phoneicon", "Width"));
        Assert.Equal("48", StyleValue(styles, "LayoutTransformControl.phone Button.phoneicon", "Height"));
        Assert.Equal("{Binding CanGoBack}", Attr(Named(frame, "PhoneBack"), "IsVisible"));
    }

    [Fact]
    public void Le_theme_mobile_a_une_cible_accessible_avant_le_reseau()
    {
        var frame = XDocument.Load(Source("Views/PhoneFrame.axaml"));
        var toggle = Named(frame, "PhoneThemeToggle");
        var network = Named(frame, "PhoneNetwork");
        Assert.Equal("{Binding ShowPhoneThemeToggle}", Attr(toggle, "IsVisible"));
        Assert.Equal("48", Attr(toggle, "Width"));
        Assert.Equal("48", Attr(toggle, "Height"));
        Assert.Equal("OnHomeThemeToggle", Attr(toggle, "Click"));
        Assert.NotNull(Attr(toggle, "AutomationProperties.Name"));
        Assert.Same(toggle.Parent, network.Parent);
        Assert.Equal("Horizontal", Attr(toggle.Parent!, "Orientation"));
        Assert.Equal("2", Attr(toggle.Parent!, "Grid.Column"));
        Assert.True(toggle.ElementsAfterSelf().Contains(network));
        var icon = Assert.Single(toggle.Elements());
        Assert.Equal("24", Attr(icon, "Width"));
        Assert.Equal("24", Attr(icon, "Height"));
    }

    [Fact]
    public void Le_menu_et_les_messages_restent_lisibles_sur_petit_ecran()
    {
        var frame = XDocument.Load(Source("Views/PhoneFrame.axaml"));
        var results = Assert.Single(frame.Descendants(), e => e.Name.LocalName == "StackPanel" &&
            Attr(e, "IsVisible") == "{Binding SettingsSearch.HasQuery}");
        Assert.Equal("0,0,0,4", Attr(results, "Margin"));
        var remote = Assert.Single(frame.Descendants(), e => Attr(e, "Classes") == "remotechip");
        // Le bandeau doit réserver sa propre place dans l'en-tête, avant le guide
        // et le contenu défilant, plutôt que flotter par-dessus leurs commandes.
        Assert.Equal("16,6,16,6", Attr(remote, "Margin"));
        Assert.Equal("PhoneRemoteNotice", Attr(remote, "Name"));
        Assert.Same(Named(frame, "PhoneHeaderGrid").Parent, remote.Parent);
        Assert.Null(Attr(remote, "Grid.Row"));
        Assert.DoesNotContain(Named(frame, "PhoneScroll").Descendants(), e => ReferenceEquals(e, remote));
        Assert.Equal("{Binding ApplyRemoteCommand}", Attr(remote, "Command"));
        Assert.Equal("48", Attr(remote, "MinHeight"));
        var label = Assert.Single(remote.Descendants(), e => e.Name.LocalName == "TextBlock");
        Assert.Equal("Wrap", Attr(label, "TextWrapping"));
        var styles = XDocument.Load(Source("Themes/Phone.axaml"));
        Assert.Equal("{DynamicResource OnAccentBrush}", StyleValue(styles, "Button.remotechip", "Foreground"));
        foreach (var hint in new[] { "Fermer la recherche", "Effacer la recherche du menu", "{Binding SettingsSearch.VoiceTip}" })
            Assert.Contains(frame.Descendants(), e => Attr(e, "AutomationProperties.Name") == hint);
    }

    [Fact]
    public void Le_dialogue_reseau_empile_ses_commandes_sur_ecran_etroit()
    {
        var network = XDocument.Load(Source("Views/NetworkView.axaml"));
        var footer = Named(network, "NetworkFooter");
        Assert.Equal("340", Attr(footer, "Adaptive.StackBelow"));
        var sync = Named(network, "NetworkSyncNow");
        Assert.Equal("48", Attr(sync, "MinHeight"));
        Assert.Equal("{Binding Sync.SyncNow}", Attr(sync, "Command"));
        Assert.Equal("{Binding Sync.CanSyncNow}", Attr(sync, "IsEnabled"));
        var close = Assert.Single(footer.Elements(), e => Attr(e, "Command") == "{Binding Close}");
        Assert.Equal("48", Attr(close, "MinHeight"));
    }

    [Fact]
    public void Les_boutons_a_icone_fluent_ne_rendent_jamais_un_nom_de_type_a_la_place_du_libelle()
    {
        // Icons.Lead construit déjà son TextBlock à partir de Content.ToString().
        // Un TextBlock enfant ne doit donc pas lui servir de contenu.
        foreach (var folder in new[] { "Views", "Controls" })
        foreach (var path in Directory.EnumerateFiles(Source(folder), "*.axaml", SearchOption.AllDirectories))
        foreach (var button in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "Button" && Attr(e, "Icons.Lead") is not null))
            Assert.DoesNotContain(button.Elements(), e => e.Name.LocalName == "TextBlock");
    }

    [Fact]
    public void Le_cadre_mobile_respecte_aussi_la_reduction_des_mouvements_systeme()
    {
        var frame = File.ReadAllText(Source("Views/PhoneFrame.axaml.cs"));
        Assert.Contains("!shell.Prefs.EffectiveAnimations", frame, StringComparison.Ordinal);
        Assert.Contains("nameof(Infrastructure.Preferences.EffectiveAnimations)", frame, StringComparison.Ordinal);
        var view = XDocument.Load(Source("Views/PhoneFrame.axaml"));
        Assert.Contains(view.Descendants(), e => Attr(e, "Classes.anim") == "{Binding Prefs.EffectiveAnimations}");
    }
    [Fact]
    public void Le_telephone_ne_construit_pas_le_grand_arbre_du_bureau()
    {
        var view = XDocument.Load(Source("Views/MainView.axaml"));
        var desktop = Named(view, "DesktopArea");
        var branch = desktop.Parent;
        Assert.NotNull(branch);
        Assert.Equal("Default", Attr(branch, "Options"));
        Assert.Equal("OnPlatform", branch.Parent?.Name.LocalName);
        var mobile = Assert.Single(branch.Parent!.Elements(), e => Attr(e, "Options") == "Android, iOS");
        Assert.Equal("False", Attr(Assert.Single(mobile.Elements()), "IsVisible"));
        Assert.DoesNotContain(mobile.Descendants(), e => Attr(e, "Name") == "DesktopArea");
        Assert.Single(view.Descendants(), e => e.Name.LocalName == "PhoneFrame");
    }
}
