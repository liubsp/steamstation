using SteamStation.Core.Providers;

namespace SteamStation.HomeAssistant.Providers;

public sealed record PowerVerificationPolicy(TimeSpan InitialDelay, TimeSpan PollInterval, TimeSpan StableDuration, TimeSpan Timeout)
{
    public static PowerVerificationPolicy Default { get; } = new(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30));
}

public sealed class HomeAssistantPowerProvider : IPowerProvider
{
    private readonly HomeAssistantTransport _transport;
    private readonly string _entityId;
    private readonly string _stateEntityId;
    private readonly PowerVerificationPolicy _policy;
    private readonly TimeProvider _timeProvider;

    public HomeAssistantPowerProvider(HomeAssistantTransport transport, string entityId, string? stateEntityId = null, PowerVerificationPolicy? policy = null, TimeProvider? timeProvider = null)
    {
        _transport = transport;
        _entityId = entityId;
        _stateEntityId = stateEntityId ?? entityId;
        _policy = policy ?? PowerVerificationPolicy.Default;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ProviderCapabilities Capabilities => ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff | ProviderCapabilities.CanVerifyPower;

    public async Task<PowerResult> TurnOnAsync(CancellationToken cancellationToken)
    {
        (string domain, _) = SplitEntity(_entityId);
        await _transport.CallServiceAsync(domain, "turn_on", new { entity_id = _entityId }, cancellationToken).ConfigureAwait(false);
        return await VerifyStateAsync(state => state.Equals("on", StringComparison.OrdinalIgnoreCase) || state.Equals("playing", StringComparison.OrdinalIgnoreCase) || state.Equals("idle", StringComparison.OrdinalIgnoreCase), "Power-on", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PowerResult> TurnOffAsync(CancellationToken cancellationToken)
    {
        (string domain, _) = SplitEntity(_entityId);
        await _transport.CallServiceAsync(domain, "turn_off", new { entity_id = _entityId }, cancellationToken).ConfigureAwait(false);
        return await VerifyStateAsync(state => state.Equals("off", StringComparison.OrdinalIgnoreCase) || state.Equals("standby", StringComparison.OrdinalIgnoreCase), "Power-off", cancellationToken).ConfigureAwait(false);
    }

    private async Task<PowerResult> VerifyStateAsync(Func<string, bool> accepted, string operation, CancellationToken cancellationToken)
    {
        if (_policy.InitialDelay > TimeSpan.Zero) await Task.Delay(_policy.InitialDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        long deadline = _timeProvider.GetTimestamp() + (long)(_policy.Timeout.TotalSeconds * _timeProvider.TimestampFrequency);
        long? stableSince = null;
        while (_timeProvider.GetTimestamp() <= deadline)
        {
            string state = await _transport.GetStateAsync(_stateEntityId, cancellationToken).ConfigureAwait(false);
            if (!accepted(state)) stableSince = null;
            else
            {
                stableSince ??= _timeProvider.GetTimestamp();
                if (_timeProvider.GetElapsedTime(stableSince.Value) >= _policy.StableDuration) return new(true, state);
            }
            await Task.Delay(_policy.PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        return new(false, "unknown", $"{operation} could not be verified within the configured timeout.");
    }
    private static (string Domain, string Name) SplitEntity(string entityId)
    {
        string[] parts = entityId.Split('.', 2);
        if (parts.Length != 2) throw new ArgumentException("Entity ID must contain a domain and name.", nameof(entityId));
        return (parts[0], parts[1]);
    }
}

public sealed class HomeAssistantSourceInputProvider : IInputProvider
{
    private readonly HomeAssistantTransport _transport; private readonly string _entityId; private readonly string _source;
    public HomeAssistantSourceInputProvider(HomeAssistantTransport transport, string entityId, string source) => (_transport, _entityId, _source) = (transport, entityId, source);
    public ProviderCapabilities Capabilities => ProviderCapabilities.CanSelectSource;
    public async Task<InputResult> SelectAsync(CancellationToken cancellationToken) { await _transport.CallServiceAsync("media_player", "select_source", new { entity_id = _entityId, source = _source }, cancellationToken).ConfigureAwait(false); return new(true); }
}

public sealed class HomeAssistantScriptInputProvider : IInputProvider
{
    private readonly HomeAssistantTransport _transport; private readonly string _service;
    public HomeAssistantScriptInputProvider(HomeAssistantTransport transport, string service) => (_transport, _service) = (transport, service);
    public ProviderCapabilities Capabilities => ProviderCapabilities.CanRunScript;
    public async Task<InputResult> SelectAsync(CancellationToken cancellationToken) { await _transport.CallServiceAsync("script", _service, new { }, cancellationToken).ConfigureAwait(false); return new(true); }
}

public static class HomeAssistantProviderDescriptors
{
    public static IReadOnlyList<ProviderDescriptor> All { get; } =
    [
        new("home-assistant-power", "Home Assistant power", 1, ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff | ProviderCapabilities.CanVerifyPower),
        new("home-assistant-source", "Home Assistant source", 1, ProviderCapabilities.CanSelectSource),
        new("home-assistant-script", "Home Assistant script", 1, ProviderCapabilities.CanRunScript),
    ];
}
