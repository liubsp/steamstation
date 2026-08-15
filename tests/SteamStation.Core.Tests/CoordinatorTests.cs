using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class CoordinatorTests
{
    [Fact]
    public async Task EnterRunsPowerInputDisplayQualityPointerInOrder()
    {
        var calls = new List<string>();
        using var coordinator = new StationCoordinator(new Display(calls), new Power(calls), new Input(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Target, Settings());
        Assert.True(result.Success);
        Assert.Equal(["on", "input", "target", "quality", "pointer"], calls);
    }

    [Fact]
    public async Task LeaveRestoresDesktopBeforeNetworkPowerOff()
    {
        var calls = new List<string>();
        using var coordinator = new StationCoordinator(new Display(calls), new Power(calls), new Input(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Desktop, Settings());
        Assert.True(result.Success);
        Assert.Equal(["desktop", "off"], calls);
    }

    [Fact]
    public async Task MissingCalibrationBlocksEveryStateChange()
    {
        var calls = new List<string>(); using var coordinator = new StationCoordinator(new Display(calls), new Power(calls), new Input(calls), new Notifier());
        TransitionResult result = await coordinator.RequestAsync(StationMode.Target, new AppSettings());
        Assert.False(result.Success); Assert.Empty(calls);
    }

    [Fact]
    public void QualityPolicyNeverLowersBetterCurrentMode()
        => Assert.True(new DisplayQuality(7680, 4320, 144, true).Meets(new(3840, 2160, 120, true)));

    private static AppSettings Settings() => new() { Displays = new() { DesktopDisplayId = "desk", TargetDisplayId = "play", CalibrationRequired = false }, Timings = new() { InputSettleSeconds = 0 } };
    private sealed class Display(List<string> calls) : IDisplayController
    {
        public Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<DisplayEndpoint>>([]);
        public Task SwitchAsync(StationMode mode, string id, CancellationToken token) { calls.Add(mode == StationMode.Target ? "target" : "desktop"); return Task.CompletedTask; }
        public Task<DisplayQuality> EnsurePinnedQualityAsync(string id, DisplayQualityPin pins, CancellationToken token) { calls.Add("quality"); return Task.FromResult(new DisplayQuality(pins.Width ?? 1920, pins.Height ?? 1080, pins.RefreshRate ?? 60, pins.Hdr ?? false)); }
        public Task ParkPointerAsync(CancellationToken token) { calls.Add("pointer"); return Task.CompletedTask; }
    }
    private sealed class Power(List<string> calls) : IPowerProvider
    {
        public ProviderCapabilities Capabilities => ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff;
        public Task<PowerResult> TurnOnAsync(CancellationToken token) { calls.Add("on"); return Task.FromResult(new PowerResult(true, "on")); }
        public Task<PowerResult> TurnOffAsync(CancellationToken token) { calls.Add("off"); return Task.FromResult(new PowerResult(true, "off")); }
    }
    private sealed class Input(List<string> calls) : IInputProvider { public ProviderCapabilities Capabilities => ProviderCapabilities.None; public Task<InputResult> SelectAsync(CancellationToken token) { calls.Add("input"); return Task.FromResult(new InputResult(true)); } }
    private sealed class Notifier : IAutomationNotifier { public void Report(TransitionStage stage, string message, bool isError = false) { } }
}
