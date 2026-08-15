using System.IO.Compression;
using System.Text.Json;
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
