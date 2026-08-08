using System.Text.Json;
using SteamStation.Core;

namespace SteamStation.App;

internal sealed class JsonLineAppLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly string _path;

    public JsonLineAppLogger()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamStation", "logs");
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "app.jsonl");
    }

    public void Info(string eventName, string? detail = null) => Write("Information", eventName, detail);

    public void LogError(string eventName, Exception exception) =>
        Write("Error", eventName, $"{exception.GetType().Name}: {exception.Message}");

    private void Write(string level, string eventName, string? detail)
    {
        string line = JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.UtcNow,
            level,
            eventName,
            detail,
        });
        lock (_gate)
            File.AppendAllText(_path, line + Environment.NewLine);
    }
}
