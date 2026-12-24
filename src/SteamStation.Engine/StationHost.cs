using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Triggers;
using SteamStation.HomeAssistant;
using SteamStation.Triggers.Steam;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Storage;

namespace SteamStation.Engine;

/// <summary>Switches between desktop and Play mode, on command or following Steam Big Picture, and reports the state.</summary>
internal sealed class StationHost : IDisposable
{
    private const string OpenBigPicture = "steam://open/bigpicture";
    private const string CloseBigPicture = "steam://close/bigpicture";
    private static readonly TimeSpan SteamMonitoringDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(60);

    private readonly EngineLoop _loop;
    private readonly TextWriter _output;
    private readonly IAppLogger _logger;
    private readonly ApplicationLifetime _lifetime = new();
    private readonly TrayStateController _station = new();
    private readonly SteamMonitorStatus _steam = new();
    private readonly SerializedSettingsStore _store;
    private readonly AutomationService _automation;
    private readonly SettingsEditor _editor;
    private readonly HealthMonitor _health;
    private readonly ISteamWindowObservationSource _steamWindows;
    private readonly SemaphoreSlim _steamMonitorGate = new(1, 1);
    private readonly List<Task> _work = [];
    private Task? _steamMonitorTask;
    private CancellationTokenSource? _steamMonitorCancellation;
    private Task<bool>? _playSessionExitTask;
    private CancellationTokenSource? _playSessionExitCancellation;
    private bool _automatic;
    private bool? _loggedAutomatic;
    private StationMode? _manualMode;
    private DateTimeOffset _manualModeSuppressUntil;
    private StationMode? _switchingTo;
    private string _message = "Ready";
    private string? _published;
    // Nothing is published until the screens have been read.
    private bool _publishing = true;

    public StationHost(EngineLoop loop, LocalAppDataPaths paths, IAppLogger logger, TextWriter output, IDisplayController displays, IAudioOutputController audio, ISteamWindowObservationSource steamWindows)
    {
        (_loop, _logger, _output, _steamWindows) = (loop, logger, output, steamWindows);
        _store = new(new AtomicJsonSettingsStore(paths));
        var secrets = new DpapiSecretStore(paths);
        var journal = new TransitionJournalStore(paths);
        var observations = new SettingsObservationSink(_store);
        var notifier = new AppAutomationNotifier();
        notifier.Changed += (_, message, isError) => _loop.Post(() =>
        {
            if (!isError && _station.IsTransitioning) Show(message);
        });
        _automation = new(_store, secrets, displays, journal, notifier, audio, observations);
        _editor = new(_store, secrets, displays, audio, new HomeAssistantControlProviderService(_store, secrets), _automation, observations, journal,
            new DiagnosticExporter(paths), logger, () => _station.IsTransitioning, Publish);
        _health = new(new HomeAssistantHealthCheck(_store, secrets), logger, () => _station.IsTransitioning,
            async () => Setup.IsReady(await _store.LoadAsync(), await secrets.HasHomeAssistantTokenAsync()));
        _health.Changed += status => _loop.Post(() => { _station.SetHealth(status); Publish(); });
        _health.ResultUpdated += _ => _loop.Post(Publish);
    }

    /// <summary>Runs until <paramref name="input"/> ends, which is how the tray app stops the engine, also when it dies.</summary>
    public async Task RunAsync(TextReader input)
    {
        _logger.Info("EngineStarted");
        await _editor.LoadAsync();
        bool automatic = _editor.Settings.General.MonitorSteamAutomatically;
        if (automatic && !Setup.IsReady(_editor.Settings, _editor.TokenStored))
        {
            automatic = false;
            await _editor.EditGeneralAsync(general => general with { MonitorSteamAutomatically = false });
            _editor.Notify(false, "Automatic switching was turned off, because the setup is not finished.");
        }
        await _editor.RefreshAsync();
        ApplicationVisualState shown = ShownMode();
        _station.SetDetected(shown);
        _publishing = false;
        Publish();
        bool playing = shown == ApplicationVisualState.TargetActive && _steamWindows.Capture().Any(SteamWindowClassifier.IsBigPicture);
        // Started again in the middle of a Play session: what the monitor finds first is no reason to switch.
        if (playing) (_manualMode, _manualModeSuppressUntil) = (StationMode.Target, DateTimeOffset.UtcNow.AddSeconds(10));
        await SetSteamMonitoringAsync(automatic);
        if (playing && !automatic) await ArmPlaySessionExitWatcherAsync();
        Task health = _health.RunAsync(HealthCheckInterval, _lifetime.Stopping);

        while (await Task.Run(input.ReadLineAsync) is { } line)
        {
            Command? command = null;
            try { command = JsonSerializer.Deserialize<Command>(line, Protocol.Json); }
            catch (JsonException exception) { _logger.LogError("CommandUnreadable", new InvalidDataException("At " + exception.Path)); }
            if (command is not null) Track(CarryOutAsync(command));
        }

        // Entering Play mode is given up, which brings the desktop back; a return to the desktop is finished.
        await _lifetime.StopAsync();
        await SetSteamMonitoringAsync(false);
        await StopPlaySessionExitWatcherAsync();
        await Task.WhenAll(_work).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        await health;
        _logger.Info("EngineStopped");
    }

