using Avalonia.Controls;
using System.ComponentModel;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views;

public partial class MarksView : UserControl
{
    private MarksPage? model;
    public MarksView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachModel();
        AttachedToVisualTree += (_, _) => AttachModel();
        DetachedFromVisualTree += (_, _) => { if (model is not null) model.PropertyChanged -= ModelChanged; model = null; };
    }

    private void AttachModel()
    {
        if (model is not null) model.PropertyChanged -= ModelChanged;
        model = DataContext as MarksPage;
        if (model is not null) model.PropertyChanged += ModelChanged;
        ApplyColumns();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MarksPage.ShowNames)) ApplyColumns();
    }

    private void ApplyColumns()
    {
        var table = this.FindControl<DataGrid>("MarkTable");
        if (table is null) return;
        // Jamais de nom ni matricule dans une feuille anonyme ; le calcul de largeur ne peut pas réafficher ces colonnes.
        foreach (var column in table.Columns.Where(c => Equals(c.Header, "Matricule") || Equals(c.Header, "Nom complet")))
            GridPriority.SetAllowed(column, model is { ShowNames: true });
        GridPriority.Apply(table);
    }
}
