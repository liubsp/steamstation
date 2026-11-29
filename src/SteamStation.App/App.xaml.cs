using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;
using SteamStation.Core.Automation;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.HomeAssistant;
using SteamStation.HomeAssistant.Providers;
using SteamStation.Core.Triggers;
using SteamStation.Triggers.Steam;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Storage;
using SteamStation.Windows.Displays;
using SteamStation.Windows.Audio;
using SteamStation.GoogleTv;
using SteamStation.Tcl;
using WinRT.Interop;

namespace SteamStation.App;

public partial class App : Application, IDisposable
{
    private static readonly TimeSpan SteamMonitoringDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(60);
    private readonly ServiceProvider _services;
    private AppInstance? _mainInstance;
    private MainWindow? _window;
    private TrayIconService? _tray;
    private DispatcherQueue? _dispatcher;
    private bool _disposed;
    private Task? _steamMonitorTask;
    private CancellationTokenSource? _steamMonitorCancellation;
    private Task<bool>? _playSessionExitTask;
    private CancellationTokenSource? _playSessionExitCancellation;
    private readonly SemaphoreSlim _steamMonitorGate = new(1, 1);
    private bool _automaticSteamMonitoringEnabled;
    private bool? _loggedAutomaticSteamMonitoringPreference;
    private Task? _healthMonitorTask;
    private string _trayMessage = "Ready";
    private StationMode? _manualMode;
    private DateTimeOffset _manualModeSuppressUntil;

    internal IServiceProvider Services => _services;
    internal IntPtr WindowHandle => _window is null ? IntPtr.Zero : WindowNative.GetWindowHandle(_window);

