namespace SteamStation.Core.Diagnostics;

public sealed record TransitionJournalEntry(
    Guid OperationId,
    string Intent,
    string Stage,
    DateTimeOffset UpdatedAt,
    bool Completed,
    string? RedactedDetail = null,
    string? FailureSummary = null);

public interface ITransitionJournalStore
{
    Task<TransitionJournalEntry?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(TransitionJournalEntry entry, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IDiagnosticExporter
{
    Task<string> ExportAsync(CancellationToken cancellationToken = default);
}
