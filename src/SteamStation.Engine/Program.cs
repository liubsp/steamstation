using System.Text;
using SteamStation.Triggers.Steam;
using SteamStation.Windows.Audio;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Displays;
using SteamStation.Windows.Storage;

namespace SteamStation.Engine;

internal static class Program
{
    private static void Main()
    {
        // Another folder keeps a test run away from the installed app's settings.
        var paths = new LocalAppDataPaths(Environment.GetEnvironmentVariable("STEAMSTATION_DATA") is { Length: > 0 } folder ? folder : null);
        var logger = new RollingJsonLineLogger(paths);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception) logger.LogError("DomainUnhandledException", exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.LogError("TaskUnhandledException", args.Exception);
            args.SetObserved();
        };

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        StationHost? host = null;
        var loop = new EngineLoop(exception => host?.ReportFault("EngineUnhandledException", exception, "Something went wrong. Export the diagnostics in Settings to see what."));
        using (host = new StationHost(loop, paths, logger, output, new WindowsDisplayController(), new WindowsAudioOutputController(), new NativeSteamWindowObservationSource())) loop.Run(() => host.RunAsync(input));
    }
}
