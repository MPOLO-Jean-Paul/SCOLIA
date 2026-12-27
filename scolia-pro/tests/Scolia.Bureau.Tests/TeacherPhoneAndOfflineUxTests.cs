using System.Xml.Linq;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>
/// Contrôle les défauts constatés sur Android : texte technique dans les boutons,
/// grande carte d'accueil enseignant, onglets inégaux et alerte hors ligne trop longue.
/// </summary>
public sealed class TeacherPhoneAndOfflineUxTests
{
    private static string Source(string relative)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Scolia.sln")))
            folder = folder.Parent;
        return Path.Combine(folder?.FullName ?? throw new DirectoryNotFoundException(), "src", "Scolia.Bureau", relative);
    }

    private static XDocument View(string relative) => XDocument.Load(Source("Views/" + relative));

    private static bool Attr(XElement element, string attribute, string value) =>
        element.Attributes().Any(a => a.Name.LocalName == attribute && a.Value == value);

    [Fact]
    public void Les_actions_enseignant_affichent_de_vrais_textes_et_pas_un_objet_TextBlock()
    {
        var doc = View("TeacherHomeView.axaml");
        var actions = doc.Descendants().Where(x =>
            x.Name.LocalName == "Button" && Attr(x, "Classes", "heroaction")).ToArray();
        Assert.Equal(5, actions.Length);
        Assert.Equal(5, actions.Select(x => x.Attribute("Command")?.Value).Distinct().Count());
        Assert.Contains(actions, x => Attr(x, "Content", "Exporter mes cotes") &&
            Attr(x, "Command", "{Binding ExportAllMarks}"));
        Assert.Contains(actions, x => Attr(x, "Content", "Encoder mes cotes") &&
            Attr(x, "Command", "{Binding EncodeByCode}"));
        Assert.Contains(actions, x => Attr(x, "Content", "Mon code d'accès") &&
            Attr(x, "Command", "{Binding ChooseCode}"));
        Assert.Contains(actions, x => Attr(x, "Content", "Mon emploi du temps") &&
            Attr(x, "Command", "{Binding OpenTimetable}"));
        Assert.Contains(actions, x => Attr(x, "Content", "Présences des apprenants") &&
            Attr(x, "Command", "{Binding OpenStudentAttendance}"));
        Assert.All(actions, x => Assert.DoesNotContain(x.Elements(), child =>
            child.Name.LocalName == "TextBlock"));
    }

    [Fact]
    public void Accueil_enseignant_android_utilise_les_groupes_du_secretariat()
    {
        var doc = View("Phone/TeacherHomeView.axaml");
        var root = Assert.Single(doc.Descendants(), x =>
            Attr(x, "Name", "TeacherPhoneSections"));
        Assert.DoesNotContain(root.Descendants(), x => x.Name.LocalName == "ScrollViewer");
        Assert.Contains(root.Descendants(), x =>
            x.Name.LocalName == "ItemsControl" && Attr(x, "ItemsSource", "{Binding Stats}"));
        Assert.Contains(root.Descendants(), x =>
            x.Name.LocalName == "ItemsControl" && Attr(x, "ItemsSource", "{Binding Courses}"));
        Assert.Contains(root.Descendants(), x =>
            x.Name.LocalName == "Button" && Attr(x, "Command", "{Binding ChooseCode}"));
        Assert.Contains(root.Descendants(), x =>
            x.Name.LocalName == "Button" && Attr(x, "Command", "{Binding EncodeByCode}"));

        Assert.Contains(root.Descendants(), x =>
            x.Name.LocalName == "Button" && Attr(x, "Command", "{Binding OpenTimetable}"));

        var desktop = Assert.Single(View("TeacherHomeView.axaml").Descendants(), x =>
            x.Name.LocalName == "ScrollViewer");
        Assert.True(Attr(desktop, "IsVisible", "{Binding NotPhone}"));
    }


    [Fact]
    public void Apercu_enseignant_conserve_des_icones_colorees_en_clair_et_en_sombre()
    {
        var source = File.ReadAllText(Source("ViewModels/TeacherSpace.cs"));
        var homeStart = source.IndexOf("public sealed class TeacherHomePage", StringComparison.Ordinal);
        Assert.True(homeStart >= 0);
        var home = source[homeStart..];
        foreach (var tone in new[] { "TonePurple", "ToneBlue", "ToneOrange", "ToneTeal" })
            Assert.Contains($"IconPalette.Get(\"{tone}\")", home, StringComparison.Ordinal);
        var stats = home[home.IndexOf("nextStats.Add(new KpiVm", StringComparison.Ordinal)..];
        Assert.DoesNotContain("ThemeBrush.Get(", stats, StringComparison.Ordinal);

        var doc = View("Phone/TeacherHomeView.axaml");
        var phone = Assert.Single(doc.Descendants(), x =>
            Attr(x, "Name", "TeacherPhoneSections"));
        var overview = Assert.Single(phone.Descendants(), x =>
            x.Name.LocalName == "ItemsControl" && Attr(x, "ItemsSource", "{Binding Stats}"));
        // Les illustrations Fluent utilisent Icon ; le fond neutre n'est plus la source de leur couleur.
        // Une ancienne liaison Brush absente de KpiVm ne doit pas revenir sur cet écran.
        Assert.NotNull(typeof(KpiVm).GetProperty(nameof(KpiVm.Accent)));
        Assert.Null(typeof(KpiVm).GetProperty("Brush"));
        Assert.True(Attr(overview, "ItemTemplate", "{StaticResource PhoneMetricTile}"));
        var theme = XDocument.Load(Source("Themes/PhonePremium.axaml"));
        var content = Assert.Single(theme.Descendants(), x => Attr(x, "Key", "PhoneMetricContent"));
        Assert.Contains(content.Descendants(), x => x.Name.LocalName == "Image" &&
            Attr(x, "Source", "{Binding Icon, Converter={x:Static infra:FluentGlyphs.ArtworkConverter}}"));
        Assert.NotNull(Scolia.Bureau.Infrastructure.FluentGlyphs.ArtworkKey(Material.Icons.MaterialIconKind.AccountSchool));
        Assert.DoesNotContain(overview.Descendants(), x =>
            x.Name.LocalName == "Border" && Attr(x, "Background", "{Binding Brush}"));
    }

    [Fact]
    public void Progression_et_regles_enseignant_restent_lisibles_et_accessibles()
    {
        var doc = View("Phone/TeacherHomeView.axaml");
        Assert.Contains(doc.Descendants(), x =>
            x.Name.LocalName == "ProgressBar" && Attr(x, "Value", "{Binding Percent, Mode=OneWay}"));
        var rule = Assert.Single(doc.Descendants(), x =>
            x.Name.LocalName == "Expander" && x.Descendants().Any(t => Attr(t, "Text", "{Binding Rules}")));
        Assert.True(Attr(rule, "IsExpanded", "False"));
        Assert.Contains(rule.Descendants(), x =>
            x.Name.LocalName == "TextBlock" && Attr(x, "Text", "{Binding Rules}"));
        var courses = Assert.Single(doc.Descendants(), x => x.Name.LocalName == "Expander" && Attr(x, "Name", "TeacherCoursesExpander"));
        Assert.True(Attr(courses, "IsExpanded", "True"));
        Assert.Contains(courses.Descendants(), x => Attr(x, "ItemsSource", "{Binding Courses}"));
        Assert.Contains(doc.Descendants(), x => Attr(x, "Command", "{Binding ExportAllMarks}"));
    }

    [Fact]
    public void Bas_ecran_trois_onglets_equilibres_et_menu_avec_indicateur()
    {
        var phone = View("PhoneFrame.axaml");
        var menu = Assert.Single(phone.Descendants(), x => Attr(x, "Name", "MenuTab"));
        Assert.Contains(menu.Descendants(), x =>
            x.Name.LocalName == "Border" && Attr(x, "Classes", "tabicon") &&
            Attr(x, "Classes.selected", "{Binding PhoneMenuSelected}"));
        var source = File.ReadAllText(Source("Views/PhoneFrame.axaml.cs"));
        Assert.Contains("TabGrid.Bounds.Width / count", source, StringComparison.Ordinal);
        Assert.Contains("nameof(ShellViewModel.PhoneTabs)", source, StringComparison.Ordinal);
        var nav = File.ReadAllText(Source("ViewModels/Sidebar.cs"));
        Assert.Contains("\"Mes cours et cotes\" => \"Cours & cotes\"", nav, StringComparison.Ordinal);
    }

}
