using SteamStation.Core.Configuration;

namespace SteamStation.Engine;

/// <summary>What has to be chosen and proven to work before SteamStation may switch on its own.</summary>
internal static class Setup
{
    public const string ControlProvider = "tcl-google-tv";

    public static IReadOnlyList<SetupStep> Steps(AppSettings settings, bool tokenStored)
    {
        bool remote = !string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) && !string.IsNullOrWhiteSpace(settings.Control.PowerEntityId) && settings.Input.ProviderId == ControlProvider;
        return
        [
            new(Step.Screen, !settings.Displays.CalibrationRequired && !string.IsNullOrWhiteSpace(settings.Displays.TargetDisplayId)),
            new(Step.Connection, !string.IsNullOrWhiteSpace(settings.Control.BaseUrl) && tokenStored && settings.Control.ConnectionVerified),
            new(Step.Remote, remote),
            new(Step.Power, remote && settings.Control.PowerVerified),
            new(Step.Input, remote && settings.Input.SelectionVerified),
        ];
    }

    public static bool IsReady(AppSettings settings, bool tokenStored) => Steps(settings, tokenStored).All(step => step.Done);
}
