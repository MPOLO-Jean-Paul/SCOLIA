using System.ComponentModel;
using Avalonia.Controls;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views;

public partial class ItmCatalogImportView : UserControl
{
    private ItmCatalogImportPage? page;
    public ItmCatalogImportView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SwitchPage(DataContext as ItmCatalogImportPage);
        DetachedFromVisualTree += (_, _) => SwitchPage(null);
        AttachedToVisualTree += (_, _) => SwitchPage(DataContext as ItmCatalogImportPage);
    }
    private void SwitchPage(ItmCatalogImportPage? next)
    {
        if (ReferenceEquals(page, next)) return;
        if (page is not null) page.PropertyChanged -= PageChanged;
        page = next;
        if (page is not null) page.PropertyChanged += PageChanged;
    }
    private void PageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ItmCatalogImportPage.Reviewing) && this.FindControl<ScrollViewer>("CatalogBody") is { } body)
            body.Offset = default;
    }
}
