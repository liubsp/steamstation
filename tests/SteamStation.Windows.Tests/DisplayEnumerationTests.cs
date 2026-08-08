using SteamStation.Windows.Displays;
using Xunit;

namespace SteamStation.Windows.Tests;

public sealed class DisplayEnumerationTests
{
    [Fact]
    public async Task ConnectedDisplaysHaveStableIdentityAndReportedModes()
    {
        var controller = new WindowsDisplayController();
        var displays = await controller.EnumerateAsync();
        Assert.NotEmpty(displays);
        Assert.All(displays, display => Assert.False(string.IsNullOrWhiteSpace(display.StableId)));
        Assert.All(displays.Where(display => display.Active), display => Assert.NotEmpty(display.Modes));
    }
}
