using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using SteamStation.HomeAssistant.Providers;

namespace SteamStation.HomeAssistant;

public sealed class HomeAssistantControlProviderService : IControlProviderService
{
    private readonly ISettingsStore _settingsStore;
    private readonly ISecretStore _secrets;

    public HomeAssistantControlProviderService(ISettingsStore settingsStore, ISecretStore secrets) => (_settingsStore, _secrets) = (settingsStore, secrets);
    public ProviderDescriptor Descriptor => new("home-assistant", "Home Assistant", 1, ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff | ProviderCapabilities.CanVerifyPower | ProviderCapabilities.CanSelectSource | ProviderCapabilities.CanRunScript);

    public ProviderValidationResult Validate(AppSettings settings)
    {
        var errors = new List<string>();
        if (!Uri.TryCreate(settings.Control.BaseUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) errors.Add("Enter a valid Home Assistant URL.");
        return new(errors);
    }

    public async Task<ProviderTestResult> TestAsync(CancellationToken cancellationToken)
    {
        AppSettings settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        ProviderValidationResult validation = Validate(settings);
        if (!validation.IsValid) return new(false, string.Join(" ", validation.Errors));
        using HomeAssistantTransport transport = CreateTransport(settings);
        return await transport.TestApiAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<EntitySuggestion>> DiscoverAsync(ProviderCapabilities required, CancellationToken cancellationToken)
    {
        AppSettings settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        ProviderValidationResult validation = Validate(settings);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        using HomeAssistantTransport transport = CreateTransport(settings);
        return EntitySuggestionRanker.Rank(await transport.DiscoverAsync(cancellationToken).ConfigureAwait(false), required);
    }

    public async Task<ProviderTestResult> TestEntityAsync(string entityId, CancellationToken cancellationToken)
    {
        AppSettings settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        using HomeAssistantTransport transport = CreateTransport(settings);
        string state = await transport.GetStateAsync(entityId, cancellationToken).ConfigureAwait(false);
        return state is "unavailable" or "unknown" or "" ? new(false, $"{entityId} is {state}.") : new(true, $"{entityId} responded with state {state}.");
    }

    private HomeAssistantTransport CreateTransport(AppSettings settings)
    {
        var baseUri = new Uri(settings.Control.BaseUrl, UriKind.Absolute);
        return new HomeAssistantTransport(new HttpClient(HomeAssistantHttpHandler.Create(baseUri, settings.Control.AllowUntrustedCertificate)), baseUri, _secrets);
    }
}
