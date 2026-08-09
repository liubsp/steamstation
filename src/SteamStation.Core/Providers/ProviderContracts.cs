using SteamStation.Core.Configuration;

namespace SteamStation.Core.Providers;

[Flags]
public enum ProviderCapabilities
{
    None = 0,
    CanPowerOn = 1 << 0,
    CanPowerOff = 1 << 1,
    CanVerifyPower = 1 << 2,
    CanSelectSource = 1 << 3,
    CanRunScript = 1 << 4,
    CanSendRemoteKeys = 1 << 5,
    CanNavigateInputs = 1 << 6,
}

public sealed record ProviderDescriptor(string Id, string DisplayName, int SettingsSchemaVersion, ProviderCapabilities Capabilities);
public sealed record ProviderValidationResult(IReadOnlyList<string> Errors) { public bool IsValid => Errors.Count == 0; public static ProviderValidationResult Valid { get; } = new([]); }
public sealed record ProviderTestResult(bool Success, string Message);
public sealed record PowerResult(bool Success, string State, string? Error = null);
public sealed record InputResult(bool Success, string? Error = null);

public interface IProviderDescriptorSource { ProviderDescriptor Descriptor { get; } ProviderValidationResult Validate(AppSettings settings); Task<ProviderTestResult> TestAsync(CancellationToken cancellationToken); }
public interface IControlProviderService : IProviderDescriptorSource { Task<IReadOnlyList<EntitySuggestion>> DiscoverAsync(ProviderCapabilities required, CancellationToken cancellationToken); Task<ProviderTestResult> TestEntityAsync(string entityId, CancellationToken cancellationToken); }
public interface IPowerProvider { ProviderCapabilities Capabilities { get; } Task<PowerResult> TurnOnAsync(CancellationToken cancellationToken); Task<PowerResult> TurnOffAsync(CancellationToken cancellationToken); }
public interface IInputProvider { ProviderCapabilities Capabilities { get; } Task<InputResult> SelectAsync(CancellationToken cancellationToken); }

public sealed class ProviderCatalog
{
    private readonly IReadOnlyList<ProviderDescriptor> _providers;
    public ProviderCatalog(IEnumerable<ProviderDescriptor> providers) => _providers = providers.OrderBy(provider => provider.DisplayName, StringComparer.Ordinal).ToArray();
    public IReadOnlyList<ProviderDescriptor> Compatible(ProviderCapabilities required) => _providers.Where(provider => (provider.Capabilities & required) == required).ToArray();
    public ProviderDescriptor? Find(string id) => _providers.SingleOrDefault(provider => string.Equals(provider.Id, id, StringComparison.Ordinal));
}
