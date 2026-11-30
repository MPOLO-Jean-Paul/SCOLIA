namespace Scolia.Mobile;

/// <summary>Le lancement n'est terminé qu'après l'initialisation et la première image de sa destination.</summary>
internal static class StartupReadiness
{
    public static async Task WaitAsync(Task startup, TimeSpan minimum,
        Func<CancellationToken, Task> firstFrame, CancellationToken cancellationToken,
        Task? presentationFrame = null)
    {
        var presentation = HoldPresentationAsync(presentationFrame, minimum, cancellationToken);
        // Annuler l'attente d'une activité détruite ne coupe pas la préparation de l'application partagée.
        await startup.WaitAsync(cancellationToken).ConfigureAwait(false);
        await presentation.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await firstFrame(cancellationToken).ConfigureAwait(false);
    }

    private static async Task HoldPresentationAsync(Task? firstFrame, TimeSpan minimum, CancellationToken cancellationToken)
    {
        if (firstFrame is not null) await firstFrame.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (minimum > TimeSpan.Zero) await Task.Delay(minimum, cancellationToken).ConfigureAwait(false);
    }
}
