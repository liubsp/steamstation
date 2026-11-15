using System.Net;
using System.Text;
using SteamStation.Core;
using SteamStation.Core.Configuration;
using SteamStation.HomeAssistant;
using Xunit;

namespace SteamStation.HomeAssistant.Tests;

public sealed class HomeAssistantHealthCheckTests
{
    [Fact]
    public async Task UnavailableAndUnknownEntitiesAreHealthyButMissingOnesAreNot()
    {
        using var transport = Create(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/" => Json(HttpStatusCode.OK, "{\"message\":\"API running.\"}"),
            "/api/states/remote.tv" => Json(HttpStatusCode.OK, "{\"state\":\"unavailable\"}"),
            "/api/states/media_player.tv" => Json(HttpStatusCode.OK, "{\"state\":\"unknown\"}"),
            _ => Json(HttpStatusCode.NotFound, "{}"),
        });
        Assert.True((await HomeAssistantHealthCheck.CheckAsync(transport, ["remote.tv", "media_player.tv"], CancellationToken.None)).Healthy);

        HealthStatus missing = await HomeAssistantHealthCheck.CheckAsync(transport, ["remote.tv", "switch.gone"], CancellationToken.None);
        Assert.False(missing.Healthy);
        Assert.Equal("Entity switch.gone was not found", missing.Reason);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RejectedTokenGivesTheTokenReason(HttpStatusCode status)
    {
        using var transport = Create(_ => Json(status, "{}"));
        HealthStatus result = await HomeAssistantHealthCheck.CheckAsync(transport, ["remote.tv"], CancellationToken.None);
        Assert.False(result.Healthy);
        Assert.Equal("Home Assistant rejected the saved token", result.Reason);
    }

    [Fact]
    public async Task ServerErrorAndNetworkFailureAreUnreachableWithoutLeakingDetails()
    {
        using var serverError = Create(_ => Json(HttpStatusCode.InternalServerError, "{}"));
        HealthStatus first = await HomeAssistantHealthCheck.CheckAsync(serverError, ["remote.tv"], CancellationToken.None);
        using var network = Create(_ => throw new HttpRequestException("connect to https://ha.example.invalid failed"));
        HealthStatus second = await HomeAssistantHealthCheck.CheckAsync(network, ["remote.tv"], CancellationToken.None);
        foreach (HealthStatus result in new[] { first, second })
        {
            Assert.False(result.Healthy);
            Assert.Equal("Home Assistant is unreachable", result.Reason);
        }
    }

    [Fact]
    public async Task EntityRequestRejectedWithTokenErrorGivesTheTokenReason()
    {
        using var transport = Create(request => request.RequestUri!.AbsolutePath == "/api/" ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.Unauthorized, "{}"));
        HealthStatus result = await HomeAssistantHealthCheck.CheckAsync(transport, ["remote.tv"], CancellationToken.None);
        Assert.Equal("Home Assistant rejected the saved token", result.Reason);
    }

    [Fact]
    public void ConfiguredEntitiesAreDistinctAndOnlyThoseSet()
    {
        var settings = new AppSettings
        {
            Control = new ControlSettings { PowerEntityId = "switch.tv", StateEntityId = " " },
            Input = new InputSettings { RemoteEntityId = "remote.tv", SourceEntityId = "switch.tv" },
        };
        Assert.Equal(["switch.tv", "remote.tv"], HomeAssistantHealthCheck.ConfiguredEntities(settings));
    }

    private static HomeAssistantTransport Create(Func<HttpRequestMessage, HttpResponseMessage> response) =>
        new(new HttpClient(new StubHandler(response)), new Uri("https://ha.example.invalid/"), new SecretStore());
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request));
    }

    private sealed class SecretStore : ISecretStore
    {
        public Task<bool> HasHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<string?> GetHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("test-token");
        public Task SetHomeAssistantTokenAsync(string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
