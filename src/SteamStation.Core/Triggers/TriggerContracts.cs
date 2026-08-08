namespace SteamStation.Core.Triggers;

public enum TriggerStableState { Inactive, Active }
public sealed record TriggerObservation(bool IsActive, DateTimeOffset ObservedAt, string Evidence);
public sealed record TriggerStateChanged(TriggerStableState State, DateTimeOffset ChangedAt, string Evidence);
public interface IAutomationTriggerProvider { IAsyncEnumerable<TriggerStateChanged> WatchAsync(CancellationToken cancellationToken); }
