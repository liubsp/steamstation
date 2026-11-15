namespace SteamStation.Core.Automation;

/// <summary>Turns a failed transition into the short sentence shown in the tray and the window. The raw provider message stays in the result, journal and diagnostics.</summary>
public static class TransitionFailureText
{
    public static string Describe(StationMode mode, TransitionResult result)
    {
        string raw = result.Message.Trim();
        return result.Error switch
        {
            TvShutdownUnverifiedException shutdown => "Desktop restored, but the TV could not be confirmed off: " + TvDetail(shutdown, raw),
            TvPowerException power => "Play mode failed: the TV did not become ready" + StateSuffix(power.State) + ".",
            _ => (mode == StationMode.Target ? "Play mode failed: " : "Return to desktop failed: ") + Sentence(raw),
        };
    }

    private static string TvDetail(TvPowerException exception, string raw) =>
        exception.State is { Length: > 0 } state && state != "unknown" ? $"Home Assistant reports the TV as {state}." : Sentence(raw);

    private static string StateSuffix(string? state) =>
        state is { Length: > 0 } && state != "unknown" ? $" (Home Assistant reports the TV as {state})" : string.Empty;

    private static string Sentence(string text) => text.Length == 0 || text.EndsWith('.') ? text : text + ".";
}
