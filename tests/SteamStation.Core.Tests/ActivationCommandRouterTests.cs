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

    [Theory]
    [InlineData("--startup", true, ApplicationCommand.OpenSettings, true)]
    [InlineData("--startup", false, ApplicationCommand.OpenSettings, false)]
    [InlineData("--STARTUP", false, ApplicationCommand.OpenSettings, false)]
    [InlineData("--tray --startup", false, ApplicationCommand.OpenSettings, true)]
    [InlineData("--tray", false, ApplicationCommand.OpenSettings, true)]
    [InlineData(null, true, ApplicationCommand.OpenSettings, false)]
    [InlineData(null, false, ApplicationCommand.OpenSettings, false)]
    [InlineData("--settings", true, ApplicationCommand.OpenSettings, false)]
    [InlineData("--settings", false, ApplicationCommand.OpenSettings, false)]
    [InlineData("--startup --tray --enter-tv", true, ApplicationCommand.EnterTarget, false)]
    [InlineData("--startup --tray --enter-tv", false, ApplicationCommand.EnterTarget, false)]
    [InlineData("--startup --tray --desktop", true, ApplicationCommand.ReturnToDesktop, false)]
    [InlineData("--startup --tray --desktop", false, ApplicationCommand.ReturnToDesktop, false)]
    [InlineData("--startup --tray --toggle-monitoring", true, ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--startup --tray --toggle-monitoring", false, ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--startup --tray --toggle-pause", true, ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--startup --tray --toggle-pause", false, ApplicationCommand.ToggleAutomaticMonitoring, false)]
    [InlineData("--startup --tray --diagnostics", true, ApplicationCommand.OpenDiagnostics, false)]
    [InlineData("--startup --tray --diagnostics", false, ApplicationCommand.OpenDiagnostics, false)]
    [InlineData("--startup --tray --exit", true, ApplicationCommand.Exit, false)]
    [InlineData("--startup --tray --exit", false, ApplicationCommand.Exit, false)]
    public void TrayPreferenceOnlyControlsSignInLaunches(string? arguments, bool preference, ApplicationCommand command, bool tray)
    {
        ActivationRequest request = ActivationCommandRouter.Route(arguments, preference);
        Assert.Equal(command, request.Command);
        Assert.Equal(tray, request.StartInTray);
    }
}
