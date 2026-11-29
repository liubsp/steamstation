using System.Collections.Concurrent;
using System.Diagnostics;
using SteamStation.Core.Triggers;
using SteamStation.Triggers.Steam;
using Xunit;

namespace SteamStation.Triggers.Steam.Tests;

public sealed class SteamMonitorLifecycleTests
{
    [Theory]
    [InlineData(0x8002, 0, 0, 0, 0, false)]
    [InlineData(0x8002, 1, 0, 0, 2, false)]
    [InlineData(0x8002, 1, 0, 0, 1, true)]
    [InlineData(0x8003, 1, 0, 0, 1, true)]
    [InlineData(0x800C, 1, 0, 0, 1, true)]
    [InlineData(0x8001, 1, 0, 0, 0, true)]
    [InlineData(0x8001, 1, 0, 0, 2, false)]
    [InlineData(0x8002, 1, 0, 0, 0, false)]
    public void NativeEventPolicyRetainsTopLevelHideAndUnqueryableDestroy(uint eventType, int window, int objectId, int childId, int root, bool expected)
    {
        bool accepted = SteamWindowObservationPolicy.ShouldSignal(eventType, new IntPtr(window), objectId, childId, _ => new IntPtr(root));
        Assert.Equal(expected, accepted);
    }

    [Fact]
    public void IrrelevantObjectsAreRejectedBeforeNativeWindowQueries()
    {
        Assert.False(SteamWindowObservationPolicy.ShouldSignal(0x8002, new IntPtr(1), -4, 0, _ => throw new InvalidOperationException("Must not query non-window objects.")));
        Assert.False(SteamWindowObservationPolicy.ShouldSignal(0x8002, new IntPtr(1), 0, 2, _ => throw new InvalidOperationException("Must not query child objects.")));
    }

    [Fact]
    public async Task NativeSubscriptionUnhooksOnItsInstallingThreadWhenDisposedElsewhere()
    {
        int installedOn = 0;
        int removedOn = 0;
        var source = new NativeSteamWindowObservationSource(_ =>
        {
            installedOn = Environment.CurrentManagedThreadId;
            return new CallbackRegistration(() => removedOn = Environment.CurrentManagedThreadId);
        });
        using IDisposable subscription = source.Subscribe(() => { });
        await Task.Factory.StartNew(subscription.Dispose, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.Equal(installedOn, removedOn);
    }

    private sealed class CallbackRegistration(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    [Fact]
    public async Task NativeHooksCanBeRemovedFromAnUnrelatedCallerThread()
    {
        var source = new NativeSteamWindowObservationSource();
        using IDisposable subscription = source.Subscribe(() => { });
        await Task.Factory.StartNew(subscription.Dispose, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Fact]
    public void FailedHookInstallationIsReportedToSubscriber()
    {
        var source = new NativeSteamWindowObservationSource(_ => throw new InvalidOperationException("Installation failed."));
        Assert.Throws<InvalidOperationException>(() => source.Subscribe(() => { }));
    }

    [Fact]
    public async Task SingleSignalsConfirmTransitionsBeforeReconciliation()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10), source);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using IAsyncEnumerator<TriggerStateChanged> iterator = monitor.WatchAsync(timeout.Token).GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        Assert.Equal(TriggerStableState.Active, iterator.Current.State);
        source.Active = false;
        source.Signal();
        Assert.True(await iterator.MoveNextAsync());
        Assert.Equal(TriggerStableState.Inactive, iterator.Current.State);
    }

    [Fact]
    public async Task ReconciliationDetectsMissedEventThenSteamCrashAndDisposesHook()
    {
        var source = new FakeSource(); var status = new SteamMonitorStatus();
        var monitor = new SteamWindowMonitor(status, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(2), source);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await using IAsyncEnumerator<TriggerStateChanged> iterator = monitor.WatchAsync(timeout.Token).GetAsyncEnumerator();
        source.Active = true;
        Assert.True(await iterator.MoveNextAsync()); Assert.Equal(TriggerStableState.Active, iterator.Current.State);
        source.Active = false;
        Assert.True(await iterator.MoveNextAsync()); Assert.Equal(TriggerStableState.Inactive, iterator.Current.State);
        await iterator.DisposeAsync(); Assert.True(source.Disposed);
    }

