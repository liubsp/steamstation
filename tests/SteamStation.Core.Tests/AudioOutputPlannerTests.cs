using SteamStation.Core.Audio;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class AudioOutputPlannerTests
{
    private static readonly AudioDevice First = new("device-a", "Alpha");
    private static readonly AudioDevice Second = new("device-b", "Beta");
    private static readonly AudioDevice Third = new("device-c", "Gamma");

    [Fact]
    public void ChoosesFirstPriorityEntryThatIsPresentRegardlessOfPresentOrder()
    {
        AudioDevice? chosen = AudioOutputPlanner.ChoosePinned([First, Second, Third], [Third, Second]);
        Assert.Equal(Second, chosen);
    }

    [Fact]
    public void ReturnsNullWhenNoPriorityEntryIsPresent()
    {
        Assert.Null(AudioOutputPlanner.ChoosePinned([First, Second], [Third]));
        Assert.Null(AudioOutputPlanner.ChoosePinned([], [First]));
        Assert.Null(AudioOutputPlanner.ChoosePinned([First], []));
    }

    [Fact]
    public void MatchesIdsIgnoringCaseAndReturnsThePriorityEntry()
    {
        AudioDevice? chosen = AudioOutputPlanner.ChoosePinned([First], [new AudioDevice("DEVICE-A", "Renamed")]);
        Assert.Equal(First, chosen);
    }
}
