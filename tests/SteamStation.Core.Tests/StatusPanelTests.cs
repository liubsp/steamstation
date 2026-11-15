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

    private static StatusLine Line(AppSettings settings, string name, HealthStatus? health = null, bool? play = null) =>
        StatusPanel.Build(new(settings, health, null, null, play)).Single(line => line.Name == name);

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

    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private static TransitionJournalEntry Entry(string intent, bool ok, TimeSpan age, string? summary = null, bool completed = true, string? detail = null) =>
        new(Guid.NewGuid(), intent, ok || !completed ? "Completed" : "Failed", Now - age, completed, detail, summary);

    private static List<StatusLine> Directions(TransitionJournal? journal, DirectionOutcome? livePlay = null, DirectionOutcome? liveDesktop = null, bool transitioning = false) =>
        StatusPanel.Build(new(Configured(), null, livePlay, liveDesktop, null, journal, Now, transitioning)).Where(line => line.Name is "Play mode" or "Back to desktop").ToList();

    [Fact]
    public void NeverRunDirectionsAreGreyNotUsedYet() =>
        Assert.Equal(
            [new StatusLine("Play mode", StatusSeverity.NotApplicable, "Not used yet"), new StatusLine("Back to desktop", StatusSeverity.NotApplicable, "Not used yet")],
            Directions(null));

    [Fact]
    public void EachDirectionShowsItsOwnPersistedResultWithAge() =>
        Assert.Equal(
            [new StatusLine("Play mode", StatusSeverity.Ok, "Ready, 12 min ago"), new StatusLine("Back to desktop", StatusSeverity.Ok, "Restored, 3 h ago")],
            Directions(new(null, Entry("Target", true, TimeSpan.FromMinutes(12)), Entry("Desktop", true, TimeSpan.FromHours(3)))));

    [Fact]
    public void AFailedPlayStaysRedAfterASuccessfulDesktopReturn()
    {
        var lines = Directions(new(null, Entry("Target", false, TimeSpan.FromMinutes(30), "Play mode failed: the TV did not become ready."), Entry("Desktop", true, TimeSpan.FromMinutes(23))));
        Assert.Equal(new StatusLine("Play mode", StatusSeverity.Problem, "Play mode failed: the TV did not become ready. (30 min ago)"), lines[0]);
        Assert.Equal(new StatusLine("Back to desktop", StatusSeverity.Ok, "Restored, 23 min ago"), lines[1]);
    }

    [Fact]
    public void ADesktopReturnWithUnconfirmedTvIsAFailureAndRawDetailIsTheFallback()
    {
        Assert.Equal(new StatusLine("Back to desktop", StatusSeverity.Problem, "Desktop restored, but the TV could not be confirmed off: x. (just now)"), Directions(new(null, null, Entry("Desktop", false, TimeSpan.Zero, "Desktop restored, but the TV could not be confirmed off: x.")))[1]);
        Assert.Equal("Return to desktop failed: boom (1 min ago)", Directions(new(null, null, Entry("Desktop", false, TimeSpan.FromMinutes(1), detail: "boom")))[1].Text);
    }

    [Fact]
    public void LiveResultsWinPerDirection()
    {
        var lines = Directions(
            new(null, Entry("Target", false, TimeSpan.FromHours(1), "old failure"), Entry("Desktop", false, TimeSpan.FromHours(1), "old failure")),
            livePlay: new(null, Now - TimeSpan.FromMinutes(2)));
        Assert.Equal(new StatusLine("Play mode", StatusSeverity.Ok, "Ready, 2 min ago"), lines[0]);
        Assert.Equal(StatusSeverity.Problem, lines[1].Severity);
    }

    [Fact]
    public void AnUnfinishedRunShowsInterruptedUnlessItIsRunningNow()
    {
        var journal = new TransitionJournal(Entry("Target", true, TimeSpan.FromMinutes(8), completed: false), Entry("Target", false, TimeSpan.FromDays(1), "old"), null);
        Assert.Equal(new StatusLine("Play mode", StatusSeverity.NotApplicable, "Interrupted, 8 min ago"), Directions(journal)[0]);
        Assert.Equal("Not used yet", Directions(journal)[1].Text);
        Assert.Equal(StatusSeverity.Problem, Directions(journal, transitioning: true)[0].Severity);
    }

    [Fact]
    public void JournalKeepsTheLastFinishedEntryPerDirectionAndClearsItsOwnInFlight()
    {
        TransitionJournalEntry running = Entry("Target", true, TimeSpan.Zero, completed: false);
        TransitionJournalEntry failed = running with { Stage = "Failed", Completed = true, FailureSummary = "x" };
        TransitionJournalEntry desktop = Entry("Desktop", true, TimeSpan.Zero);
        TransitionJournal journal = new TransitionJournal().With(running).With(failed).With(desktop);
        Assert.Null(journal.InFlight);
        Assert.Equal(failed, journal.Target);
        Assert.Equal(desktop, journal.Desktop);
        Assert.Equal(running, journal.With(running).InFlight);
    }
}
