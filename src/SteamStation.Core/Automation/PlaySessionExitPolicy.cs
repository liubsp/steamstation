namespace SteamStation.Core.Automation;

public static class PlaySessionExitPolicy
{
    public static bool ShouldArm(bool fullAutomaticMonitoringEnabled, TransitionResult playTransition) =>
        !fullAutomaticMonitoringEnabled &&
        playTransition is { Success: true, Mode: StationMode.Target, Superseded: false };
}
