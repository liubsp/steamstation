using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("SteamStation.Triggers.Steam.Tests")]

namespace SteamStation.Triggers.Steam;

internal sealed record SteamWindowCandidate(uint ProcessId, string ClassName, string Title);

internal static class SteamWindowObservationPolicy
{
    internal static bool ShouldSignal(uint eventType, IntPtr window, int objectId, int childId, Func<IntPtr, IntPtr> getRoot)
    {
        if (window == IntPtr.Zero || objectId != 0 || childId != 0) return false;
        IntPtr root = getRoot(window);
        // A destroyed window may already be unavailable to GetAncestor.
        return root == window || (eventType == 0x8001 && root == IntPtr.Zero);
    }

    internal static IReadOnlyList<SteamWindowSnapshot> Capture(
        IEnumerable<SteamWindowCandidate> windows,
        Func<IReadOnlyDictionary<uint, uint>> captureParents,
        Func<uint, string?> readProcessName)
    {
        IReadOnlyDictionary<uint, uint>? parents = null;
        var result = new List<SteamWindowSnapshot>();
        foreach (SteamWindowCandidate window in windows)
        {
            string? processName = readProcessName(window.ProcessId);
            if (processName is null) continue;
            var snapshot = new SteamWindowSnapshot(processName, [], window.ClassName, window.Title, true);
            if (SteamWindowClassifier.IsBigPicture(snapshot))
            {
                result.Add(snapshot);
                continue;
            }
            if (!window.ClassName.Equals("SDL_app", StringComparison.OrdinalIgnoreCase) || !window.Title.Contains("Big Picture", StringComparison.OrdinalIgnoreCase)) continue;
            parents ??= captureParents();
            var ancestors = new List<string>();
            uint current = window.ProcessId;
            for (int depth = 0; depth < 4 && parents.TryGetValue(current, out uint parent) && parent != 0; depth++, current = parent)
            {
                string? ancestor = readProcessName(parent);
                if (ancestor is null) break;
                ancestors.Add(ancestor);
            }
            result.Add(snapshot with { AncestorProcessNames = ancestors });
        }
        return result;
    }
}
