namespace SteamStation.Core.Configuration;

public interface ISettingsStore
{
    string? LastRecoveryMessage { get; }
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

public interface ISecretStore
{
    Task<bool> HasHomeAssistantTokenAsync(CancellationToken cancellationToken = default);
    Task<string?> GetHomeAssistantTokenAsync(CancellationToken cancellationToken = default);
    Task SetHomeAssistantTokenAsync(string token, CancellationToken cancellationToken = default);
    Task DeleteHomeAssistantTokenAsync(CancellationToken cancellationToken = default);
}

public sealed record SettingsValidationResult(IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static class SettingsValidator
{
    public static SettingsValidationResult Validate(AppSettings settings)
    {
        var errors = new List<string>();
        if (settings.General is null || settings.Displays is null || settings.Control is null || settings.Input is null || settings.Timings is null)
            return new(["Settings sections cannot be null."]);
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion) errors.Add("Unsupported settings schema version.");
        if (settings.General.EnterDebounceMilliseconds is < 0 or > 60000) errors.Add("Enter debounce must be between 0 and 60000 milliseconds.");
        if (settings.General.ExitDebounceMilliseconds is < 0 or > 60000) errors.Add("Exit debounce must be between 0 and 60000 milliseconds.");
        if (settings.Displays.MinimumWidth < 640 || settings.Displays.MinimumHeight < 480) errors.Add("Minimum display resolution is invalid.");
        if (settings.Displays.MinimumRefreshRate is < 24 or > 1000) errors.Add("Minimum refresh rate is invalid.");
        if (!string.IsNullOrWhiteSpace(settings.Control.BaseUrl) &&
            (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)))
            errors.Add("Control URL must be an absolute HTTP or HTTPS URL.");
        if (settings.Input.TclHdmiNumber is < 1 or > 8) errors.Add("TCL HDMI number must be between 1 and 8.");
        if (settings.Timings.ReadyConfirmations is < 1 or > 20) errors.Add("Ready confirmations must be between 1 and 20.");
        if (settings.Input.TclMenuStartDelayMilliseconds is < 0 or > 60000 || settings.Input.TclMenuOpenDelayMilliseconds is < 0 or > 60000) errors.Add("TCL menu delays must be between 0 and 60000 milliseconds.");
        if (settings.Input.TclMenuKeyDelaySeconds is < 0 or > 10) errors.Add("TCL key delay must be between 0 and 10 seconds.");
        int[] boundedSeconds = [settings.Timings.PowerCommandDelaySeconds, settings.Timings.ReadyTimeoutSeconds, settings.Timings.HdmiNegotiationSeconds, settings.Timings.TargetSettleSeconds, settings.Timings.InputSettleSeconds, settings.Timings.DesktopRestoreSeconds, settings.Timings.PowerOffInitialDelaySeconds, settings.Timings.PowerOffTimeoutSeconds, settings.Timings.PowerOffRetrySeconds, settings.Timings.PowerOffStableSeconds, settings.Timings.SteamStartupTimeoutSeconds];
        if (boundedSeconds.Any(value => value is < 0 or > 600)) errors.Add("Timing seconds must be between 0 and 600.");
        if (settings.Timings.ReadyTimeoutSeconds == 0 || settings.Timings.PowerOffTimeoutSeconds == 0 || settings.Timings.PowerOffRetrySeconds == 0 || settings.Timings.SteamStartupTimeoutSeconds == 0) errors.Add("Timeout and retry timings must be greater than zero.");
        if (settings.Timings.SteamMonitorPollMilliseconds is < 100 or > 60000) errors.Add("Steam polling must be between 100 and 60000 milliseconds.");
        if (settings.Timings.SteamExitConfirmations is < 1 or > 20) errors.Add("Steam exit confirmations must be between 1 and 20.");
        return new(errors);
    }
}
