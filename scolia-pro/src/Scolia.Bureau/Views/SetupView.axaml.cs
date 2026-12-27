using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views;

public partial class SetupView : UserControl
{
    private const double MediumBelow = 1100;
    private const double NarrowBelow = 760;
    private SetupViewModel? subscribed;

    public SetupView()
    {
        InitializeComponent();
        SetupRoot.SizeChanged += (_, e) =>
        {
            SetupRoot.Classes.Set("medium", e.NewSize.Width < MediumBelow);
            SetupRoot.Classes.Set("narrow", e.NewSize.Width < NarrowBelow);
        };
        DataContextChanged += (_, _) => Subscribe();
        AttachedToVisualTree += (_, _) => Subscribe();
        DetachedFromVisualTree += (_, _) => Release();
    }

    private void Subscribe()
    {
        Release();
        subscribed = DataContext as SetupViewModel;
        if (subscribed is not null) subscribed.PropertyChanged += OnStepChanged;
        ResetScroll();
    }

    private void Release()
    {
        if (subscribed is not null) subscribed.PropertyChanged -= OnStepChanged;
        subscribed = null;
    }

    private void ResetScroll()
    {
        SetupBodyScroll.Offset = default;
        SetupTypeScroll.Offset = default;
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SetupViewModel.Step)) return;
        ResetScroll();
        var vm = subscribed;
        var step = vm?.Step;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(subscribed, vm) && vm?.Step == step) ResetScroll();
        }, DispatcherPriority.Background);
    }
}
