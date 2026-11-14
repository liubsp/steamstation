using System.Text.Json;
using System.Text.Json.Nodes;
using SteamStation.Core.Configuration;

namespace SteamStation.Windows.Storage;

public static class SettingsDocumentMigrator
{
    public static AppSettings DeserializeAndMigrate(JsonDocument document, JsonSerializerOptions options)
    {
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Settings must contain a JSON object.");
        int version = 0;
        if (root.TryGetProperty("schemaVersion", out JsonElement versionElement))
        {
            if (versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out version)) throw new JsonException("Settings schema version is invalid.");
        }
        if (version > AppSettings.CurrentSchemaVersion) throw new JsonException("Settings were created by a newer SteamStation version.");
        JsonObject node = JsonNode.Parse(root.GetRawText())?.AsObject() ?? throw new JsonException("Settings document is empty.");
        if (version == 0)
        {
            node["schemaVersion"] = AppSettings.CurrentSchemaVersion;
            if (!node.ContainsKey("general"))
            {
                node["general"] = new JsonObject
                {
                    ["monitorSteamAutomatically"] = ReadLegacy(node, "monitorSteamAutomatically", false),
                    ["startAutomaticallyWhenSignedIn"] = ReadLegacy(node, "startAutomaticallyWhenSignedIn", false),
                    ["showNotifications"] = ReadLegacy(node, "showNotifications", true),
                    ["enterDebounceMilliseconds"] = ReadLegacy(node, "enterDebounceMilliseconds", 2000),
                    ["exitDebounceMilliseconds"] = ReadLegacy(node, "exitDebounceMilliseconds", 3000),
                };
            }
        }
        if (version < 5)
        {
            node["schemaVersion"] = AppSettings.CurrentSchemaVersion;
            if (node["input"] is JsonObject input)
            {
                input["tclMenuStartDelayMilliseconds"] = 2000;
                input["tclMenuOpenDelayMilliseconds"] = 2000;
            }
        }
        if (version == 5) node["schemaVersion"] = AppSettings.CurrentSchemaVersion;
        return node.Deserialize<AppSettings>(options) ?? throw new JsonException("Settings document is empty.");
    }

    private static JsonNode? ReadLegacy(JsonObject node, string name, object fallback)
    {
        if (node.TryGetPropertyValue(name, out JsonNode? value))
        {
            node.Remove(name);
            return value?.DeepClone();
        }
        return JsonValue.Create(fallback);
    }
}
