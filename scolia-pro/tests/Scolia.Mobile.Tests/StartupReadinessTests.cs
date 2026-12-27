using Scolia.Mobile;

namespace Scolia.Mobile.Tests;

public sealed class StartupReadinessTests
{
    [Fact]
    public async Task KeepsTheLogoUntilInitializationAndDestinationFrameAreReady()
    {
        var startup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = StartupReadiness.WaitAsync(startup.Task, TimeSpan.Zero, _ =>
        {
            frameRequested.SetResult();
            return frame.Task;
        }, CancellationToken.None);

        Assert.False(opening.IsCompleted);
        Assert.False(frameRequested.Task.IsCompleted);
        startup.SetResult();
        await frameRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(opening.IsCompleted);
        frame.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task LoadingScreenMinimumStartsWhenItsFirstFrameIsVisible()
    {
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destinationRequested = false;
        var opening = StartupReadiness.WaitAsync(Task.CompletedTask, TimeSpan.FromMilliseconds(40), _ =>
        {
            destinationRequested = true;
            return Task.CompletedTask;
        }, CancellationToken.None, visible.Task);
        await Task.Delay(80);
        Assert.False(opening.IsCompleted);
        Assert.False(destinationRequested);
        var shown = System.Diagnostics.Stopwatch.StartNew();
        visible.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(shown.Elapsed >= TimeSpan.FromMilliseconds(35));
        Assert.True(destinationRequested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedInitializationReachesTheRetryScreenWithoutWaitingForAFrame(bool presentationRequired)
    {
        using var lifetime = new CancellationTokenSource();
        var frameRequested = false;
        var failure = new InvalidOperationException("Le serveur n'a pas pu démarrer.");
        var opening = StartupReadiness.WaitAsync(Task.FromException(failure), TimeSpan.FromSeconds(1), _ =>
        {
            frameRequested = true;
            return Task.CompletedTask;
        }, lifetime.Token, presentationRequired ? new TaskCompletionSource().Task : null);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => opening));
        Assert.False(frameRequested);
        lifetime.Cancel();
    }

    [Fact]
    public async Task DestroyingTheActivityCancelsItsWaitWithoutStoppingSharedInitialization()
    {
        using var destroyed = new CancellationTokenSource();
        var startup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameRequested = false;
        var opening = StartupReadiness.WaitAsync(startup.Task, TimeSpan.Zero, _ =>
        {
            frameRequested = true;
            return Task.CompletedTask;
        }, destroyed.Token);

        destroyed.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        Assert.False(startup.Task.IsCompleted);
        Assert.False(frameRequested);
        startup.SetResult();
    }

    [Fact]
    public async Task MissingDestinationFrameReachesRetryWithoutRestartingSharedInitialization()
    {
        var startup = Task.CompletedTask;
        var requested = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = StartupReadiness.WaitAsync(startup, TimeSpan.Zero, token =>
        {
            requested.SetResult(token);
            return never.Task;
        }, CancellationToken.None, frameTimeout: TimeSpan.FromMilliseconds(100));
        var frameToken = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<TimeoutException>(() => opening);
        Assert.True(frameToken.IsCancellationRequested);
        Assert.True(startup.IsCompletedSuccessfully);
        // Une seconde attente de présentation suffit quand la page est enfin dessinée.
        await StartupReadiness.WaitAsync(startup, TimeSpan.Zero, _ => Task.CompletedTask, CancellationToken.None);
    }

    [Fact]
    public async Task MissingNativePresentationFrameCannotBlockForeverAfterInitialization()
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAsync<TimeoutException>(() => StartupReadiness.WaitAsync(
            Task.CompletedTask, TimeSpan.Zero, _ => Task.CompletedTask, CancellationToken.None,
            frame.Task, TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task DroppedFrameRequestIsRepeatedWithoutFakingReadiness()
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = StartupReadiness.RequestFrameUntilReadyAsync(frame.Task, () =>
        {
            if (++requests == 2) second.TrySetResult();
        }, TimeSpan.FromMilliseconds(20), timeout.Token);
        await second.Task.WaitAsync(timeout.Token);
        Assert.False(wait.IsCompleted);
        frame.SetResult();
        await wait;
        Assert.True(requests >= 2);
    }

    [Fact]
    public async Task RepeatedFrameRequestsStillRespectCancellation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StartupReadiness.RequestFrameUntilReadyAsync(frame.Task, () => { },
                TimeSpan.FromMilliseconds(10), timeout.Token));
        Assert.False(frame.Task.IsCompleted);
    }
    [Fact]
    public async Task RecoveringALostCompositionWaitsForARealNewFrameWithoutRestartingInitialization()
    {
        var requests = 0;
        var recoveries = 0;
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = Task.CompletedTask;
        var opening = StartupReadiness.WaitWithFrameRecoveryAsync(startup, TimeSpan.Zero,
            _ => ++requests == 1 ? lost.Task : newFrame.Task,
            _ => { ++recoveries; recovered.SetResult(); return Task.CompletedTask; },
            CancellationToken.None, initialTimeout: TimeSpan.FromMilliseconds(50));
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(opening.IsCompleted);
        Assert.True(startup.IsCompletedSuccessfully);
        newFrame.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, requests);
        Assert.Equal(1, recoveries);
        Assert.False(lost.Task.IsCompleted);
    }

    [Fact]
    public async Task RecoveryIsBoundedAndDoesNotDeclareUnrenderedPageReady()
    {
        var recoveries = 0;
        var requests = 0;
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAsync<TimeoutException>(() => StartupReadiness.WaitWithFrameRecoveryAsync(
            Task.CompletedTask, TimeSpan.Zero, _ => { ++requests; return never.Task; },
            _ => { ++recoveries; return Task.CompletedTask; }, CancellationToken.None,
            initialTimeout: TimeSpan.FromMilliseconds(50), retryTimeout: TimeSpan.FromMilliseconds(50)));
        Assert.Equal(2, requests);
        Assert.Equal(1, recoveries);
        Assert.False(never.Task.IsCompleted);
    }

    [Fact]
    public async Task RecoveryDoesNotRetryFailedBusinessInitializationOrACancelledActivity()
    {
        var recoveries = 0;
        var failed = Task.FromException(new TimeoutException("Initialisation"));
        Task Recover(CancellationToken _) { ++recoveries; return Task.CompletedTask; }
        await Assert.ThrowsAsync<TimeoutException>(() => StartupReadiness.WaitWithFrameRecoveryAsync(
            failed, TimeSpan.Zero, _ => Task.CompletedTask, Recover, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartupReadiness.WaitWithFrameRecoveryAsync(
            Task.CompletedTask, TimeSpan.Zero, _ => Task.CompletedTask, Recover, cancelled.Token));
        Assert.Equal(0, recoveries);
    }
    [Fact]
    public async Task ABlockedNativeRecoveryCannotKeepTheLoadingScreenIndefinitely()
    {
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAsync<TimeoutException>(() => StartupReadiness.WaitWithFrameRecoveryAsync(
            Task.CompletedTask, TimeSpan.Zero, _ => never.Task, _ => never.Task, CancellationToken.None,
            initialTimeout: TimeSpan.FromMilliseconds(50), recoveryTimeout: TimeSpan.FromMilliseconds(50)));
        Assert.False(never.Task.IsCompleted);
    }
}
