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

    private void OnToggleMarkList(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (model is null) return;
        var table = this.FindControl<DataGrid>("MarkTable");
        // Intégrer d'abord une édition de cellule à la saisie locale. Ni sauvegarde réseau ni changement de feuille.
        if (model.MarkListExpanded && !model.Phone && table is { IsReadOnly: false } && !table.CommitEdit())
            return;
        model.MarkListExpanded = !model.MarkListExpanded;
    }

    private void OnBeginningMarkEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (model is { IsTeacher: true } && e.Row.DataContext is MarkEditRowVm { HasOfficialCode: false })
            e.Cancel = true;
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
