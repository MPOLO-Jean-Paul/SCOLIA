using Avalonia;
using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class PhoneTabSwipeTests
{
    [Theory]
    [InlineData(-100, 5, -1)]
    [InlineData(100, 5, 1)]
    [InlineData(40, 1, 0)]
    [InlineData(100, 100, 0)]
    [InlineData(25, 100, 0)]
    [InlineData(0, 0, 0)]
    public void Intention_confirmee_uniquement_horizontalement(double x, double y, int direction)
    {
        var swipe = new PhoneTabSwipe(new Point(150, 100));
        swipe.Observe(new Point(150 + x / 2, 100 + y / 2));
        Assert.Equal(direction, swipe.Complete(new Point(150 + x, 100 + y)));
    }

    [Fact]
    public void Une_direction_verticale_initiale_ne_se_transformera_pas_en_navigation()
    {
        var swipe = new PhoneTabSwipe(new Point(150, 100));
        swipe.Observe(new Point(155, 140));
        Assert.True(swipe.Cancelled);
        Assert.Equal(0, swipe.Complete(new Point(280, 102)));
    }

    [Fact]
    public void Un_geste_retourne_ou_trop_diagonal_est_annule()
    {
        var swipe = new PhoneTabSwipe(new Point(150, 100));
        swipe.Observe(new Point(190, 103));
        Assert.True(swipe.Claimed);
        swipe.Observe(new Point(120, 103));
        Assert.Equal(0, swipe.Complete(new Point(45, 103)));
        var diagonal = new PhoneTabSwipe(new Point(150, 100));
        diagonal.Observe(new Point(190, 103));
        diagonal.Observe(new Point(220, 170));
        Assert.Equal(0, diagonal.Complete(new Point(245, 170)));
    }

    [Theory]
    [InlineData(0, -1, 3, -1)]
    [InlineData(0, 1, 3, 1)]
    [InlineData(1, 1, 3, 2)]
    [InlineData(2, -1, 3, 1)]
    [InlineData(2, 1, 3, 3)]
    [InlineData(3, 1, 3, -1)]
    [InlineData(3, -1, 3, 2)]
    [InlineData(1, 1, 1, -1)]
    [InlineData(0, 1, 1, 1)]
    [InlineData(-1, 1, 3, -1)]
    [InlineData(0, 0, 3, -1)]
    public void Les_voisins_suivent_les_onglets_du_role_sans_boucle(int current, int direction, int count, int expected) =>
        Assert.Equal(expected, PhoneTabSwipe.Neighbor(current, direction, count));

    [Theory]
    [InlineData(5, false)]
    [InlineData(24, true)]
    [InlineData(160, true)]
    [InlineData(296, true)]
    [InlineData(315, false)]
    public void Les_bords_restent_reserves_aux_gestes_systeme(double x, bool accepted) =>
        Assert.Equal(accepted, PhoneTabSwipe.CanBegin(new Point(x, 50), 320));
}
