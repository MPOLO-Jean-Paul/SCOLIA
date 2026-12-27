using System.Xml.Linq;
using Scolia.Bureau.Controls;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class SchoolCarouselTests
{
    [Theory]
    [InlineData(3, true, true, true, true, false, false, true)]
    [InlineData(4, true, true, true, true, false, false, true)]
    [InlineData(0, true, true, true, true, false, false, false)]
    [InlineData(2, true, true, true, true, false, false, false)]
    [InlineData(5, true, true, true, true, false, false, false)]
    [InlineData(4, false, true, true, true, false, false, false)]
    [InlineData(4, true, false, true, true, false, false, false)]
    [InlineData(4, true, true, false, true, false, false, false)]
    [InlineData(4, true, true, true, false, false, false, false)]
    [InlineData(4, true, true, true, true, true, false, false)]
    [InlineData(4, true, true, true, true, false, true, false)]
    public void Lecture_automatique_uniquement_dans_accueil_visible_et_actif(
        int count, bool visible, bool foreground, bool activeHome, bool motion, bool paused, bool interacting, bool expected)
    {
        Assert.Equal(expected, SchoolCarouselPolicy.CanAutoplay(count, visible, foreground, activeHome,
            motion, paused, interacting));
        Assert.InRange(SchoolCarouselPolicy.Dwell.TotalSeconds, 6, 8);
        Assert.InRange(SchoolCarouselPolicy.Fade.TotalMilliseconds, 100, 250);
    }

    [Theory]
    [InlineData(80, 10, -1)]
    [InlineData(-80, 10, 1)]
    [InlineData(47, 0, 0)]
    [InlineData(60, 60, 0)]
    [InlineData(10, 90, 0)]
    [InlineData(-60, 50, 0)]
    public void Le_geste_de_diapositive_est_horizontal_et_confirme(double dx, double dy, int expected) =>
        Assert.Equal(expected, SchoolCarouselPolicy.SwipeDirection(dx, dy));

    [Theory]
    [InlineData(0, 4, -1, 3)]
    [InlineData(3, 4, 1, 0)]
    [InlineData(1, 3, 1, 2)]
    [InlineData(1, 3, -1, 0)]
    [InlineData(0, 0, 1, 0)]
    public void Les_illustrations_defilent_independamment_des_onglets(int index, int count, int direction, int expected) =>
        Assert.Equal(expected, SchoolCarouselPolicy.StepIndex(index, count, direction));

    [Fact]
    public void Le_carrousel_exclut_la_navigation_par_glissement_et_garde_le_journal_natif()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln"))) dir = dir.Parent;
        var source = Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable"),
            "src", "Scolia.Bureau");
        var carousel = XDocument.Load(Path.Combine(source, "Controls", "SchoolIllustrationCarousel.axaml"));
        Assert.Equal("swipeexcluded", Attr(carousel.Root!, "Classes"));
        foreach (var name in new[] { "PlayButton", "PreviousButton", "NextButton" })
        {
            var button = Assert.Single(carousel.Descendants(), e => Attr(e, "Name") == name);
            Assert.Equal("48", Attr(button, "Width"));
            Assert.Equal("48", Attr(button, "Height"));
            Assert.NotNull(Attr(button, "AutomationProperties.Name"));
        }
        var home = XDocument.Load(Path.Combine(source, "Views", "Phone", "HomeView.axaml"));
        var link = Assert.Single(home.Descendants(), e => Attr(e, "Name") == "RecentReceiptsLink");
        var fallback = Assert.Single(home.Descendants(), e => Attr(e, "Name") == "RecentReceiptsFallback");
        Assert.Contains(link.Descendants(), e => Attr(e, "Path") == "CanReadRecentReceipts");
        Assert.Contains(link.Descendants(), e => Attr(e, "Command") == "{Binding OpenRecentReceipts}");
        Assert.Contains(fallback.Descendants(), e => Attr(e, "ItemsSource") == "{Binding Receipts}");
        Assert.Contains(fallback.Descendants(), e => Attr(e, "Path") == "!HasSlides");
        Assert.Contains(home.Descendants(), e => Attr(e, "ItemsSource") == "{Binding Kpis}");
    }

    private static string? Attr(XElement node, string name) =>
        node.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
}
