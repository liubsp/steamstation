using SteamStation.Core.Audio;

namespace SteamStation.Core.Automation;

public static class AudioRestore
{
    /// <summary>Returns true when the restore point was consumed (restored, nothing to do, or the device is gone) and cleared.</summary>
    public static async Task<bool> RestoreAsync(IAudioOutputController audio, IStationObservations? observations, string? previousDeviceId, Action<string> warn, CancellationToken token)
    {
        if (previousDeviceId is null) return false;
        try
        {
            IReadOnlyList<AudioDevice> present = await audio.EnumerateAsync(token).ConfigureAwait(false);
            if (!present.Any(device => string.Equals(device.Id, previousDeviceId, StringComparison.OrdinalIgnoreCase)))
                warn("The previous audio output is no longer available, so the current output was kept.");
            else if (!string.Equals(await audio.GetDefaultIdAsync(token).ConfigureAwait(false), previousDeviceId, StringComparison.OrdinalIgnoreCase))
                await audio.SetDefaultAsync(previousDeviceId, token).ConfigureAwait(false);
            if (observations is not null) await observations.SetPendingAudioRestoreAsync(null, token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            warn("Audio output was not restored: " + exception.Message);
            return false;
        }
    }
}
