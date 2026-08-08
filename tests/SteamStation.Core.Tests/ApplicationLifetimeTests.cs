using SteamStation.Core;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class ApplicationLifetimeTests
{
    [Fact]
    public async Task StopCancelsOwnedTokenAndRunsCleanupOnce()
    {
        using var lifetime = new ApplicationLifetime();
        int calls = 0;
        Task Cleanup(CancellationToken _) { Interlocked.Increment(ref calls); return Task.CompletedTask; }

        await Task.WhenAll(lifetime.StopAsync(Cleanup), lifetime.StopAsync(Cleanup));

        Assert.True(lifetime.IsStopping);
        Assert.True(lifetime.Stopping.IsCancellationRequested);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task TimedOutCleanupDoesNotBlockShutdown()
    {
        using var lifetime = new ApplicationLifetime();
        await lifetime.StopAsync(async token => await Task.Delay(Timeout.InfiniteTimeSpan, token), TimeSpan.FromMilliseconds(20));
        Assert.True(lifetime.IsStopping);
    }

    [Fact]
    public async Task StopAsyncEnforcesTimeoutWhenCleanupIgnoresCancellation()
    {
        using var lifetime = new ApplicationLifetime();
        var neverCompletes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await lifetime.StopAsync(_ => neverCompletes.Task, TimeSpan.FromMilliseconds(25));

        Assert.True(lifetime.IsStopping);
    }
}
