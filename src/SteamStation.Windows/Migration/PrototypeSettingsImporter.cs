using System.Text.Json;
using SteamStation.Core.Configuration;

namespace SteamStation.Windows.Migration;

public sealed record PrototypeImportPreview(AppSettings Settings, string RedactedSummary);

public sealed class PrototypeSettingsImporter
{
    private static readonly HashSet<string> KnownKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "HaUrl", "HaAllowUntrustedCertificate", "TvPowerEntity", "TvStateEntity", "InputMethod", "TvSourceEntity",
        "TvSourceName", "TvRemoteEntity", "TvRemoteCommand", "TvInputScriptService", "TvTclHdmiNumber",
        "TvTclMenuStartDelayMilliseconds", "TvTclMenuOpenDelayMilliseconds", "TvTclMenuKeyDelaySeconds",
        "DesktopDisplayTopology", "TvDisplayTopology", "DisplayMappingConfirmed", "TvWidth", "TvHeight", "TvRefreshRate",
        "TvHdrEnabled", "TvPowerCommandDelaySeconds", "TvReadyTimeoutSeconds", "TvReadyConfirmations", "HdmiNegotiationSeconds",
        "TvSettleSeconds", "InputSettleSeconds", "DesktopRestoreSeconds", "TvPowerOffInitialDelaySeconds", "TvPowerOffTimeoutSeconds",
        "TvPowerOffRetrySeconds", "TvPowerOffStableSeconds", "SteamBigPictureStartupTimeoutSeconds", "SteamMonitorPollMilliseconds",
        "SteamBigPictureExitConfirmations"
    };

    public static async Task<PrototypeImportPreview> PreviewAsync(string selectedPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedPath);
        await using FileStream stream = File.OpenRead(selectedPath);
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The selected snapshot must contain a JSON object.");
        JsonElement root = document.RootElement;
        var unknown = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
            if (!KnownKeys.Contains(property.Name) && !IsSensitiveName(property.Name)) unknown[property.Name] = SanitizeUnknown(property.Value);

        var settings = new AppSettings
        {
            Displays = new DisplaySettings
            {
                ImportedDesktopTopologyHint = GetString(root, "DesktopDisplayTopology"),
                ImportedTargetTopologyHint = GetString(root, "TvDisplayTopology"),
                CalibrationRequired = true,
                MinimumWidth = GetInt(root, "TvWidth", 3840),
                MinimumHeight = GetInt(root, "TvHeight", 2160),
                MinimumRefreshRate = GetInt(root, "TvRefreshRate", 120),
                RequireHdrWhenAvailable = GetBool(root, "TvHdrEnabled", true),
            },
            Control = new ControlSettings
            {
                BaseUrl = GetString(root, "HaUrl") ?? string.Empty,
                AllowUntrustedCertificate = GetBool(root, "HaAllowUntrustedCertificate", false),
                PowerEntityId = GetString(root, "TvPowerEntity"),
                StateEntityId = GetString(root, "TvStateEntity"),
            },
            Input = new InputSettings
            {
                ProviderId = MapInputProvider(GetString(root, "InputMethod")),
                SourceEntityId = GetString(root, "TvSourceEntity"),
                SourceName = GetString(root, "TvSourceName"),
                RemoteEntityId = GetString(root, "TvRemoteEntity"),
                RemoteCommand = GetString(root, "TvRemoteCommand"),
                ScriptService = GetString(root, "TvInputScriptService"),
                TclHdmiNumber = GetInt(root, "TvTclHdmiNumber", 1),
                TclMenuStartDelayMilliseconds = GetInt(root, "TvTclMenuStartDelayMilliseconds", 900),
                TclMenuOpenDelayMilliseconds = GetInt(root, "TvTclMenuOpenDelayMilliseconds", 1200),
                TclMenuKeyDelaySeconds = GetDouble(root, "TvTclMenuKeyDelaySeconds", 0.18),
            },
            Timings = new TimingSettings
            {
                PowerCommandDelaySeconds = GetInt(root, "TvPowerCommandDelaySeconds", 3),
                ReadyTimeoutSeconds = GetInt(root, "TvReadyTimeoutSeconds", 30),
                ReadyConfirmations = GetInt(root, "TvReadyConfirmations", 2),
                HdmiNegotiationSeconds = GetInt(root, "HdmiNegotiationSeconds", 6),
                TargetSettleSeconds = GetInt(root, "TvSettleSeconds", 2),
                InputSettleSeconds = GetInt(root, "InputSettleSeconds", 2),
                DesktopRestoreSeconds = GetInt(root, "DesktopRestoreSeconds", 4),
                PowerOffInitialDelaySeconds = GetInt(root, "TvPowerOffInitialDelaySeconds", 8),
                PowerOffTimeoutSeconds = GetInt(root, "TvPowerOffTimeoutSeconds", 30),
                PowerOffRetrySeconds = GetInt(root, "TvPowerOffRetrySeconds", 5),
                PowerOffStableSeconds = GetInt(root, "TvPowerOffStableSeconds", 8),
                SteamStartupTimeoutSeconds = GetInt(root, "SteamBigPictureStartupTimeoutSeconds", 45),
                SteamMonitorPollMilliseconds = GetInt(root, "SteamMonitorPollMilliseconds", 1000),
                SteamExitConfirmations = GetInt(root, "SteamBigPictureExitConfirmations", 3),
            },
            UnknownImportedProperties = unknown,
        };
        SettingsValidationResult validation = SettingsValidator.Validate(settings);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        string summary = $"Provider: Home Assistant; input: {settings.Input.ProviderId}; display calibration required; {unknown.Count} unknown non-secret field(s) preserved.";
        return new(settings, summary);
    }

    private static JsonElement SanitizeUnknown(JsonElement value)
    {
        string redacted = Diagnostics.SensitiveDataRedactor.Redact(value.GetRawText());
        using JsonDocument sanitized = JsonDocument.Parse(redacted);
        return sanitized.RootElement.Clone();
    }
    private static bool IsSensitiveName(string name) => name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("password", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) || name.Contains("authorization", StringComparison.OrdinalIgnoreCase) || name.Contains("api_key", StringComparison.OrdinalIgnoreCase) || name.Contains("apikey", StringComparison.OrdinalIgnoreCase);
    private static string MapInputProvider(string? value) => value switch { "TclGoogleTvMenu" => "tcl-google-tv", "SelectSource" or "HomeAssistantSource" => "home-assistant-source", "HaScript" or "HomeAssistantScript" => "home-assistant-script", "RemoteCommand" or "GoogleTvRemote" => "google-tv-remote", _ => "none" };
    private static string? GetString(JsonElement root, string name) => root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int GetInt(JsonElement root, string name, int fallback) => root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int result) ? result : fallback;
    private static double GetDouble(JsonElement root, string name, double fallback) => root.TryGetProperty(name, out JsonElement value) && value.TryGetDouble(out double result) ? result : fallback;
    private static bool GetBool(JsonElement root, string name, bool fallback) => root.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
}