    private void Track(Task work)
    {
        _work.RemoveAll(done => done.IsCompleted);
        _work.Add(work);
    }

    /// <summary>The mode the screens are in: Play mode when only the play screen is on.</summary>
    private ApplicationVisualState ShownMode() =>
        _editor.PlayScreen is { Active: true } play && _editor.Displays.All(display => !display.Active || display == play)
            ? ApplicationVisualState.TargetActive
            : ApplicationVisualState.Desktop;

    private async Task CarryOutAsync(Command command)
    {
        try { await DispatchAsync(command); }
        catch (Exception exception)
        {
            _logger.LogError(command.GetType().Name + "Failed", exception);
            _editor.Notify(false, exception.Message);
        }
    }

    private Task DispatchAsync(Command command) => command switch
    {
        Refresh => RefreshAsync(),
        SettingsOpened => Task.WhenAll(RefreshAsync(), _editor.CheckConnectionIfConfiguredAsync()),
        EnterPlay => StartPlayModeAsync(),
        EnterDesktop => ReturnToDesktopAsync(),
        ToggleAutomatic => SetAutomaticAsync(!_editor.Settings.General.MonitorSteamAutomatically),
        SetAutomatic { On: var on } => SetAutomaticAsync(on),
        SetNotifications { On: var on } => _editor.EditGeneralAsync(general => general with { ShowNotifications = on }),
        SetStartMinimized { On: var on } => _editor.EditGeneralAsync(general => general with { StartMinimizedToTray = on }),
        SetScreen { Id: var id } => _editor.SetScreenAsync(id),
        SetPins { Pins: var pins } => _editor.SetPinsAsync(pins),
        PinCurrent => _editor.PinCurrentAsync(),
        EnableScreen => _editor.EnableScreenAsync(),
        AddSound { Id: var id } => _editor.AddSoundAsync(id),
        RemoveSound { Id: var id } => _editor.RemoveSoundAsync(id),
        MoveSound { Id: var id, By: var by } => _editor.MoveSoundAsync(id, by),
        ForgetSound { Id: var id } => _editor.ForgetSoundAsync(id),
        SetConnection { Url: var url, AllowUntrusted: var allow } => _editor.SetConnectionAsync(url, allow),
        SetToken { Token: var token } => _editor.SetTokenAsync(token),
        RemoveToken => _editor.RemoveTokenAsync(),
        CheckConnection => _editor.CheckConnectionAsync(),
        SetRemote { Id: var id } => _editor.SetRemoteAsync(id),
        SetHdmi { Number: var number } => _editor.SetHdmiAsync(number),
        TestPower => _editor.TestPowerAsync(),
        TestInput => _editor.TestInputAsync(),
        ExportSettings { Path: var path } => _editor.ExportSettingsAsync(path),
        ExportDiagnostics { Path: var path } => _editor.ExportDiagnosticsAsync(path),
        PreviewImport { Path: var path } => _editor.PreviewImportAsync(path),
        ApplyImport => ApplyImportAsync(),
        CancelImport => _editor.CancelImportAsync(),
        _ => throw new UnreachableException(),
    };

