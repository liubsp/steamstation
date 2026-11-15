using SteamStation.Core.Audio;

namespace SteamStation.Core.Automation;

/// <summary>
/// Keeps looking for a higher-priority audio output for a bounded time after Play mode starts, because display audio
/// endpoints (HDMI/DisplayPort) can appear a few seconds after the display switch. It never throws and never blocks a transition.
/// </summary>
public sealed class PlayAudioWatcher(IAudioOutputController audio, IStationObservations? observations, IAutomationNotifier notifier, Func<TimeSpan, CancellationToken, Task>? delay = null) : IDisposable
{
    private const int MaxChecks = 30;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly object _lock = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private volatile string? _previous;

    /// <summary>The default output from before this Play session changed it; restored on leave. Never overwritten by an intermediate device.</summary>
    public string? Previous { get => _previous; set => _previous = value; }

    public void Start(IReadOnlyList<AudioDevice> priority, string? appliedId, string? originalDefault)
    {
        lock (_lock)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _task = Task.Run(() => RunAsync(priority, appliedId, originalDefault, token));
        }
    }

    public void Cancel() { lock (_lock) _cts?.Cancel(); }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts; Task task;
        lock (_lock) { cts = _cts; task = _task; _cts = null; _task = Task.CompletedTask; }
        if (cts is null) return;
        cts.Cancel();
        try { await task.ConfigureAwait(false); } catch (Exception) { }
        cts.Dispose();
    }

    public void Dispose() => Cancel();

    private async Task RunAsync(IReadOnlyList<AudioDevice> priority, string? applied, string? original, CancellationToken token)
    {
        try
        {
            for (int check = 0; check < MaxChecks; check++)
            {
                await _delay(Interval, token).ConfigureAwait(false);
                applied = await CheckAsync(priority, applied, original, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            try { notifier.Report(TransitionStage.ApplyingQuality, "Audio output watching stopped: " + exception.Message); } catch (Exception) { }
        }
    }

    private async Task<string?> CheckAsync(IReadOnlyList<AudioDevice> priority, string? applied, string? original, CancellationToken token)
    {
        IReadOnlyList<AudioDevice> present = await audio.EnumerateAsync(token).ConfigureAwait(false);
        AudioDevice? chosen = AudioOutputPlanner.ChoosePinned(priority, present);
        if (chosen is null) return applied;
        string? current = await audio.GetDefaultIdAsync(token).ConfigureAwait(false);
        if (AudioDeviceLists.SameId(current, chosen.Id)) return chosen.Id;
        if (applied is not null && (AudioDeviceLists.SameId(applied, chosen.Id) || Rank(priority, chosen.Id) >= Rank(priority, applied))) return applied;
        if (_previous is null)
        {
            string? previous = original ?? current;
            if (previous is not null)
            {
                if (observations is not null) await observations.SetPendingAudioRestoreAsync(previous, token).ConfigureAwait(false);
                _previous = previous;
            }
        }
        await audio.SetDefaultAsync(chosen.Id, token).ConfigureAwait(false);
        notifier.Report(TransitionStage.ApplyingQuality, $"Audio output switched to {chosen.Name} when it became available.");
        return chosen.Id;
    }

    private static int Rank(IReadOnlyList<AudioDevice> priority, string id)
    {
        for (int index = 0; index < priority.Count; index++) if (AudioDeviceLists.SameId(priority[index].Id, id)) return index;
        return int.MaxValue;
    }
}
