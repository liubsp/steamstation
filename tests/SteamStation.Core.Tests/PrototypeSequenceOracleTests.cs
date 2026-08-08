using System.Text.Json;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class PrototypeSequenceOracleTests
{
    [Fact]
    public void CurrentSourcePreservesExactSafeOracleValues()
    {
        using JsonDocument document = Load("prototype", "current-import-source.json");
        JsonElement root = document.RootElement;

        Assert.Equal("HDMI 1", root.GetProperty("TvSourceName").GetString());
        Assert.Equal(1, root.GetProperty("TvTclHdmiNumber").GetInt32());
        Assert.Equal(30, root.GetProperty("TvReadyTimeoutSeconds").GetInt32());
        Assert.Equal(2, root.GetProperty("TvReadyConfirmations").GetInt32());
        Assert.Equal(6, root.GetProperty("HdmiNegotiationSeconds").GetInt32());
        Assert.Equal(2, root.GetProperty("TvSettleSeconds").GetInt32());
        Assert.Equal(4, root.GetProperty("DesktopRestoreSeconds").GetInt32());
        Assert.Equal(30, root.GetProperty("TvPowerOffTimeoutSeconds").GetInt32());
        Assert.Equal(45, root.GetProperty("SteamBigPictureStartupTimeoutSeconds").GetInt32());
        Assert.Equal(1000, root.GetProperty("SteamMonitorPollMilliseconds").GetInt32());
    }

    [Fact]
    public void TclReadySequenceRequiresTwoConsecutiveActiveObservations()
    {
        using JsonDocument document = Load("transitions", "enter-tcl-sequence.json");
        JsonElement root = document.RootElement;
        JsonElement[] observations = root.GetProperty("steps").EnumerateArray()
            .Where(step => step.GetProperty("operation").GetString() == "ready-observation")
            .ToArray();

        Assert.Equal(2, root.GetProperty("requiredReadyConfirmations").GetInt32());
        int[] consecutive = observations
            .Select(step => step.GetProperty("consecutive").GetInt32()).ToArray();
        Assert.Equal(3, consecutive.Length);
        Assert.Equal(0, consecutive[0]);
        Assert.Equal(1, consecutive[1]);
        Assert.Equal(2, consecutive[2]);

        Assert.Equal(1, root.GetProperty("selectInputCallCount").GetInt32());
    }

    [Fact]
    public void NonTclInputIsSelectedThreeTimesAroundDisplaySwitch()
    {
        using JsonDocument document = Load("transitions", "enter-non-tcl-input-sequence.json");
        JsonElement root = document.RootElement;
        string[] operations = root.GetProperty("steps").EnumerateArray()
            .Select(step => step.GetProperty("operation").GetString()!).ToArray();

        Assert.Equal(3, operations.Count(operation => operation == "select-input"));
        int display = Array.IndexOf(operations, "activate-target-display");
        Assert.Equal(2, operations.Take(display).Count(operation => operation == "select-input"));
        Assert.Equal(1, operations.Skip(display).Count(operation => operation == "select-input"));
    }

    [Fact]
    public void DesktopRestorePrecedesEveryNetworkDependentLeaveStep()
    {
        using JsonDocument document = Load("transitions", "leave-desktop-first-sequence.json");
        JsonElement root = document.RootElement;
        string[] operations = root.GetProperty("steps").EnumerateArray()
            .Select(step => step.GetProperty("operation").GetString()!).ToArray();

        Assert.Equal(0, Array.IndexOf(operations, "restore-desktop-display"));
        Assert.True(Array.IndexOf(operations, "initialize-ha") > 0);
        Assert.True(Array.IndexOf(operations, "power-off") >
            Array.IndexOf(operations, "initialize-ha"));
        Assert.Equal(5, root.GetProperty("retrySeconds").GetInt32());
        Assert.Equal(8, root.GetProperty("stableSecondsDefault").GetInt32());
        Assert.Equal(30, root.GetProperty("powerOffTimeoutSeconds").GetInt32());
    }

    [Fact]
    public void SteamExitRequiresThreeConsecutiveMissingPolls()
    {
        using JsonDocument document = Load("transitions", "steam-exit-debounce.json");
        JsonElement root = document.RootElement;
        JsonElement[] observations = root.GetProperty("observations").EnumerateArray().ToArray();

        Assert.Equal(3, root.GetProperty("exitConfirmations").GetInt32());
        Assert.Equal(0, observations[2].GetProperty("exitCount").GetInt32());
        Assert.Equal(6, root.GetProperty("expectedExitPoll").GetInt32());
    }

    private static JsonDocument Load(params string[] segments)
    {
        string path = segments.Aggregate(
            Path.Combine(AppContext.BaseDirectory, "fixtures"), Path.Combine);
        return JsonDocument.Parse(File.ReadAllText(path));
    }
}
