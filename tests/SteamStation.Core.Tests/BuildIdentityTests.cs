using SteamStation.Core;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class BuildIdentityTests
{
    [Fact]
    public void ProductIdentityIsStableAndConsistent()
    {
        Assert.Equal("SteamStation", BuildIdentity.ProductName);
        Assert.StartsWith("org.steamstation.", BuildIdentity.PackageIdentityName);
        Assert.Contains("SteamStation", BuildIdentity.DevelopmentPublisher);
    }
}
