using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class AudioDeviceListsTests
{
    private static readonly AudioDevice A = new("device-a", "Alpha");
    private static readonly AudioDevice B = new("device-b", "Beta");
    private static readonly AudioDevice C = new("device-c", "Gamma");

    [Fact]
    public void ChoicesUniteLiveAndKnownLabelAbsentOnesAndSkipPrioritized()
    {
        IReadOnlyList<AudioChoice> choices = AudioDeviceLists.AddChoices([A, new AudioDevice("DEVICE-B", "Beta live")], [B, C], [A]);
        Assert.Collection(choices,
            live => { Assert.Equal("Beta live", live.Label); Assert.True(live.Connected); },
            absent => { Assert.Equal("Gamma (not connected)", absent.Label); Assert.False(absent.Connected); });
    }

    [Fact]
    public void FailedEnumerationOffersKnownDevicesWithoutClaimingTheyAreDisconnected()
    {
        AudioChoice choice = Assert.Single(AudioDeviceLists.AddChoices(null, [A], []));
        Assert.Null(choice.Connected);
        Assert.Equal("Alpha", choice.Label);
    }

    [Fact]
    public void ForgettingAKnownDeviceSurvivesLaterPageSaves()
    {
        var stored = new AppSettings { Audio = new AudioSettings { Priority = [A], Known = [A, B] } };
        AppSettings afterForget = stored with { Audio = stored.Audio with { Known = AudioDeviceLists.Remove(stored.Audio.Known, B.Id) } };
        AppSettings pageCopy = afterForget with { General = afterForget.General with { ShowNotifications = false } };
        AppSettings saved = SettingsMerge.TakeObservations(pageCopy, afterForget);
        Assert.Equal([A], saved.Audio.Known);
        Assert.Equal([A], saved.Audio.Priority);
    }

    [Fact]
    public void MoveSwapsNeighboursAndIgnoresOutOfRange()
    {
        Assert.Equal([B, A, C], AudioDeviceLists.Move([A, B, C], 1, -1));
        Assert.Equal([A, C, B], AudioDeviceLists.Move([A, B, C], 1, 1));
        Assert.Equal([A, B, C], AudioDeviceLists.Move([A, B, C], 0, -1));
        Assert.Equal([A, B, C], AudioDeviceLists.Move([A, B, C], 2, 1));
    }

    [Fact]
    public void AppendIgnoresDuplicateIdsAndRemoveMatchesIgnoringCase()
    {
        Assert.Equal([A], AudioDeviceLists.Append([A], new AudioDevice("DEVICE-A", "Other")));
        Assert.Equal([A, B], AudioDeviceLists.Append([A], B));
        Assert.Equal([B], AudioDeviceLists.Remove([A, B], "DEVICE-A"));
    }

    [Fact]
    public void AnnotateMarksListedDevicesAbsentFromLiveAndTreatsUnknownLiveAsConnected()
    {
        Assert.Equal<bool?>([true, false], AudioDeviceLists.Annotate([A, B], [A]).Select(choice => choice.Connected));
        Assert.All(AudioDeviceLists.Annotate([A, B], null), choice => Assert.Null(choice.Connected));
    }
}
