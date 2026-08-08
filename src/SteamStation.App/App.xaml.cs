using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using SteamStation.Core;
using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.HomeAssistant;
using SteamStation.HomeAssistant.Providers;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Storage;
using WinRT.Interop;

namespace SteamStation.App;

public partial class App : Application, IDisposable
{
    private readonly ServiceProvider _services;
    private AppInstance? _mainInstance;
    private MainWindow? _window;
    private TrayIconService? _tray;
    private DispatcherQueue? _dispatcher;
    private bool _disposed;

    internal IServiceProvider Services => _services;
    internal IntPtr WindowHandle => _window is null ? IntPtr.Zero : WindowNative.GetWindowHandle(_window);

    public App()
    {
        InitializeComponent();
        _services = new ServiceCollection()
            .AddSingleton<ApplicationLifetime>()
            .AddSingleton<TrayStateController>()
            .AddSingleton<LocalAppDataPaths>()
            .AddSingleton<ISettingsStore, AtomicJsonSettingsStore>()
            .AddSingleton<ISecretStore, DpapiSecretStore>()
            .AddSingleton<ITransitionJournalStore, TransitionJournalStore>()
            .AddSingleton<IDiagnosticExporter, DiagnosticExporter>()
            .AddSingleton<IAppLogger, RollingJsonLineLogger>()
            .AddSingleton<IControlProviderService, HomeAssistantControlProviderService>()
            .AddSingleton(new ProviderCatalog(HomeAssistantProviderDescriptors.All))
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
            logger.Info("ApplicationStarted");

            ActivationRequest request = ActivationCommandRouter.Route(args.Arguments);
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
        _dispatcher?.TryEnqueue(() =>
            Dispatch(ActivationCommandRouter.Route(arguments).Command));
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
            case ApplicationCommand.TogglePause:
                ApplicationVisualState state = _services.GetRequiredService<TrayStateController>().TogglePause();
                _tray.Update(state, state == ApplicationVisualState.Paused
                    ? "Automatic switching paused"
                    : "Automatic switching resumed");
                break;
            case ApplicationCommand.EnterTarget:
            case ApplicationCommand.ReturnToDesktop:
                _tray.Update(_services.GetRequiredService<TrayStateController>().Set(ApplicationVisualState.Desktop), "Automation is not configured yet");
                break;
            case ApplicationCommand.Exit:
                _ = ShutdownAsync();
                break;
        }
    }

    private async Task ShutdownAsync()
    {
        ApplicationLifetime lifetime = _services.GetRequiredService<ApplicationLifetime>();
        await lifetime.StopAsync(_ => Task.CompletedTask);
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

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        _services.GetRequiredService<IAppLogger>().LogError("UiUnhandledException", args.Exception);
        args.Handled = true;
        _tray?.Update(_services.GetRequiredService<TrayStateController>().Set(ApplicationVisualState.Error), "Unexpected error - open diagnostics");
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
        _tray?.Dispose();
        _services.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
            _services.GetRequiredService<IAppLogger>().LogError("DomainUnhandledException", exception);
    }
}
