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
            if (!present.Any(device => AudioDeviceLists.SameId(device.Id, previousDeviceId)))
                warn("The previous audio output is no longer available, so the current output was kept.");
            else if (!AudioDeviceLists.SameId(await audio.GetDefaultIdAsync(token).ConfigureAwait(false), previousDeviceId))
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
