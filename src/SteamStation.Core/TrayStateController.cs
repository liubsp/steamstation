namespace SteamStation.Core;

public enum ApplicationVisualState
{
    Desktop,
    TargetActive,
    Transition,
    Paused,
    Error,
}

public sealed class TrayStateController
{
    private ApplicationVisualState _stableState = ApplicationVisualState.Desktop;

    public ApplicationVisualState Current { get; private set; } = ApplicationVisualState.Desktop;

    public ApplicationVisualState TogglePause()
    {
        if (Current == ApplicationVisualState.Paused)
            Current = _stableState;
        else
        {
            if (Current != ApplicationVisualState.Transition)
                _stableState = Current;
            Current = ApplicationVisualState.Paused;
        }

        return Current;
    }

    public ApplicationVisualState Set(ApplicationVisualState state)
    {
        if (state is not ApplicationVisualState.Paused and not ApplicationVisualState.Transition)
            _stableState = state;
        if (Current != ApplicationVisualState.Paused)
            Current = state;
        return Current;
    }
}
