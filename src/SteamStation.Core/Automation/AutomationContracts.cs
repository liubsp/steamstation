using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;

namespace SteamStation.Core.Automation;

public enum StationMode { Desktop, Target }
public enum TransitionStage { Starting, PoweringOn, SelectingInput, SwitchingDisplay, ApplyingQuality, ParkingPointer, RestoringDesktop, PoweringOff, Completed, Failed }
public sealed record TransitionResult(bool Success, StationMode Mode, TransitionStage Stage, string Message, Exception? Error = null, bool Superseded = false)
{
    /// <summary>A request interrupted by cancellation: superseded when a newer request took over, a plain cancellation when the caller cancelled.</summary>
    public static TransitionResult Interrupted(StationMode mode, bool cancelledByCaller) => cancelledByCaller
        ? new(false, mode, TransitionStage.Failed, "The transition was cancelled.")
        : new(false, mode, TransitionStage.Failed, "Superseded by a newer request.", Superseded: true);
}

/// <summary>The TV did not reach the wanted power state; <see cref="State"/> is the last state Home Assistant reported.</summary>
public class TvPowerException(bool poweringOn, string? state, string message) : InvalidOperationException(message)
{
    public bool PoweringOn { get; } = poweringOn;
    public string? State { get; } = state;
}

/// <summary>Return to desktop restored the display, but the TV could not be confirmed off.</summary>
public sealed class TvShutdownUnverifiedException(string? state, string message) : TvPowerException(false, state, message);

public interface IDisplayController
{
    Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken cancellationToken = default);
    Task SwitchAsync(StationMode mode, string expectedDisplayId, CancellationToken cancellationToken);
    Task EnableAsync(string displayId, CancellationToken cancellationToken) => throw new NotSupportedException("Enabling an additional display is not supported.");
    Task<DisplayQuality> EnsurePinnedQualityAsync(string displayId, DisplayQualityPin pins, CancellationToken cancellationToken);
    Task ParkPointerAsync(CancellationToken cancellationToken);
}

public sealed record DisplayEndpoint(string StableId, string FriendlyName, bool Active, bool Primary, IReadOnlyList<DisplayQuality> Modes, DisplayQuality? Current = null, bool HdrSupported = false);
public sealed record DisplayQualityPolicy(bool PreserveWidth, bool PreserveHeight, bool PreserveRefreshRate, bool PreserveHdr);
public sealed record DisplayQualityPin(int? Width, int? Height, int? RefreshRate, bool? Hdr)
{
    public bool IsEmpty => Width is null && Height is null && RefreshRate is null && Hdr is null;
}
public sealed record DisplayQuality(int Width, int Height, int RefreshRate, bool Hdr)
{
    public bool Meets(DisplayQuality minimum) => Width >= minimum.Width && Height >= minimum.Height && RefreshRate >= minimum.RefreshRate && (!minimum.Hdr || Hdr);
}

public interface IStationObservations
{
    Task ObserveDisplayAsync(DisplayEndpoint playScreen, CancellationToken cancellationToken);
    Task ObserveAudioDevicesAsync(IReadOnlyList<AudioDevice> present, CancellationToken cancellationToken);
    Task SetPendingAudioRestoreAsync(string? deviceId, CancellationToken cancellationToken);
}

public interface IAutomationNotifier { void Report(TransitionStage stage, string message, bool isError = false); }

public sealed class NullInputProvider : IInputProvider
{
    public ProviderCapabilities Capabilities => ProviderCapabilities.None;
    public Task<InputResult> SelectAsync(CancellationToken cancellationToken) => Task.FromResult(new InputResult(true));
}

