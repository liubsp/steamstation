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
    public ApplicationVisualState Current { get; private set; } = ApplicationVisualState.Desktop;

    public ApplicationVisualState Set(ApplicationVisualState state)
    {
        Current = state;
        return Current;
    }
}
