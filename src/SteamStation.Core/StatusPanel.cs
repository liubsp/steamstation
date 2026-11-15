using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;

namespace SteamStation.Core;

public enum StatusSeverity { Ok, Attention, Problem, NotApplicable }

public sealed record StatusLine(string Name, StatusSeverity Severity, string Text);

/// <summary>Everything the settings page status list shows; the play screen flag is null when it could not be read.</summary>
public sealed record StatusInputs(AppSettings Settings, HealthStatus? LatestHealth, string? SwitchFailure, string? LastSwitchSuccess, bool? PlayScreenConnected, TransitionJournalEntry? Journal = null, DateTimeOffset? Now = null, bool Transitioning = false);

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
            LastSwitch(input),
        };
        return lines;
    }

    // The live result of this run wins; after a restart the persisted journal entry stands in, with its age.
    private static StatusLine LastSwitch(StatusInputs input)
    {
        if (input.SwitchFailure is not null) return new("Last switch", StatusSeverity.Problem, input.SwitchFailure);
        if (input.LastSwitchSuccess is not null) return new("Last switch", StatusSeverity.Ok, input.LastSwitchSuccess);
        if (input.Transitioning) return new("Last switch", StatusSeverity.NotApplicable, "Switching now");
        if (input.Journal is not { } entry) return new("Last switch", StatusSeverity.NotApplicable, "No switch yet");

        bool toPlay = entry.Intent == nameof(Automation.StationMode.Target);
        string age = Age((input.Now ?? DateTimeOffset.UtcNow) - entry.UpdatedAt);
        if (!entry.Completed) return new("Last switch", StatusSeverity.NotApplicable, $"Interrupted: {(toPlay ? "Play mode" : "Return to desktop")}, {age}");
        if (entry.Stage == nameof(Automation.TransitionStage.Completed)) return new("Last switch", StatusSeverity.Ok, $"{(toPlay ? "Play mode ready" : "Desktop restored")}, {age}");
        string reason = entry.FailureSummary ?? $"{(toPlay ? "Play mode failed" : "Return to desktop failed")}: {entry.RedactedDetail}".TrimEnd(':', ' ');
        return new("Last switch", StatusSeverity.Problem, $"{reason} ({age})");
    }

    private static string Age(TimeSpan elapsed) => elapsed switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalMinutes: < 60 } => $"{(int)elapsed.TotalMinutes} min ago",
        { TotalHours: < 24 } => $"{(int)elapsed.TotalHours} h ago",
        _ => $"{(int)elapsed.TotalDays} d ago",
    };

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