    private Task RefreshAsync() => Task.WhenAll(_editor.RefreshAsync(), _health.CheckIfStaleAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), _lifetime.Stopping));

    private async Task SetAutomaticAsync(bool on)
    {
        if (on && !Setup.IsReady(_editor.Settings, _editor.TokenStored))
        {
            _editor.Notify(false, "Finish the setup before turning on automatic switching.");
            return;
        }
        await _editor.EditGeneralAsync(general => general with { MonitorSteamAutomatically = on });
        await SetSteamMonitoringAsync(on);
    }

    private async Task ApplyImportAsync()
    {
        await _editor.ApplyImportAsync();
        await SetSteamMonitoringAsync(_editor.Settings.General.MonitorSteamAutomatically);
    }

    private async Task SetSteamMonitoringAsync(bool enabled)
    {
        await _steamMonitorGate.WaitAsync();
        try
        {
            _automatic = enabled;
            if (_loggedAutomatic != enabled)
            {
                _logger.Info("SteamAutomaticMonitoringPreferenceChanged", enabled ? "enabled" : "disabled");
                _loggedAutomatic = enabled;
            }
            if (enabled)
            {
                await StopPlaySessionExitWatcherCoreAsync();
                if (_steamMonitorTask is null || _steamMonitorTask.IsCompleted)
                {
                    _steamMonitorCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Stopping);
                    _steamMonitorTask = MonitorSteamAsync(new(_steam, SteamMonitoringDelay, SteamMonitoringDelay, source: _steamWindows), _steamMonitorCancellation.Token);
                }
            }
            else if (_steamMonitorCancellation is not null)
            {
                _steamMonitorCancellation.Cancel();
                if (_steamMonitorTask is not null) await _steamMonitorTask;
                _steamMonitorCancellation.Dispose();
                _steamMonitorCancellation = null;
                _steamMonitorTask = null;
            }
        }
        finally { _steamMonitorGate.Release(); }
    }

    private async Task MonitorSteamAsync(SteamWindowMonitor monitor, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (TriggerStateChanged change in monitor.WatchAsync(cancellationToken))
            {
                bool active = change.State == TriggerStableState.Active;
                StationMode mode = active ? StationMode.Target : StationMode.Desktop;
                _station.SetDetected(active ? ApplicationVisualState.TargetActive : ApplicationVisualState.Desktop);
                Show(active ? "Steam Big Picture is open" : "Steam Big Picture is closed");
                if (_manualMode == mode && DateTimeOffset.UtcNow < _manualModeSuppressUntil) continue;
                Track(RunAutomationAsync(mode));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { ReportFault("SteamMonitorFailed", exception, "SteamStation stopped following Steam. Restart it to try again."); }
    }

    public void ReportFault(string eventName, Exception exception, string reason)
    {
        _logger.LogError(eventName, exception);
        _loop.Post(() =>
        {
            _station.ReportFault(reason);
            Publish();
        });
    }

    private async Task StartPlayModeAsync()
    {
        await StopPlaySessionExitWatcherAsync();
        _manualMode = StationMode.Target;
        _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddMinutes(2);
        try
        {
            await Task.WhenAny(OpenSteamAsync(OpenBigPicture), Task.Delay(750));
            if (PlaySessionExitPolicy.ShouldArm(_automatic, await RunAutomationAsync(StationMode.Target))) await ArmPlaySessionExitWatcherAsync();
        }
        finally { _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddSeconds(5); }
    }

    private async Task ReturnToDesktopAsync()
    {
        if (await StopPlaySessionExitWatcherAsync()) return;
        _manualMode = StationMode.Desktop;
        _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddMinutes(2);
        try
        {
            await Task.WhenAny(OpenSteamAsync(CloseBigPicture), Task.Delay(750));
            await RunAutomationAsync(StationMode.Desktop);
        }
        finally { _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddSeconds(5); }
    }

    private Task OpenSteamAsync(string address) => Task.Run(() =>
    {
        try { using Process? _ = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception exception) { _logger.LogError("SteamLaunchFailed", exception); }
    });

    private async Task ArmPlaySessionExitWatcherAsync()
    {
        await _steamMonitorGate.WaitAsync();
        try
        {
            await StopPlaySessionExitWatcherCoreAsync();
            if (_automatic || _lifetime.IsStopping) return;
            _playSessionExitCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Stopping);
            _playSessionExitTask = WatchPlaySessionExitAsync(new(_steam, SteamMonitoringDelay, SteamMonitoringDelay, source: _steamWindows), _playSessionExitCancellation.Token);
        }
        finally { _steamMonitorGate.Release(); }
    }

    /// <summary>Returns true when the watcher had already returned to the desktop.</summary>
    private async Task<bool> StopPlaySessionExitWatcherAsync()
    {
        await _steamMonitorGate.WaitAsync();
        try { return await StopPlaySessionExitWatcherCoreAsync(); }
        finally { _steamMonitorGate.Release(); }
    }

    private async Task<bool> StopPlaySessionExitWatcherCoreAsync()
    {
        if (_playSessionExitCancellation is null) return false;
        _playSessionExitCancellation.Cancel();
        bool handled = _playSessionExitTask is not null && await _playSessionExitTask;
        _playSessionExitCancellation.Dispose();
        _playSessionExitCancellation = null;
        _playSessionExitTask = null;
        return handled;
    }

    private async Task<bool> WatchPlaySessionExitAsync(SteamWindowMonitor monitor, CancellationToken cancellationToken)
    {
        _logger.Info("SteamPlaySessionExitWatcherStarted");
        try
        {
            await monitor.WaitForInactiveAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _logger.Info("SteamPlaySessionExitDetected");
            _station.SetDetected(ApplicationVisualState.Desktop);
            Show("Steam Big Picture is closed");
            return (await RunAutomationAsync(StationMode.Desktop)).Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            ReportFault("SteamPlaySessionExitWatcherFailed", exception, "SteamStation lost track of this Play session. Use Desktop to return.");
            return false;
        }
        finally { _logger.Info("SteamPlaySessionExitWatcherStopped"); }
    }

    private async Task<TransitionResult> RunAutomationAsync(StationMode mode)
    {
        if (mode == StationMode.Target && _lifetime.IsStopping) return TransitionResult.Interrupted(mode, cancelledByCaller: true);
        long transition = _station.BeginTransition();
        _switchingTo = mode;
        Show(mode == StationMode.Target ? "Entering Play mode" : "Returning to the desktop");
        TransitionResult result = await _automation.RequestAsync(mode, mode == StationMode.Target ? _lifetime.Stopping : CancellationToken.None);
        // A newer request owns the state now.
        if (result.Superseded || !_station.IsCurrent(transition)) return result;
        string message;
        if (result.Success)
        {
            await _editor.SwitchSucceededAsync();
            message = mode == StationMode.Target && !await SteamBigPictureWindowActivator.MaximizeAndFocusAsync(TimeSpan.FromSeconds(15))
                ? "Play mode is ready, but Steam Big Picture could not be brought to the front."
                : result.Message;
            if (!_station.IsCurrent(transition)) return result;
            _station.CompleteTransition(transition, mode == StationMode.Target ? ApplicationVisualState.TargetActive : ApplicationVisualState.Desktop);
        }
        else
        {
            // How far it got shows in the screens.
            await _editor.RefreshAsync();
            if (!_station.IsCurrent(transition)) return result;
            _station.SetDetected(ShownMode());
            message = TransitionFailureText.Describe(mode, result);
            _station.FailTransition(transition, mode, message);
            _logger.Info("TransitionFailed", result.Message);
        }
        _switchingTo = null;
        Show(message);
        await _editor.RefreshAsync();
        return result;
    }

    private void Show(string message)
    {
        _message = message;
        Publish();
    }

    /// <summary>Sends the state once the work at hand is done, so that several changes make one line.</summary>
    private void Publish()
    {
        if (_publishing) return;
        _publishing = true;
        _loop.Post(() =>
        {
            _publishing = false;
            string state = JsonSerializer.Serialize(StateProjection.Build(_editor, _station, _switchingTo, _message, _health.LatestResult), Protocol.Json);
            if (state == _published) return;
            _published = state;
            try { _output.WriteLine(state); }
            // The tray app is gone; its input ending stops the engine.
            catch (IOException) { }
        });
    }

    public void Dispose()
    {
        _automation.Dispose();
        _playSessionExitCancellation?.Dispose();
        _steamMonitorCancellation?.Dispose();
        _steamMonitorGate.Dispose();
        _store.Dispose();
        _lifetime.Dispose();
    }
}
