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
        Assert.Equal(ApplicationVisualState.Desktop, controller.Set(ApplicationVisualState.Desktop));
    }
}
