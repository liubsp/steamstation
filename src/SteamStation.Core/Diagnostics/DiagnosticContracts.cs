namespace SteamStation.Core.Diagnostics;

public sealed record TransitionJournalEntry(
    Guid OperationId,
    string Intent,
    string Stage,
    DateTimeOffset UpdatedAt,
    bool Completed,
    string? RedactedDetail = null,
    string? FailureSummary = null);

/// <summary>The run in flight plus the last finished entry per direction, so a failed Play result survives a later desktop return.</summary>
public sealed record TransitionJournal(TransitionJournalEntry? InFlight = null, TransitionJournalEntry? Target = null, TransitionJournalEntry? Desktop = null)
{
    public TransitionJournalEntry? Last(string intent) => intent == nameof(Automation.StationMode.Target) ? Target : Desktop;

    public TransitionJournal With(TransitionJournalEntry entry)
    {
        if (!entry.Completed) return this with { InFlight = entry };
        TransitionJournal next = this with { InFlight = InFlight?.OperationId == entry.OperationId ? null : InFlight };
        return entry.Intent == nameof(Automation.StationMode.Target) ? next with { Target = entry } : next with { Desktop = entry };
    }
}

public interface ITransitionJournalStore
{
    Task<TransitionJournal> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(TransitionJournalEntry entry, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IDiagnosticExporter
{
    Task<string> ExportAsync(CancellationToken cancellationToken = default);
}
