using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;

namespace SteamStation.HomeAssistant;

public sealed class HomeAssistantApiException : Exception
{
    public HomeAssistantApiException(HttpStatusCode statusCode, string message) : base(message) => StatusCode = statusCode;
    public HttpStatusCode StatusCode { get; }
}

public static class HomeAssistantHttpHandler
{
    public static HttpClientHandler Create(Uri configuredBaseUri, bool allowUntrustedCertificate)
    {
        var handler = new HttpClientHandler();
        if (allowUntrustedCertificate)
            handler.ServerCertificateCustomValidationCallback = (request, _, _, errors) => errors == SslPolicyErrors.None || string.Equals(request.RequestUri?.Host, configuredBaseUri.Host, StringComparison.OrdinalIgnoreCase);
        return handler;
    }
}

public sealed class HomeAssistantTransport : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _client;
    private readonly ISecretStore _secrets;
    private readonly TimeSpan _timeout;

    public HomeAssistantTransport(HttpClient client, Uri baseUri, ISecretStore secrets, TimeSpan? timeout = null)
    {
        _client = client; _client.BaseAddress = baseUri; _client.Timeout = Timeout.InfiniteTimeSpan;
        _secrets = secrets; _timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    public async Task<ProviderTestResult> TestApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument response = await SendAsync(HttpMethod.Get, "api/", null, cancellationToken).ConfigureAwait(false);
            return new(true, response.RootElement.TryGetProperty("message", out JsonElement message) ? message.GetString() ?? "API reachable." : "API reachable.");
        }
        catch (HomeAssistantApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { return new(false, "Authentication failed."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(false, "Connection timed out."); }
        catch (HttpRequestException exception) { return new(false, exception.Message); }
    }

    public async Task<IReadOnlyList<DiscoveredEntity>> DiscoverAsync(CancellationToken cancellationToken)
    {
        using JsonDocument response = await SendAsync(HttpMethod.Get, "api/states", null, cancellationToken).ConfigureAwait(false);
        var entities = new List<DiscoveredEntity>();
        foreach (JsonElement item in response.RootElement.EnumerateArray())
        {
            string id = item.GetProperty("entity_id").GetString() ?? string.Empty;
            JsonElement attributes = item.TryGetProperty("attributes", out JsonElement found) ? found : default;
            var sources = new List<string>();
            if (attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty("source_list", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
                sources.AddRange(list.EnumerateArray().Select(source => source.GetString()).Where(source => source is not null).Select(source => source!));
            entities.Add(new(id, item.GetProperty("state").GetString() ?? string.Empty, GetString(attributes, "friendly_name"), GetString(attributes, "device_class"), GetInt64(attributes, "supported_features"), sources, attributes.Clone()));
        }
        return entities;
    }

    public async Task<string> GetStateAsync(string entityId, CancellationToken cancellationToken)
    {
        using JsonDocument response = await SendAsync(HttpMethod.Get, "api/states/" + Uri.EscapeDataString(entityId), null, cancellationToken).ConfigureAwait(false);
        return response.RootElement.GetProperty("state").GetString() ?? string.Empty;
    }

    public async Task CallServiceAsync(string domain, string service, object payload, CancellationToken cancellationToken)
    {
        using JsonDocument ignored = await SendAsync(HttpMethod.Post, $"api/services/{Uri.EscapeDataString(domain)}/{Uri.EscapeDataString(service)}", payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? payload, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(_timeout);
        using var request = new HttpRequestMessage(method, path);
        string? token = await _secrets.GetHomeAssistantTokenAsync(deadline.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) throw new HomeAssistantApiException(HttpStatusCode.Unauthorized, "A Home Assistant token is not stored.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (payload is not null) request.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        string content = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HomeAssistantApiException(response.StatusCode, $"Home Assistant returned {(int)response.StatusCode}.");
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(content) ? "{}" : content);
    }

    private static string? GetString(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement result) ? result.GetString() : null;
    private static long GetInt64(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement result) && result.TryGetInt64(out long number) ? number : 0;
    public void Dispose() => _client.Dispose();
}
