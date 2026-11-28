using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class ReadingSpacingTests
{
    [Theory]
    [InlineData(-2, 1, 0.75)]
    [InlineData(0, 1, 0.75)]
    [InlineData(1.25, 1.25, 1.25)]
    [InlineData(99, 1.6, 1.5)]
    [InlineData(double.NaN, 1, 1)]
    [InlineData(double.PositiveInfinity, 1, 1)]
    [InlineData(double.NegativeInfinity, 1, 1)]
    public void Les_reglages_restent_valides_meme_avec_une_preference_endommagee(double value, double line, double content)
    {
        var prefs = new Preferences { LineSpacing = value, ContentSpacing = value };
        Assert.Equal(line, prefs.LineSpacing);
        Assert.Equal(content, prefs.ContentSpacing);
    }

    [Fact]
    public void Retablir_les_espaces_conserve_la_police_la_taille_et_les_autres_choix()
    {
        var prefs = new Preferences { LineSpacing = 1.6, ContentSpacing = 0.75, Font = "inter", Scale = 1.3, Theme = "dark", Compact = true };
        prefs.ResetReadingSpacing();
        Assert.Equal(1, prefs.LineSpacing);
        Assert.Equal(1, prefs.ContentSpacing);
        Assert.Equal("inter", prefs.Font);
        Assert.Equal(1.3, prefs.Scale);
        Assert.Equal("dark", prefs.Theme);
        Assert.True(prefs.Compact);
    }

    [Fact]
    public void Les_libelles_se_mettent_a_jour_pour_les_deux_curseurs()
    {
        var prefs = new Preferences();
        var changed = new List<string?>();
        prefs.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        prefs.LineSpacing = 1.4;
        prefs.ContentSpacing = 0.85;
        Assert.Equal("140 %", prefs.LineSpacingLabel);
        Assert.Equal("85 %", prefs.ContentSpacingLabel);
        Assert.Contains(nameof(Preferences.LineSpacingLabel), changed);
        Assert.Contains(nameof(Preferences.ContentSpacingLabel), changed);
    }
}
