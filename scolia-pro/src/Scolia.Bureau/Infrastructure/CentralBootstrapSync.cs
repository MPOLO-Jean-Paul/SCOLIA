using Scolia.Domain.School;

namespace Scolia.Bureau.Infrastructure;

public interface IBootstrapTransport
{
    Task<BootstrapAcknowledgment> StageAsync(SignedBootstrapOperation operation, CancellationToken cancellationToken);
}

/// <summary>
/// Ordered automatic retry worker for a future authorized transport. Connectivity notification wakes
/// the worker; unavailable network/ACK never advances the encrypted journal. It does not activate a school.
/// </summary>
public sealed class CentralBootstrapSync(CentralBootstrapJournal journal, IBootstrapTransport transport,
    Func<bool> connected, TimeSpan? maximumPoll = null) : IDisposable
{
    private readonly SemaphoreSlim wake = new(0, 1);
    private int running;
    private readonly TimeSpan poll = maximumPoll is { } configured && configured >= TimeSpan.FromMilliseconds(20) && configured <= TimeSpan.FromSeconds(30)
        ? configured : TimeSpan.FromSeconds(15);

    public void NotifyConnectivityChanged()
    {
        try { wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref running, 1) != 0)
            throw new InvalidOperationException("Dispatcher déjà démarré.");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var sent = false;
                if (connected() && journal.Next() is { } operation)
                {
                    try
                    {
                        var ack = await transport.StageAsync(operation, ct);
                        journal.ApplyAck(ack);
                        sent = ack.Result is BootstrapResultKind.Staged or BootstrapResultKind.Duplicate;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or TaskCanceledException or InvalidOperationException)
                    {
                        // Lost receipt, mismatched ACK or connection failure: leave the operation intact.
                        if (ct.IsCancellationRequested) break;
                    }
                }
                if (!sent) await wake.WaitAsync(poll, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { Interlocked.Exchange(ref running, 0); }
    }

    public void Dispose() => wake.Dispose();
}
