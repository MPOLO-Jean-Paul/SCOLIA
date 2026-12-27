namespace Scolia.Bureau.Controls;

/// <summary>Règles de défilement pures, indépendantes du calendrier et du rendu natif.</summary>
internal static class SchoolCarouselPolicy
{
    internal const int MinimumSlides = 3;
    internal const int MaximumSlides = 4;
    internal static readonly TimeSpan Dwell = TimeSpan.FromSeconds(6);
    internal static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(250);

    internal static bool CanAutoplay(int count, bool visible, bool foreground, bool activeHome,
        bool motionAllowed, bool paused, bool interacting) =>
        count is >= MinimumSlides and <= MaximumSlides && visible && foreground && activeHome && motionAllowed && !paused && !interacting;

    internal static int StepIndex(int index, int count, int direction) =>
        count <= 0 ? 0 : (index + Math.Sign(direction) + count) % count;

    // Le geste appartient seulement à l'illustration; un défilement ou une diagonale
    // conserve le comportement du ScrollViewer vertical qui contient l'accueil.
    internal static int SwipeDirection(double dx, double dy) =>
        Math.Abs(dx) >= 48 && Math.Abs(dx) >= 1.6 * Math.Abs(dy) ? -Math.Sign(dx) : 0;

    internal static bool HasHorizontalIntent(double dx, double dy) =>
        Math.Abs(dx) >= 24 && Math.Abs(dx) >= 1.6 * Math.Abs(dy);
}
