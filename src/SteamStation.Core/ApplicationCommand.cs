namespace SteamStation.Core;

public enum ApplicationCommand
{
    OpenSettings,
    EnterTarget,
    ReturnToDesktop,
    ToggleAutomaticMonitoring,
    OpenDiagnostics,
    Exit,
}

public sealed record ActivationRequest(ApplicationCommand Command, bool StartInTray = false);
