using System.Text.Json;
using SteamStation.Core.Diagnostics;
using SteamStation.Windows.Storage;

namespace SteamStation.Windows.Diagnostics;

public sealed class TransitionJournalStore : ITransitionJournalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly LocalAppDataPaths _paths;

    public TransitionJournalStore(LocalAppDataPaths paths) => _paths = paths;

    public async Task<TransitionJournalEntry?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.JournalFile)) return null;
        await using FileStream stream = File.OpenRead(_paths.JournalFile);
        return await JsonSerializer.DeserializeAsync<TransitionJournalEntry>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(TransitionJournalEntry entry, CancellationToken cancellationToken = default)
    {
        string? directory = Path.GetDirectoryName(_paths.JournalFile);
        Directory.CreateDirectory(directory!);
        string temporary = _paths.JournalFile + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, entry with { RedactedDetail = SensitiveDataRedactor.Redact(entry.RedactedDetail) }, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }
            File.Move(temporary, _paths.JournalFile, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(_paths.JournalFile)) File.Delete(_paths.JournalFile);
        return Task.CompletedTask;
    }
}
