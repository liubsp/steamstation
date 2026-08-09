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
