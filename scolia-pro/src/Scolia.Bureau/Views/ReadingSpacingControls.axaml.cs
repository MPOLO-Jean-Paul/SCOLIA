using Avalonia.Controls;
using Avalonia.Interactivity;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Views;

public partial class ReadingSpacingControls : UserControl
{
    public ReadingSpacingControls() => InitializeComponent();

    private void ResetSpacing(object? sender, RoutedEventArgs args)
    {
        if (DataContext is Preferences prefs) prefs.ResetReadingSpacing();
    }
}
