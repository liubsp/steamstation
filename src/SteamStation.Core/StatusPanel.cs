using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;

namespace SteamStation.Core;

public enum StatusSeverity { Ok, Attention, Problem, NotApplicable }

public sealed record StatusLine(string Name, StatusSeverity Severity, string Text);

/// <summary>Everything the settings page status list shows; the play screen flag is null when it could not be read.</summary>
public sealed record StatusInputs(AppSettings Settings, HealthStatus? LatestHealth, DirectionOutcome? LivePlay, DirectionOutcome? LiveDesktop, bool? PlayScreenConnected, TransitionJournal? Journal = null, DateTimeOffset? Now = null, bool Transitioning = false);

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
            Direction("Play mode", nameof(Automation.StationMode.Target), "Ready", input.LivePlay, input),
            Direction("Back to desktop", nameof(Automation.StationMode.Desktop), "Restored", input.LiveDesktop, input),
        };
        return lines;
    }

    // Per direction: this run's result wins, then a run that never finished, then the persisted last result, so a failed Play stays after a later desktop return.
    private static StatusLine Direction(string name, string intent, string success, DirectionOutcome? live, StatusInputs input)
    {
        DateTimeOffset now = input.Now ?? DateTimeOffset.UtcNow;
        if (live is not null) return Render(name, success, live.Failure, now - live.At);
        TransitionJournalEntry? last = input.Journal?.Last(intent);
        if (!input.Transitioning && input.Journal?.InFlight is { } running && running.Intent == intent && (last is null || running.UpdatedAt > last.UpdatedAt))
            return new(name, StatusSeverity.NotApplicable, $"Interrupted, {Age(now - running.UpdatedAt)}");
        if (last is null) return new(name, StatusSeverity.NotApplicable, "Not used yet");
        bool toPlay = intent == nameof(Automation.StationMode.Target);
        bool ok = last.Stage == nameof(Automation.TransitionStage.Completed);
        string? failure = ok ? null : last.FailureSummary ?? $"{(toPlay ? "Play mode failed" : "Return to desktop failed")}: {last.RedactedDetail}".TrimEnd(':', ' ');
        return Render(name, success, failure, now - last.UpdatedAt);
    }

    private static StatusLine Render(string name, string success, string? failure, TimeSpan elapsed) =>
        failure is null ? new(name, StatusSeverity.Ok, $"{success}, {Age(elapsed)}") : new(name, StatusSeverity.Problem, $"{failure} ({Age(elapsed)})");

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
