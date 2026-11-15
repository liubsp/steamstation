namespace SteamStation.Core.Audio;

public sealed record AudioDevice(string Id, string Name);

public interface IAudioOutputController
{
    Task<IReadOnlyList<AudioDevice>> EnumerateAsync(CancellationToken cancellationToken);
    Task<string?> GetDefaultIdAsync(CancellationToken cancellationToken);
    Task SetDefaultAsync(string deviceId, CancellationToken cancellationToken);
}

public static class AudioOutputPlanner
{
    public static AudioDevice? ChoosePinned(IReadOnlyList<AudioDevice> priority, IReadOnlyList<AudioDevice> present)
    {
        foreach (AudioDevice candidate in priority)
        {
            if (present.Any(device => string.Equals(device.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))) return candidate;
        }
        return null;
    }
}
