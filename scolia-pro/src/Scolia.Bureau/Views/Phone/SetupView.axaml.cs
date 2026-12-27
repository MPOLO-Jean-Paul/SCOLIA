using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views.Phone;

/// <summary>Assistant de configuration mobile : en-tête fixe et corps défilant, sans conserver le défilement d'une autre étape.</summary>
public partial class SetupView : UserControl
{
    private SetupViewModel? subscribed;

    public SetupView()
    {
        InitializeComponent();
        AuthLayout.Track(SetupRoot);
        DataContextChanged += (_, _) => Subscribe();
        AttachedToVisualTree += (_, _) => Subscribe();
        DetachedFromVisualTree += (_, _) => Release();
    }

    private void Subscribe()
    {
        Release();
        subscribed = DataContext as SetupViewModel;
        if (subscribed is not null) subscribed.PropertyChanged += OnStepChanged;
        SetupBodyScroll.Offset = default;
    }

    private void Release()
    {
        if (subscribed is not null) subscribed.PropertyChanged -= OnStepChanged;
        subscribed = null;
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SetupViewModel.Step)) return;
        SetupBodyScroll.Offset = default;
        var vm = subscribed;
        var step = vm?.Step;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(subscribed, vm) && vm?.Step == step)
                SetupBodyScroll.Offset = default;
        }, DispatcherPriority.Background);
    }
}
