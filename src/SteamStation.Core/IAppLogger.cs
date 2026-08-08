namespace SteamStation.Core;

public interface IAppLogger
{
    void Info(string eventName, string? detail = null);
    void LogError(string eventName, Exception exception);
}
