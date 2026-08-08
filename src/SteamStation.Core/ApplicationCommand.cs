namespace SteamStation.Core;

public enum ApplicationCommand
{
    OpenSettings,
    EnterTarget,
    ReturnToDesktop,
    TogglePause,
    OpenDiagnostics,
    Exit,
}

public sealed record ActivationRequest(ApplicationCommand Command, bool StartInTray = false);