    public App()
    {
        InitializeComponent();
        _services = new ServiceCollection()
            .AddSingleton<ApplicationLifetime>()
            .AddSingleton<TrayStateController>()
            .AddSingleton<LocalAppDataPaths>()
            .AddSingleton<AtomicJsonSettingsStore>()
            .AddSingleton(services => new SerializedSettingsStore(services.GetRequiredService<AtomicJsonSettingsStore>()))
            .AddSingleton<ISettingsStore>(services => services.GetRequiredService<SerializedSettingsStore>())
            .AddSingleton<SettingsObservationSink>()
            .AddSingleton<IStationObservations>(services => services.GetRequiredService<SettingsObservationSink>())
            .AddSingleton<ISecretStore, DpapiSecretStore>()
            .AddSingleton<ITransitionJournalStore, TransitionJournalStore>()
            .AddSingleton<IDiagnosticExporter, DiagnosticExporter>()
            .AddSingleton<IAppLogger, RollingJsonLineLogger>()
            .AddSingleton<IControlProviderService, HomeAssistantControlProviderService>()
            .AddSingleton(new ProviderCatalog(HomeAssistantProviderDescriptors.All.Concat([GoogleTvInputProvider.Descriptor, TclGoogleTvInputProvider.Descriptor, new ProviderDescriptor("none", "No input change", 1, ProviderCapabilities.None)])))
            .AddSingleton<SteamMonitorStatus>()
            .AddSingleton<IDisplayController, WindowsDisplayController>()
            .AddSingleton<IAudioOutputController, WindowsAudioOutputController>()
            .AddSingleton<AppAutomationNotifier>()
            .AddSingleton<IAutomationNotifier>(services => services.GetRequiredService<AppAutomationNotifier>())
            .AddSingleton<AutomationService>()
            .AddSingleton<IHealthCheck, HomeAssistantHealthCheck>()
            .AddSingleton(services => new HealthMonitor(services.GetRequiredService<IHealthCheck>(), services.GetRequiredService<IAppLogger>(), () => services.GetRequiredService<TrayStateController>().IsTransitioning, IsHealthCheckConfiguredAsync))
            .BuildServiceProvider();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            _mainInstance = AppInstance.FindOrRegisterForKey("SteamStation.Primary");
            if (!_mainInstance.IsCurrent)
            {
                await _mainInstance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                Exit();
                return;
            }

            _mainInstance.Activated += OnActivated;
            IAppLogger logger = _services.GetRequiredService<IAppLogger>();
            _window = new MainWindow(_services.GetRequiredService<ApplicationLifetime>());
            _tray = new TrayIconService(WindowNative.GetWindowHandle(_window), Dispatch, logger);
            _tray.Start();
            _services.GetRequiredService<AppAutomationNotifier>().Changed += (_, message, isError) => _dispatcher?.TryEnqueue(() =>
            {
                if (!isError && _services.GetRequiredService<TrayStateController>().IsTransitioning) UpdateTray(message);
            });
            logger.Info("ApplicationStarted");
            AppSettings settings = await _services.GetRequiredService<ISettingsStore>().LoadAsync();
            if (settings.General.MonitorSteamAutomatically && !IsSetupReady(settings))
            {
                settings = settings with { General = settings.General with { MonitorSteamAutomatically = false } };
                await _services.GetRequiredService<ISettingsStore>().SaveAsync(settings);
            }
            await SetSteamMonitoringAsync(settings.General.MonitorSteamAutomatically);
            StartHealthMonitoring();

            string arguments = string.Join(' ', Environment.GetCommandLineArgs().Skip(1));
            ActivationRequest request = ActivationCommandRouter.Route(arguments, settings.General.StartMinimizedToTray);
            if (!request.StartInTray)
                Dispatch(request.Command);
        }
        catch (Exception exception)
        {
            _services.GetRequiredService<IAppLogger>().LogError("LaunchFailed", exception);
            throw;
        }
    }

    private void OnActivated(object? sender, AppActivationArguments args)
    {
        string arguments = args.Data is global::Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch ? launch.Arguments : string.Empty;
        if (_dispatcher?.TryEnqueue(async () =>
        {
            bool startMinimizedToTray = true;
            try
            {
                startMinimizedToTray = (await _services.GetRequiredService<ISettingsStore>().LoadAsync()).General.StartMinimizedToTray;
            }
            catch (Exception exception)
            {
                _services.GetRequiredService<IAppLogger>().LogError("ActivationSettingsLoadFailed", exception);
            }
            try
            {
                ActivationRequest request = ActivationCommandRouter.Route(arguments, startMinimizedToTray);
                if (!request.StartInTray) Dispatch(request.Command);
            }
            catch (Exception exception)
            {
                _services.GetRequiredService<IAppLogger>().LogError("ActivationFailed", exception);
            }
        }) != true)
            _services.GetRequiredService<IAppLogger>().LogError("ActivationDispatchFailed", new InvalidOperationException("The UI dispatcher is unavailable."));
    }

    internal async Task SetSteamMonitoringAsync(bool enabled)
    {
        await _steamMonitorGate.WaitAsync();
        try
        {
            _automaticSteamMonitoringEnabled = enabled;
            if (_loggedAutomaticSteamMonitoringPreference != enabled)
            {
                _services.GetRequiredService<IAppLogger>().Info("SteamAutomaticMonitoringPreferenceChanged", enabled ? "enabled" : "disabled");
                _loggedAutomaticSteamMonitoringPreference = enabled;
            }
            if (enabled)
            {
                await StopPlaySessionExitWatcherCoreAsync();
                if (_steamMonitorTask is null || _steamMonitorTask.IsCompleted)
                {
                    _steamMonitorCancellation = CancellationTokenSource.CreateLinkedTokenSource(_services.GetRequiredService<ApplicationLifetime>().Stopping);
                    var monitor = new SteamWindowMonitor(_services.GetRequiredService<SteamMonitorStatus>(), SteamMonitoringDelay, SteamMonitoringDelay);
                    _steamMonitorTask = MonitorSteamAsync(monitor, _steamMonitorCancellation.Token);
                }
            }
            else if (!enabled && _steamMonitorCancellation is not null)
            {
                _steamMonitorCancellation.Cancel();
                if (_steamMonitorTask is not null) await _steamMonitorTask;
                _steamMonitorCancellation.Dispose();
                _steamMonitorCancellation = null;
                _steamMonitorTask = null;
            }
        }
        finally
        {
            _tray?.SetAutomaticMonitoringEnabled(enabled);
            _steamMonitorGate.Release();
        }
    }
    private async Task MonitorSteamAsync(SteamWindowMonitor monitor, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (TriggerStateChanged change in monitor.WatchAsync(cancellationToken))
            {
                _dispatcher?.TryEnqueue(() =>
                {
                    ApplicationVisualState detected = change.State == TriggerStableState.Active ? ApplicationVisualState.TargetActive : ApplicationVisualState.Desktop;
                    _services.GetRequiredService<TrayStateController>().SetDetected(detected);
                    UpdateTray(change.State == TriggerStableState.Active ? "Steam Big Picture active" : "Steam Big Picture inactive");
                    StationMode mode = change.State == TriggerStableState.Active ? StationMode.Target : StationMode.Desktop;
                    if (_manualMode == mode && DateTimeOffset.UtcNow < _manualModeSuppressUntil) return;
                    _ = RunAutomationAsync(mode);
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            ReportSteamMonitoringFailure("SteamMonitorFailed", exception);
        }
    }

    private void ReportSteamMonitoringFailure(string eventName, Exception exception)
    {
        _services.GetRequiredService<IAppLogger>().LogError(eventName, exception);
        _dispatcher?.TryEnqueue(() =>
        {
            const string reason = "Steam monitoring stopped unexpectedly: open Diagnostics for details.";
            _services.GetRequiredService<TrayStateController>().ReportFault(reason);
            UpdateTray(reason);
        });
    }
    private void Dispatch(ApplicationCommand command)
    {
        if (_window is null || _tray is null) return;
        switch (command)
        {
            case ApplicationCommand.OpenSettings:
                _window.ShowSettings();
                break;
            case ApplicationCommand.OpenDiagnostics:
                _window.ShowDiagnostics();
                break;
            case ApplicationCommand.ToggleAutomaticMonitoring:
                _ = ToggleAutomaticMonitoringAsync();
                break;
            case ApplicationCommand.EnterTarget:
                _ = StartPlayModeAsync();
                break;
            case ApplicationCommand.ReturnToDesktop:
                _ = ReturnToDesktopAsync();
                break;
            case ApplicationCommand.Exit:
                _ = ShutdownAsync();
                break;
        }
    }

    private async Task ToggleAutomaticMonitoringAsync()
    {
        bool enabled = false; bool ready = true;
        await _services.GetRequiredService<SerializedSettingsStore>().UpdateAsync(settings =>
        {
            enabled = !settings.General.MonitorSteamAutomatically;
            ready = !enabled || IsSetupReady(settings);
            return ready ? settings with { General = settings.General with { MonitorSteamAutomatically = enabled } } : settings;
        });
        if (!ready)
        {
            _window?.ShowMessage("Finish Displays and Play screen control before enabling automatic switching.");
            return;
        }
        await SetSteamMonitoringAsync(enabled);
        _window?.UpdateSteamMonitoringPreference(enabled);
    }

    private static bool IsSetupReady(AppSettings settings) =>
        !settings.Displays.CalibrationRequired && !string.IsNullOrWhiteSpace(settings.Displays.TargetDisplayId) &&
        !string.IsNullOrWhiteSpace(settings.Control.BaseUrl) && !string.IsNullOrWhiteSpace(settings.Control.PowerEntityId) && settings.Control.ConnectionVerified && settings.Control.PowerVerified &&
        !string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) && settings.Input.ProviderId == "tcl-google-tv" && settings.Input.SelectionVerified;

    internal async Task StartPlayModeAsync()
    {
        await StopPlaySessionExitWatcherAsync();
        _manualMode = StationMode.Target; _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddMinutes(2);
        try
        {
            Task launch = global::Windows.System.Launcher.LaunchUriAsync(new Uri("steam://open/bigpicture")).AsTask();
            await Task.WhenAny(launch, Task.Delay(750));
            TransitionResult result = await RunAutomationAsync(StationMode.Target);
            await ArmPlaySessionExitWatcherAsync(result);
        }
        finally { _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddSeconds(5); }
    }

    internal async Task ReturnToDesktopAsync()
    {
        if (await StopPlaySessionExitWatcherAsync()) return;
        _manualMode = StationMode.Desktop; _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddMinutes(2);
        try { Task launch = global::Windows.System.Launcher.LaunchUriAsync(new Uri("steam://close/bigpicture")).AsTask(); await Task.WhenAny(launch, Task.Delay(750)); await RunAutomationAsync(StationMode.Desktop); }
        finally { _manualModeSuppressUntil = DateTimeOffset.UtcNow.AddSeconds(5); }
    }

    private async Task ArmPlaySessionExitWatcherAsync(TransitionResult playTransition)
    {
        await _steamMonitorGate.WaitAsync();
        try
        {
            await StopPlaySessionExitWatcherCoreAsync();
            if (!PlaySessionExitPolicy.ShouldArm(_automaticSteamMonitoringEnabled, playTransition)) return;
            _playSessionExitCancellation = CancellationTokenSource.CreateLinkedTokenSource(_services.GetRequiredService<ApplicationLifetime>().Stopping);
            CancellationToken cancellationToken = _playSessionExitCancellation.Token;
            var monitor = new SteamWindowMonitor(_services.GetRequiredService<SteamMonitorStatus>(), SteamMonitoringDelay, SteamMonitoringDelay);
            _playSessionExitTask = Task.Run(() => WatchPlaySessionExitAsync(monitor, cancellationToken));
        }
        finally { _steamMonitorGate.Release(); }
    }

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
        IAppLogger logger = _services.GetRequiredService<IAppLogger>();
        logger.Info("SteamPlaySessionExitWatcherStarted");
        try
        {
            await monitor.WaitForInactiveAsync(cancellationToken).ConfigureAwait(false);
            logger.Info("SteamPlaySessionExitDetected");
            return await DispatchPlaySessionExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            ReportSteamMonitoringFailure("SteamPlaySessionExitWatcherFailed", exception);
            return false;
        }
        finally { logger.Info("SteamPlaySessionExitWatcherStopped"); }
    }

    private Task<bool> DispatchPlaySessionExitAsync(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        if (_dispatcher?.TryEnqueue(async () =>
        {
            if (cancellationToken.IsCancellationRequested || completion.Task.IsCompleted)
            {
                registration.Dispose();
                return;
            }
            registration.Dispose();
            if (cancellationToken.IsCancellationRequested || completion.Task.IsCompleted) return;
            try
            {
                _services.GetRequiredService<TrayStateController>().SetDetected(ApplicationVisualState.Desktop);
                UpdateTray("Steam Big Picture inactive");
                TransitionResult result = await RunAutomationAsync(StationMode.Desktop);
                completion.TrySetResult(result.Success);
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        }) != true)
        {
            registration.Dispose();
            completion.TrySetException(new InvalidOperationException("The UI dispatcher is unavailable."));
        }
        return completion.Task;
    }

    private async Task<TransitionResult> RunAutomationAsync(StationMode mode)
    {
        TrayStateController controller = _services.GetRequiredService<TrayStateController>();
        long transition = controller.BeginTransition();
        UpdateTray(mode == StationMode.Target ? "Entering play mode" : "Returning to desktop");
        _window?.UpdateMessage(mode == StationMode.Target ? "Entering Play mode..." : "Entering Desktop mode...");
        TransitionResult result = await _services.GetRequiredService<AutomationService>().RequestAsync(mode);
        // A newer request owns the tray and the window message now.
        if (result.Superseded || !controller.IsCurrent(transition)) return result;
        string? warning = null;
        if (result.Success)
        {
            await _services.GetRequiredService<SerializedSettingsStore>().UpdateAsync(verified => verified with { Control = verified.Control with { ConnectionVerified = true, PowerVerified = true }, Input = verified.Input with { SelectionVerified = true } });
            if (_window is not null) await _window.RefreshSetupStatusAsync();
            if (mode == StationMode.Target && !await SteamBigPictureWindowActivator.MaximizeAndFocusAsync(TimeSpan.FromSeconds(15)))
                warning = "Play mode is ready, but Steam Big Picture could not be brought to the front.";
            if (!controller.IsCurrent(transition)) return result;
        }
        string message;
        if (result.Success)
        {
            controller.CompleteTransition(transition, mode == StationMode.Target ? ApplicationVisualState.TargetActive : ApplicationVisualState.Desktop);
            message = warning ?? result.Message;
        }
        else
        {
            message = TransitionFailureText.Describe(mode, result);
            controller.FailTransition(transition, mode, message);
            _services.GetRequiredService<IAppLogger>().Info("TransitionFailed", result.Message);
        }
        UpdateTray(message);
        _window?.UpdateMessage(message);
        return result;
    }

    internal event Action? StatusChanged;

    internal async Task EnsureFreshHealthAsync()
    {
        try { await _services.GetRequiredService<HealthMonitor>().CheckIfStaleAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), _services.GetRequiredService<ApplicationLifetime>().Stopping); }
        catch (Exception exception) when (exception is not OperationCanceledException) { _services.GetRequiredService<IAppLogger>().LogError("HealthCheckFailed", exception); }
    }

    private void UpdateTray(string? message = null)
    {
        if (message is not null) _trayMessage = message;
        TrayStateController controller = _services.GetRequiredService<TrayStateController>();
        _tray?.Update(controller.Effective, _trayMessage, controller.FailureReason, controller.HealthReason);
        StatusChanged?.Invoke();
    }

    private void StartHealthMonitoring()
    {
        HealthMonitor monitor = _services.GetRequiredService<HealthMonitor>();
        monitor.Changed += status => _dispatcher?.TryEnqueue(() =>
        {
            _services.GetRequiredService<TrayStateController>().SetHealth(status);
            UpdateTray();
        });
        monitor.ResultUpdated += _ => _dispatcher?.TryEnqueue(() => StatusChanged?.Invoke());
        _healthMonitorTask = monitor.RunAsync(HealthCheckInterval, _services.GetRequiredService<ApplicationLifetime>().Stopping);
    }

    private async Task<bool> IsHealthCheckConfiguredAsync()
    {
        AppSettings settings = await _services.GetRequiredService<ISettingsStore>().LoadAsync();
        return IsSetupReady(settings) && await _services.GetRequiredService<ISecretStore>().HasHomeAssistantTokenAsync();
    }

    private async Task ShutdownAsync()
    {
        ApplicationLifetime lifetime = _services.GetRequiredService<ApplicationLifetime>();
        await StopPlaySessionExitWatcherAsync();
        await SetSteamMonitoringAsync(false);
        await lifetime.StopAsync(_ => Task.CompletedTask);
        try
        {
            if (_healthMonitorTask is not null) await _healthMonitorTask;
        }
        catch (Exception exception) { _services.GetRequiredService<IAppLogger>().LogError("HealthMonitorStopFailed", exception); }
        finally
        {
            _tray?.Dispose();
            if (_window is not null)
            {
                _window.AllowClose = true;
                _window.Close();
            }
            _mainInstance?.UnregisterKey();
            _services.GetRequiredService<IAppLogger>().Info("ApplicationStopped");
            Exit();
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        _services.GetRequiredService<IAppLogger>().LogError("UiUnhandledException", args.Exception);
        args.Handled = true;
        _services.GetRequiredService<TrayStateController>().ReportFault("Unexpected error: open Diagnostics for details.");
        UpdateTray("Unexpected error: open Diagnostics for details.");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        _services.GetRequiredService<IAppLogger>().LogError("TaskUnhandledException", args.Exception);
        args.SetObserved();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playSessionExitCancellation?.Cancel();
        if (_playSessionExitTask is not null)
        {
            try { _playSessionExitTask.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        _tray?.Dispose();
        _playSessionExitCancellation?.Dispose();
        _steamMonitorCancellation?.Dispose();
        _steamMonitorGate.Dispose();
        _services.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
            _services.GetRequiredService<IAppLogger>().LogError("DomainUnhandledException", exception);
    }
}
