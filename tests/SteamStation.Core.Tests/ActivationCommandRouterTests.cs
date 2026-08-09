using SteamStation.Core;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class ActivationCommandRouterTests
{
    [Theory]
    [InlineData(null, ApplicationCommand.OpenSettings, false)]
    [InlineData("--settings", ApplicationCommand.OpenSettings, false)]
    [InlineData("--tray", ApplicationCommand.OpenSettings, true)]
    [InlineData("--startup", ApplicationCommand.OpenSettings, true)]
    [InlineData("--enter-tv", ApplicationCommand.EnterTarget, false)]
    [InlineData("--desktop", ApplicationCommand.ReturnToDesktop, false)]
    [InlineData("--toggle-monitoring", ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--toggle-pause", ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--diagnostics", ApplicationCommand.OpenDiagnostics, false)]
    [InlineData("--exit", ApplicationCommand.Exit, false)]
    public void RoutesSupportedActivations(string? arguments, ApplicationCommand command, bool tray)
    {
        ActivationRequest request = ActivationCommandRouter.Route(arguments);
        Assert.Equal(command, request.Command);
        Assert.Equal(tray, request.StartInTray);
    }

    [Fact]
    public void ExitHasPriorityOverOtherArguments()
    {
        Assert.Equal(ApplicationCommand.Exit,
            ActivationCommandRouter.Route("--enter-tv --exit").Command);
    }
}
