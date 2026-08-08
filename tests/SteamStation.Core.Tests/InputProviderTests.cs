using SteamStation.GoogleTv;
using SteamStation.Tcl;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class InputProviderTests
{
    [Fact]
    public async Task GenericProviderPreservesConfiguredOrder()
    {
        var sender = new Sender();
        await new GoogleTvInputProvider(sender, ["HOME", "DPAD_RIGHT", "ENTER"]).SelectAsync(default);
        Assert.Equal(["HOME", "DPAD_RIGHT", "ENTER"], sender.Keys);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    [InlineData(3, 5)]
    [InlineData(4, 6)]
    public async Task TclUsesExactHdmiRightPressFormula(int hdmi, int rights)
    {
        var sender = new Sender();
        await new TclGoogleTvInputProvider(sender, hdmi, new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero)).SelectAsync(default);
        Assert.Equal("HOME", sender.Keys[0]); Assert.Equal("F3", sender.Keys[1]);
        Assert.Equal(rights, sender.Keys.Count(key => key == "DPAD_RIGHT")); Assert.Equal("DPAD_CENTER", sender.Keys[^1]);
    }
    private sealed class Sender : IRemoteKeySender { public List<string> Keys { get; } = []; public Task SendAsync(string key, CancellationToken token) { Keys.Add(key); return Task.CompletedTask; } }
}
