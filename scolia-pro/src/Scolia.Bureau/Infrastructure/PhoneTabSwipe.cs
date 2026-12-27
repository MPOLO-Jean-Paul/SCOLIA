using Avalonia;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Intention horizontale conservatrice : aucune navigation sur un tap, un défilement vertical,
/// un geste diagonal ou depuis la zone des gestes système. Un seul voisin, jamais de rebouclage.</summary>
internal sealed class PhoneTabSwipe(Point origin)
{
    internal const double EdgeInset = 24;
    internal const double IntentDistance = 24;
    internal const double TravelDistance = 72;
    private const double Ratio = 1.65;
    private double maxVertical;
    private int lockedDirection;
    internal bool Cancelled { get; private set; }
    internal bool Claimed => lockedDirection != 0;
    internal static bool CanBegin(Point point, double width) =>
        point.X >= EdgeInset && point.X <= width - EdgeInset;

    internal void Observe(Point point)
    {
        if (Cancelled) return;
        var dx = point.X - origin.X;
        var dy = Math.Abs(point.Y - origin.Y);
        maxVertical = Math.Max(maxVertical, dy);
        var horizontal = Math.Abs(dx);
        if (!Claimed)
        {
            // La première intention verticale/diagonale revient définitivement au ScrollViewer.
            if (dy >= IntentDistance && horizontal < dy * Ratio) { Cancelled = true; return; }
            if (horizontal >= IntentDistance && horizontal >= Math.Max(maxVertical * Ratio, IntentDistance))
                lockedDirection = Math.Sign(dx);
        }
        else if (Math.Sign(dx) != lockedDirection && horizontal >= IntentDistance)
            Cancelled = true;
    }

    internal int Complete(Point point)
    {
        Observe(point);
        var dx = point.X - origin.X;
        if (Cancelled || !Claimed || Math.Sign(dx) != lockedDirection
            || Math.Abs(dx) < TravelDistance || Math.Abs(dx) < maxVertical * Ratio)
            return 0;
        return lockedDirection; // doigt à droite -> onglet à droite
    }

    internal static int Neighbor(int index, int direction, int tabCount)
    {
        // tabCount compte les outils ; Menu occupe l'indice tabCount.
        if (direction is not (-1 or 1) || tabCount < 1 || index < 0 || index > tabCount) return -1;
        var neighbor = index + direction;
        return neighbor >= 0 && neighbor <= tabCount ? neighbor : -1;
    }
}
