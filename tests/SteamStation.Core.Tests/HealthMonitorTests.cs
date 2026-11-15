using Xunit;
using SteamStation.Core;

namespace SteamStation.Core.Tests;

public sealed class HealthMonitorTests
{
    private static readonly HealthStatus Bad = new(false, "Home Assistant is unreachable");
    private static readonly HealthStatus Good = new(true);

    [Fact]
    public async Task OneFailureStaysHealthyAndTwoFlip()
    {
        var (monitor, _, _) = Create(Bad, Bad);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.True(monitor.Status.Healthy);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.False(monitor.Status.Healthy);
        Assert.Equal("Home Assistant is unreachable", monitor.Status.Reason);
    }

    [Fact]
    public async Task SuccessBetweenFailuresResetsTheCount()
    {
        var (monitor, _, _) = Create(Bad, Good, Bad);
        for (int i = 0; i < 3; i++) await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.True(monitor.Status.Healthy);
    }

    [Fact]
    public async Task FirstSuccessRecovers()
    {
        var (monitor, _, _) = Create(Bad, Bad, Good);
        for (int i = 0; i < 3; i++) await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.True(monitor.Status.Healthy);
        Assert.Null(monitor.Status.Reason);
    }

    [Fact]
    public async Task ThrowingOrTimedOutCheckCountsAsFailure()
    {
        var logger = new RecordingLogger();
        var check = new ScriptedCheck(_ => Task.FromException<HealthStatus>(new InvalidOperationException("secret-token https://ha.local")));
        var monitor = new HealthMonitor(check, logger, () => false, () => Task.FromResult(true), TimeSpan.FromMilliseconds(30));
        await monitor.CheckOnceAsync(CancellationToken.None);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.False(monitor.Status.Healthy);
        Assert.DoesNotContain("secret-token", monitor.Status.Reason);
        Assert.DoesNotContain("ha.local", monitor.Status.Reason);

        var hanging = new ScriptedCheck(async token => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return Good; });
        var timed = new HealthMonitor(hanging, logger, () => false, () => Task.FromResult(true), TimeSpan.FromMilliseconds(30));
        await timed.CheckOnceAsync(CancellationToken.None);
        await timed.CheckOnceAsync(CancellationToken.None);
        Assert.False(timed.Status.Healthy);
    }

    [Fact]
    public async Task SkipsWhileTransitionRuns()
    {
        var check = new ScriptedCheck(_ => Task.FromResult(Bad));
        var monitor = new HealthMonitor(check, new RecordingLogger(), () => true, () => Task.FromResult(true));
        await monitor.CheckOnceAsync(CancellationToken.None);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.Equal(0, check.Calls);
        Assert.True(monitor.Status.Healthy);
    }

    [Fact]
    public async Task StoppingDuringACheckThatThrowsDoesNotFaultTheLoop()
    {
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var check = new ScriptedCheck(async _ =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token); }
            catch (OperationCanceledException) { }
            throw new HttpRequestException("connection closed");
        });
        var monitor = new HealthMonitor(check, new RecordingLogger(), () => false, () => Task.FromResult(true));
        Task loop = monitor.RunAsync(TimeSpan.FromHours(1), stop.Token);
        await started.Task;
        stop.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task IncompleteSetupClearsAnExistingIssue()
    {
        bool configured = true;
        var check = new ScriptedCheck(_ => Task.FromResult(Bad));
        var monitor = new HealthMonitor(check, new RecordingLogger(), () => false, () => Task.FromResult(configured));
        await monitor.CheckOnceAsync(CancellationToken.None);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.False(monitor.Status.Healthy);
        configured = false;
        int calls = check.Calls;
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.True(monitor.Status.Healthy);
        Assert.Equal(calls, check.Calls);
    }

    [Fact]
    public async Task ReportsAndLogsOnlyChanges()
    {
        var (monitor, logger, changes) = Create(Good, Bad, Bad, Bad, Good, Good);
        for (int i = 0; i < 6; i++) await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.Equal(2, changes.Count);
        Assert.False(changes[0].Healthy);
        Assert.True(changes[1].Healthy);
        Assert.Equal(2, logger.Events.Count);
    }

    [Fact]
    public async Task LatestResultIsPublishedForEveryCheckEvenBeforeTheAggregateFlips()
    {
        var (monitor, _, changes) = Create(Bad, Good);
        var updates = new List<HealthStatus>();
        monitor.ResultUpdated += updates.Add;
        Assert.Null(monitor.LatestResult);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.Equal(Bad, monitor.LatestResult);
        Assert.True(monitor.Status.Healthy);
        await monitor.CheckOnceAsync(CancellationToken.None);
        Assert.Equal([Bad, Good], updates);
        Assert.Empty(changes);
    }

    [Fact]
    public async Task StaleCheckRunsOnlyWithoutAFreshResultAndNeverOverlapsARunningCheck()
    {
        var release = new TaskCompletionSource<HealthStatus>();
        var check = new ScriptedCheck(_ => release.Task);
        var monitor = new HealthMonitor(check, new RecordingLogger(), () => false, () => Task.FromResult(true));
        Task running = monitor.CheckOnceAsync(CancellationToken.None);
        await monitor.CheckIfStaleAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(1, check.Calls);
        release.SetResult(Good);
        await running;

        await monitor.CheckIfStaleAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(1, check.Calls);
        await monitor.CheckIfStaleAsync(TimeSpan.Zero, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(2, check.Calls);
    }

    private static (HealthMonitor Monitor, RecordingLogger Logger, List<HealthStatus> Changes) Create(params HealthStatus[] results)
    {
        var queue = new Queue<HealthStatus>(results);
        var logger = new RecordingLogger();
        var monitor = new HealthMonitor(new ScriptedCheck(_ => Task.FromResult(queue.Dequeue())), logger, () => false, () => Task.FromResult(true));
        var changes = new List<HealthStatus>();
        monitor.Changed += changes.Add;
        return (monitor, logger, changes);
    }

    private sealed class ScriptedCheck(Func<CancellationToken, Task<HealthStatus>> run) : IHealthCheck
    {
        public int Calls { get; private set; }
        public Task<HealthStatus> CheckAsync(CancellationToken cancellationToken) { Calls++; return run(cancellationToken); }
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public List<string> Events { get; } = [];
        public void Info(string eventName, string? detail = null) => Events.Add(eventName);
        public void LogError(string eventName, Exception exception) => Events.Add(eventName);
    }
}
