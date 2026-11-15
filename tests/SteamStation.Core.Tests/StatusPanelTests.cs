using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class StatusPanelTests
{
    private static AppSettings Configured() => new()
    {
        Displays = new() { TargetDisplayId = "play", CalibrationRequired = false },
        Control = new() { BaseUrl = "https://ha.example.invalid" },
        Input = new() { RemoteEntityId = "remote.tv" },
    };

    private static HealthStatus Health(string? tvState, HomeAssistantLink link = HomeAssistantLink.Connected, bool missing = false) =>
        new(tvState is not "unavailable" && !missing && link == HomeAssistantLink.Connected, null, new HealthDetail(link, "remote.tv", tvState, missing));

    private static StatusLine Line(AppSettings settings, string name, HealthStatus? health = null, string? failure = null, string? success = null, bool? play = null) =>
        StatusPanel.Build(new(settings, health, failure, success, play)).Single(line => line.Name == name);

    [Theory]
    [InlineData("off", StatusSeverity.Ok, "Off")]
    [InlineData("standby", StatusSeverity.Ok, "Off")]
    [InlineData("on", StatusSeverity.Ok, "On")]
    [InlineData("unavailable", StatusSeverity.Problem, "Unavailable")]
    [InlineData("unknown", StatusSeverity.Attention, "Unknown")]
    public void TvRemoteShowsTheLiveHomeAssistantState(string state, StatusSeverity severity, string text) =>
        Assert.Equal(new StatusLine("TV remote", severity, text), Line(Configured(), "TV remote", Health(state)));

    [Fact]
    public void MissingTvRemoteIsAProblem() =>
        Assert.Equal(new StatusLine("TV remote", StatusSeverity.Problem, "Not found"), Line(Configured(), "TV remote", Health(null, missing: true)));

    [Theory]
    [InlineData(HomeAssistantLink.Connected, StatusSeverity.Ok, "Connected")]
    [InlineData(HomeAssistantLink.Unreachable, StatusSeverity.Problem, "Unreachable")]
    [InlineData(HomeAssistantLink.TokenRejected, StatusSeverity.Problem, "Token rejected")]
    public void HomeAssistantShowsTheLiveLink(HomeAssistantLink link, StatusSeverity severity, string text) =>
        Assert.Equal(new StatusLine("Home Assistant", severity, text), Line(Configured(), "Home Assistant", Health("off", link)));

    [Fact]
    public void WithoutAConnectionTheTvStateIsUnknownNotAProblem() =>
        Assert.Equal(new StatusLine("TV remote", StatusSeverity.NotApplicable, "Unknown"), Line(Configured(), "TV remote", Health(null, HomeAssistantLink.Unreachable)));

    [Fact]
    public void NothingIsClaimedBeforeAnyCheckOrWithoutSetup()
    {
        Assert.Equal(new StatusLine("Home Assistant", StatusSeverity.NotApplicable, "Not checked yet"), Line(Configured(), "Home Assistant"));
        Assert.Equal(new StatusLine("Home Assistant", StatusSeverity.NotApplicable, "Not configured"), Line(new AppSettings(), "Home Assistant"));
        Assert.Equal(new StatusLine("TV remote", StatusSeverity.NotApplicable, "Not configured"), Line(new AppSettings(), "TV remote"));
    }

    [Fact]
    public void PlayScreenNotConnectedIsNeverRed()
    {
        Assert.Equal(StatusSeverity.Ok, Line(Configured(), "Play screen", play: true).Severity);
        Assert.Equal(new StatusLine("Play screen", StatusSeverity.NotApplicable, "Selected, not connected"), Line(Configured(), "Play screen", play: false));
        Assert.Equal(new StatusLine("Play screen", StatusSeverity.Attention, "Not selected"), Line(new AppSettings(), "Play screen", play: false));
    }

    [Fact]
    public void LastSwitchShowsTheFailureUntilASuccessReplacesIt()
    {
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Problem, "Play mode failed: x."), Line(Configured(), "Last switch", failure: "Play mode failed: x.", success: "Desktop restored"));
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Ok, "Play mode ready"), Line(Configured(), "Last switch", success: "Play mode ready"));
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.NotApplicable, "No switch yet"), Line(Configured(), "Last switch"));
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private static StatusLine Persisted(string intent, string stage, bool completed, TimeSpan age, string? detail = null, string? summary = null, string? failure = null, string? success = null) =>
        StatusPanel.Build(new(Configured(), null, failure, success, null, new TransitionJournalEntry(Guid.NewGuid(), intent, stage, Now - age, completed, detail, summary), Now)).Single(line => line.Name == "Last switch");

    [Fact]
    public void LastSwitchFallsBackToTheJournalWithItsAge()
    {
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Ok, "Play mode ready, 12 min ago"), Persisted("Target", "Completed", true, TimeSpan.FromMinutes(12)));
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Ok, "Desktop restored, just now"), Persisted("Desktop", "Completed", true, TimeSpan.FromSeconds(5)));
        Assert.Equal("Desktop restored, 3 h ago", Persisted("Desktop", "Completed", true, TimeSpan.FromHours(3)).Text);
        Assert.Equal("Desktop restored, 2 d ago", Persisted("Desktop", "Completed", true, TimeSpan.FromDays(2)).Text);
    }

    [Fact]
    public void PersistedFailuresAreRedWithTheirReason()
    {
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Problem, "Play mode failed: the TV did not become ready. (4 min ago)"), Persisted("Target", "Failed", true, TimeSpan.FromMinutes(4), "raw", "Play mode failed: the TV did not become ready."));
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.Problem, "Return to desktop failed: boom (1 min ago)"), Persisted("Desktop", "Failed", true, TimeSpan.FromMinutes(1), "boom"));
    }

    [Fact]
    public void AnInFlightJournalEntryIsShownAsInterrupted() =>
        Assert.Equal(new StatusLine("Last switch", StatusSeverity.NotApplicable, "Interrupted: Play mode, 8 min ago"), Persisted("Target", "Starting", false, TimeSpan.FromMinutes(8)));

    [Fact]
    public void ALiveResultWinsOverTheJournal()
    {
        Assert.Equal("Play mode ready", Persisted("Desktop", "Failed", true, TimeSpan.FromMinutes(1), "x", success: "Play mode ready").Text);
        Assert.Equal("Play mode failed: y.", Persisted("Desktop", "Completed", true, TimeSpan.FromMinutes(1), failure: "Play mode failed: y.").Text);
    }

    [Fact]
    public void ASwitchInProgressIsReportedInsteadOfAStaleJournal() =>
        Assert.Equal("Switching now", StatusPanel.Build(new(Configured(), null, null, null, null, new TransitionJournalEntry(Guid.NewGuid(), "Desktop", "Completed", Now, true), Now, true)).Single(line => line.Name == "Last switch").Text);
}
