using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Un contact tactile ne crée pas d'état décoratif de survol ou d'appui. Les cartes, leurs
/// pictogrammes et leurs contours restent solidaires pendant un glissement.
/// Le retour visuel attend le clic confirmé ; la sélection et le focus clavier sont conservés.
/// </summary>
public static class NativeInput
{
    private static bool installed;

    /// <summary>Applique la même règle aux contrôles, à leurs templates et aux fenêtres contextuelles.</summary>
    public static void Install()
    {
        if (installed) return;
        installed = true;
        InputElement.PointerEnteredEvent.AddClassHandler<Control>(NeutralizeContact, RoutingStrategies.Direct, handledEventsToo: true);
        // Le bouton pose :pressed pendant son traitement natif. Intervenir ensuite,
        // dans la phase Bubble, avant qu'une image soit dessinée, sans traiter l'événement.
        InputElement.PointerPressedEvent.AddClassHandler<Button>(NeutralizeContact, RoutingStrategies.Bubble, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<Control>(NeutralizeContact, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void NeutralizeContact(Control control, PointerEventArgs args)
    {
        if (!Platform.IsMobile && !PhoneLayout.Active && args.Pointer.Type != PointerType.Touch) return;
        // Les propriétés natives IsPointerOver/IsPressed, le hit-test, la capture
        // et les gestes de défilement restent sous le contrôle d'Avalonia.
        var visualStates = (IPseudoClasses)control.Classes;
        visualStates.Remove(":pointerover");
        if (control is Button) visualStates.Remove(":pressed");
        // Les curseurs et barres de défilement conservent leur retour de manipulation.
        // TouchFeedback produit l'onde et la vibration au seul Button.Click confirmé.
    }
}
