using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Migration;
using SteamStation.Windows.Storage;
using Xunit;

namespace SteamStation.Windows.Tests;

public sealed class StorageAndDiagnosticsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SteamStation.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SettingsRoundTripUsesAtomicJson()
    {
        var paths = new LocalAppDataPaths(_root);
        var store = new AtomicJsonSettingsStore(paths);
        var expected = new AppSettings { General = new GeneralSettings { MonitorSteamAutomatically = true } };
        await store.SaveAsync(expected);
        AppSettings actual = await store.LoadAsync();
        Assert.True(actual.General.MonitorSteamAutomatically);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CorruptSettingsAreBackedUpAndDefaultsReturned()
    {
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, "{broken");
        var store = new AtomicJsonSettingsStore(paths);
        AppSettings settings = await store.LoadAsync();
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.NotNull(store.LastRecoveryMessage);
        Assert.Single(Directory.GetFiles(_root, "settings.json.corrupt-*"));
    }

    [Fact]
    public async Task VersionFiveSetupMigratesWithoutLosingConfiguration()
    {
        const string configured = """
            {
              "schemaVersion": 5,
              "general": { "monitorSteamAutomatically": true, "startAutomaticallyWhenSignedIn": true, "showNotifications": false, "setupCompleted": true },
              "displays": { "desktopDisplayId": "desktop-screen", "targetDisplayId": "play-screen", "importedDesktopTopologyHint": "desktop-layout", "importedTargetTopologyHint": "play-layout", "calibrationRequired": false, "pinsInitialized": true, "pinnedWidth": 3840, "pinnedHeight": 2160, "pinnedRefreshRate": 120, "pinnedHdr": true },
              "control": { "providerId": "home-assistant", "baseUrl": "https://example.invalid", "allowUntrustedCertificate": true, "connectionVerified": true, "powerVerified": true, "powerEntityId": "remote.play_screen", "stateEntityId": "media_player.play_screen", "futureControl": { "enabled": true } },
              "input": { "providerId": "tcl-google-tv", "sourceEntityId": "media_player.play_screen", "sourceName": "HDMI 2", "remoteEntityId": "remote.play_screen", "remoteEntityName": "Play screen", "selectionVerified": true, "remoteCommand": "HDMI2", "scriptService": "script.play_input", "tclHdmiNumber": 2, "tclMenuStartDelayMilliseconds": 2300, "tclMenuOpenDelayMilliseconds": 2400, "tclMenuKeyDelaySeconds": 0.25, "futureInput": [1, 2] },
              "timings": { "powerCommandDelaySeconds": 4, "readyTimeoutSeconds": 40, "readyConfirmations": 3, "hdmiNegotiationSeconds": 7, "targetSettleSeconds": 3, "inputSettleSeconds": 4, "desktopRestoreSeconds": 5, "powerOffInitialDelaySeconds": 9, "powerOffTimeoutSeconds": 40, "powerOffRetrySeconds": 6, "powerOffStableSeconds": 9, "steamStartupTimeoutSeconds": 50, "steamMonitorPollMilliseconds": 1500, "steamExitConfirmations": 4 },
              "unknownImportedProperties": { "customOption": { "value": 42 } },
              "futureSection": { "enabled": false }
            }
            """;
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, configured);
        var store = new AtomicJsonSettingsStore(paths);

        AppSettings settings = await store.LoadAsync();

        Assert.Null(store.LastRecoveryMessage);
        JsonNode expected = JsonNode.Parse(configured)!;
        expected["schemaVersion"] = AppSettings.CurrentSchemaVersion;
        expected["general"]!["startMinimizedToTray"] = true;
        AddVersionSevenDefaults(expected);
        JsonNode actual = JsonNode.Parse(await File.ReadAllTextAsync(paths.SettingsFile))!;
        Assert.True(JsonNode.DeepEquals(expected, actual), "Migration must add only the new defaults and advance the schema.");
        await store.SaveAsync(settings);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await File.ReadAllTextAsync(paths.SettingsFile))));

        settings = settings with { General = settings.General with { StartMinimizedToTray = false } };
        await store.SaveAsync(settings);
        AppSettings reloaded = await new AtomicJsonSettingsStore(paths).LoadAsync();
        Assert.False(reloaded.General.StartMinimizedToTray);
        expected["general"]!["startMinimizedToTray"] = false;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await File.ReadAllTextAsync(paths.SettingsFile))));
    }

    [Fact]
    public async Task VersionSixSettingsMigrateKeepingEverySectionAndAddEmptyAudioAndSnapshot()
    {
        const string configured = """
            {
              "schemaVersion": 6,
              "general": { "monitorSteamAutomatically": true, "startAutomaticallyWhenSignedIn": true, "startMinimizedToTray": false, "showNotifications": false, "setupCompleted": true },
              "displays": { "desktopDisplayId": "desktop-screen", "targetDisplayId": "play-screen", "importedDesktopTopologyHint": "desktop-layout", "importedTargetTopologyHint": "play-layout", "calibrationRequired": false, "pinsInitialized": true, "pinnedWidth": 3840, "pinnedHeight": 2160, "pinnedRefreshRate": 120, "pinnedHdr": true },
              "control": { "providerId": "home-assistant", "baseUrl": "https://example.invalid", "allowUntrustedCertificate": true, "connectionVerified": true, "powerVerified": true, "powerEntityId": "remote.play_screen", "stateEntityId": "media_player.play_screen", "futureControl": { "enabled": true } },
              "input": { "providerId": "tcl-google-tv", "sourceEntityId": "media_player.play_screen", "sourceName": "HDMI 2", "remoteEntityId": "remote.play_screen", "remoteEntityName": "Play screen", "selectionVerified": true, "remoteCommand": "HDMI2", "scriptService": "script.play_input", "tclHdmiNumber": 2, "tclMenuStartDelayMilliseconds": 2300, "tclMenuOpenDelayMilliseconds": 2400, "tclMenuKeyDelaySeconds": 0.25, "futureInput": [1, 2] },
              "timings": { "powerCommandDelaySeconds": 4, "readyTimeoutSeconds": 40, "readyConfirmations": 3, "hdmiNegotiationSeconds": 7, "targetSettleSeconds": 3, "inputSettleSeconds": 4, "desktopRestoreSeconds": 5, "powerOffInitialDelaySeconds": 9, "powerOffTimeoutSeconds": 40, "powerOffRetrySeconds": 6, "powerOffStableSeconds": 9, "steamStartupTimeoutSeconds": 50, "steamMonitorPollMilliseconds": 1500, "steamExitConfirmations": 4 },
              "unknownImportedProperties": { "customOption": { "value": 42 } },
              "futureSection": { "enabled": false }
            }
            """;
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, configured);

        AppSettings settings = await new AtomicJsonSettingsStore(paths).LoadAsync();

        Assert.Empty(settings.Audio.Priority);
        Assert.Empty(settings.Audio.Known);
        Assert.Null(settings.Audio.PendingRestoreDeviceId);
        Assert.Empty(settings.Displays.KnownModes);
        Assert.False(settings.Displays.KnownHdrSupported);
        JsonNode expected = JsonNode.Parse(configured)!;
        expected["schemaVersion"] = AppSettings.CurrentSchemaVersion;
        AddVersionSevenDefaults(expected);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await File.ReadAllTextAsync(paths.SettingsFile))), "Migration must change nothing but the schema and the new empty defaults.");
    }

    [Fact]
    public async Task AudioAndDisplaySnapshotSettingsRoundTrip()
    {
        var store = new AtomicJsonSettingsStore(new LocalAppDataPaths(_root));
        var expected = new AppSettings
        {
            Audio = new AudioSettings
            {
                Priority = [new AudioDevice("device-a", "Alpha"), new AudioDevice("device-b", "Beta")],
                Known = [new AudioDevice("device-c", "Gamma")],
                PendingRestoreDeviceId = "device-c",
            },
            Displays = new DisplaySettings
            {
                KnownModes = [new DisplayQuality(3840, 2160, 120, true), new DisplayQuality(1920, 1080, 60, false)],
                KnownHdrSupported = true,
            },
        };
        await store.SaveAsync(expected);
        AppSettings actual = await new AtomicJsonSettingsStore(new LocalAppDataPaths(_root)).LoadAsync();
        Assert.Equal(expected.Audio.Priority, actual.Audio.Priority);
        Assert.Equal(expected.Audio.Known, actual.Audio.Known);
        Assert.Equal("device-c", actual.Audio.PendingRestoreDeviceId);
        Assert.Equal(expected.Displays.KnownModes, actual.Displays.KnownModes);
        Assert.True(actual.Displays.KnownHdrSupported);
    }

    [Fact]
    public async Task SettingsFromNewerVersionAreStillRefused()
    {
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, $"{{\"schemaVersion\":{AppSettings.CurrentSchemaVersion + 1}}}");
        var store = new AtomicJsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.NotNull(store.LastRecoveryMessage);
        Assert.Single(Directory.GetFiles(_root, "settings.json.corrupt-*"));
    }

    private static void AddVersionSevenDefaults(JsonNode document)
    {
        document["displays"]!["knownModes"] = new JsonArray();
        document["displays"]!["knownHdrSupported"] = false;
        document["audio"] = new JsonObject { ["priority"] = new JsonArray(), ["known"] = new JsonArray(), ["pendingRestoreDeviceId"] = null };
    }

    [Fact]
    public async Task LegacySettingsAreMigratedAndUnknownConfigurationIsPreserved()
    {
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, "{\"monitorSteamAutomatically\":true,\"futureSection\":{\"enabled\":false}}");
        var store = new AtomicJsonSettingsStore(paths);
        AppSettings settings = await store.LoadAsync();
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.True(settings.General.MonitorSteamAutomatically);
        Assert.True(settings.ExtensionData.ContainsKey("futureSection"));
        await store.SaveAsync(settings);
        string migratedDocument = await File.ReadAllTextAsync(paths.SettingsFile);
        Assert.Contains($"\"schemaVersion\": {AppSettings.CurrentSchemaVersion}", migratedDocument, StringComparison.Ordinal);
        Assert.Contains("futureSection", migratedDocument, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task OlderSettingsNormalizeTclOverlayDelayToProvenTiming(int schemaVersion)
    {
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, $"{{\"schemaVersion\":{schemaVersion},\"input\":{{\"tclMenuOpenDelayMilliseconds\":1700}}}}");
        AppSettings settings = await new AtomicJsonSettingsStore(paths).LoadAsync();
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(2000, settings.Input.TclMenuStartDelayMilliseconds);
        Assert.Equal(2000, settings.Input.TclMenuOpenDelayMilliseconds);
    }

    [Fact]
    public async Task DpapiTokenCanBeReplacedAndDeletedWithoutPlaintextStorage()
    {
        var paths = new LocalAppDataPaths(_root);
        var store = new DpapiSecretStore(paths);
        await store.SetHomeAssistantTokenAsync("first-secret");
        Assert.DoesNotContain("first-secret", Convert.ToBase64String(await File.ReadAllBytesAsync(paths.HomeAssistantTokenFile)), StringComparison.Ordinal);
        await store.SetHomeAssistantTokenAsync("replacement-secret");
        Assert.True(await store.HasHomeAssistantTokenAsync());
        Assert.Equal("replacement-secret", await store.GetHomeAssistantTokenAsync());
        await store.DeleteHomeAssistantTokenAsync();
        Assert.False(await store.HasHomeAssistantTokenAsync());
        Assert.Null(await store.GetHomeAssistantTokenAsync());
    }

    [Fact]
    public async Task SettingsRejectCredentialsEmbeddedInUrl()
    {
        var paths = new LocalAppDataPaths(_root);
        var store = new AtomicJsonSettingsStore(paths);
        var settings = new AppSettings { Control = new ControlSettings { BaseUrl = "https://user:password@example.invalid" } };
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(settings));
    }
    [Fact]
    public void RedactorRemovesHeadersJsonSecretsAndUriCredentials()
    {
        string input = "Authorization: Bearer abc123 {\"CustomToken\":\"secret\",\"client_secret\":\"client-value\"} https://user:pass@example.invalid/path?access_token=query-secret";
        string output = SensitiveDataRedactor.Redact(input);
        Assert.DoesNotContain("abc123", output, StringComparison.Ordinal);
        Assert.DoesNotContain(":\"secret\"", output, StringComparison.Ordinal);
        Assert.DoesNotContain("user:pass", output, StringComparison.Ordinal);
        Assert.DoesNotContain("client-value", output, StringComparison.Ordinal);
        Assert.DoesNotContain("query-secret", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://example.invalid/?client_secret=alpha", "alpha")]
    [InlineData("https://example.invalid/?authorization=bravo", "bravo")]
    [InlineData("https://example.invalid/?CustomToken=charlie", "charlie")]
    public void QuerySecretValuesAreRedacted(string url, string secret)
    {
        Assert.DoesNotContain(secret, SensitiveDataRedactor.Redact(url), StringComparison.Ordinal);
    }
    [Fact]
    public void RollingLoggerRedactsAndRotates()
    {
        var paths = new LocalAppDataPaths(_root);
        var logger = new RollingJsonLineLogger(paths, maximumBytes: 32, maximumFiles: 3);
        logger.Info("Connection", "Bearer top-secret");
        logger.Info("Connection", "second line");
        string combined = string.Join("", Directory.GetFiles(paths.LogsDirectory).Select(File.ReadAllText));
        Assert.DoesNotContain("top-secret", combined, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", combined, StringComparison.Ordinal);
        Assert.InRange(Directory.GetFiles(paths.LogsDirectory).Length, 1, 3);
    }

    [Fact]
    public async Task JournalAndDiagnosticExportRemainRedacted()
    {
        var paths = new LocalAppDataPaths(_root);
        var journal = new TransitionJournalStore(paths);
        await journal.SaveAsync(new TransitionJournalEntry(Guid.NewGuid(), "enter", "started", DateTimeOffset.UtcNow, false, "Bearer journal-secret"));
        Assert.Equal("enter", (await journal.LoadAsync()).InFlight?.Intent);
        Directory.CreateDirectory(paths.LogsDirectory);
        await File.WriteAllTextAsync(Path.Combine(paths.LogsDirectory, "app.jsonl"), "{\"password\":\"log-secret\"}");
        await File.WriteAllTextAsync(paths.SettingsFile, JsonSerializer.Serialize(new AppSettings()));
        string archivePath = await new DiagnosticExporter(paths).ExportAsync();
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        string contents = string.Join("", archive.Entries.Select(entry => { using var reader = new StreamReader(entry.Open()); return reader.ReadToEnd(); }));
        Assert.DoesNotContain("journal-secret", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("log-secret", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("home-assistant-token.dpapi", contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrototypeImportUsesDefaultsPreservesUnknownAndRequiresCalibration()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "current-import-source.json");
        PrototypeImportPreview preview = await PrototypeSettingsImporter.PreviewAsync(fixture);
        Assert.Equal("tcl-google-tv", preview.Settings.Input.ProviderId);
        Assert.Equal(2000, preview.Settings.Input.TclMenuOpenDelayMilliseconds);
        Assert.Equal(8, preview.Settings.Timings.PowerOffInitialDelaySeconds);
        Assert.Equal(8, preview.Settings.Timings.PowerOffStableSeconds);
        Assert.True(preview.Settings.Displays.CalibrationRequired);
        Assert.DoesNotContain("ha.invalid.example", preview.RedactedSummary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SelectSource", "home-assistant-source")]
    [InlineData("RemoteCommand", "google-tv-remote")]
    [InlineData("HaScript", "home-assistant-script")]
    [InlineData("TclGoogleTvMenu", "tcl-google-tv")]
    [InlineData("None", "none")]
    public async Task PrototypeImportMapsActualInputMethods(string method, string expected)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, method + ".json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { InputMethod = method }));
        PrototypeImportPreview preview = await PrototypeSettingsImporter.PreviewAsync(path);
        Assert.Equal(expected, preview.Settings.Input.ProviderId);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":\"bad\"}")]
    public async Task StructurallyCorruptSettingsAreRecovered(string content)
    {
        var paths = new LocalAppDataPaths(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.SettingsFile, content);
        AppSettings settings = await new AtomicJsonSettingsStore(paths).LoadAsync();
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Single(Directory.GetFiles(_root, "settings.json.corrupt-*"));
    }

    [Fact]
    public async Task InvalidTimingSettingsAreRejected()
    {
        var paths = new LocalAppDataPaths(_root);
        var settings = new AppSettings { Timings = new TimingSettings { SteamMonitorPollMilliseconds = 0 } };
        await Assert.ThrowsAsync<InvalidDataException>(() => new AtomicJsonSettingsStore(paths).SaveAsync(settings));
    }
    [Fact]
    public async Task PrototypeImportDropsUnknownSecretFields()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "snapshot.json");
        await File.WriteAllTextAsync(path, "{\"HaUrl\":\"https://example.invalid\",\"CustomValue\":{\"token\":\"nested-secret\",\"value\":42},\"CustomToken\":\"secret\"}");
        PrototypeImportPreview preview = await PrototypeSettingsImporter.PreviewAsync(path);
        Assert.True(preview.Settings.UnknownImportedProperties.ContainsKey("CustomValue"));
        Assert.False(preview.Settings.UnknownImportedProperties.ContainsKey("CustomToken"));
        Assert.DoesNotContain("nested-secret", preview.Settings.UnknownImportedProperties["CustomValue"].GetRawText(), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
