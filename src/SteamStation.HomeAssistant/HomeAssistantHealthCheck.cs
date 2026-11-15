using System.Net;
using SteamStation.Core;
using SteamStation.Core.Configuration;

namespace SteamStation.HomeAssistant;

public sealed class HomeAssistantHealthCheck : IHealthCheck
{
    private const string TokenReason = "Home Assistant rejected the saved token";
    private readonly ISettingsStore _settingsStore;
    private readonly ISecretStore _secrets;

    public HomeAssistantHealthCheck(ISettingsStore settingsStore, ISecretStore secrets) => (_settingsStore, _secrets) = (settingsStore, secrets);

    public async Task<HealthStatus> CheckAsync(CancellationToken cancellationToken)
    {
        AppSettings settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? baseUri) || baseUri.Scheme is not ("http" or "https"))
            return new(false, HealthMonitor.UnreachableReason);
        using var transport = new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(baseUri, settings.Control.AllowUntrustedCertificate)), baseUri, _secrets);
        return await CheckAsync(transport, ConfiguredEntities(settings), cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyList<string> ConfiguredEntities(AppSettings settings) =>
        new[] { settings.Control.PowerEntityId, settings.Control.StateEntityId, settings.Input.RemoteEntityId, settings.Input.SourceEntityId }
            .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!.Trim()).Distinct(StringComparer.Ordinal).ToArray();

    public static async Task<HealthStatus> CheckAsync(HomeAssistantTransport transport, IEnumerable<string> entityIds, CancellationToken cancellationToken)
    {
        string? current = null;
        try
        {
            var api = await transport.TestApiAsync(cancellationToken).ConfigureAwait(false);
            if (!api.Success) return new(false, api.Message == "Authentication failed." ? TokenReason : HealthMonitor.UnreachableReason);
            foreach (string entityId in entityIds)
            {
                current = entityId;
                await transport.GetStateAsync(entityId, cancellationToken).ConfigureAwait(false);
            }
            return new(true);
        }
        catch (HomeAssistantApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { return new(false, TokenReason); }
        catch (HomeAssistantApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound && current is not null) { return new(false, $"Entity {current} was not found"); }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException && current is not null) { return new(false, $"Entity {current} returned no state"); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { return new(false, HealthMonitor.UnreachableReason); }
    }
}
