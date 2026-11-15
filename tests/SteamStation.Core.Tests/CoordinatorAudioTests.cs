using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class CoordinatorAudioTests
{
    private static readonly AudioDevice Tv = new("tv", "Screen speakers");
    private static readonly AudioDevice Dac = new("dac", "Desk interface");
    private static readonly AudioDevice Headset = new("headset", "Headset");

    [Fact]
    public async Task AbsentPinnedDeviceLeavesOutputAndListUnchangedAndPlayModeSucceeds()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac], "dac"); var observations = new Observations(log);
        AppSettings settings = Settings(priority: [Tv]);
        TransitionResult result = await Run(StationMode.Target, settings, audio, observations);
        Assert.True(result.Success);
        Assert.DoesNotContain(log, entry => entry.StartsWith("set:", StringComparison.Ordinal) || entry.StartsWith("pending:", StringComparison.Ordinal));
        Assert.Equal([Tv], settings.Audio.Priority);
    }

    [Fact]
    public async Task FirstPresentDeviceInPriorityOrderWins()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "other");
        await Run(StationMode.Target, Settings(priority: [Tv, Headset, Dac]), audio, new Observations(log));
        Assert.Equal(["set:headset"], log.Where(entry => entry.StartsWith("set:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AlreadyDefaultDeviceIsNotSetAndLeavesNoRestorePoint()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac], "DAC"); var observations = new Observations(log);
        await Run(StationMode.Target, Settings(priority: [Dac]), audio, observations);
        Assert.DoesNotContain(log, entry => entry.StartsWith("set:", StringComparison.Ordinal) || entry.StartsWith("pending:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreviousDefaultIsPersistedBeforeTheNewDefaultIsSet()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "headset");
        await Run(StationMode.Target, Settings(priority: [Dac]), audio, new Observations(log));
        Assert.True(log.IndexOf("pending:headset") >= 0 && log.IndexOf("pending:headset") < log.IndexOf("set:dac"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSetCompletesPlayModeKeepsTheRestorePointAndTheNextLeaveRestoresAndClearsIt(bool partiallyApplied)
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "headset") { FailSet = true, ChangeThenFail = partiallyApplied }; var observations = new Observations(log); var notifier = new Notifier();
        TransitionResult enter = await Run(StationMode.Target, Settings(priority: [Dac]), audio, observations, notifier);
        Assert.True(enter.Success);
        Assert.Contains(notifier.Messages, message => message.StartsWith("Audio output was not changed", StringComparison.Ordinal));
        Assert.Equal("headset", observations.Pending);
        audio.FailSet = false;
        TransitionResult leave = await Run(StationMode.Desktop, Settings(priority: [Dac]) with { Audio = new() { Priority = [Dac], PendingRestoreDeviceId = observations.Pending } }, audio, observations);
        Assert.True(leave.Success);
        Assert.Equal("headset", audio.Current);
        Assert.Null(observations.Pending);
    }

    [Fact]
    public async Task FailedEnterRecoveryRestoresThisRunsPreviousOutputNotAStaleSavedOne()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset, new("stale", "Old")], "headset"); var observations = new Observations(log);
        AppSettings settings = Settings(priority: [Dac]) with { Audio = new() { Priority = [Dac], PendingRestoreDeviceId = "stale" } };
        using var coordinator = new StationCoordinator(new Display { FailPark = true }, new Power(log), new Input(), new Notifier(), audio, observations);
        TransitionResult result = await coordinator.RequestAsync(StationMode.Target, settings);
        Assert.False(result.Success);
        Assert.Equal("headset", audio.Current);
        Assert.DoesNotContain("set:stale", log);
        Assert.Null(observations.Pending);
    }

    [Fact]
    public async Task InactiveOrModelessPlayScreenIsNotObserved()
    {
        var log = new List<string>(); var observations = new Observations(log);
        using var coordinator = new StationCoordinator(new Display { Active = false }, new Power(log), new Input(), new Notifier(), null, observations);
        await coordinator.RequestAsync(StationMode.Target, Settings(priority: []));
        Assert.Null(observations.Display);
    }

    [Fact]
    public async Task FailedRestorePointPersistenceSkipsTheSwitch()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "headset");
        TransitionResult result = await Run(StationMode.Target, Settings(priority: [Dac]), audio, new Observations(log) { FailPending = true });
        Assert.True(result.Success);
        Assert.DoesNotContain("set:dac", log);
    }

    [Fact]
    public async Task AudioEnumerationFailureDoesNotBlockPlayMode()
    {
        var log = new List<string>();
        TransitionResult result = await Run(StationMode.Target, Settings(priority: [Dac]), new Audio(log, [], null) { FailEnumerate = true }, new Observations(log));
        Assert.True(result.Success);
    }

    [Fact]
    public async Task LeaveRestoresPersistedPreviousDefaultInAFreshCoordinator()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "dac"); var observations = new Observations(log) { Pending = "headset" };
        AppSettings settings = Settings(priority: [Dac]) with { Audio = new() { Priority = [Dac], PendingRestoreDeviceId = "headset" } };
        TransitionResult result = await Run(StationMode.Desktop, settings, audio, observations);
        Assert.True(result.Success);
        Assert.Contains("set:headset", log);
        Assert.Null(observations.Pending);
    }

    [Fact]
    public async Task LeaveRestoresInMemoryPreviousWhenNoObservationSinkExists()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "headset");
        AppSettings settings = Settings(priority: [Dac]);
        using var coordinator = new StationCoordinator(new Display(), new Power(), new Input(), new Notifier(), audio);
        await coordinator.RequestAsync(StationMode.Target, settings);
        await coordinator.RequestAsync(StationMode.Desktop, settings);
        Assert.Equal(["set:dac", "set:headset"], log.Where(entry => entry.StartsWith("set:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task MissingPreviousDeviceOnRestoreIsReportedClearedAndDesktopCompletes()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac], "dac"); var observations = new Observations(log) { Pending = "gone" }; var notifier = new Notifier();
        TransitionResult result = await Run(StationMode.Desktop, Settings(priority: [Dac]) with { Audio = new() { Priority = [Dac], PendingRestoreDeviceId = "gone" } }, audio, observations, notifier);
        Assert.True(result.Success);
        Assert.DoesNotContain(log, entry => entry.StartsWith("set:", StringComparison.Ordinal));
        Assert.Null(observations.Pending);
        Assert.NotEmpty(notifier.Messages);
        Assert.Contains("off", log);
    }

    [Fact]
    public async Task FailedRestoreNeverBlocksTvPowerOffAndKeepsTheRestorePoint()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "dac") { FailSet = true }; var observations = new Observations(log) { Pending = "headset" };
        TransitionResult result = await Run(StationMode.Desktop, Settings(priority: [Dac]) with { Audio = new() { PendingRestoreDeviceId = "headset" } }, audio, observations);
        Assert.True(result.Success);
        Assert.Contains("off", log);
        Assert.Equal("headset", observations.Pending);
    }

    [Fact]
    public async Task AudioWarningsAreNotReportedAsErrors()
    {
        var log = new List<string>(); var notifier = new Notifier();
        await Run(StationMode.Target, Settings(priority: [Dac]), new Audio(log, [Dac, Headset], "headset") { FailSet = true }, new Observations(log), notifier);
        Assert.Contains(notifier.Reports, report => report.Message.StartsWith("Audio output was not changed", StringComparison.Ordinal) && !report.IsError);
        Assert.DoesNotContain(notifier.Reports, report => report.IsError);
    }

    [Fact]
    public async Task PlayScreenCapabilitiesAreObservedWhileEnteringPlayMode()
    {
        var log = new List<string>(); var observations = new Observations(log);
        await Run(StationMode.Target, Settings(priority: []), null, observations);
        Assert.Equal("play", observations.Display?.StableId);
    }

    private static readonly AudioDevice Realtek = new("realtek", "Speakers");
    private static readonly AudioDevice Monitor = new("monitor", "Monitor audio");

    [Fact]
    public async Task DeviceThatAppearsLateAndIsPreferredBecomesTheDefaultAndRestoreKeepsTheOriginalOutput()
    {
        var log = new List<string>(); var audio = new Audio(log, [Realtek], "realtek"); var observations = new Observations(log); var notifier = new Notifier(); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, observations, notifier, clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), notifier, audio, observations, watcher);
        AppSettings settings = Settings(priority: [Tv, Monitor, Realtek]);
        audio.Current = "monitor";
        audio.Present = [Monitor, Realtek];
        Assert.True((await coordinator.RequestAsync(StationMode.Target, settings)).Success);
        audio.Present = [Realtek]; audio.Current = "realtek";
        await clock.TickAsync();
        Assert.Equal("realtek", audio.Current);
        audio.Present = [Realtek, Tv];
        await clock.TickAsync();
        Assert.Equal("tv", audio.Current);
        Assert.Contains(notifier.Messages, message => message.Contains("Screen speakers", StringComparison.Ordinal));
        Assert.Equal("monitor", observations.Pending);
        audio.Present = [Monitor, Realtek]; audio.Current = "monitor";
        Assert.True((await coordinator.RequestAsync(StationMode.Desktop, settings)).Success);
        Assert.Equal("monitor", audio.Current);
        Assert.Null(observations.Pending);
    }

    [Fact]
    public async Task LowerPriorityDeviceChosenFirstIsUpgradedWhenAHigherOneAppearsAndTheFirstPreviousDefaultIsKept()
    {
        var log = new List<string>(); var audio = new Audio(log, [Realtek, Headset], "headset"); var observations = new Observations(log); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, observations, new Notifier(), clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), new Notifier(), audio, observations, watcher);
        await coordinator.RequestAsync(StationMode.Target, Settings(priority: [Tv, Realtek]));
        Assert.Equal("realtek", audio.Current);
        audio.Present = [Realtek, Headset, Tv];
        await clock.TickAsync();
        Assert.Equal("tv", audio.Current);
        Assert.Equal(["pending:headset"], log.Where(entry => entry.StartsWith("pending:", StringComparison.Ordinal)));
        await coordinator.RequestAsync(StationMode.Desktop, Settings(priority: [Tv, Realtek]));
        Assert.Equal("headset", audio.Current);
    }

    [Fact]
    public async Task AppearingDeviceOfLowerPriorityThanTheAppliedOneDoesNotSwitch()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac], "headset"); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, null, new Notifier(), clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), new Notifier(), audio, null, watcher);
        await coordinator.RequestAsync(StationMode.Target, Settings(priority: [Dac, Headset, Realtek]));
        audio.Present = [Dac, Headset, Realtek];
        audio.Current = "headset";
        await clock.TickAsync();
        Assert.Equal(["set:dac"], log.Where(entry => entry.StartsWith("set:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task NoUpgradeHappensAfterLeave()
    {
        var log = new List<string>(); var audio = new Audio(log, [Realtek], "realtek"); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, null, new Notifier(), clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), new Notifier(), audio, null, watcher);
        AppSettings settings = Settings(priority: [Tv, Realtek]);
        await coordinator.RequestAsync(StationMode.Target, settings);
        await coordinator.RequestAsync(StationMode.Desktop, settings);
        audio.Present = [Realtek, Tv];
        await clock.TickAsync(expectMore: false);
        await Task.Delay(50);
        Assert.DoesNotContain("set:tv", log);
    }

    [Fact]
    public async Task WatcherFailureIsReportedAndDoesNotFailPlayMode()
    {
        var log = new List<string>(); var audio = new Audio(log, [Realtek], "realtek"); var notifier = new Notifier(); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, null, notifier, clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), notifier, audio, null, watcher);
        AppSettings settings = Settings(priority: [Tv, Realtek]);
        Assert.True((await coordinator.RequestAsync(StationMode.Target, settings)).Success);
        audio.FailEnumerateLater = true;
        await clock.TickAsync(expectMore: false);
        TransitionResult leave = await coordinator.RequestAsync(StationMode.Desktop, settings);
        Assert.True(leave.Success);
        Assert.Contains(notifier.Reports, report => report.Message.StartsWith("Audio output watching stopped", StringComparison.Ordinal) && !report.IsError);
    }

    [Fact]
    public async Task LeaveCancelsTheWatcherBeforeRestoringTheOutput()
    {
        var log = new List<string>(); var audio = new Audio(log, [Realtek], "monitor") { BlockSetFor = "tv" }; var observations = new Observations(log); var clock = new Clock();
        using var watcher = new PlayAudioWatcher(audio, observations, new Notifier(), clock.DelayAsync);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), new Notifier(), audio, observations, watcher);
        AppSettings settings = Settings(priority: [Tv, Realtek]);
        audio.Present = [Realtek, Monitor];
        audio.Current = "monitor";
        await coordinator.RequestAsync(StationMode.Target, settings);
        audio.Present = [Realtek, Monitor, Tv];
        audio.Current = "realtek";
        Task tick = clock.TickAsync(expectMore: false);
        await WaitUntilAsync(() => log.Contains("set-blocked"));
        audio.Present = [Realtek, Monitor];
        TransitionResult leave = await coordinator.RequestAsync(StationMode.Desktop, settings);
        await tick;
        Assert.True(leave.Success);
        Assert.True(log.IndexOf("set-cancelled") >= 0 && log.IndexOf("set-cancelled") < log.IndexOf("set:monitor"));
        Assert.Equal("monitor", audio.Current);
    }

    [Fact]
    public async Task RestoreDoesNotSetAnythingWhenWindowsAlreadyMadeThePreviousDeviceTheDefault()
    {
        var log = new List<string>(); var audio = new Audio(log, [Dac, Headset], "headset"); var observations = new Observations(log);
        AppSettings settings = Settings(priority: [Dac]);
        using var coordinator = new StationCoordinator(new Display(), new Power(log), new Input(), new Notifier(), audio, observations);
        await coordinator.RequestAsync(StationMode.Target, settings);
        audio.Current = "headset";
        log.Clear();
        await coordinator.RequestAsync(StationMode.Desktop, settings);
        Assert.DoesNotContain(log, entry => entry.StartsWith("set:", StringComparison.Ordinal));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 500 && !condition(); attempt++) await Task.Delay(10);
        Assert.True(condition());
    }

    /// <summary>A delay that completes only when the test ticks it.</summary>
    private sealed class Clock
    {
        private readonly List<TaskCompletionSource> _delays = [];
        private int _ticked;

        public Task DelayAsync(TimeSpan interval, CancellationToken token)
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => source.TrySetCanceled(token));
            lock (_delays) _delays.Add(source);
            return source.Task;
        }

        public async Task TickAsync(bool expectMore = true)
        {
            await WaitUntilAsync(() => { lock (_delays) return _delays.Count > _ticked; });
            TaskCompletionSource current; lock (_delays) current = _delays[_ticked++];
            current.TrySetResult();
            if (expectMore) await WaitUntilAsync(() => { lock (_delays) return _delays.Count > _ticked; });
        }
    }

    private static Task<TransitionResult> Run(StationMode mode, AppSettings settings, IAudioOutputController? audio, Observations observations, Notifier? notifier = null)
    {
        using var coordinator = new StationCoordinator(new Display(), new Power(observations.Log), new Input(), notifier ?? new Notifier(), audio, observations);
        return coordinator.RequestAsync(mode, settings);
    }

    private static AppSettings Settings(IReadOnlyList<AudioDevice> priority) => new()
    {
        Displays = new() { DesktopDisplayId = "desk", TargetDisplayId = "play", CalibrationRequired = false },
        Audio = new() { Priority = priority },
        Timings = new() { InputSettleSeconds = 0 },
    };

    private sealed class Audio(List<string> log, IReadOnlyList<AudioDevice> present, string? current) : IAudioOutputController
    {
        public IReadOnlyList<AudioDevice> Present { get; set; } = present;
        public string? BlockSetFor { get; set; }
        public bool FailEnumerateLater { get; set; }
        public bool FailSet { get; set; }
        public bool ChangeThenFail { get; init; }
        public string? Current { get => current; set => current = value; }
        public bool FailEnumerate { get; init; }
        public Task<IReadOnlyList<AudioDevice>> EnumerateAsync(CancellationToken token) => FailEnumerate || FailEnumerateLater ? throw new InvalidOperationException("enumeration failed") : Task.FromResult(Present);
        public Task<string?> GetDefaultIdAsync(CancellationToken token) => Task.FromResult(current);
        public async Task SetDefaultAsync(string deviceId, CancellationToken token)
        {
            if (deviceId == BlockSetFor)
            {
                log.Add("set-blocked");
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { log.Add("set-cancelled"); throw; }
            }
            log.Add("set:" + deviceId); if (FailSet) { if (ChangeThenFail) current = deviceId; throw new InvalidOperationException("set failed"); }
            current = deviceId;
        }
    }

    private sealed class Observations(List<string> log) : IStationObservations
    {
        public List<string> Log { get; } = log;
        public string? Pending { get; set; }
        public bool FailPending { get; init; }
        public DisplayEndpoint? Display { get; private set; }
        public Task ObserveDisplayAsync(DisplayEndpoint playScreen, CancellationToken token) { Display = playScreen; return Task.CompletedTask; }
        public Task ObserveAudioDevicesAsync(IReadOnlyList<AudioDevice> present, CancellationToken token) => Task.CompletedTask;
        public Task SetPendingAudioRestoreAsync(string? deviceId, CancellationToken token)
        {
            if (FailPending) throw new IOException("save failed");
            Pending = deviceId; Log.Add("pending:" + deviceId); return Task.CompletedTask;
        }
    }

    private sealed class Display : IDisplayController
    {
        public bool Active { get; init; } = true;
        public bool FailPark { get; init; }
        public Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<DisplayEndpoint>>([new("play", "Play screen", Active, false, [new(1920, 1080, 60, false)], new DisplayQuality(1920, 1080, 60, false))]);
        public Task SwitchAsync(StationMode mode, string id, CancellationToken token) => Task.CompletedTask;
        public Task<DisplayQuality> EnsurePinnedQualityAsync(string id, DisplayQualityPin pins, CancellationToken token) => Task.FromResult(new DisplayQuality(1920, 1080, 60, false));
        public Task ParkPointerAsync(CancellationToken token) => FailPark ? throw new InvalidOperationException("park failed") : Task.CompletedTask;
    }

    private sealed class Power(List<string>? log = null) : IPowerProvider
    {
        public ProviderCapabilities Capabilities => ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff;
        public Task<PowerResult> TurnOnAsync(CancellationToken token) => Task.FromResult(new PowerResult(true, "on"));
        public Task<PowerResult> TurnOffAsync(CancellationToken token) { log?.Add("off"); return Task.FromResult(new PowerResult(true, "off")); }
    }

    private sealed class Input : IInputProvider
    {
        public ProviderCapabilities Capabilities => ProviderCapabilities.None;
        public Task<InputResult> SelectAsync(CancellationToken token) => Task.FromResult(new InputResult(true));
    }

    private sealed class Notifier : IAutomationNotifier
    {
        public List<(string Message, bool IsError)> Reports { get; } = [];
        public IEnumerable<string> Messages => Reports.Select(report => report.Message);
        public void Report(TransitionStage stage, string message, bool isError = false) => Reports.Add((message, isError));
    }
}
