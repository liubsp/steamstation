using System.Text.Json;
using System.Text.Json.Serialization;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;

namespace SteamStation.Core.Configuration;

public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 7;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public GeneralSettings General { get; init; } = new();
    public DisplaySettings Displays { get; init; } = new();
    public ControlSettings Control { get; init; } = new();
    public InputSettings Input { get; init; } = new();
    public AudioSettings Audio { get; init; } = new();
    public TimingSettings Timings { get; init; } = new();
    public Dictionary<string, JsonElement> UnknownImportedProperties { get; init; } = new(StringComparer.Ordinal);
    [JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; } = new(StringComparer.Ordinal);
}

public sealed record GeneralSettings
{
    public bool MonitorSteamAutomatically { get; init; }
    public bool StartAutomaticallyWhenSignedIn { get; init; }
    public bool StartMinimizedToTray { get; init; } = true;
    public bool ShowNotifications { get; init; } = true;
    public bool SetupCompleted { get; init; }
}

public sealed record DisplaySettings
{
    public string? DesktopDisplayId { get; init; }
    public string? TargetDisplayId { get; init; }
    public string? ImportedDesktopTopologyHint { get; init; }
    public string? ImportedTargetTopologyHint { get; init; }
    public bool CalibrationRequired { get; init; } = true;
    public bool PinsInitialized { get; init; }
    public int? PinnedWidth { get; init; }
    public int? PinnedHeight { get; init; }
    public int? PinnedRefreshRate { get; init; }
    public bool? PinnedHdr { get; init; }
    public IReadOnlyList<DisplayQuality> KnownModes { get; init; } = [];
    public bool KnownHdrSupported { get; init; }
}

public sealed record AudioSettings
{
    public IReadOnlyList<AudioDevice> Priority { get; init; } = [];
    public IReadOnlyList<AudioDevice> Known { get; init; } = [];
    public string? PendingRestoreDeviceId { get; init; }
}

public sealed record ControlSettings
{
    public string ProviderId { get; init; } = "home-assistant";
    public string BaseUrl { get; init; } = string.Empty;
    public bool AllowUntrustedCertificate { get; init; }
    public bool ConnectionVerified { get; init; }
    public bool PowerVerified { get; init; }
    public string? PowerEntityId { get; init; }
    public string? StateEntityId { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; } = new(StringComparer.Ordinal);
}

public sealed record InputSettings
{
    public string ProviderId { get; init; } = "none";
    public string? SourceEntityId { get; init; }
    public string? SourceName { get; init; }
    public string? RemoteEntityId { get; init; }
    public string? RemoteEntityName { get; init; }
    public bool SelectionVerified { get; init; }
    public string? RemoteCommand { get; init; }
    public string? ScriptService { get; init; }
    public int TclHdmiNumber { get; init; } = 1;
    public int TclMenuStartDelayMilliseconds { get; init; } = 2000;
    public int TclMenuOpenDelayMilliseconds { get; init; } = 2000;
    public double TclMenuKeyDelaySeconds { get; init; } = 0.18;
    [JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; } = new(StringComparer.Ordinal);
}

public sealed record TimingSettings
{
    public int PowerCommandDelaySeconds { get; init; } = 3;
    public int ReadyTimeoutSeconds { get; init; } = 30;
    public int ReadyConfirmations { get; init; } = 2;
    public int HdmiNegotiationSeconds { get; init; } = 6;
    public int TargetSettleSeconds { get; init; } = 2;
    public int InputSettleSeconds { get; init; } = 2;
    public int DesktopRestoreSeconds { get; init; } = 4;
    public int PowerOffInitialDelaySeconds { get; init; } = 8;
    public int PowerOffTimeoutSeconds { get; init; } = 30;
    public int PowerOffRetrySeconds { get; init; } = 5;
    public int PowerOffStableSeconds { get; init; } = 8;
    public int SteamStartupTimeoutSeconds { get; init; } = 45;
    public int SteamMonitorPollMilliseconds { get; init; } = 1000;
    public int SteamExitConfirmations { get; init; } = 3;
}