public sealed class StationCoordinator : IDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly IDisplayController _displays;
    private readonly IPowerProvider _power;
    private readonly IInputProvider _input;
    private readonly IAutomationNotifier _notifications;
    private readonly IAudioOutputController? _audio;
    private readonly IStationObservations? _observations;
    private readonly PlayAudioWatcher? _watcher;
    private readonly bool _ownsWatcher;
    private CancellationTokenSource? _transition;
    public StationMode CurrentMode { get; private set; } = StationMode.Desktop;

    public StationCoordinator(IDisplayController displays, IPowerProvider power, IInputProvider input, IAutomationNotifier notifications, IAudioOutputController? audio = null, IStationObservations? observations = null, PlayAudioWatcher? watcher = null)
    {
        (_displays, _power, _input, _notifications, _audio, _observations) = (displays, power, input, notifications, audio, observations);
        _ownsWatcher = watcher is null && audio is not null;
        _watcher = watcher ?? (audio is null ? null : new PlayAudioWatcher(audio, observations, notifications));
    }

    public async Task<TransitionResult> RequestAsync(StationMode requested, AppSettings settings, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource next = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? previous = Interlocked.Exchange(ref _transition, next);
        previous?.Cancel();
        previous?.Dispose();
        _watcher?.Cancel();
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_watcher is not null) await _watcher.StopAsync().ConfigureAwait(false);
            if (!ReferenceEquals(_transition, next)) return TransitionResult.Interrupted(CurrentMode, cancellationToken.IsCancellationRequested);
            return requested == StationMode.Target
                ? await EnterAsync(settings, next.Token).ConfigureAwait(false)
                : await LeaveAsync(settings, next.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested)
        {
            return TransitionResult.Interrupted(CurrentMode, cancellationToken.IsCancellationRequested);
        }
        catch (Exception exception)
        {
            _notifications.Report(TransitionStage.Failed, exception.Message, true);
            return new(false, CurrentMode, TransitionStage.Failed, exception.Message, exception);
        }
        finally
        {
            _serial.Release();
            if (ReferenceEquals(Interlocked.CompareExchange(ref _transition, null, next), next)) next.Dispose();
        }
    }

    private async Task<TransitionResult> EnterAsync(AppSettings settings, CancellationToken token)
    {
        RequirePlayScreen(settings);
        bool powered = false;
        try
        {
            string? originalAudio = await TryGetDefaultAudioAsync(token).ConfigureAwait(false);
            Report(TransitionStage.PoweringOn, "Turning on the TV.");
            powered = true;
            PowerResult power = await _power.TurnOnAsync(token).ConfigureAwait(false);
            if (!power.Success) throw new TvPowerException(true, power.State, power.Error ?? "TV power-on could not be verified.");
            if (settings.Timings.InputSettleSeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(settings.Timings.InputSettleSeconds), token).ConfigureAwait(false);
            Report(TransitionStage.SelectingInput, "Selecting the configured input.");
            InputResult input = await _input.SelectAsync(token).ConfigureAwait(false);
            if (!input.Success) throw new InvalidOperationException(input.Error ?? "Input selection failed.");
            Report(TransitionStage.SwitchingDisplay, "Switching to the play display.");
            await _displays.SwitchAsync(StationMode.Target, settings.Displays.TargetDisplayId!, token).ConfigureAwait(false);
            Report(TransitionStage.ApplyingQuality, "Checking display quality.");
            DisplayQuality verifiedQuality = await _displays.EnsurePinnedQualityAsync(settings.Displays.TargetDisplayId!, new(settings.Displays.PinnedWidth, settings.Displays.PinnedHeight, settings.Displays.PinnedRefreshRate, settings.Displays.PinnedHdr), token).ConfigureAwait(false);
            string? appliedAudio = await ApplyAudioAsync(settings, originalAudio, token).ConfigureAwait(false);
            Report(TransitionStage.ParkingPointer, "Parking the pointer.");
            await _displays.ParkPointerAsync(token).ConfigureAwait(false);
            CurrentMode = StationMode.Target;
            string completion = $"Play mode is ready at {verifiedQuality.Width}x{verifiedQuality.Height}, {verifiedQuality.RefreshRate} Hz, HDR {(verifiedQuality.Hdr ? "on" : "off")}.";
            Report(TransitionStage.Completed, completion);
            if (_audio is not null && settings.Audio.Priority.Count > 0) _watcher?.Start(settings.Audio.Priority, appliedAudio, originalAudio);
            return new(true, CurrentMode, TransitionStage.Completed, completion);
        }
        catch
        {
            if (powered)
            {
                using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { await _displays.SwitchAsync(StationMode.Desktop, settings.Displays.TargetDisplayId!, recovery.Token).ConfigureAwait(false); CurrentMode = StationMode.Desktop; }
                catch (Exception exception) { _notifications.Report(TransitionStage.Failed, "Automatic desktop recovery failed: " + exception.Message, true); }
                await RestoreAudioAsync(settings, recovery.Token).ConfigureAwait(false);
                try { await _power.TurnOffAsync(recovery.Token).ConfigureAwait(false); } catch (Exception) { }
            }
            throw;
        }
    }

    private async Task<TransitionResult> LeaveAsync(AppSettings settings, CancellationToken token)
    {
        RequirePlayScreen(settings);
        Report(TransitionStage.RestoringDesktop, "Restoring the desktop display.");
        await _displays.SwitchAsync(StationMode.Desktop, settings.Displays.TargetDisplayId!, token).ConfigureAwait(false);
        CurrentMode = StationMode.Desktop;
        await RestoreAudioAsync(settings, token).ConfigureAwait(false);
        Report(TransitionStage.PoweringOff, "Turning off the TV.");
        PowerResult result = new(false, "unknown", "TV shutdown was not verified.");
        for (int attempt = 0; attempt < 3 && !result.Success; attempt++)
        {
            result = await _power.TurnOffAsync(token).ConfigureAwait(false);
            if (!result.Success && attempt < 2) await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.Timings.PowerOffRetrySeconds)), token).ConfigureAwait(false);
        }
        if (!result.Success) throw new TvShutdownUnverifiedException(result.State, result.Error ?? "TV shutdown could not be verified after three attempts.");
        Report(TransitionStage.Completed, "Desktop restored and TV is off.");
        return new(true, CurrentMode, TransitionStage.Completed, "Desktop restored and TV is off.");
    }

    public void Dispose() { _transition?.Cancel(); _transition?.Dispose(); if (_ownsWatcher) _watcher?.Dispose(); _serial.Dispose(); }

    private async Task<string?> TryGetDefaultAudioAsync(CancellationToken token)
    {
        if (_audio is null) return null;
        try { return await _audio.GetDefaultIdAsync(token).ConfigureAwait(false); }
        catch (Exception) when (!token.IsCancellationRequested) { return null; }
    }

    private async Task<string?> ApplyAudioAsync(AppSettings settings, string? originalDefault, CancellationToken token)
    {
        try
        {
            DisplayEndpoint? play = (await _displays.EnumerateAsync(token).ConfigureAwait(false)).FirstOrDefault(endpoint => endpoint.StableId == settings.Displays.TargetDisplayId);
            if (play is { Active: true, Current: not null } && _observations is not null) await _observations.ObserveDisplayAsync(play, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (!token.IsCancellationRequested) { ReportWarning("The play screen capabilities could not be saved: " + exception.Message); }
        if (_audio is null) return null;
        bool pendingStored = false;
        bool setAttempted = false;
        try
        {
            IReadOnlyList<AudioDevice> present = await _audio.EnumerateAsync(token).ConfigureAwait(false);
            if (_observations is not null) await _observations.ObserveAudioDevicesAsync(present, token).ConfigureAwait(false);
            AudioDevice? chosen = AudioOutputPlanner.ChoosePinned(settings.Audio.Priority, present);
            if (chosen is null) return null;
            string? current = await _audio.GetDefaultIdAsync(token).ConfigureAwait(false);
            if (AudioDeviceLists.SameId(current, chosen.Id)) return chosen.Id;
            string? previous = originalDefault ?? current;
            if (_observations is not null && previous is not null)
            {
                await _observations.SetPendingAudioRestoreAsync(previous, token).ConfigureAwait(false);
                pendingStored = true;
            }
            _watcher!.Previous = previous;
            setAttempted = true;
            await _audio.SetDefaultAsync(chosen.Id, token).ConfigureAwait(false);
            return chosen.Id;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            ReportWarning("Audio output was not changed: " + exception.Message);
            if (setAttempted) return null;
            _watcher!.Previous = null;
            if (pendingStored)
            {
                try { await _observations!.SetPendingAudioRestoreAsync(null, token).ConfigureAwait(false); }
                catch (Exception clearFailure) when (!token.IsCancellationRequested) { ReportWarning("The saved audio restore point could not be cleared: " + clearFailure.Message); }
            }
            return null;
        }
    }

    private async Task RestoreAudioAsync(AppSettings settings, CancellationToken token)
    {
        if (_audio is null) return;
        if (await AudioRestore.RestoreAsync(_audio, _observations, _watcher!.Previous ?? settings.Audio.PendingRestoreDeviceId, ReportWarning, token).ConfigureAwait(false)) _watcher.Previous = null;
    }

    private void ReportWarning(string message) => _notifications.Report(CurrentMode == StationMode.Target ? TransitionStage.ApplyingQuality : TransitionStage.RestoringDesktop, message);
    private void Report(TransitionStage stage, string message) => _notifications.Report(stage, message);
    private static void RequirePlayScreen(AppSettings settings)
    {
        if (settings.Displays.CalibrationRequired || string.IsNullOrWhiteSpace(settings.Displays.TargetDisplayId))
            throw new InvalidOperationException("Select a play screen before enabling automatic switching.");
    }
}
