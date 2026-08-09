using SteamStation.Core.Triggers;
using SteamStation.Triggers.Steam;
using Xunit;

namespace SteamStation.Triggers.Steam.Tests;

public sealed class SteamMonitorLifecycleTests
{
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
    private sealed class FakeSource : ISteamWindowObservationSource
    {
        public bool Active { get; set; }
        public bool Disposed { get; private set; }
        public IReadOnlyList<SteamWindowSnapshot> Capture() => Active ? [new("steam", [], "SDL_app", "Steam Big Picture", true)] : [];
        public IDisposable Subscribe(Action changed) => new Registration(() => Disposed = true);
        private sealed class Registration(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }
}
