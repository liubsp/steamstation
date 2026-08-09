using SteamStation.Core.Automation;
using SteamStation.Windows.Displays;
using Xunit;

namespace SteamStation.Windows.Tests;

public sealed class LiveDisplayCycleTests
{
    [Fact]
    public async Task CalibratedTargetAndDesktopCycleRestoresDesktop()
    {
        string? desk = Environment.GetEnvironmentVariable("STEAMSTATION_LIVE_DESK_ID");
        string? target = Environment.GetEnvironmentVariable("STEAMSTATION_LIVE_TARGET_ID");
        if (string.IsNullOrWhiteSpace(desk) || string.IsNullOrWhiteSpace(target)) return;
        var controller = new WindowsDisplayController();
        DisplayQuality desktopBefore = (await controller.EnumerateAsync()).Single(display => display.Active && display.StableId == desk).Modes[0];
        try
        {
            await controller.SwitchAsync(StationMode.Target, target, default);
            DisplayEndpoint active = (await controller.EnumerateAsync()).Single(display => display.Active);
            DisplayQuality current = active.Modes[0];
            DisplayQuality verified = await controller.EnsurePinnedQualityAsync(target, new(current.Width, current.Height, current.RefreshRate, current.Hdr), default);
            Assert.Equal(current.Width, verified.Width); Assert.Equal(current.Height, verified.Height); Assert.Equal(current.RefreshRate, verified.RefreshRate);
            await controller.ParkPointerAsync(default);
        }
        finally { await controller.SwitchAsync(StationMode.Desktop, target, default); }
        DisplayEndpoint desktopAfter = (await controller.EnumerateAsync()).Single(display => display.Active && display.StableId == desk);
        Assert.Equal(desktopBefore.Width, desktopAfter.Modes[0].Width); Assert.Equal(desktopBefore.Height, desktopAfter.Modes[0].Height); Assert.Equal(desktopBefore.RefreshRate, desktopAfter.Modes[0].RefreshRate); Assert.Equal(desktopBefore.Hdr, desktopAfter.Modes[0].Hdr);
    }
}
