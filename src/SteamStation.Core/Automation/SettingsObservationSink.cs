using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;

namespace SteamStation.Core.Automation;

public sealed class SettingsObservationSink(SerializedSettingsStore store) : IStationObservations
{
    public Task ObserveDisplayAsync(DisplayEndpoint playScreen, CancellationToken cancellationToken)
        => playScreen.Modes.Count == 0 ? Task.CompletedTask : store.UpdateAsync(settings =>
            settings.Displays.KnownHdrSupported == playScreen.HdrSupported && settings.Displays.KnownModes.SequenceEqual(playScreen.Modes)
                ? settings
                : settings with { Displays = settings.Displays with { KnownModes = playScreen.Modes, KnownHdrSupported = playScreen.HdrSupported } }, cancellationToken);

    public Task ObserveAudioDevicesAsync(IReadOnlyList<AudioDevice> present, CancellationToken cancellationToken)
        => store.UpdateAsync(settings =>
        {
            List<AudioDevice> merged = Merge(settings.Audio.Known, present);
            return merged.SequenceEqual(settings.Audio.Known) ? settings : settings with { Audio = settings.Audio with { Known = merged } };
        }, cancellationToken);

    public Task SetPendingAudioRestoreAsync(string? deviceId, CancellationToken cancellationToken)
        => store.UpdateAsync(settings => settings.Audio.PendingRestoreDeviceId == deviceId ? settings : settings with { Audio = settings.Audio with { PendingRestoreDeviceId = deviceId } }, cancellationToken);

    private static List<AudioDevice> Merge(IReadOnlyList<AudioDevice> known, IReadOnlyList<AudioDevice> present)
    {
        var merged = known.ToList();
        foreach (AudioDevice device in present)
        {
            int index = merged.FindIndex(entry => string.Equals(entry.Id, device.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) merged[index] = device; else merged.Add(device);
        }
        return merged;
    }
}
