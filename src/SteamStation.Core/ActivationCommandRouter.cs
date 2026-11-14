namespace SteamStation.Core;

public sealed class ActivationCommandRouter
{
    public static ActivationRequest Route(string? arguments, bool startMinimizedToTray = true)
    {
        string[] values = (arguments ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (values.Contains("--exit", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.Exit);
        if (values.Contains("--enter-tv", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.EnterTarget);
        if (values.Contains("--desktop", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.ReturnToDesktop);
        if (values.Contains("--toggle-monitoring", StringComparer.OrdinalIgnoreCase) ||
            values.Contains("--toggle-pause", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.ToggleAutomaticMonitoring);
        if (values.Contains("--diagnostics", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.OpenDiagnostics);
        if (values.Contains("--tray", StringComparer.OrdinalIgnoreCase) ||
            startMinimizedToTray && values.Contains("--startup", StringComparer.OrdinalIgnoreCase))
            return new(ApplicationCommand.OpenSettings, StartInTray: true);

        return new(ApplicationCommand.OpenSettings);
    }
}
