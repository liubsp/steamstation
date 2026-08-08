namespace SteamStation.Triggers.Steam;

public sealed record SteamWindowSnapshot(string ProcessName, IReadOnlyList<string> AncestorProcessNames, string ClassName, string Title, bool IsVisible);
public static class SteamWindowClassifier
{
    public static bool IsBigPicture(SteamWindowSnapshot window)
    {
        if (!window.IsVisible) return false;
        bool steamProcess = IsSteam(window.ProcessName) || window.AncestorProcessNames.Any(IsSteam);
        bool steamClass = window.ClassName.Equals("SDL_app", StringComparison.OrdinalIgnoreCase) || window.ProcessName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase);
        bool title = window.Title.Contains("Big Picture", StringComparison.OrdinalIgnoreCase) || window.Title.Equals("Steam", StringComparison.OrdinalIgnoreCase) && window.ClassName.Equals("SDL_app", StringComparison.OrdinalIgnoreCase);
        return steamProcess && steamClass && title;
    }
    private static bool IsSteam(string value) => value.Equals("steam", StringComparison.OrdinalIgnoreCase) || value.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase);
}

public sealed class SteamDebouncer
{
    private readonly TimeSpan _enterDelay; private readonly TimeSpan _exitDelay;
    private bool? _candidate; private DateTimeOffset _candidateSince; private bool _stable;
    public SteamDebouncer(TimeSpan enterDelay, TimeSpan exitDelay) => (_enterDelay, _exitDelay) = (enterDelay, exitDelay);
    public bool Stable => _stable;
    public bool? Observe(bool active, DateTimeOffset now)
    {
        if (active == _stable) { _candidate = null; return null; }
        if (_candidate != active) { _candidate = active; _candidateSince = now; return null; }
        if (now - _candidateSince < (active ? _enterDelay : _exitDelay)) return null;
        _stable = active; _candidate = null; return _stable;
    }
}

public sealed class SteamMonitorStatus
{
    private readonly object _gate = new(); private bool _raw; private bool _stable; private string _evidence = "Not observed";
    public (bool Raw, bool Stable, string Evidence) Snapshot { get { lock (_gate) return (_raw, _stable, _evidence); } }
    internal void Update(bool raw, bool stable, string evidence) { lock (_gate) (_raw, _stable, _evidence) = (raw, stable, evidence); }
}
