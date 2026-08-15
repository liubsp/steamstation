using System.Text.Json;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class PrototypeMigrationDefaultTests
{
    [Fact]
    public void AbsentCurrentKeysHaveExplicitMigrationDefaults()
    {
        using JsonDocument source = Load("current-import-source.json");
        using JsonDocument expectations = Load("current-import-migration-expectations.json");

        JsonElement presence = expectations.RootElement.GetProperty("sourcePresence");
        JsonElement defaults = expectations.RootElement.GetProperty("migrationDefaults");
        foreach (JsonProperty property in presence.EnumerateObject())
        {
            Assert.False(property.Value.GetBoolean());
            Assert.False(source.RootElement.TryGetProperty(property.Name, out _));
            Assert.True(defaults.TryGetProperty(property.Name, out _));
        }

        Assert.Equal(8, defaults.GetProperty("TvPowerOffInitialDelaySeconds").GetInt32());
        Assert.Equal(8, defaults.GetProperty("TvPowerOffStableSeconds").GetInt32());
        Assert.Equal(1000, defaults.GetProperty("TvTclMenuOpenDelayMilliseconds").GetInt32());
    }

    private static JsonDocument Load(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "prototype", name);
        return JsonDocument.Parse(File.ReadAllText(path));
    }
}
