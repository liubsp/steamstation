using SteamStation.Core.Automation;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class PlaySessionExitPolicyTests
{
    private static readonly TransitionResult SuccessfulPlay = new(true, StationMode.Target, TransitionStage.Completed, "Play mode ready.");

    [Fact]
    public void SuccessfulManualPlayArmsExitWatch()
    {
        Assert.True(PlaySessionExitPolicy.ShouldArm(fullAutomaticMonitoringEnabled: false, SuccessfulPlay));
    }

    [Fact]
    public void FullAutomaticMonitoringOwnsSuccessfulPlayExit()
    {
        Assert.False(PlaySessionExitPolicy.ShouldArm(fullAutomaticMonitoringEnabled: true, SuccessfulPlay));
    }

    [Fact]
    public void FailedManualPlayDoesNotArmExitWatch()
    {
        var failed = new TransitionResult(false, StationMode.Target, TransitionStage.Failed, "Play mode failed.");

        Assert.False(PlaySessionExitPolicy.ShouldArm(fullAutomaticMonitoringEnabled: false, failed));
    }
}
