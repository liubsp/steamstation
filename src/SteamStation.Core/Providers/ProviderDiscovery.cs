using System.Text.Json;

namespace SteamStation.Core.Providers;

public sealed record DiscoveredEntity(string EntityId, string State, string? FriendlyName, string? DeviceClass, long SupportedFeatures, IReadOnlyList<string> Sources, JsonElement Attributes);
public sealed record EntitySuggestion(DiscoveredEntity Entity, int Score, ProviderCapabilities Capabilities, string Reason);

public static class EntitySuggestionRanker
{
    public static IReadOnlyList<EntitySuggestion> Rank(IEnumerable<DiscoveredEntity> entities, ProviderCapabilities required = ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff) => entities.Select(entity =>
    {
        ProviderCapabilities capabilities = CapabilitiesFor(entity);
        int score = 0;
        string text = $"{entity.EntityId} {entity.FriendlyName} {entity.DeviceClass}";
        if (text.Contains("google", StringComparison.OrdinalIgnoreCase) || text.Contains("android", StringComparison.OrdinalIgnoreCase)) score += 40;
        if (text.Contains("tv", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (entity.EntityId.StartsWith("remote.", StringComparison.Ordinal)) score += 20;
        if (entity.Sources.Count > 0) score += 15;
        string reason = score > 50 ? "Likely TV controller with matching platform capabilities." : "Compatible entity; verify before selection.";
        return new EntitySuggestion(entity, score, capabilities, reason);
    }).Where(item => required != ProviderCapabilities.None && (item.Capabilities & required) == required).OrderByDescending(item => item.Score).ThenBy(item => item.Entity.EntityId, StringComparer.Ordinal).ToArray();

    private static ProviderCapabilities CapabilitiesFor(DiscoveredEntity entity)
    {
        if (entity.EntityId.StartsWith("remote.", StringComparison.Ordinal))
        {
            const long activityFeature = 4;
            if ((entity.SupportedFeatures & activityFeature) == 0) return ProviderCapabilities.None;
            return ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff | ProviderCapabilities.CanVerifyPower | ProviderCapabilities.CanSendRemoteKeys;
        }
        if (entity.EntityId.StartsWith("media_player.", StringComparison.Ordinal))
        {
            ProviderCapabilities value = ProviderCapabilities.None;
            if ((entity.SupportedFeatures & 128) != 0) value |= ProviderCapabilities.CanPowerOn;
            if ((entity.SupportedFeatures & 256) != 0) value |= ProviderCapabilities.CanPowerOff;
            if ((entity.SupportedFeatures & 2048) != 0 && entity.Sources.Count > 0) value |= ProviderCapabilities.CanSelectSource;
            if ((value & (ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff)) != 0) value |= ProviderCapabilities.CanVerifyPower;
            return value;
        }
        return ProviderCapabilities.None;
    }
}
