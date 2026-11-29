using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Un contact tactile ne crée pas d'état décoratif de survol. Les cartes, leurs
/// pictogrammes et leurs contours restent solidaires pendant un glissement.
/// L'appui, la sélection et le focus clavier conservent leurs états propres.
/// </summary>
public static class NativeInput
{
    private static bool installed;

    /// <summary>Applique la même règle aux contrôles, à leurs templates et aux fenêtres contextuelles.</summary>
    public static void Install()
    {
        if (installed) return;
        installed = true;
        InputElement.PointerEnteredEvent.AddClassHandler<Control>((control, args) =>
        {
            if (!Platform.IsMobile && !PhoneLayout.Active && args.Pointer.Type != PointerType.Touch) return;
            // IsPointerOver reste géré par Avalonia : le hit-test, la capture et
            // la validation du clic au relâchement gardent leur fonctionnement.
            // Seul le pseudo-état visuel est retiré, avant le rendu des styles.
            ((IPseudoClasses)control.Classes).Remove(":pointerover");
        }, RoutingStrategies.Direct, handledEventsToo: true);
    }
}
