using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;

namespace SteamStation.Core;

public enum StatusSeverity { Ok, Attention, Problem, NotApplicable }

public sealed record StatusLine(string Name, StatusSeverity Severity, string Text);

/// <summary>Everything the settings page status list shows; the play screen flag and the present audio devices are null when they could not be read.</summary>
public sealed record StatusInputs(AppSettings Settings, HealthStatus? LatestHealth, string? SwitchFailure, string? LastSwitchSuccess, bool? PlayScreenConnected, IReadOnlyList<AudioDevice>? PresentAudioDevices);

public static class StatusPanel
{
    public static IReadOnlyList<StatusLine> Build(StatusInputs input)
    {
        AppSettings settings = input.Settings;
        HealthDetail? detail = input.LatestHealth?.Detail;
        bool haConfigured = !string.IsNullOrWhiteSpace(settings.Control.BaseUrl);
        bool tvConfigured = new[] { settings.Input.RemoteEntityId, settings.Control.StateEntityId, settings.Control.PowerEntityId }.Any(id => !string.IsNullOrWhiteSpace(id));

        var lines = new List<StatusLine>
        {
            new("Home Assistant", !haConfigured ? StatusSeverity.NotApplicable : detail is null ? StatusSeverity.NotApplicable : detail.Link == HomeAssistantLink.Connected ? StatusSeverity.Ok : StatusSeverity.Problem,
                !haConfigured ? "Not configured" : detail is null ? "Not checked yet" : detail.Link switch { HomeAssistantLink.Connected => "Connected", HomeAssistantLink.TokenRejected => "Token rejected", _ => "Unreachable" }),
            TvRemote(tvConfigured, detail),
            PlayScreen(settings, input.PlayScreenConnected),
            input.SwitchFailure is not null ? new("Last switch", StatusSeverity.Problem, input.SwitchFailure)
                : input.LastSwitchSuccess is not null ? new("Last switch", StatusSeverity.Ok, input.LastSwitchSuccess)
                : new("Last switch", StatusSeverity.NotApplicable, "No switch yet"),
        };
        if (settings.Audio.Priority.Count > 0)
            lines.Add(AudioOutput(settings.Audio.Priority, input.PresentAudioDevices));
        return lines;
    }

    // Answers what Play mode will use. The top device is often the TV, which is normally not connected while it is off, so a missing device is never a problem.
    private static StatusLine AudioOutput(IReadOnlyList<AudioDevice> priority, IReadOnlyList<AudioDevice>? present)
    {
        if (present is null) return new("Audio output", StatusSeverity.NotApplicable, "Devices could not be listed");
        IReadOnlyList<AudioChoice> rows = AudioDeviceLists.Annotate(priority, present);
        AudioChoice? connected = rows.FirstOrDefault(row => row.Connected == true);
        if (connected is null) return new("Audio output", StatusSeverity.NotApplicable, "No listed device connected: output stays unchanged");
        return ReferenceEquals(connected, rows[0])
            ? new("Audio output", StatusSeverity.Ok, $"Play mode will use {connected.Device.Name}")
            : new("Audio output", StatusSeverity.NotApplicable, $"Play mode will use {connected.Device.Name} ({rows[0].Device.Name} not connected)");
    }

    private static StatusLine TvRemote(bool configured, HealthDetail? detail)
    {
        if (!configured) return new("TV remote", StatusSeverity.NotApplicable, "Not configured");
        if (detail is null || detail.Link != HomeAssistantLink.Connected) return new("TV remote", StatusSeverity.NotApplicable, "Unknown");
        if (detail.TvMissing) return new("TV remote", StatusSeverity.Problem, "Not found");
        return detail.TvState switch
        {
            null or "" => new("TV remote", StatusSeverity.Attention, "No state"),
            string state when state.Equals("unavailable", StringComparison.OrdinalIgnoreCase) => new("TV remote", StatusSeverity.Problem, "Unavailable"),
            string state when state.Equals("off", StringComparison.OrdinalIgnoreCase) || state.Equals("standby", StringComparison.OrdinalIgnoreCase) => new("TV remote", StatusSeverity.Ok, "Off"),
            string state when state.Equals("on", StringComparison.OrdinalIgnoreCase) => new("TV remote", StatusSeverity.Ok, "On"),
            string state => new("TV remote", StatusSeverity.Attention, char.ToUpperInvariant(state[0]) + state[1..]),
        };
    }

    // Not connected is normal while the TV is off, so it is never a problem.
    private static StatusLine PlayScreen(AppSettings settings, bool? connected) =>
        string.IsNullOrWhiteSpace(settings.Displays.TargetDisplayId) || settings.Displays.CalibrationRequired
            ? new("Play screen", StatusSeverity.Attention, "Not selected")
            : connected switch
            {
                true => new("Play screen", StatusSeverity.Ok, "Selected, connected"),
                false => new("Play screen", StatusSeverity.NotApplicable, "Selected, not connected"),
                null => new("Play screen", StatusSeverity.NotApplicable, "Selected"),
            };
}
