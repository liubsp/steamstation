using Xunit;
using SteamStation.Core;

namespace SteamStation.Core.Tests;

public sealed class TrayStateControllerTests
{
    [Fact]
    public void TogglePauseRestoresPriorStableState()
    {
        var controller = new TrayStateController();
        controller.Set(ApplicationVisualState.TargetActive);

        Assert.Equal(ApplicationVisualState.Paused, controller.TogglePause());
        Assert.Equal(ApplicationVisualState.TargetActive, controller.TogglePause());
    }

    [Fact]
    public void TransitionDoesNotReplaceLastStableState()
    {
        var controller = new TrayStateController();
        controller.Set(ApplicationVisualState.TargetActive);
        controller.Set(ApplicationVisualState.Transition);

        controller.TogglePause();
        Assert.Equal(ApplicationVisualState.TargetActive, controller.TogglePause());
    }
}
