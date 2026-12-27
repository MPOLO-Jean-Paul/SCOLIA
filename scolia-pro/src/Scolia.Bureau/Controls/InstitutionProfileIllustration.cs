using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Scolia.Bureau.Controls;

/// <summary>Une vignette locale et statique du profil choisi dans l'assistant; pas de marque d'école inventée.</summary>
public sealed class InstitutionProfileIllustration : Border
{
    public static readonly StyledProperty<string?> InstitutionTypeProperty =
        AvaloniaProperty.Register<InstitutionProfileIllustration, string?>(nameof(InstitutionType));

    private readonly Image preview = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private SchoolArt? selected;
    private Rect visibleViewport;
    private bool attached;

    public InstitutionProfileIllustration()
    {
        Child = preview;
        Height = 108;
        MaxWidth = 208;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        CornerRadius = new CornerRadius(14);
        ClipToBounds = true;
        IsHitTestVisible = false;
        IsVisible = false;
        EffectiveViewportChanged += (_, e) =>
        {
            visibleViewport = e.EffectiveViewport;
            UpdateImage();
        };
        SizeChanged += (_, _) => UpdateImage();
    }

    public string? InstitutionType
    {
        get => GetValue(InstitutionTypeProperty);
        set => SetValue(InstitutionTypeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InstitutionTypeProperty) SelectArt();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        SelectArt();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        visibleViewport = default;
        ReleaseImage();
        base.OnDetachedFromVisualTree(e);
    }

    private void SelectArt()
    {
        var art = SchoolArtCatalog.PreviewFor(InstitutionType);
        if (art is not null && !AssetLoader.Exists(SchoolArtCatalog.AssetUri(art))) art = null;
        if (!Equals(selected, art))
        {
            selected = art;
            ReleaseImage();
        }
        IsVisible = selected is not null;
        AutomationProperties.SetName(preview, selected is null ? string.Empty : $"Illustration : {selected.Caption}");
        UpdateImage();
    }

    private void UpdateImage()
    {
        if (!attached || !IsEffectivelyVisible || selected is null || Bounds.Width <= 0 || Bounds.Height <= 0 ||
            visibleViewport.Intersect(new Rect(Bounds.Size)) is not { Width: > 0, Height: > 0 })
        {
            ReleaseImage();
            return;
        }
        if (preview.Source is not null) return;
        try
        {
            using var stream = AssetLoader.Open(SchoolArtCatalog.AssetUri(selected));
            preview.Source = Bitmap.DecodeToWidth(stream, 420);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            // Un asset indisponible ne bloque jamais l'installation et ne laisse pas de place vide.
            IsVisible = false;
        }
    }

    private void ReleaseImage()
    {
        if (preview.Source is not Bitmap bitmap) return;
        preview.Source = null;
        Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
    }
}
