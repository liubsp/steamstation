using System.Text.Json;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class MilestoneZeroOracleTests
{
    [Fact]
    public void CurrentImportSourceUsesPrototypeFlatSchema()
    {
        using JsonDocument document = Load("prototype", "current-import-source.json");
        JsonElement root = document.RootElement;

        Assert.True(root.TryGetProperty("HaUrl", out _));
        Assert.False(root.TryGetProperty("TvPowerOffInitialDelaySeconds", out _));
        Assert.False(root.TryGetProperty("TvPowerOffStableSeconds", out _));
        Assert.False(root.TryGetProperty("TvTclMenuOpenDelayMilliseconds", out _));
        Assert.Equal("TclGoogleTvMenu", root.GetProperty("InputMethod").GetString());
        Assert.False(root.GetProperty("TvInputScriptService").GetString()!.StartsWith("script.", StringComparison.Ordinal));
        Assert.DoesNotContain(root.EnumerateObject(), property => property.Name == "TokenFile");
    }

    [Fact]
    public void HomeAssistantStateCapturesCurrentAndAvailableSources()
    {
        using JsonDocument document = Load("home-assistant", "state-with-current-source.json");
        JsonElement attributes = document.RootElement.GetProperty("attributes");

        Assert.Equal("HDMI 2", attributes.GetProperty("source").GetString());
        Assert.Contains("HDMI 2", attributes.GetProperty("source_list").EnumerateArray()
            .Select(value => value.GetString()));
    }

    [Fact]
    public void DisplayBaselineRecordsAcceptedPrototypeEvidence()
    {
        using JsonDocument document = Load("displays", "redacted-baseline-observations.json");
        JsonElement root = document.RootElement;
        JsonElement observation = root.GetProperty("liveObservation");

        Assert.True(root.GetProperty("userAcceptedPrototypeBaseline").GetBoolean());
        Assert.Equal(2, observation.GetProperty("connectedIdentityCount").GetInt32());
        Assert.Equal(2, root.GetProperty("connectedDisplays").GetArrayLength());
        Assert.Equal("3840x2160@120", observation.GetProperty("targetTopology").GetProperty("mode").GetString());
        Assert.True(observation.GetProperty("targetTopology").GetProperty("hdrEnabled").GetBoolean());
        Assert.True(observation.GetProperty("tvOffSettled").GetBoolean());
        Assert.True(root.GetProperty("steamStationLiveVerificationRequired").GetBoolean());
    }

    private static JsonDocument Load(params string[] segments)
    {
        string path = segments.Aggregate(
            Path.Combine(AppContext.BaseDirectory, "fixtures"), Path.Combine);
        return JsonDocument.Parse(File.ReadAllText(path));
    }
}
