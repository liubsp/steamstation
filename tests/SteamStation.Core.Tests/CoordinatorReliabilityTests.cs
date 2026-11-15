using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class CoordinatorReliabilityTests
{
    [Fact]
    public async Task FailedInputCompensatesToDesktopBeforePowerOff()
    {
        var calls = new List<string>(); using var coordinator = new StationCoordinator(new Display(calls), new Power(calls), new FailingInput(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Target, Settings());
        Assert.False(result.Success); Assert.Equal(["on", "input", "desktop", "off"], calls);
    }

    [Fact]
    public async Task ShutdownRetriesAreBoundedAndDesktopAlwaysComesFirst()
    {
        var calls = new List<string>(); using var coordinator = new StationCoordinator(new Display(calls), new Power(calls, failOff: true), new FailingInput(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Desktop, Settings() with { Timings = new() { PowerOffRetrySeconds = 0 } });
        Assert.False(result.Success); Assert.Equal("desktop", calls[0]); Assert.Equal(3, calls.Count(value => value == "off"));
    }

    [Fact]
    public async Task NewerRequestCancelsAnInFlightTransitionWithoutOverlap()
    {
        var calls = new List<string>(); var display = new BlockingDisplay(calls); using var coordinator = new StationCoordinator(display, new Power(calls), new FailingInput(calls, succeeds: true), new Notifier());
        Task<TransitionResult> enter = coordinator.RequestAsync(StationMode.Target, Settings());
        await display.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task<TransitionResult> leave = coordinator.RequestAsync(StationMode.Desktop, Settings());
        Assert.False((await enter).Success); Assert.True((await leave).Success); Assert.Equal(1, display.MaximumConcurrent);
    }

    [Fact]
    public async Task SupersededTransitionIsFlaggedAndALaterFailureIsNot()
    {
        var calls = new List<string>(); var display = new BlockingDisplay(calls); using var coordinator = new StationCoordinator(display, new Power(calls), new FailingInput(calls, succeeds: true), new Notifier());
        Task<TransitionResult> enter = coordinator.RequestAsync(StationMode.Target, Settings());
        await display.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task<TransitionResult> leave = coordinator.RequestAsync(StationMode.Desktop, Settings());
        Assert.True((await enter).Superseded);
        Assert.False((await leave).Superseded);
    }

    [Fact]
    public async Task UnverifiedShutdownAfterTheDesktopIsRestoredHasATypedError()
    {
        var calls = new List<string>(); using var coordinator = new StationCoordinator(new Display(calls), new Power(calls, failOff: true), new FailingInput(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Desktop, Settings() with { Timings = new() { PowerOffRetrySeconds = 0 } });
        Assert.IsType<TvShutdownUnverifiedException>(result.Error);
        Assert.False(result.Superseded);
    }

    private static AppSettings Settings() => new() { Displays = new() { DesktopDisplayId = "desk", TargetDisplayId = "play", CalibrationRequired = false }, Timings = new() { InputSettleSeconds = 0, PowerOffRetrySeconds = 1 } };
    private sealed class Display(List<string> calls) : IDisplayController
    {
        public Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<DisplayEndpoint>>([]);
        public Task SwitchAsync(StationMode mode, string id, CancellationToken token) { calls.Add(mode == StationMode.Desktop ? "desktop" : "target"); return Task.CompletedTask; }
        public Task<DisplayQuality> EnsurePinnedQualityAsync(string id, DisplayQualityPin pins, CancellationToken token) => Task.FromResult(new DisplayQuality(pins.Width ?? 1920, pins.Height ?? 1080, pins.RefreshRate ?? 60, pins.Hdr ?? false));
        public Task ParkPointerAsync(CancellationToken token) => Task.CompletedTask;
    }
    private sealed class BlockingDisplay(List<string> calls) : IDisplayController
    {
        private int _concurrent; public int MaximumConcurrent { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<DisplayEndpoint>>([]);
        public async Task SwitchAsync(StationMode mode, string id, CancellationToken token) { int current = Interlocked.Increment(ref _concurrent); MaximumConcurrent = Math.Max(MaximumConcurrent, current); calls.Add(mode == StationMode.Desktop ? "desktop" : "target"); try { if (mode == StationMode.Target) { Started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); } } finally { Interlocked.Decrement(ref _concurrent); } }
        public Task<DisplayQuality> EnsurePinnedQualityAsync(string id, DisplayQualityPin pins, CancellationToken token) => Task.FromResult(new DisplayQuality(pins.Width ?? 1920, pins.Height ?? 1080, pins.RefreshRate ?? 60, pins.Hdr ?? false));
        public Task ParkPointerAsync(CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Power(List<string> calls, bool failOff = false) : IPowerProvider
    {
        public ProviderCapabilities Capabilities => ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff;
        public Task<PowerResult> TurnOnAsync(CancellationToken token) { calls.Add("on"); return Task.FromResult(new PowerResult(true, "on")); }
        public Task<PowerResult> TurnOffAsync(CancellationToken token) { calls.Add("off"); return Task.FromResult(new PowerResult(!failOff, failOff ? "unknown" : "off", failOff ? "not verified" : null)); }
    }
    private sealed class FailingInput(List<string> calls, bool succeeds = false) : IInputProvider { public ProviderCapabilities Capabilities => ProviderCapabilities.None; public Task<InputResult> SelectAsync(CancellationToken token) { calls.Add("input"); return Task.FromResult(new InputResult(succeeds, succeeds ? null : "failed")); } }
    private sealed class Notifier : IAutomationNotifier { public void Report(TransitionStage stage, string message, bool isError = false) { } }
}
