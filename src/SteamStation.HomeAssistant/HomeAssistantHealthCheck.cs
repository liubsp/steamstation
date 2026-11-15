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
            return new(false, HealthMonitor.UnreachableReason, new HealthDetail(HomeAssistantLink.Unreachable));
        using var transport = new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(baseUri, settings.Control.AllowUntrustedCertificate)), baseUri, _secrets);
        return await CheckAsync(transport, ConfiguredEntities(settings), cancellationToken, TvEntity(settings)).ConfigureAwait(false);
    }

    public static IReadOnlyList<string> ConfiguredEntities(AppSettings settings) =>
        new[] { settings.Control.PowerEntityId, settings.Control.StateEntityId, settings.Input.RemoteEntityId, settings.Input.SourceEntityId }
            .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!.Trim()).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The entity whose state tells whether the TV can be switched on: the configured remote, else the power state entity.</summary>
    public static string? TvEntity(AppSettings settings) =>
        new[] { settings.Input.RemoteEntityId, settings.Control.StateEntityId, settings.Control.PowerEntityId }.FirstOrDefault(id => !string.IsNullOrWhiteSpace(id))?.Trim();

    public static async Task<HealthStatus> CheckAsync(HomeAssistantTransport transport, IEnumerable<string> entityIds, CancellationToken cancellationToken, string? tvEntityId = null)
    {
        try
        {
            var api = await transport.TestApiAsync(cancellationToken).ConfigureAwait(false);
            if (!api.Success)
            {
                bool rejected = api.Message == "Authentication failed.";
                return new(false, rejected ? TokenReason : HealthMonitor.UnreachableReason, new HealthDetail(rejected ? HomeAssistantLink.TokenRejected : HomeAssistantLink.Unreachable));
            }
            string? problem = null;
            string? tvState = null;
            bool tvMissing = false;
            foreach (string entityId in entityIds)
            {
                bool isTv = entityId == tvEntityId;
                try
                {
                    string state = await transport.GetStateAsync(entityId, cancellationToken).ConfigureAwait(false);
                    if (isTv) tvState = state;
                    if (state.Equals("unavailable", StringComparison.OrdinalIgnoreCase))
                        problem ??= $"{(entityId.StartsWith("remote.", StringComparison.Ordinal) ? "TV remote" : "Entity")} {entityId} is unavailable in Home Assistant";
                }
                catch (HomeAssistantApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { problem ??= $"Entity {entityId} was not found"; tvMissing |= isTv; }
                catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException) { problem ??= $"Entity {entityId} returned no state"; }
            }
            var detail = new HealthDetail(HomeAssistantLink.Connected, tvEntityId, tvState, tvMissing);
            return problem is null ? new(true, null, detail) : new(false, problem, detail);
        }
        catch (HomeAssistantApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { return new(false, TokenReason, new HealthDetail(HomeAssistantLink.TokenRejected)); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { return new(false, HealthMonitor.UnreachableReason, new HealthDetail(HomeAssistantLink.Unreachable)); }
    }
}
