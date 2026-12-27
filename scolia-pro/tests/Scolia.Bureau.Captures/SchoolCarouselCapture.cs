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

/// <summary>Recette du véritable bandeau du profil authentifié, sans données d'une école réelle.</summary>
internal static class SchoolCarouselCapture
{
    public static void Verify(Window window, ShellViewModel shell,
        Action<string, bool> check, Action<string> render, Action<Task> wait)
    {
        if (!Preferences.MobileLayout || shell.Current is not HomePage home) return;
        var carousel = window.GetVisualDescendants().OfType<SchoolIllustrationCarousel>().Single();
        var expected = SchoolArtCatalog.For(shell.Session?.IllustrationInstitutionType);
        check("Carrousel : aucun raccourci redondant de reçus en accueil mobile",
            !window.GetVisualDescendants().OfType<TextBlock>().Any(c => c.IsEffectivelyVisible
                && c.Text is "Encaissements récents" or "Consulter le journal des reçus"));
        check("Carrousel : journal Paiement toujours disponible pour le rôle autorisé",
            shell.PhoneTabs.Any(item => item.PageType == typeof(ReceiptsPage)) == shell.Can(Perm.PaymentsRead));
        check("Carrousel : catalogue exact du profil déclaré, sans mélange", carousel.SlideCount == expected.Count);
        if (expected.Count == 0)
        {
            check("Profil non confirmé : aucun emplacement ni image d'un type supposé",
                !carousel.HasSlides && !carousel.IsEffectivelyVisible && carousel.LoadedImageCount == 0 && !carousel.IsAutoplayRunning);
            return;
        }
        check("Profil confirmé : bandeau natif du profil visible, placé avant Outils recommandés",
            carousel.IsEffectivelyVisible && carousel.VisualInstitutionType == shell.Session?.IllustrationInstitutionType
            && carousel.Parent is StackPanel sections && sections.Children.IndexOf(carousel) < sections.Children.IndexOf(
                sections.Children.OfType<StackPanel>().Single(p => p.Children.OfType<TextBlock>().Any(t => t.Text == "Outils recommandés"))));
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(c => c.Name == "PhoneScroll");
        var initialOffset = scroll.Offset;
        var originalAnimations = shell.Prefs.Animations;
        var originalHeight = window.Height;

        void Reveal(Control target, double inset = 0)
        {
            var current = target.TranslatePoint(default, scroll);
            if (current is { } point)
                scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + point.Y - inset,
                    0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            wait(Task.Delay(100));
        }
        bool Click(Button button)
        {
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            if (point is not { } tap) return false;
            using var contact = window.TouchBegin(tap);
            window.TouchEnd(contact, tap);
            wait(Task.Delay(80));
            return true;
        }
        bool CorrectImage() => carousel.ActiveAsset == SchoolArtCatalog.AssetUri(expected[carousel.ActiveSlideIndex]);
        bool OutsideViewport()
        {
            var point = carousel.TranslatePoint(default, scroll);
            if (point is not { } p) return true;
            var overlap = Math.Min(p.Y + carousel.Bounds.Height, scroll.Viewport.Height) - Math.Max(p.Y, 0);
            return overlap < Math.Min(48, carousel.Bounds.Height);
        }

        try
        {
            window.Activate();
            Reveal(carousel, 8);
            check("Carrousel : première image décodée uniquement dans le viewport et profil correct",
                carousel.LoadedImageCount > 0 && CorrectImage());
            render("illustrations-accueil");
            // Le contrôle masqué (photo unique) peut ne pas être matérialisé
            // dans l'arbre visuel headless; le NameScope XAML reste disponible.
            var progress = carousel.FindControl<Button>("ProgressButton")!;
            var play = carousel.FindControl<Button>("PlayButton")!;
            var indicators = carousel.FindControl<StackPanel>("SlideButtons")!;
            if (expected.Count == 1)
            {
                check("Profil maternelle : photo statique, aucun contrôle ni minuteur", !progress.IsEffectivelyVisible
                    && !play.IsEffectivelyVisible && !carousel.IsAutoplayRunning);
            }
            else
            {
                check("Carrousel : segments du profil et cible tactile accessible de 48dp",
                    progress.Bounds.Width >= 48 && progress.Bounds.Height >= 47.5 && indicators.Children.Count == expected.Count
                    && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(progress)) && play.Bounds.Width >= 47.5 && play.Bounds.Height >= 47.5);
                var before = carousel.ActiveSlideIndex;
                Reveal(progress, Math.Max(0, scroll.Viewport.Height / 2));
                check("Carrousel : appui confirmé affiche une seule illustration du profil, pas la page",
                    Click(progress) && carousel.ActiveSlideIndex == SchoolCarouselPolicy.StepIndex(before, expected.Count, 1)
                        && CorrectImage() && ReferenceEquals(shell.Current, home));
                render("illustrations-accueil-suivante");
                check("Carrousel : animations désactivées, aucun minuteur", !carousel.IsAutoplayRunning);
                var image = carousel.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "PhotoArea");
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
                    check("Carrousel : balayage horizontal local sans navigation d'onglet ou changement de profil",
                        carousel.ActiveSlideIndex == SchoolCarouselPolicy.StepIndex(prior, expected.Count, 1)
                        && CorrectImage() && ReferenceEquals(shell.Current, home));
                }
                else check("Carrousel : image disponible pour geste tactile", false);
                shell.Prefs.Animations = true;
                wait(Task.Delay(120));
                check("Carrousel : lecture automatique seulement au premier plan", carousel.IsAutoplayRunning);
                if (window.Width == 390 && window.Height == 844 && shell.Session?.UserName == "admin")
                {
                    var timed = carousel.ActiveSlideIndex;
                    // RunJobs seul ne délivre pas les échéances DispatcherTimer dans
                    // Avalonia Headless : la vraie boucle attend un délai réel.
                    using (var stop = new CancellationTokenSource(SchoolCarouselPolicy.Dwell + TimeSpan.FromMilliseconds(600)))
                        Dispatcher.UIThread.MainLoop(stop.Token);
                    check("Carrousel : délai natif fait avancer une seule illustration du profil automatiquement",
                        carousel.ActiveSlideIndex == SchoolCarouselPolicy.StepIndex(timed, expected.Count, 1) && CorrectImage());
                    render("illustrations-accueil-automatique");
                    Reveal(play, Math.Max(0, scroll.Viewport.Height / 2));
                    check("Carrousel : pause manuelle confirmée sans changer la page", play.IsEffectivelyVisible && play.IsEnabled
                        && Click(play) && !carousel.IsAutoplayRunning && ReferenceEquals(shell.Current, home));
                    check("Carrousel : reprise manuelle confirmée", Click(play) && carousel.IsAutoplayRunning
                        && ReferenceEquals(shell.Current, home));
                }
            }
            Platform.NotifyPresentationChanged(false);
            check("Carrousel : mise en arrière-plan arrête la lecture et libère les images",
                !carousel.IsAutoplayRunning && carousel.LoadedImageCount == 0);
            Platform.NotifyPresentationChanged(true);
            wait(Task.Delay(120));
            check("Carrousel : retour actif reprend le visuel du même profil, sans navigation", carousel.LoadedImageCount > 0
                && CorrectImage() && ReferenceEquals(shell.Current, home));
            scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            wait(Task.Delay(120));
            if (!OutsideViewport())
            {
                // Si le petit contenu tient presque tout entier sur un grand appareil,
                // réduire la fenêtre de recette pour provoquer un vrai hors-viewport.
                window.Height = Math.Min(originalHeight, 360);
                wait(Task.Delay(200));
                scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
                wait(Task.Delay(150));
            }
            check("Carrousel : hors viewport libère les images et arrête la minuterie",
                OutsideViewport() && !carousel.IsAutoplayRunning && carousel.LoadedImageCount == 0);
        }
        finally
        {
            Platform.NotifyPresentationChanged(true);
            shell.Prefs.Animations = originalAnimations;
            window.Height = originalHeight;
            scroll.Offset = initialOffset;
            wait(Task.Delay(100));
        }
    }
}
