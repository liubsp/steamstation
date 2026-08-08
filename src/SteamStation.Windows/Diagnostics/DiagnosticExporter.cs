using System.IO.Compression;
using System.Text;
using SteamStation.Core.Diagnostics;
using SteamStation.Windows.Storage;

namespace SteamStation.Windows.Diagnostics;

public sealed class DiagnosticExporter : IDiagnosticExporter
{
    private readonly LocalAppDataPaths _paths;

    public DiagnosticExporter(LocalAppDataPaths paths) => _paths = paths;

    public async Task<string> ExportAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_paths.DiagnosticExportsDirectory);
        string destination = Path.Combine(_paths.DiagnosticExportsDirectory, $"SteamStation-diagnostics-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.zip");
        await using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        await AddFileAsync(archive, _paths.SettingsFile, "settings.json", cancellationToken).ConfigureAwait(false);
        await AddFileAsync(archive, _paths.JournalFile, "last-operation.json", cancellationToken).ConfigureAwait(false);
        if (Directory.Exists(_paths.LogsDirectory))
            foreach (string log in Directory.EnumerateFiles(_paths.LogsDirectory, "*.jsonl"))
                await AddFileAsync(archive, log, "logs/" + Path.GetFileName(log), cancellationToken).ConfigureAwait(false);
        ZipArchiveEntry summary = archive.CreateEntry("system.txt", CompressionLevel.Optimal);
        await using StreamWriter writer = new(summary.Open(), new UTF8Encoding(false));
        await writer.WriteAsync($"SteamStation diagnostics{Environment.NewLine}OS: {Environment.OSVersion.VersionString}{Environment.NewLine}Process: x64{Environment.NewLine}".AsMemory(), cancellationToken).ConfigureAwait(false);
        return destination;
    }

    private static async Task AddFileAsync(ZipArchive archive, string source, string name, CancellationToken cancellationToken)
    {
        if (!File.Exists(source)) return;
        string content = SensitiveDataRedactor.Redact(await File.ReadAllTextAsync(source, cancellationToken).ConfigureAwait(false));
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        await using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