    [Fact]
    public async Task ContinuousEventsBoundCapturesWithoutStarvingEnterOrExit()
    {
        var source = new FakeSource { Active = true };
        var changes = new ConcurrentQueue<TriggerStableState>();
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10), source);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task watching = CollectAsync(monitor, changes, cancellation.Token);
        try
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromMilliseconds(1400))
            {
                if (elapsed.Elapsed >= TimeSpan.FromMilliseconds(650)) source.Active = false;
                source.Signal();
                await Task.Delay(2, cancellation.Token);
            }
            Assert.Equal([TriggerStableState.Active, TriggerStableState.Inactive], changes.ToArray());
            long[] captures = source.CaptureTimes.ToArray();
            Assert.InRange(captures.Length, 4, 7);
            Assert.All(captures.Zip(captures.Skip(1)), pair =>
                Assert.True(Stopwatch.GetElapsedTime(pair.First, pair.Second) >= TimeSpan.FromMilliseconds(235), "Captures exceeded the default 250ms cadence."));
        }
        finally
        {
            cancellation.Cancel();
            await watching;
        }
        Assert.True(source.Disposed);
    }

    [Fact]
    public async Task CancellationDisposesSubscriptionAndStopsPendingDebounceWork()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(10), source);
        using var cancellation = new CancellationTokenSource();
        Task watching = CollectAsync(monitor, new(), cancellation.Token);
        await Task.Delay(40);
        cancellation.Cancel();
        await watching.WaitAsync(TimeSpan.FromSeconds(2));
        int captures = source.CaptureTimes.Count;
        source.Signal();
        await Task.Delay(550);
        Assert.True(source.Disposed);
        Assert.Equal(captures, source.CaptureTimes.Count);
    }

    [Fact]
    public async Task SessionExitWaitCompletesOnceAfterConfirmedInactive()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(30), TimeSpan.FromSeconds(10), source, TimeSpan.FromMilliseconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        Task waiting = monitor.WaitForInactiveAsync(timeout.Token);
        await WaitForCaptureAsync(source, timeout.Token);
        source.Active = false;
        source.Signal();

        await waiting.WaitAsync(timeout.Token);
        int captures = source.CaptureTimes.Count;
        source.Signal();
        await Task.Delay(50, timeout.Token);
        Assert.True(source.Disposed);
        Assert.Equal(captures, source.CaptureTimes.Count);
    }

    [Fact]
    public async Task SessionExitWaitDoesNotTreatTheAssumedActiveSessionAsANewEntry()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(10), source, TimeSpan.FromMilliseconds(5));
        using var cancellation = new CancellationTokenSource();

        Task waiting = monitor.WaitForInactiveAsync(cancellation.Token);
        await WaitForCaptureAsync(source, cancellation.Token);
        await Task.Delay(60, cancellation.Token);

        Assert.False(waiting.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task SessionExitWaitIgnoresTransientInactiveObservation()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(40), TimeSpan.FromSeconds(10), source, TimeSpan.FromMilliseconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        Task waiting = monitor.WaitForInactiveAsync(timeout.Token);
        await WaitForCaptureAsync(source, timeout.Token);
        source.Active = false;
        source.Signal();
        await Task.Delay(15, timeout.Token);
        source.Active = true;
        source.Signal();
        await Task.Delay(60, timeout.Token);
        Assert.False(waiting.IsCompleted);

        source.Active = false;
        source.Signal();
        await waiting.WaitAsync(timeout.Token);
    }

    [Fact]
    public async Task CancellingSessionExitWaitDisposesItsSubscription()
    {
        var source = new FakeSource { Active = true };
        var monitor = new SteamWindowMonitor(new(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), source, TimeSpan.FromMilliseconds(5));
        using var cancellation = new CancellationTokenSource();

        Task waiting = monitor.WaitForInactiveAsync(cancellation.Token);
        await WaitForCaptureAsync(source, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.True(source.Disposed);
    }

    private static async Task WaitForCaptureAsync(FakeSource source, CancellationToken cancellationToken)
    {
        while (source.CaptureTimes.IsEmpty)
            await Task.Delay(1, cancellationToken);
    }

    private static async Task CollectAsync(SteamWindowMonitor monitor, ConcurrentQueue<TriggerStableState> changes, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (TriggerStateChanged change in monitor.WatchAsync(cancellationToken)) changes.Enqueue(change.State);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private sealed class FakeSource : ISteamWindowObservationSource
    {
        private volatile bool _active;
        private Action? _changed;
        public bool Active { get => _active; set => _active = value; }
        public bool Disposed { get; private set; }
        public ConcurrentQueue<long> CaptureTimes { get; } = new();
        public IReadOnlyList<SteamWindowSnapshot> Capture()
        {
            CaptureTimes.Enqueue(Stopwatch.GetTimestamp());
            return Active ? [new("steam", [], "SDL_app", "Steam Big Picture", true)] : [];
        }
        public void Signal() => _changed?.Invoke();
        public IDisposable Subscribe(Action changed)
        {
            _changed = changed;
            return new Registration(() => { _changed = null; Disposed = true; });
        }
        private sealed class Registration(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }
}
