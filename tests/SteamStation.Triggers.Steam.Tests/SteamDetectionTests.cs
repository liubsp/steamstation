using SteamStation.Triggers.Steam;
using Xunit;

namespace SteamStation.Triggers.Steam.Tests;

public sealed class SteamDetectionTests
{
    [Theory]
    [InlineData("steamwebhelper", "Chrome_WidgetWin_0", "Steam Big Picture", true, true)]
    [InlineData("steam", "SDL_app", "Steam", true, false)]
    [InlineData("other", "SDL_app", "Steam Big Picture", true, false)]
    [InlineData("steamwebhelper", "Chrome_WidgetWin_0", "Store", true, false)]
    [InlineData("steam", "SDL_app", "Steam", false, false)]
    public void ClassifierUsesMultipleSignals(string process, string windowClass, string title, bool visible, bool expected)
    {
        Assert.Equal(expected, SteamWindowClassifier.IsBigPicture(new(process, [], windowClass, title, visible)));
    }

    [Fact]
    public void ClassifierAcceptsSteamAncestor()
    {
        Assert.True(SteamWindowClassifier.IsBigPicture(new("child", ["steam"], "SDL_app", "Big Picture", true)));
    }

    [Theory]
    [InlineData("steam", "SDL_app", "Steam Big Picture", true)]
    [InlineData("steamwebhelper", "Chrome_WidgetWin_0", "Steam Big Picture", true)]
    [InlineData("other", "SDL_app", "Store", false)]
    [InlineData("other", "OtherClass", "Steam Big Picture", false)]
    public void CaptureSkipsAncestryForOwnedOrImplausibleWindows(string process, string windowClass, string title, bool expected)
    {
        IReadOnlyList<SteamWindowSnapshot> windows = SteamWindowObservationPolicy.Capture(
            [new(1, windowClass, title)],
            () => throw new InvalidOperationException("No parent snapshot should be needed."),
            _ => process);
        Assert.Equal(expected, windows.Any(SteamWindowClassifier.IsBigPicture));
    }

    [Fact]
    public void CaptureWithoutWindowsNeedsNoProcessSnapshot()
    {
        Assert.Empty(SteamWindowObservationPolicy.Capture([], () => throw new InvalidOperationException("No windows to classify."), _ => null));
    }

    [Fact]
    public void CaptureLazilySharesAncestryAndPreservesDescendantClassification()
    {
        int snapshots = 0;
        IReadOnlyList<SteamWindowSnapshot> windows = SteamWindowObservationPolicy.Capture(
            [new(1, "SDL_app", "Steam Big Picture"), new(2, "SDL_app", "Steam Big Picture")],
            () => { snapshots++; return new Dictionary<uint, uint> { [1] = 3, [2] = 3, [3] = 4 }; },
            id => id switch { 1 or 2 => "child", 3 => "launcher", 4 => "steam", _ => null });
        Assert.Equal(1, snapshots);
        Assert.Equal(2, windows.Count(SteamWindowClassifier.IsBigPicture));
    }

    [Fact]
    public void CaptureToleratesProcessesExitingDuringObservation()
    {
        IReadOnlyList<SteamWindowSnapshot> windows = SteamWindowObservationPolicy.Capture(
            [new(1, "SDL_app", "Steam Big Picture"), new(2, "SDL_app", "Steam Big Picture"), new(3, "SDL_app", "Steam Big Picture")],
            () => new Dictionary<uint, uint> { [2] = 4, [3] = 5, [5] = 4 },
            id => id switch { 2 or 3 => "child", 5 => "steam", _ => null });
        Assert.Single(windows, SteamWindowClassifier.IsBigPicture);
    }

    [Fact]
    public void DebounceIgnoresRapidCloseAndReopen()
    {
        var debounce = new SteamDebouncer(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));
        DateTimeOffset start = DateTimeOffset.UtcNow;
        Assert.Null(debounce.Observe(true, start));
        Assert.True(debounce.Observe(true, start.AddSeconds(1)));
        Assert.Null(debounce.Observe(false, start.AddSeconds(2)));
        Assert.Null(debounce.Observe(true, start.AddSeconds(3)));
        Assert.True(debounce.Stable);
    }

    [Fact]
    public void DebounceConfirmsSteamExitAfterConfiguredDelay()
    {
        var debounce = new SteamDebouncer(TimeSpan.Zero, TimeSpan.FromSeconds(3));
        DateTimeOffset start = DateTimeOffset.UtcNow;
        debounce.Observe(true, start); Assert.True(debounce.Observe(true, start));
        Assert.Null(debounce.Observe(false, start.AddSeconds(1)));
        Assert.Null(debounce.Observe(false, start.AddSeconds(3)));
        Assert.False(debounce.Observe(false, start.AddSeconds(4)));
    }

    [Fact]
    public void ReorderedDuplicateObservationsProduceOneChange()
    {
        var debounce = new SteamDebouncer(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        DateTimeOffset start = DateTimeOffset.UtcNow;
        bool?[] values = [debounce.Observe(true, start), debounce.Observe(true, start), debounce.Observe(false, start.AddMilliseconds(100)), debounce.Observe(true, start.AddMilliseconds(200)), debounce.Observe(true, start.AddSeconds(2))];
        Assert.Single(values, value => value is not null);
    }
}
