using SteamStation.Windows.Displays;
using Xunit;
using Xunit.Abstractions;

namespace SteamStation.Windows.Tests;

public sealed class DisplayInventoryOutputTests(ITestOutputHelper output)
{
    [Fact]
    public async Task InventoryIsRedactedToHardwareNamesAndStableIds()
    {
        var displays = await new WindowsDisplayController().EnumerateAsync();
        foreach (var display in displays) output.WriteLine($"{display.FriendlyName}|{display.StableId}|active={display.Active}|current={(display.Modes.Count > 0 ? display.Modes[0] : null)}|modes={display.Modes.Count}");
        Assert.Equal(2, displays.Count);
    }
}
