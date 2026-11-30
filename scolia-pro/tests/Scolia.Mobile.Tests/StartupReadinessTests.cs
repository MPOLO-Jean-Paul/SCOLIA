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

}
