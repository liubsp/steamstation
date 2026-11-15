namespace SteamStation.Core.Audio;

public sealed record AudioChoice(AudioDevice Device, bool? Connected)
{
    public string Label => Connected == false ? Device.Name + " (not connected)" : Device.Name;
}

public static class AudioDeviceLists
{
    internal static bool SameId(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool Same(AudioDevice left, AudioDevice right) => SameId(left.Id, right.Id);

    private static bool Contains(IReadOnlyList<AudioDevice> list, string id) => list.Any(device => SameId(device.Id, id));

    // With no live list (enumeration failed) connectivity is unknown, so known devices carry no claim.
    // Live devices first (with their current names), then known devices that are not connected; devices already in the priority list are left out.
    public static IReadOnlyList<AudioChoice> AddChoices(IReadOnlyList<AudioDevice>? live, IReadOnlyList<AudioDevice> known, IReadOnlyList<AudioDevice> priority)
    {
        var choices = new List<AudioChoice>();
        foreach (AudioDevice device in live ?? [])
            if (!Contains(priority, device.Id) && !choices.Any(choice => Same(choice.Device, device))) choices.Add(new AudioChoice(device, true));
        foreach (AudioDevice device in known)
            if (!Contains(priority, device.Id) && !choices.Any(choice => Same(choice.Device, device))) choices.Add(new AudioChoice(device, live is null ? null : false));
        return choices;
    }

    public static IReadOnlyList<AudioChoice> Annotate(IReadOnlyList<AudioDevice> list, IReadOnlyList<AudioDevice>? live) =>
        [.. list.Select(device => new AudioChoice(device, live is null ? null : Contains(live, device.Id)))];

    public static IReadOnlyList<AudioDevice> Append(IReadOnlyList<AudioDevice> list, AudioDevice device) =>
        Contains(list, device.Id) ? list : [.. list, device];

    public static IReadOnlyList<AudioDevice> Remove(IReadOnlyList<AudioDevice> list, string id) =>
        [.. list.Where(device => !SameId(device.Id, id))];

    public static IReadOnlyList<AudioDevice> Move(IReadOnlyList<AudioDevice> list, int index, int offset)
    {
        int target = index + offset;
        if (index < 0 || index >= list.Count || target < 0 || target >= list.Count) return list;
        var moved = list.ToList();
        (moved[index], moved[target]) = (moved[target], moved[index]);
        return moved;
    }
}
