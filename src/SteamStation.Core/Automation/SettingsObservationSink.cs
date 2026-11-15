using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;

namespace SteamStation.Core.Automation;

public sealed class SettingsObservationSink(SerializedSettingsStore store) : IStationObservations
{
    public event Action<AppSettings>? Saved;

    public Task ObserveDisplayAsync(DisplayEndpoint playScreen, CancellationToken cancellationToken)
        => playScreen.Modes.Count == 0 ? Task.CompletedTask : UpdateAsync(settings => settings with { Displays = settings.Displays with { KnownModes = playScreen.Modes, KnownHdrSupported = playScreen.HdrSupported } }, cancellationToken);

    public Task ObserveAudioDevicesAsync(IReadOnlyList<AudioDevice> present, CancellationToken cancellationToken)
        => UpdateAsync(settings => settings with { Audio = settings.Audio with { Known = Merge(settings.Audio.Known, present) } }, cancellationToken);

    public Task SetPendingAudioRestoreAsync(string? deviceId, CancellationToken cancellationToken)
        => UpdateAsync(settings => settings with { Audio = settings.Audio with { PendingRestoreDeviceId = deviceId } }, cancellationToken);

    private async Task UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken cancellationToken)
    {
        AppSettings saved = await store.UpdateAsync(update, cancellationToken).ConfigureAwait(false);
        Saved?.Invoke(saved);
    }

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
