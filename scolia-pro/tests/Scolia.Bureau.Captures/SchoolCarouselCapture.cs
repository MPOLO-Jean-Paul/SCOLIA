using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Scolia.Bureau.Controls;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Captures;

/// <summary>Vérifie le véritable carrousel et son isolation des gestes du cadre natif.</summary>
internal static class SchoolCarouselCapture
{
    public static void Verify(Window window, ShellViewModel shell,
        Action<string, bool> check, Action<string> render, Action<Task> wait)
    {
        if (!Preferences.MobileLayout || shell.Current is not HomePage home) return;
        var carousel = window.GetVisualDescendants().OfType<SchoolIllustrationCarousel>().Single();
        var fallback = window.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "RecentReceiptsFallback");
        var link = window.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "RecentReceiptsLink");
        if (!carousel.HasSlides)
        {
            check("Carrousel sans illustrations approuvées : aucun emplacement vide",
                !carousel.IsEffectivelyVisible && !link.IsEffectivelyVisible && fallback.IsEffectivelyVisible == home.OverviewAvailable);
            return;
        }
        check("Carrousel approuvé : historique conservé par le journal natif",
            carousel.IsEffectivelyVisible && !fallback.IsEffectivelyVisible && link.IsEffectivelyVisible == home.CanReadRecentReceipts);
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(c => c.Name == "PhoneScroll");
        var initialOffset = scroll.Offset;
        var originalAnimations = shell.Prefs.Animations;

        void Reveal(Control target, double inset = 0)
        {
            var current = target.TranslatePoint(default, scroll);
            if (current is { } point)
                scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + point.Y - inset,
                    0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            wait(Task.Delay(100));
        }

        try
        {
            window.Activate();
            Reveal(carousel, 8);
            check("Carrousel : première image décodée uniquement dans le viewport", carousel.LoadedImageCount > 0);
            render("illustrations-accueil");
            var next = carousel.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "NextButton");
            Reveal(next, Math.Max(0, scroll.Viewport.Height / 2));
            var before = carousel.ActiveSlideIndex;
            var nextPoint = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), window);
            if (nextPoint is { } tap)
            {
                using var contact = window.TouchBegin(tap);
                window.TouchEnd(contact, tap);
                wait(Task.Delay(80));
            }
            check("Carrousel : appui confirmé change une seule illustration, pas la page",
                carousel.ActiveSlideIndex != before && ReferenceEquals(shell.Current, home));
            check("Carrousel : animations désactivées, aucun minuteur", !carousel.IsAutoplayRunning);

            var image = carousel.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "ImageArea");
            Reveal(image, 12);
            var center = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), window);
            if (center is { } start)
            {
                var end = start - new Vector(72, 0);
                var prior = carousel.ActiveSlideIndex;
                using var contact = window.TouchBegin(start);
                window.TouchMove(contact, start - new Vector(30, 0));
                window.TouchMove(contact, end);
                window.TouchEnd(contact, end);
                wait(Task.Delay(120));
                check("Carrousel : balayage horizontal local sans navigation d'onglet",
                    carousel.ActiveSlideIndex != prior && ReferenceEquals(shell.Current, home));
            }
            shell.Prefs.Animations = true;
            wait(Task.Delay(120));
            check("Carrousel : lecture automatique seulement au premier plan", carousel.IsAutoplayRunning);
            Platform.NotifyPresentationChanged(false);
            check("Carrousel : mise en arrière-plan arrête la lecture et libère les images",
                !carousel.IsAutoplayRunning && carousel.LoadedImageCount == 0);
            Platform.NotifyPresentationChanged(true);
            wait(Task.Delay(120));
            check("Carrousel : retour actif reprend le visuel, sans navigation", carousel.LoadedImageCount > 0
                && ReferenceEquals(shell.Current, home));
            scroll.Offset = default;
            wait(Task.Delay(120));
            check("Carrousel : hors viewport libère les images et arrête la minuterie",
                !carousel.IsAutoplayRunning && carousel.LoadedImageCount == 0);
        }
        finally
        {
            Platform.NotifyPresentationChanged(true);
            shell.Prefs.Animations = originalAnimations;
            scroll.Offset = initialOffset;
            wait(Task.Delay(100));
        }
    }
}
