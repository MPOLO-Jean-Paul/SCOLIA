namespace Scolia.Mobile;

/// <summary>Le lancement n'est terminé qu'après l'initialisation et la première image de sa destination.</summary>
internal static class StartupReadiness
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(15);

    public static async Task WaitAsync(Task startup, TimeSpan minimum,
        Func<CancellationToken, Task> firstFrame, CancellationToken cancellationToken,
        Task? presentationFrame = null, TimeSpan? frameTimeout = null)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = attempt.Token;
        var presentation = HoldPresentationAsync(presentationFrame, minimum, token);
        try
        {
            // Annuler une attente d'activité ne coupe pas la préparation partagée.
            await startup.WaitAsync(token).ConfigureAwait(false);
            // Après la préparation métier, un moteur graphique qui n'annonce jamais
            // sa première image ne doit pas laisser un logo bloqué indéfiniment.
            // Le bouton Réessayer relance alors uniquement l'attente de cette image.
            attempt.CancelAfter(frameTimeout ?? FrameTimeout);
            await presentation.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await firstFrame(token).WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && token.IsCancellationRequested)
        {
            throw new TimeoutException("La première image de SCOLIA n'est pas encore disponible.");
        }
        finally
        {
            // Libérer aussi l'attente de présentation en cas d'échec initial.
            await attempt.CancelAsync().ConfigureAwait(false);
        }
    }

    // Une composition Android peut rester bloquée après un redémarrage ou un changement
    // de thème. Relancer une seule fois la présentation (jamais l'initialisation métier),
    // et toujours exiger les deux signaux de dessin avant d'ouvrir la page.
    internal static async Task WaitWithFrameRecoveryAsync(Task startup, TimeSpan minimum,
        Func<CancellationToken, Task> firstFrame, Func<CancellationToken, Task> recover,
        CancellationToken cancellationToken, Task? presentationFrame = null,
        TimeSpan? initialTimeout = null, TimeSpan? retryTimeout = null, TimeSpan? recoveryTimeout = null)
    {
        try
        {
            await WaitAsync(startup, minimum, firstFrame, cancellationToken, presentationFrame,
                initialTimeout ?? TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        }
        catch (TimeoutException) when (startup.IsCompletedSuccessfully && !cancellationToken.IsCancellationRequested)
        {
            await recover(cancellationToken).WaitAsync(recoveryTimeout ?? TimeSpan.FromSeconds(3),
                cancellationToken).ConfigureAwait(false);
            await WaitAsync(startup, TimeSpan.Zero, firstFrame, cancellationToken, presentationFrame,
                retryTimeout ?? FrameTimeout).ConfigureAwait(false);
        }
    }

    // Android peut perdre une demande d'image pendant la reprise ou le changement du thème.
    // Réinscrire la demande sans déclarer la page prête tant qu'aucun callback réel n'a répondu.
    internal static async Task RequestFrameUntilReadyAsync(Task frame, Action requestFrame,
        TimeSpan retryInterval, CancellationToken token)
    {
        while (!frame.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            requestFrame();
            await Task.WhenAny(frame, Task.Delay(retryInterval, token)).ConfigureAwait(false);
        }
        await frame.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task HoldPresentationAsync(Task? firstFrame, TimeSpan minimum, CancellationToken cancellationToken)
    {
        if (firstFrame is not null) await firstFrame.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (minimum > TimeSpan.Zero) await Task.Delay(minimum, cancellationToken).ConfigureAwait(false);
    }
}
