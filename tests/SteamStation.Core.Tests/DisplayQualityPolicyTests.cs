using SteamStation.Core.Automation;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class DisplayQualityPolicyTests
{
    private static readonly DisplayQuality Current = new(3840, 2160, 60, true);
    private static readonly DisplayQuality Minimum = new(1920, 1080, 120, false);
    private static readonly DisplayQuality[] Modes = [new(1920, 1080, 120, false), new(3840, 2160, 120, true)];

    [Fact] public void AllSafeguardsKeepResolutionAndHdrWhileRaisingRefresh() => Assert.Equal(Modes[1], DisplayQualitySelector.Select(Current, Modes, Minimum, new(true, true, true, true)));
    [Fact] public void WidthAndHeightCanBeRelaxedIndependently() => Assert.Equal(Modes[0], DisplayQualitySelector.Select(Current, Modes, Minimum, new(false, false, true, false)));
    [Fact] public void HdrSafeguardAloneRejectsAnHdrDisablingMode() => Assert.Equal(Modes[1], DisplayQualitySelector.Select(Current, Modes, Minimum, new(false, false, false, true)));
    [Fact] public void HdrRequirementIsInapplicableWhenUnsupported() => Assert.False(DisplayQualitySelector.EffectiveMinimum(Minimum with { Hdr = true }, false).Hdr);
    [Fact] public void PreserveHdrRequiresReenableAfterModeChange() => Assert.True(DisplayQualitySelector.MustEnableHdr(Current, Minimum, new(false, false, false, true), true));
    [Fact] public void ExistingBetterModeIsNeverChanged() => Assert.Same(Current, DisplayQualitySelector.Select(Current, Modes, new(1920, 1080, 30, false), new(false, false, false, false)));
}
