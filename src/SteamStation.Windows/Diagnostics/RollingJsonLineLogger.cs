using System.Globalization;
using System.Text.Json;
using SteamStation.Core;
using SteamStation.Windows.Storage;

namespace SteamStation.Windows.Diagnostics;

public sealed class RollingJsonLineLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly LocalAppDataPaths _paths;
    private readonly long _maximumBytes;
    private readonly TimeSpan _maximumAge;
    private readonly int _maximumFiles;

    public RollingJsonLineLogger(LocalAppDataPaths paths, long maximumBytes = 1_048_576, TimeSpan? maximumAge = null, int maximumFiles = 5)
    {
        _paths = paths;
        _maximumBytes = maximumBytes;
        _maximumAge = maximumAge ?? TimeSpan.FromDays(7);
        _maximumFiles = maximumFiles;
        Directory.CreateDirectory(_paths.LogsDirectory);
        Prune();
    }

    public void Info(string eventName, string? detail = null) => Write("Information", eventName, detail);

    public void LogError(string eventName, Exception exception) => Write("Error", eventName, $"{exception.GetType().Name}: {exception.Message}");

    private void Write(string level, string eventName, string? detail)
    {
        lock (_gate)
        {
            string current = Path.Combine(_paths.LogsDirectory, "app.jsonl");
            if (File.Exists(current) && new FileInfo(current).Length >= _maximumBytes)
            {
                string rotated = Path.Combine(_paths.LogsDirectory, $"app-{DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture)}.jsonl");
                File.Move(current, rotated, true);
            }
            string line = JsonSerializer.Serialize(new
            {
                timestamp = DateTimeOffset.UtcNow,
                level,
                eventName = SensitiveDataRedactor.Redact(eventName),
                detail = SensitiveDataRedactor.Redact(detail),
            });
            File.AppendAllText(current, line + Environment.NewLine);
            Prune();
        }
    }

    private void Prune()
    {
        DateTime cutoff = DateTime.UtcNow - _maximumAge;
        FileInfo[] files = new DirectoryInfo(_paths.LogsDirectory).GetFiles("app*.jsonl")
            .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
        foreach (FileInfo file in files.Where((file, index) => index >= _maximumFiles || file.LastWriteTimeUtc < cutoff)) file.Delete();
    }
}
