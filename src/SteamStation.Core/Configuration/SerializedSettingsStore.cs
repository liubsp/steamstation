namespace SteamStation.Core.Configuration;

public sealed class SerializedSettingsStore(ISettingsStore inner) : ISettingsStore, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string? LastRecoveryMessage => inner.LastRecoveryMessage;

    public void Dispose() => _gate.Dispose();

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await inner.LoadAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await inner.SaveAsync(settings, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppSettings current = await inner.LoadAsync(cancellationToken).ConfigureAwait(false);
            AppSettings updated = update(current);
            if (!ReferenceEquals(updated, current)) await inner.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally { _gate.Release(); }
    }
}

public static class SettingsMerge
{
    // Audio.Known, Audio.PendingRestoreDeviceId and the display snapshot are written by Play-mode observations, not by the settings UI.
    public static AppSettings TakeObservations(AppSettings page, AppSettings current) => page with
    {
        Displays = page.Displays with { KnownModes = current.Displays.KnownModes, KnownHdrSupported = current.Displays.KnownHdrSupported },
        Audio = page.Audio with { Known = current.Audio.Known, PendingRestoreDeviceId = current.Audio.PendingRestoreDeviceId },
    };
}
