using SteamStation.Core.Automation;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class TransitionFailureTextTests
{
    private const string Raw = "Power-on remained in Home Assistant state 'unavailable' until the configured timeout.";

    [Fact]
    public void PowerOnTimeoutNamesTheStateHomeAssistantReported()
    {
        var result = new TransitionResult(false, StationMode.Target, TransitionStage.Failed, Raw, new TvPowerException(true, "unavailable", Raw));
        Assert.Equal("Play mode failed: the TV did not become ready (Home Assistant reports the TV as unavailable).", TransitionFailureText.Describe(StationMode.Target, result));
    }

    [Fact]
    public void UnverifiedShutdownSaysTheDesktopIsRestored()
    {
        var result = new TransitionResult(false, StationMode.Desktop, TransitionStage.Failed, Raw, new TvShutdownUnverifiedException("unavailable", Raw));
        Assert.Equal("Desktop restored, but the TV could not be confirmed off: Home Assistant reports the TV as unavailable.", TransitionFailureText.Describe(StationMode.Desktop, result));
    }

    [Fact]
    public void OtherFailuresKeepTheirMessageUnderTheModeName()
    {
        var target = new TransitionResult(false, StationMode.Target, TransitionStage.Failed, "Input selection failed");
        var desktop = new TransitionResult(false, StationMode.Desktop, TransitionStage.Failed, "Select a play screen before using Return to desktop.");
        Assert.Equal("Play mode failed: Input selection failed.", TransitionFailureText.Describe(StationMode.Target, target));
        Assert.Equal("Return to desktop failed: Select a play screen before using Return to desktop.", TransitionFailureText.Describe(StationMode.Desktop, desktop));
    }

    [Fact]
    public void InterruptedIsSupersededOnlyWhenTheCallerDidNotCancel()
    {
        Assert.True(TransitionResult.Interrupted(StationMode.Target, cancelledByCaller: false).Superseded);
        TransitionResult cancelled = TransitionResult.Interrupted(StationMode.Target, cancelledByCaller: true);
        Assert.False(cancelled.Superseded);
        Assert.False(cancelled.Success);
    }
}
