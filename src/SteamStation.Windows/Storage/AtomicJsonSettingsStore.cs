using System.Text.Json;
using SteamStation.Core.Configuration;

namespace SteamStation.Windows.Storage;

public sealed class AtomicJsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly LocalAppDataPaths _paths;

    public AtomicJsonSettingsStore(LocalAppDataPaths paths) => _paths = paths;

    public string? LastRecoveryMessage { get; private set; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastRecoveryMessage = null;
        if (!File.Exists(_paths.SettingsFile)) return new AppSettings();
        try
        {
            AppSettings settings;
            bool migrated;
            await using (FileStream stream = File.OpenRead(_paths.SettingsFile))
            using (JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                JsonElement root = document.RootElement;
                migrated = root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int parsedVersion) || parsedVersion != AppSettings.CurrentSchemaVersion;
                settings = SettingsDocumentMigrator.DeserializeAndMigrate(document, JsonOptions);
            }
            SettingsValidationResult validation = SettingsValidator.Validate(settings);
            if (!validation.IsValid) throw new JsonException(string.Join(" ", validation.Errors));
            if (migrated) await SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            return settings;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            string backup = _paths.SettingsFile + ".corrupt-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            File.Move(_paths.SettingsFile, backup, true);
            LastRecoveryMessage = $"Invalid settings were moved to {Path.GetFileName(backup)}.";
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        SettingsValidationResult validation = SettingsValidator.Validate(settings);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        string? directory = Path.GetDirectoryName(_paths.SettingsFile);
        Directory.CreateDirectory(directory!);
        string temporary = _paths.SettingsFile + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }
            File.Move(temporary, _paths.SettingsFile, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
