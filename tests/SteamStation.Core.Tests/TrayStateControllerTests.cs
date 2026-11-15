using Xunit;
using SteamStation.Core;

namespace SteamStation.Core.Tests;

public sealed class TrayStateControllerTests
{
    [Fact]
    public void TracksLatestVisualState()
    {
        var controller = new TrayStateController();
        Assert.Equal(ApplicationVisualState.TargetActive, controller.Set(ApplicationVisualState.TargetActive));
        Assert.Equal(ApplicationVisualState.Transition, controller.Set(ApplicationVisualState.Transition));
        Assert.Equal(ApplicationVisualState.Desktop, controller.CompleteTransition(ApplicationVisualState.Desktop));
    }

    [Fact]
    public void HealthIssueShowsErrorAndRecoveryRestoresTheBaseState()
    {
        var controller = new TrayStateController();
        controller.Set(ApplicationVisualState.TargetActive);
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
        Assert.Equal(ApplicationVisualState.Transition, controller.Set(ApplicationVisualState.Transition));
        Assert.Equal(ApplicationVisualState.Error, controller.CompleteTransition(ApplicationVisualState.Desktop));
        controller.SetHealth(new HealthStatus(true));
        Assert.Equal(ApplicationVisualState.Desktop, controller.Effective);
    }

    [Fact]
    public void TransitionErrorSurvivesHealthRecoveryUntilASuccessfulTransition()
    {
        var controller = new TrayStateController();
        controller.Set(ApplicationVisualState.Desktop);
        controller.Set(ApplicationVisualState.Transition);
        Assert.Equal(ApplicationVisualState.Error, controller.Set(ApplicationVisualState.Error));

        controller.SetHealth(new HealthStatus(false, "x"));
        controller.SetHealth(new HealthStatus(true));
        Assert.Equal(ApplicationVisualState.Error, controller.Effective);

        controller.Set(ApplicationVisualState.TargetActive);
        Assert.Equal(ApplicationVisualState.Error, controller.Effective);

        controller.Set(ApplicationVisualState.Transition);
        Assert.Equal(ApplicationVisualState.TargetActive, controller.CompleteTransition(ApplicationVisualState.TargetActive));
    }
}
