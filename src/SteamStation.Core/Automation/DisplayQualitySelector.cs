namespace SteamStation.Core.Automation;

public static class DisplayQualitySelector
{
    public static DisplayQuality EffectiveMinimum(DisplayQuality minimum, bool hdrSupported) => minimum with { Hdr = minimum.Hdr && hdrSupported };
    public static bool MustEnableHdr(DisplayQuality current, DisplayQuality effectiveMinimum, DisplayQualityPolicy policy, bool hdrSupported) => hdrSupported && (effectiveMinimum.Hdr || (policy.PreserveHdr && current.Hdr));
    public static DisplayQuality Select(DisplayQuality current, IEnumerable<DisplayQuality> supported, DisplayQuality minimum, DisplayQualityPolicy policy)
    {
        if (current.Meets(minimum)) return current;
        return supported.Where(candidate =>
                (!policy.PreserveWidth || candidate.Width >= current.Width) &&
                (!policy.PreserveHeight || candidate.Height >= current.Height) &&
                (!policy.PreserveRefreshRate || candidate.RefreshRate >= current.RefreshRate) &&
                (!policy.PreserveHdr || !current.Hdr || candidate.Hdr) &&
                candidate.Meets(minimum))
            .OrderBy(candidate => (long)candidate.Width * candidate.Height)
            .ThenBy(candidate => candidate.RefreshRate)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("No display mode satisfies the quality minimum and enabled preservation safeguards.");
    }
}
