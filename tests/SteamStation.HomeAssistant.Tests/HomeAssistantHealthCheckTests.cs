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
    public async Task UnavailableAndMissingEntitiesAreUnhealthyButUnknownIsNot()
    {
        using var transport = Create(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/" => Json(HttpStatusCode.OK, "{\"message\":\"API running.\"}"),
            "/api/states/remote.tv" => Json(HttpStatusCode.OK, "{\"state\":\"unavailable\"}"),
            "/api/states/media_player.tv" => Json(HttpStatusCode.OK, "{\"state\":\"unknown\"}"),
            _ => Json(HttpStatusCode.NotFound, "{}"),
        });
        Assert.True((await HomeAssistantHealthCheck.CheckAsync(transport, ["media_player.tv"], CancellationToken.None)).Healthy);

        HealthStatus unavailable = await HomeAssistantHealthCheck.CheckAsync(transport, ["media_player.tv", "remote.tv"], CancellationToken.None, "remote.tv");
        Assert.False(unavailable.Healthy);
        Assert.Equal("TV remote remote.tv is unavailable in Home Assistant", unavailable.Reason);
        Assert.Equal(new HealthDetail(HomeAssistantLink.Connected, "remote.tv", "unavailable"), unavailable.Detail);

        HealthStatus missing = await HomeAssistantHealthCheck.CheckAsync(transport, ["media_player.tv", "switch.gone"], CancellationToken.None, "switch.gone");
        Assert.False(missing.Healthy);
        Assert.Equal("Entity switch.gone was not found", missing.Reason);
        Assert.True(missing.Detail!.TvMissing);
    }

    [Fact]
    public async Task DetailCarriesTheTvStateFromTheRequestsAlreadyMade()
    {
        int stateRequests = 0;
        using var transport = Create(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/") stateRequests++;
            return request.RequestUri.AbsolutePath == "/api/" ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.OK, "{\"state\":\"off\"}");
        });
        HealthStatus result = await HomeAssistantHealthCheck.CheckAsync(transport, ["switch.tv", "remote.tv"], CancellationToken.None, "remote.tv");
        Assert.True(result.Healthy);
        Assert.Equal(new HealthDetail(HomeAssistantLink.Connected, "remote.tv", "off"), result.Detail);
        Assert.Equal(2, stateRequests);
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
        Assert.Equal(HomeAssistantLink.TokenRejected, result.Detail!.Link);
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
            Assert.Equal(HomeAssistantLink.Unreachable, result.Detail!.Link);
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
    public async Task StateWithoutStateFieldGivesADistinctReason()
    {
        using var transport = Create(request => request.RequestUri!.AbsolutePath == "/api/" ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.OK, "{\"attributes\":{}}"));
        HealthStatus result = await HomeAssistantHealthCheck.CheckAsync(transport, ["remote.tv"], CancellationToken.None);
        Assert.Equal("Entity remote.tv returned no state", result.Reason);
    }

    [Fact]
    public async Task TimeoutAppliesPerRequestSoSlowButWorkingRequestsPass()
    {
        using var slowButWorking = Create(async _ => { await Task.Delay(40); return Json(HttpStatusCode.OK, "{\"state\":\"on\"}"); }, TimeSpan.FromMilliseconds(100));
        Assert.True((await HomeAssistantHealthCheck.CheckAsync(slowButWorking, ["a.one", "b.two", "c.three"], CancellationToken.None)).Healthy);

        using var hanging = Create(request => request.RequestUri!.AbsolutePath == "/api/" ? Task.FromResult(Json(HttpStatusCode.OK, "{}")) : Task.Delay(Timeout.InfiniteTimeSpan).ContinueWith(_ => Json(HttpStatusCode.OK, "{}")), TimeSpan.FromMilliseconds(30));
        Assert.Equal("Home Assistant is unreachable", (await HomeAssistantHealthCheck.CheckAsync(hanging, ["a.one"], CancellationToken.None)).Reason);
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

    private static HomeAssistantTransport Create(Func<HttpRequestMessage, HttpResponseMessage> response) => Create(request => Task.FromResult(response(request)));
    private static HomeAssistantTransport Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> response, TimeSpan? timeout = null) =>
        new(new HttpClient(new StubHandler(response)), new Uri("https://ha.example.invalid/"), new SecretStore(), timeout);
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response(request).WaitAsync(cancellationToken);
    }

    private sealed class SecretStore : ISecretStore
    {
        public Task<bool> HasHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<string?> GetHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("test-token");
        public Task SetHomeAssistantTokenAsync(string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
