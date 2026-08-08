namespace SteamStation.Windows.Storage;

public sealed class LocalAppDataPaths
{
    public LocalAppDataPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamStation");
    }

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string SecretsDirectory => Path.Combine(Root, "secrets");
    public string HomeAssistantTokenFile => Path.Combine(SecretsDirectory, "home-assistant-token.dpapi");
    public string LogsDirectory => Path.Combine(Root, "logs");
    public string JournalFile => Path.Combine(Root, "state", "last-operation.json");
    public string DiagnosticExportsDirectory => Path.Combine(Root, "diagnostics");
}
