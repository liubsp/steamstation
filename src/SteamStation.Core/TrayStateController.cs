namespace SteamStation.Core;

public enum ApplicationVisualState
{
    Desktop,
    TargetActive,
    Transition,
    Error,
}

public sealed class TrayStateController
{
    private ApplicationVisualState _base = ApplicationVisualState.Desktop;
    private bool _transitioning;
    private bool _transitionError;
    private HealthStatus _health = new(true);

    public ApplicationVisualState Effective =>
        _transitioning ? ApplicationVisualState.Transition :
        _transitionError || !_health.Healthy ? ApplicationVisualState.Error :
        _base;

    public bool IsTransitioning => _transitioning;
    public string? HealthReason => _health.Healthy ? null : _health.Reason;

    public ApplicationVisualState Set(ApplicationVisualState state)
    {
        switch (state)
        {
            case ApplicationVisualState.Transition: _transitioning = true; break;
            case ApplicationVisualState.Error: _transitioning = false; _transitionError = true; break;
            default: _base = state; _transitioning = false; break;
        }
        return Effective;
    }

    public ApplicationVisualState CompleteTransition(ApplicationVisualState state)
    {
        _transitionError = false;
        return Set(state);
    }

    public ApplicationVisualState SetHealth(HealthStatus health)
    {
        _health = health;
        return Effective;
    }
}
