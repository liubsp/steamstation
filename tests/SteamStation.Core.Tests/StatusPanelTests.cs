using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;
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

    private static StatusLine Line(AppSettings settings, string name, HealthStatus? health = null, string? failure = null, string? success = null, bool? play = null, IReadOnlyList<AudioDevice>? audio = null) =>
        StatusPanel.Build(new(settings, health, failure, success, play, audio)).Single(line => line.Name == name);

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

    private static readonly AudioDevice Tv = new("tv", "TV speakers");
    private static readonly AudioDevice Desk = new("desk", "Desk speakers");

    private static AppSettings WithList() => Configured() with { Audio = new() { Priority = [Tv, Desk] } };

    [Fact]
    public void AudioLineIsOmittedWithoutAPriorityList() =>
        Assert.DoesNotContain(StatusPanel.Build(new(Configured(), null, null, null, null, [Desk])), line => line.Name == "Audio output");

    [Fact]
    public void AudioLineNamesTheTopDeviceWhenItIsConnected() =>
        Assert.Equal(new StatusLine("Audio output", StatusSeverity.Ok, "Play mode will use TV speakers"), Line(WithList(), "Audio output", audio: [Desk, Tv]));

    [Fact]
    public void AudioLineNamesTheFallbackAndNeverTurnsAmberOrRedForTheMissingTopDevice() =>
        Assert.Equal(new StatusLine("Audio output", StatusSeverity.NotApplicable, "Play mode will use Desk speakers (TV speakers not connected)"), Line(WithList(), "Audio output", audio: [Desk]));

    [Fact]
    public void AudioLineSaysTheOutputStaysUnchangedWhenNothingListedIsConnected()
    {
        Assert.Equal(new StatusLine("Audio output", StatusSeverity.NotApplicable, "No listed device connected: output stays unchanged"), Line(WithList(), "Audio output", audio: [new AudioDevice("other", "Headset")]));
        Assert.Equal(StatusSeverity.NotApplicable, Line(WithList(), "Audio output", audio: null).Severity);
    }
}
