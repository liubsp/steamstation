using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.GoogleTv;
using SteamStation.HomeAssistant;
using SteamStation.HomeAssistant.Providers;
using SteamStation.Tcl;

namespace SteamStation.Engine;

internal sealed class AutomationService : IDeviceTests, IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IDisplayController _displays;
    private readonly ITransitionJournalStore _journal;
    private readonly IAutomationNotifier _notifier;
    private readonly IAudioOutputController _audio;
    private readonly IStationObservations _observations;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly object _activeLock = new();
    private readonly PlayAudioWatcher _watcher;
    private CancellationTokenSource? _active;

    public AutomationService(ISettingsStore settings, ISecretStore secrets, IDisplayController displays, ITransitionJournalStore journal, IAutomationNotifier notifier, IAudioOutputController audio, IStationObservations observations)
        => (_settings, _secrets, _displays, _journal, _notifier, _audio, _observations, _watcher) = (settings, secrets, displays, journal, notifier, audio, observations, new PlayAudioWatcher(audio, observations, notifier));

    public async Task<TransitionResult> RequestAsync(StationMode mode, CancellationToken token = default)
    {
        var next = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_activeLock) { _active?.Cancel(); _active = next; }
        _watcher.Cancel();
        await _serial.WaitAsync(token).ConfigureAwait(false);
        Guid operationId = Guid.NewGuid();
        try
        {
            if (next.IsCancellationRequested) return TransitionResult.Interrupted(mode, token.IsCancellationRequested);
            AppSettings settings = await _settings.LoadAsync(next.Token).ConfigureAwait(false);
            await _journal.SaveAsync(new(operationId, mode.ToString(), TransitionStage.Starting.ToString(), DateTimeOffset.UtcNow, false), next.Token).ConfigureAwait(false);
            TransitionResult result;
            if (!TryCreateGraph(settings, out ProviderGraph? graph, out string? configurationError))
            {
                if (mode == StationMode.Target) result = new(false, mode, TransitionStage.Failed, configurationError!);
                else if (settings.Displays.CalibrationRequired || string.IsNullOrWhiteSpace(settings.Displays.TargetDisplayId)) result = new(false, mode, TransitionStage.Failed, "Select a play screen before using Return to desktop.");
                else
                {
                    await _watcher.StopAsync().ConfigureAwait(false);
                    await _displays.SwitchAsync(StationMode.Desktop, settings.Displays.TargetDisplayId, next.Token).ConfigureAwait(false);
                    await AudioRestore.RestoreAsync(_audio, _observations, settings.Audio.PendingRestoreDeviceId, message => _notifier.Report(TransitionStage.RestoringDesktop, message), next.Token).ConfigureAwait(false);
                    result = new(true, StationMode.Desktop, TransitionStage.Completed, "Desktop restored. TV shutdown was skipped because device control is not configured.");
                }
            }
            else
            {
                ProviderGraph activeGraph = graph!;
                using (activeGraph)
                using (var coordinator = new StationCoordinator(_displays, activeGraph.Power, activeGraph.Input, _notifier, _audio, _observations, _watcher))
                    result = await coordinator.RequestAsync(mode, settings, next.Token).ConfigureAwait(false);
            }
            await SaveOutcomeAsync(operationId, mode, result).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { return TransitionResult.Interrupted(mode, token.IsCancellationRequested); }
        catch (Exception exception)
        {
            var failed = new TransitionResult(false, mode, TransitionStage.Failed, exception.Message, exception);
            try { await SaveOutcomeAsync(operationId, mode, failed).ConfigureAwait(false); } catch (Exception) { }
            return failed;
        }
        finally
        {
            _serial.Release();
            lock (_activeLock) { if (ReferenceEquals(_active, next)) _active = null; }
            next.Dispose();
        }
    }

    // A superseded request leaves the journal to the request that replaced it.
    private Task SaveOutcomeAsync(Guid operationId, StationMode mode, TransitionResult result) =>
        result.Superseded ? Task.CompletedTask : _journal.SaveAsync(new(operationId, mode.ToString(), result.Stage.ToString(), DateTimeOffset.UtcNow, true, result.Message, result.Success ? null : TransitionFailureText.Describe(mode, result)), CancellationToken.None);

    public async Task<InputResult> TestInputAsync(AppSettings settings, CancellationToken token = default)
    {
        string? error = ValidateInput(settings.Input);
        if (error is not null) return new(false, error);
        if (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? uri)) return new(false, "Configure Home Assistant first.");
        using var transport = new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(uri, settings.Control.AllowUntrustedCertificate)), uri, _secrets);
        try { return await CreateInput(settings, transport).SelectAsync(token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException) { return new(false, exception.Message); }
    }

    public async Task<PowerResult> TestPowerAsync(AppSettings settings, CancellationToken token = default)
    {
        if (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? uri) || string.IsNullOrWhiteSpace(settings.Control.PowerEntityId)) return new(false, "unknown", "Configure Home Assistant and select a remote first.");
        using var transport = new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(uri, settings.Control.AllowUntrustedCertificate)), uri, _secrets);
        string powerOffEntity = settings.Input.ProviderId is "tcl-google-tv" or "google-tv-remote" && !string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId)
            ? settings.Input.RemoteEntityId
            : settings.Control.PowerEntityId;
        using var graph = new ProviderGraph(
            transport,
            new HomeAssistantPowerProvider(
                transport,
                settings.Control.PowerEntityId,
                settings.Control.StateEntityId,
                CreatePowerOnPolicy(settings),
                powerOffPolicy: CreatePowerOffPolicy(settings),
                powerOffEntityId: powerOffEntity,
                powerOffStateEntityId: powerOffEntity),
            new NullInputProvider());
        try
        {
            PowerResult on = await graph.Power.TurnOnAsync(token).ConfigureAwait(false);
            if (!on.Success) return on with { Error = "Power on failed: " + (on.Error ?? "the Play screen did not become ready.") };
            PowerResult off = await graph.Power.TurnOffAsync(token).ConfigureAwait(false);
            return off.Success ? off : off with { Error = "Power off failed: " + (off.Error ?? "the Play screen did not turn off.") };
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { return new(false, "unknown", exception.Message); }
    }

    private bool TryCreateGraph(AppSettings settings, out ProviderGraph? graph, out string? error)
    {
        graph = null;
        if (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) { error = "Configure the Home Assistant connection first."; return false; }
        if (string.IsNullOrWhiteSpace(settings.Control.PowerEntityId)) { error = "Select and test a TV power controller first."; return false; }
        error = ValidateInput(settings.Input); if (error is not null) return false;
        var transport = new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(uri, settings.Control.AllowUntrustedCertificate)), uri, _secrets);
        string? remotePowerEntity = settings.Input.ProviderId is "tcl-google-tv" or "google-tv-remote" && !string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) ? settings.Input.RemoteEntityId : null;
        graph = new(transport, new HomeAssistantPowerProvider(transport, settings.Control.PowerEntityId, settings.Control.StateEntityId, CreatePowerOnPolicy(settings), powerOffPolicy: CreatePowerOffPolicy(settings), powerOffEntityId: remotePowerEntity, powerOffStateEntityId: remotePowerEntity), CreateInput(settings, transport));
        return true;
    }

    private static PowerVerificationPolicy CreatePowerOnPolicy(AppSettings settings) => new(TimeSpan.FromSeconds(settings.Timings.PowerCommandDelaySeconds), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(Math.Max(0, settings.Timings.ReadyConfirmations - 1)), TimeSpan.FromSeconds(settings.Timings.ReadyTimeoutSeconds));
    private static PowerVerificationPolicy CreatePowerOffPolicy(AppSettings settings) => new(TimeSpan.FromSeconds(settings.Timings.PowerOffInitialDelaySeconds), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(settings.Timings.PowerOffStableSeconds), TimeSpan.FromSeconds(settings.Timings.PowerOffTimeoutSeconds));

    private static string? ValidateInput(InputSettings input) => input.ProviderId switch
    {
        "none" => null,
        "home-assistant-source" when string.IsNullOrWhiteSpace(input.SourceEntityId) || string.IsNullOrWhiteSpace(input.SourceName) => "Enter both the media-player entity and source name.",
        "home-assistant-script" when string.IsNullOrWhiteSpace(input.ScriptService) => "Enter the Home Assistant script service name.",
        "google-tv-remote" when string.IsNullOrWhiteSpace(input.RemoteEntityId) || string.IsNullOrWhiteSpace(input.RemoteCommand) => "Enter the remote entity and at least one remote key.",
        "tcl-google-tv" when string.IsNullOrWhiteSpace(input.RemoteEntityId) || input.TclHdmiNumber is < 1 or > 4 => "Enter the TCL remote entity and an HDMI number from 1 to 4.",
        "none" or "home-assistant-source" or "home-assistant-script" or "google-tv-remote" or "tcl-google-tv" => null,
        _ => "The selected input provider is not installed.",
    };

    private static IInputProvider CreateInput(AppSettings settings, HomeAssistantTransport transport) => settings.Input.ProviderId switch
    {
        "none" => new NullInputProvider(),
        "home-assistant-source" => new HomeAssistantSourceInputProvider(transport, settings.Input.SourceEntityId!, settings.Input.SourceName!),
        "home-assistant-script" => new HomeAssistantScriptInputProvider(transport, settings.Input.ScriptService!),
        "google-tv-remote" => new GoogleTvInputProvider(new HomeAssistantRemoteSender(transport, settings.Input.RemoteEntityId!), (settings.Input.RemoteCommand ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
        "tcl-google-tv" => new TclGoogleTvInputProvider(new HomeAssistantRemoteSender(transport, settings.Input.RemoteEntityId!), settings.Input.TclHdmiNumber, new(TimeSpan.FromMilliseconds(settings.Input.TclMenuStartDelayMilliseconds), TimeSpan.FromMilliseconds(settings.Input.TclMenuOpenDelayMilliseconds), TimeSpan.FromSeconds(settings.Input.TclMenuKeyDelaySeconds))),
        _ => throw new InvalidOperationException("The selected input provider is not installed."),
    };

    public void Dispose() { lock (_activeLock) { _active?.Cancel(); _active?.Dispose(); _active = null; } _watcher.Dispose(); _serial.Dispose(); }
    private sealed class ProviderGraph(HomeAssistantTransport transport, IPowerProvider power, IInputProvider input) : IDisposable { public IPowerProvider Power { get; } = power; public IInputProvider Input { get; } = input; public void Dispose() => transport.Dispose(); }
}

internal sealed class HomeAssistantRemoteSender(HomeAssistantTransport transport, string entityId) : IRemoteKeySender { public Task SendAsync(string key, CancellationToken token) => transport.CallServiceAsync("remote", "send_command", new { entity_id = entityId, command = key }, token); }
internal sealed class AppAutomationNotifier : IAutomationNotifier
{
    private readonly Queue<string> _history = new();
    public event Action<TransitionStage, string, bool>? Changed;
    public IReadOnlyList<string> History { get { lock (_history) return [.. _history]; } }
    public void Report(TransitionStage stage, string message, bool isError = false) { lock (_history) { _history.Enqueue($"{DateTimeOffset.Now:t} {stage}: {message}"); while (_history.Count > 12) _history.Dequeue(); } Changed?.Invoke(stage, message, isError); }
}
