using System.Text.Json;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class MilestoneZeroFixtureTests
{
    public static IEnumerable<object[]> JsonFixtures()
    {
        string root = FixturePath();
        return Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => new object[] { path });
    }

    [Theory]
    [MemberData(nameof(JsonFixtures))]
    public void EverySyntheticFixtureIsValidJson(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.NotEqual(JsonValueKind.Undefined, document.RootElement.ValueKind);
    }

    [Fact]
    public void TclHdmiThreeUsesFiveRightPresses()
    {
        using JsonDocument document = Load("transitions", "tcl-hdmi-3.json");
        JsonElement root = document.RootElement;
        int hdmi = root.GetProperty("hdmiNumber").GetInt32();
        int expected = 3 + (hdmi - 1);
        int actual = root.GetProperty("commands").EnumerateArray()
            .Count(value => value.GetString() == "DPAD_RIGHT");

        Assert.Equal(expected, actual);
        Assert.Equal(expected, root.GetProperty("rightPressCount").GetInt32());
    }

    [Fact]
    public void UnavailableNeverCompletesSettledOff()
    {
        using JsonDocument document = Load("transitions", "power-off-unavailable.json");
        JsonElement root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("expectedSuccessAtSeconds").ValueKind);
        Assert.All(root.GetProperty("samples").EnumerateArray().Skip(1),
            sample => Assert.Equal("unavailable", sample.GetProperty("state").GetString()));
    }

    [Fact]
    public void LegacyInventoryRecordsObservedSchemaDifferences()
    {
        using JsonDocument document = Load("prototype", "schema-key-inventory.json");
        JsonElement differences = document.RootElement.GetProperty("legacyDifferences");
        string[] missing = differences.GetProperty("missing").EnumerateArray()
            .Select(value => value.GetString()!).ToArray();
        string[] additional = differences.GetProperty("additional").EnumerateArray()
            .Select(value => value.GetString()!).ToArray();

        Assert.Contains("TvPowerOffStableSeconds", missing);
        Assert.Contains("TvTclMenuOpenDelayMilliseconds", missing);
        Assert.Contains("TvPowerOffConfirmations", additional);
        Assert.False(document.RootElement.GetProperty("secretMaterialIncluded").GetBoolean());
    }

    private static JsonDocument Load(params string[] segments) =>
        JsonDocument.Parse(File.ReadAllText(FixturePath(segments)));

    private static string FixturePath(params string[] segments)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures");
        return segments.Aggregate(path, Path.Combine);
    }
}
