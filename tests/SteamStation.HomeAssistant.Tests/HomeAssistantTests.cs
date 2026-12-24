using System.Net;
using System.Net.Security;
using System.Text;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using SteamStation.HomeAssistant;
using SteamStation.HomeAssistant.Providers;
using Xunit;

namespace SteamStation.HomeAssistant.Tests;

public sealed class HomeAssistantTests
{
    [Fact]
    public async Task HealthTestSendsBearerToken()
    {
        string? authorization = null;
        using var transport = Create((request, _) => { authorization = request.Headers.Authorization?.ToString(); return Json(HttpStatusCode.OK, "{\"message\":\"API running.\"}"); });
        ProviderTestResult result = await transport.TestApiAsync(CancellationToken.None);
        Assert.True(result.Success); Assert.Equal("Bearer test-token", authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task HealthTestReportsAuthenticationFailure(HttpStatusCode status)
    {
        using var transport = Create((_, _) => Json(status, "{}"));
        ProviderTestResult result = await transport.TestApiAsync(CancellationToken.None);
        Assert.False(result.Success); Assert.Equal("Authentication failed.", result.Message);
    }

    [Fact]
    public async Task HealthTestReportsTimeout()
    {
        using var transport = Create(async (_, token) => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return Json(HttpStatusCode.OK, "{}"); }, TimeSpan.FromMilliseconds(20));
        ProviderTestResult result = await transport.TestApiAsync(CancellationToken.None);
        Assert.False(result.Success); Assert.Equal("Connection timed out.", result.Message);
    }

    [Fact]
    public async Task DiscoveryHandlesRemoteWithoutMediaPlayer()
    {
        const string body = "[{\"entity_id\":\"remote.google_tv\",\"state\":\"on\",\"attributes\":{\"friendly_name\":\"Google TV\",\"supported_features\":4}}]";
        using var transport = Create((_, _) => Json(HttpStatusCode.OK, body));
        IReadOnlyList<EntitySuggestion> suggestions = EntitySuggestionRanker.Rank(await transport.DiscoverAsync(CancellationToken.None));
        Assert.Single(suggestions); Assert.Equal("remote.google_tv", suggestions[0].Entity.EntityId); Assert.True(suggestions[0].Capabilities.HasFlag(ProviderCapabilities.CanPowerOff));
    }

    [Fact]
    public void UntrustedTlsOverrideIsLimitedToConfiguredHost()
    {
        using var handler = HomeAssistantHttpHandler.Create(new Uri("https://ha.example.invalid"), true);
        var configured = new HttpRequestMessage(HttpMethod.Get, "https://ha.example.invalid/api/");
        var other = new HttpRequestMessage(HttpMethod.Get, "https://other.example.invalid/api/");
        Assert.True(handler.ServerCertificateCustomValidationCallback!(configured, null, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(handler.ServerCertificateCustomValidationCallback!(other, null, null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public async Task PowerOffRequiresContinuousSettledState()
    {
        string[] states = ["off", "on", "off", "off", "off", "off"];
        int index = 0;
        using var transport = Create((request, _) => request.Method == HttpMethod.Post ? Json(HttpStatusCode.OK, "[]") : Json(HttpStatusCode.OK, $"{{\"state\":\"{states[Math.Min(index++, states.Length - 1)]}\"}}"));
        var policy = new PowerVerificationPolicy(TimeSpan.Zero, TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(200));
        PowerResult result = await new HomeAssistantPowerProvider(transport, "remote.tv", policy: policy).TurnOffAsync(CancellationToken.None);
        Assert.True(result.Success); Assert.True(index >= 4);
    }

    [Fact]
    public async Task PowerOnAlsoRequiresContinuousActiveState()
    {
        string[] states = ["off", "paused", "off", "buffering", "buffering", "buffering"];
        int index = 0;
        using var transport = Create((request, _) => request.Method == HttpMethod.Post ? Json(HttpStatusCode.OK, "[]") : Json(HttpStatusCode.OK, $"{{\"state\":\"{states[Math.Min(index++, states.Length - 1)]}\"}}"));
        var policy = new PowerVerificationPolicy(TimeSpan.Zero, TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(200));
        PowerResult result = await new HomeAssistantPowerProvider(transport, "remote.tv", policy: policy).TurnOnAsync(CancellationToken.None);
        Assert.True(result.Success);
        Assert.True(index >= 5);
    }

    [Fact]
    public void RankingExcludesScriptsAndEntitiesWithoutAdvertisedCapabilities()
    {
        using var attributes = System.Text.Json.JsonDocument.Parse("{}");
        DiscoveredEntity[] entities =
        [
            new("script.turn_on_tv", "off", "TV script", null, 0, [], attributes.RootElement.Clone()),
            new("remote.no_features", "on", "TV", null, 0, [], attributes.RootElement.Clone()),
        ];
        Assert.Empty(EntitySuggestionRanker.Rank(entities));
    }
    [Fact]
    public void CapabilitySpecificRankingIncludesOnlyCompatibleInputEntities()
    {
        using var attributes = System.Text.Json.JsonDocument.Parse("{}");
        DiscoveredEntity[] entities =
        [
            new("media_player.source_only", "on", "Source only", null, 2048, ["HDMI 1"], attributes.RootElement.Clone()),
            new("media_player.power_only", "on", "Power only", null, 128 | 256, [], attributes.RootElement.Clone()),
            new("remote.tv", "on", "Remote", null, 4, [], attributes.RootElement.Clone()),
        ];

        Assert.Equal("media_player.source_only", Assert.Single(EntitySuggestionRanker.Rank(entities, ProviderCapabilities.CanSelectSource)).Entity.EntityId);
        Assert.Equal("remote.tv", Assert.Single(EntitySuggestionRanker.Rank(entities, ProviderCapabilities.CanSendRemoteKeys)).Entity.EntityId);
    }

    [Fact]
    public void RankingRequiresAdvertisedPowerFeatures()
    {
        using var attributes = System.Text.Json.JsonDocument.Parse("{}");
        DiscoveredEntity[] entities =
        [
            new("remote.learn_only", "on", "Remote", null, 1, [], attributes.RootElement.Clone()),
            new("media_player.source_only", "on", "Source only", null, 2048, ["HDMI 1"], attributes.RootElement.Clone()),
            new("media_player.power", "on", "TV", null, 128 | 256, [], attributes.RootElement.Clone()),
        ];
        EntitySuggestion suggestion = Assert.Single(EntitySuggestionRanker.Rank(entities));
        Assert.Equal("media_player.power", suggestion.Entity.EntityId);
        Assert.True(suggestion.Capabilities.HasFlag(ProviderCapabilities.CanVerifyPower));
    }
    [Fact]
    public async Task UnavailableStateNeverCountsAsSettled()
    {
        using var transport = Create((request, _) => request.Method == HttpMethod.Post ? Json(HttpStatusCode.OK, "[]") : Json(HttpStatusCode.OK, "{\"state\":\"unavailable\"}"));
        var policy = new PowerVerificationPolicy(TimeSpan.Zero, TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(12));
        PowerResult result = await new HomeAssistantPowerProvider(transport, "remote.tv", policy: policy).TurnOffAsync(CancellationToken.None);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task PowerOffUsesConfiguredRemoteEntityWithoutChangingPowerOnEntity()
    {
        var requests = new List<(HttpMethod Method, string Path, string Body)>();
        using var transport = Create(async (request, token) =>
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(token);
            requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return request.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, "{\"state\":\"off\"}") : Json(HttpStatusCode.OK, "[]");
        });
        var immediate = new PowerVerificationPolicy(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
        var provider = new HomeAssistantPowerProvider(transport, "media_player.tv", policy: immediate, powerOffPolicy: immediate, powerOffEntityId: "remote.tv", powerOffStateEntityId: "remote.tv");

        PowerResult result = await provider.TurnOffAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains(requests, request => request.Method == HttpMethod.Post && request.Path == "/api/services/remote/turn_off" && request.Body.Contains("remote.tv", StringComparison.Ordinal));
        Assert.Contains(requests, request => request.Method == HttpMethod.Get && request.Path == "/api/states/remote.tv");
    }

    [Fact]
    public async Task SourceAndScriptProvidersSendCorrectServices()
    {
        var calls = new List<string>();
        using var transport = Create((request, _) => { calls.Add(request.RequestUri!.AbsolutePath); return Json(HttpStatusCode.OK, "[]"); });
        await new HomeAssistantSourceInputProvider(transport, "media_player.tv", "HDMI 1").SelectAsync(CancellationToken.None);
        await new HomeAssistantScriptInputProvider(transport, "select_pc").SelectAsync(CancellationToken.None);
        Assert.Equal(["/api/services/media_player/select_source", "/api/services/script/select_pc"], calls);
    }

    [Fact]
    public void CatalogReturnsOnlyCompatibleImplementedProviders()
    {
        var catalog = new ProviderCatalog(HomeAssistantProviderDescriptors.All);
        Assert.Equal("home-assistant-source", Assert.Single(catalog.Compatible(ProviderCapabilities.CanSelectSource)).Id);
        Assert.Null(catalog.Find("speculative-provider"));
    }

    private static HomeAssistantTransport Create(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> response, TimeSpan? timeout = null) => Create((request, token) => Task.FromResult(response(request, token)), timeout);
    private static HomeAssistantTransport Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response, TimeSpan? timeout = null) => new(new HttpClient(new StubHandler(response)), new Uri("https://ha.example.invalid/"), new SecretStore(), timeout);
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response(request, cancellationToken);
    }

    private sealed class SecretStore : ISecretStore
    {
        public Task<bool> HasHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<string?> GetHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("test-token");
        public Task SetHomeAssistantTokenAsync(string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
