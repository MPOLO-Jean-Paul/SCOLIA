using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Controls;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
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
        check("Carrousel : aucun raccourci redondant de reçus en accueil mobile",
            !window.GetVisualDescendants().OfType<TextBlock>().Any(c => c.IsEffectivelyVisible
                && c.Text is "Encaissements récents" or "Consulter le journal des reçus"));
        check("Carrousel : journal natif Paiement toujours réservé au rôle autorisé",
            shell.PhoneTabs.Any(item => item.PageType == typeof(ReceiptsPage)) == shell.Can(Perm.PaymentsRead));
        if (!carousel.HasSlides)
        {
            check("Carrousel sans illustrations approuvées : aucun emplacement vide", !carousel.IsEffectivelyVisible);
            return;
        }
        check("Carrousel approuvé : bandeau natif visible", carousel.IsEffectivelyVisible);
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
            var before = carousel.ActiveSlideIndex;
            var expected = SchoolCarouselPolicy.StepIndex(before, carousel.SlideCount, 1);
            var next = carousel.GetVisualDescendants().OfType<Button>().Single(c => c.Name == $"SlideButton{expected + 1}");
            var indicators = carousel.GetVisualDescendants().OfType<Button>().Where(c => c.Name?.StartsWith("SlideButton", StringComparison.Ordinal) == true).ToArray();
            check("Carrousel : une cible tactile accessible de 44dp par segment",
                indicators.Length == carousel.SlideCount && indicators.All(c => c.Bounds.Width >= 43.5 && c.Bounds.Height >= 43.5
                    && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))));
            Reveal(next, Math.Max(0, scroll.Viewport.Height / 2));
            var nextPoint = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), window);
            if (nextPoint is { } tap)
            {
                using var contact = window.TouchBegin(tap);
                window.TouchEnd(contact, tap);
                wait(Task.Delay(80));
            }
            check("Carrousel : appui confirmé change une seule illustration, pas la page",
                carousel.ActiveSlideIndex == expected && ReferenceEquals(shell.Current, home));
            render("illustrations-accueil-suivante");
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
                    carousel.ActiveSlideIndex == SchoolCarouselPolicy.StepIndex(prior, carousel.SlideCount, 1) && ReferenceEquals(shell.Current, home));
            }
            shell.Prefs.Animations = true;
            wait(Task.Delay(120));
            check("Carrousel : lecture automatique seulement au premier plan", carousel.IsAutoplayRunning);
            // Un seul parcours de recette temps réel vérifie le minuteur natif (6 s),
            // en plus de sa politique testée pour toutes les autres configurations.
            if (window.Width == 390 && window.Height == 844 && shell.Session?.UserName == "admin")
            {
                var timed = carousel.ActiveSlideIndex;
                // RunJobs seul ne délivre pas les échéances du DispatcherTimer dans
                // Avalonia Headless. La boucle native, avec une échéance réelle,
                // les délivre sans simuler de Tick ni faire avancer l'index nous-mêmes.
                using (var stop = new CancellationTokenSource(SchoolCarouselPolicy.Dwell + TimeSpan.FromMilliseconds(600)))
                    Dispatcher.UIThread.MainLoop(stop.Token);
                check("Carrousel : le délai natif fait avancer une seule illustration automatiquement",
                    carousel.ActiveSlideIndex == SchoolCarouselPolicy.StepIndex(timed, carousel.SlideCount, 1));
                render("illustrations-accueil-automatique");
                var play = carousel.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "PlayButton");
                check("Carrousel : commande de pause accessible", play.IsEffectivelyVisible && play.IsEnabled);
                Reveal(play, Math.Max(0, scroll.Viewport.Height / 2));
                if (play.TranslatePoint(new Point(play.Bounds.Width / 2, play.Bounds.Height / 2), window) is { } playPoint)
                {
                    using (var contact = window.TouchBegin(playPoint)) window.TouchEnd(contact, playPoint);
                    wait(Task.Delay(80));
                    check("Carrousel : pause manuelle confirmée sans changer la page", !carousel.IsAutoplayRunning
                        && ReferenceEquals(shell.Current, home));
                    using (var contact = window.TouchBegin(playPoint)) window.TouchEnd(contact, playPoint);
                    wait(Task.Delay(80));
                    check("Carrousel : reprise manuelle confirmée", carousel.IsAutoplayRunning
                        && ReferenceEquals(shell.Current, home));
                }
                else check("Carrousel : cible tactile de pause dans la fenêtre", false);
            }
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
