using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;

namespace SteamStation.Engine.Tests;

public sealed class ProtocolTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "engine", name);

    // The tray app reads and writes the same two files in its own tests.
    [Fact]
    public void StateHasTheShapeOfTheSharedFixture()
    {
        string fixture = File.ReadAllText(Fixture("state.json"));
        EngineState state = JsonSerializer.Deserialize<EngineState>(fixture, Protocol.Json)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(fixture), JsonSerializer.SerializeToNode(state, Protocol.Json)));
    }

    [Fact]
    public void EveryCommandOfTheSharedFixtureIsUnderstood()
    {
        string[] lines = File.ReadAllLines(Fixture("commands.jsonl"));
        Command[] commands = [.. lines.Select(line => JsonSerializer.Deserialize<Command>(line, Protocol.Json)!)];
        Assert.All(lines.Zip(commands), pair => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(pair.First), JsonSerializer.SerializeToNode(pair.Second, Protocol.Json))));
        Assert.Equal(typeof(Command).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(known => known.DerivedType.Name).Order(), commands.Select(command => command.GetType().Name).Order());
    }
}
