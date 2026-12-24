using SteamStation.Core.Automation;

namespace SteamStation.Core;

public enum ApplicationVisualState
{
    Desktop,
    TargetActive,
    Transition,
    Error,
}

/// <summary>The outcome of one direction (Play mode or return to desktop) in this run; <see cref="Failure"/> is null on success.</summary>
public sealed record DirectionOutcome(string? Failure, DateTimeOffset At);

public sealed class TrayStateController
{
    private ApplicationVisualState _base = ApplicationVisualState.Desktop;
    private long _latestTransition;
    private bool _transitioning;
    private string? _failure;
    private DirectionOutcome? _play;
    private DirectionOutcome? _desktop;
    private HealthStatus _health = new(true);

    public ApplicationVisualState Effective =>
        _transitioning ? ApplicationVisualState.Transition :
        _failure is not null || !_health.Healthy ? ApplicationVisualState.Error :
        _base;

    /// <summary>The mode last switched to or observed, whatever is happening now.</summary>
    public ApplicationVisualState Settled => _base;
    public bool IsTransitioning => _transitioning;
    public HealthStatus Health => _health;
    public string? HealthReason => _health.Healthy ? null : _health.Reason;
    public string? FailureReason => _failure;
    public DirectionOutcome? PlayOutcome => _play;
    public DirectionOutcome? DesktopOutcome => _desktop;

    /// <summary>Starts a transition and returns its token; only the latest token may finish it.</summary>
    public long BeginTransition()
    {
        _transitioning = true;
        return ++_latestTransition;
    }

    public bool IsCurrent(long transition) => _transitioning && transition == _latestTransition;

    /// <summary>Ends the transition with a settled state and clears the failure. Ignored unless <paramref name="transition"/> is the latest.</summary>
    public ApplicationVisualState CompleteTransition(long transition, ApplicationVisualState state)
    {
        if (!IsCurrent(transition)) return Effective;
        _base = state;
        _transitioning = false;
        _failure = null;
        var outcome = new DirectionOutcome(null, DateTimeOffset.UtcNow);
        if (state == ApplicationVisualState.TargetActive) _play = outcome; else _desktop = outcome;
        return Effective;
    }

    /// <summary>Ends the transition with a sticky failure that stays until the next successful transition. Ignored unless <paramref name="transition"/> is the latest.</summary>
    public ApplicationVisualState FailTransition(long transition, StationMode mode, string reason)
    {
        if (!IsCurrent(transition)) return Effective;
        _transitioning = false;
        _failure = reason;
        var outcome = new DirectionOutcome(reason, DateTimeOffset.UtcNow);
        if (mode == StationMode.Target) _play = outcome; else _desktop = outcome;
        return Effective;
    }

    /// <summary>Records an error outside a transition; it stays until the next successful transition.</summary>
    public ApplicationVisualState ReportFault(string reason)
    {
        _failure = reason;
        return Effective;
    }

    /// <summary>Records the mode observed from Steam without touching a running transition.</summary>
    public ApplicationVisualState SetDetected(ApplicationVisualState state)
    {
        _base = state;
        return Effective;
    }

    public ApplicationVisualState SetHealth(HealthStatus health)
    {
        _health = health;
        return Effective;
    }
}
