using Xunit;
using SteamStation.Core;
using SteamStation.Core.Automation;

namespace SteamStation.Core.Tests;

public sealed class TrayStateControllerTests
{
    [Fact]
    public void TransitionSettlesIntoTheRequestedState()
    {
        var controller = new TrayStateController();
        controller.SetDetected(ApplicationVisualState.TargetActive);
        long transition = controller.BeginTransition();
        Assert.Equal(ApplicationVisualState.Transition, controller.Effective);
        Assert.Equal(ApplicationVisualState.Desktop, controller.CompleteTransition(transition, ApplicationVisualState.Desktop));
    }

    [Fact]
    public void HealthIssueShowsErrorAndRecoveryRestoresTheBaseState()
    {
        var controller = new TrayStateController();
        controller.SetDetected(ApplicationVisualState.TargetActive);
        controller.SetHealth(new HealthStatus(false, "Home Assistant is unreachable"));
        Assert.Equal(ApplicationVisualState.Error, controller.Effective);
        Assert.Equal("Home Assistant is unreachable", controller.HealthReason);

        controller.SetHealth(new HealthStatus(true));
        Assert.Equal(ApplicationVisualState.TargetActive, controller.Effective);
        Assert.Null(controller.HealthReason);
    }

    [Fact]
    public void TransitionShowsTransitionEvenWithHealthIssue()
    {
        var controller = new TrayStateController();
        controller.SetHealth(new HealthStatus(false, "x"));
        long transition = controller.BeginTransition();
        Assert.Equal(ApplicationVisualState.Transition, controller.Effective);
        Assert.Equal(ApplicationVisualState.Error, controller.CompleteTransition(transition, ApplicationVisualState.Desktop));
        controller.SetHealth(new HealthStatus(true));
        Assert.Equal(ApplicationVisualState.Desktop, controller.Effective);
    }

    [Fact]
    public void FailureKeepsItsReasonThroughHealthRecoveryAndDetectionUntilASuccessfulTransition()
    {
        var controller = new TrayStateController();
        Assert.Equal(ApplicationVisualState.Error, controller.FailTransition(controller.BeginTransition(), StationMode.Target, "Play mode failed: x."));
        Assert.Equal("Play mode failed: x.", controller.FailureReason);

        controller.SetHealth(new HealthStatus(false, "x"));
        controller.SetHealth(new HealthStatus(true));
        controller.SetDetected(ApplicationVisualState.TargetActive);
        Assert.Equal(ApplicationVisualState.Error, controller.Effective);

        Assert.Equal(ApplicationVisualState.TargetActive, controller.CompleteTransition(controller.BeginTransition(), ApplicationVisualState.TargetActive));
        Assert.Null(controller.FailureReason);
    }

    [Fact]
    public void AnOlderTransitionCannotEndOrFailANewerOne()
    {
        var controller = new TrayStateController();
        long older = controller.BeginTransition();
        long newer = controller.BeginTransition();

        Assert.Equal(ApplicationVisualState.Transition, controller.FailTransition(older, StationMode.Target, "old"));
        Assert.Equal(ApplicationVisualState.Transition, controller.CompleteTransition(older, ApplicationVisualState.Desktop));
        Assert.True(controller.IsTransitioning);
        Assert.Null(controller.FailureReason);

        Assert.Equal(ApplicationVisualState.Desktop, controller.CompleteTransition(newer, ApplicationVisualState.Desktop));
    }

    [Fact]
    public void DetectingSteamDuringATransitionDoesNotEndIt()
    {
        var controller = new TrayStateController();
        long transition = controller.BeginTransition();
        controller.SetDetected(ApplicationVisualState.Desktop);
        Assert.True(controller.IsTransitioning);
        Assert.True(controller.IsCurrent(transition));
    }

    [Fact]
    public void ResultsAreRememberedPerDirectionAndADesktopReturnDoesNotReplaceAFailedPlay()
    {
        var controller = new TrayStateController();
        controller.FailTransition(controller.BeginTransition(), StationMode.Target, "Play mode failed: x.");
        long back = controller.BeginTransition();
        controller.CompleteTransition(back, ApplicationVisualState.Desktop);
        Assert.Equal("Play mode failed: x.", controller.PlayOutcome?.Failure);
        Assert.NotNull(controller.DesktopOutcome);
        Assert.Null(controller.DesktopOutcome.Failure);
    }
}
