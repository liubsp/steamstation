using System.Reflection;
using SteamStation.ToolchainValidation;
using Xunit;

namespace SteamStation.ToolchainValidation.Tests;

public sealed class WindowsAppSdkResolutionTests
{
    [Fact]
    public void AssemblyRecordsExactResolvedWindowsAppSdkVersion()
    {
        Assembly assembly = typeof(ToolchainMarker).Assembly;
        string? resolved = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute =>
                attribute.Key == "Microsoft.WindowsAppSDK.ResolvedVersion")
            .Value;

        Assert.Equal(ToolchainMarker.ExpectedWindowsAppSdkVersion, resolved);
        Assert.Equal("2.3.1", resolved);
    }
}
