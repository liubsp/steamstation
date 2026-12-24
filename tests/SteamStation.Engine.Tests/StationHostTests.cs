using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Triggers.Steam;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Storage;
using Xunit;

namespace SteamStation.Engine.Tests;

/// <summary>Runs the whole engine through its input and output, with the screens, Steam and Home Assistant replaced.</summary>
public sealed class StationHostTests : IDisposable
{
    private static readonly DisplayQuality Hd60 = new(1920, 1080, 60, false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SteamStation.Tests", Guid.NewGuid().ToString("N"));
    private readonly AnonymousPipeServerStream _input = new(PipeDirection.Out);
    private readonly Room _room = new();
    private readonly States _states = new();
    private readonly HomeAssistant _homeAssistant = new();
    private Task _engine = Task.CompletedTask;

    private async Task StartAsync(bool automatic, bool ready = true)
    {
        var paths = new LocalAppDataPaths(_root);
        await new DpapiSecretStore(paths).SetHomeAssistantTokenAsync("example-token");
        await new AtomicJsonSettingsStore(paths).SaveAsync(new()
        {
            General = new() { MonitorSteamAutomatically = automatic },
            Displays = new() { TargetDisplayId = "tv", CalibrationRequired = false },
            Control = new() { BaseUrl = _homeAssistant.Address, ConnectionVerified = true, PowerVerified = ready, PowerEntityId = "remote.tv", StateEntityId = "remote.tv" },
            Input = new() { ProviderId = Setup.ControlProvider, RemoteEntityId = "remote.tv", SelectionVerified = true },
            Timings = new() { PowerCommandDelaySeconds = 0, PowerOffInitialDelaySeconds = 0, PowerOffStableSeconds = 0 },
        });
        var reader = new StreamReader(new AnonymousPipeClientStream(PipeDirection.In, _input.ClientSafePipeHandle));
        _engine = Task.Run(() =>
        {
            var loop = new EngineLoop(_ => { });
            using var host = new StationHost(loop, paths, new RollingJsonLineLogger(paths), _states, _room, _room, _room);
            loop.Run(() => host.RunAsync(reader));
        });
    }

    private Task StopAsync()
    {
        _input.Dispose();
        return _engine.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task EndingTheInputWhileEnteringPlayModeBringsTheDesktopBack()
    {
        _homeAssistant.TurnsOn = false;
        _room.BigPicture = true;
        await StartAsync(automatic: true);
        await _homeAssistant.CalledAsync("turn_on");
        await StopAsync();
        Assert.Equal([StationMode.Desktop], _room.Switches);
        await _homeAssistant.CalledAsync("turn_off");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartedDuringAPlaySessionItOnlyReturnsToTheDesktop(bool automatic)
    {
        _room.Show("tv");
        _room.BigPicture = true;
        await StartAsync(automatic);
        Assert.Equal(Mode.Play, (await _states.NextAsync(_ => true)).Mode);
        // Longer than it takes to notice Big Picture.
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Empty(_room.Switches);
        _room.BigPicture = false;
        await _states.NextAsync(state => state is { Mode: Mode.Desktop, SwitchingTo: null, Problem: null });
        Assert.Equal([StationMode.Desktop], _room.Switches);
        await StopAsync();
    }

    [Fact]
    public async Task AFailedPlayModeEndsOnTheDesktop()
    {
        _homeAssistant.Refuses = true;
        _room.BigPicture = true;
        await StartAsync(automatic: true);
        EngineState failed = await _states.NextAsync(state => state.Problem is not null);
        Assert.Equal((Mode.Desktop, null), (failed.Mode, failed.SwitchingTo));
        await StopAsync();
    }

    [Fact]
    public async Task AutomaticSwitchingIsNotTurnedOffSilently()
    {
        await StartAsync(automatic: true, ready: false);
        EngineState state = await _states.NextAsync(state => !state.Automatic);
        Assert.False(state.Notice!.Ok);
        await StopAsync();
    }

    public void Dispose()
    {
        _input.Dispose();
        _homeAssistant.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>What the engine published, in order.</summary>
    private sealed class States : TextWriter
    {
        private readonly BlockingCollection<EngineState> _lines = [];
        public override Encoding Encoding => Encoding.UTF8;
        public override void WriteLine(string? value) => _lines.Add(JsonSerializer.Deserialize<EngineState>(value!, Protocol.Json)!);

        public Task<EngineState> NextAsync(Func<EngineState, bool> wanted) => Task.Run(() =>
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return _lines.GetConsumingEnumerable(limit.Token).First(wanted);
        });
    }

    /// <summary>A desk screen, a TV and Steam.</summary>
    private sealed class Room : IDisplayController, IAudioOutputController, ISteamWindowObservationSource
    {
        private volatile string _shown = "desk";
        private volatile bool _bigPicture;
        private Action? _changed;
        public ConcurrentQueue<StationMode> Switches { get; } = [];
        public bool BigPicture { set { _bigPicture = value; _changed?.Invoke(); } }
        public void Show(string display) => _shown = display;

        Task<IReadOnlyList<DisplayEndpoint>> IDisplayController.EnumerateAsync(CancellationToken cancellationToken)
        {
            DisplayEndpoint Screen(string id) => new(id, id, _shown == id, _shown == id, [Hd60], _shown == id ? Hd60 : null);
            return Task.FromResult<IReadOnlyList<DisplayEndpoint>>([Screen("desk"), Screen("tv")]);
        }

        public Task SwitchAsync(StationMode mode, string expectedDisplayId, CancellationToken cancellationToken)
        {
            Switches.Enqueue(mode);
            Show(mode == StationMode.Target ? "tv" : "desk");
            return Task.CompletedTask;
        }

        public Task<DisplayQuality> EnsurePinnedQualityAsync(string displayId, DisplayQualityPin pins, CancellationToken cancellationToken) => Task.FromResult(Hd60);
        public Task ParkPointerAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        Task<IReadOnlyList<AudioDevice>> IAudioOutputController.EnumerateAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AudioDevice>>([]);
        public Task<string?> GetDefaultIdAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task SetDefaultAsync(string deviceId, CancellationToken cancellationToken) => Task.CompletedTask;

        public IReadOnlyList<SteamWindowSnapshot> Capture() => _bigPicture ? [new("steam", [], "SDL_app", "Steam Big Picture", true)] : [];
        public IDisposable Subscribe(Action changed)
        {
            _changed = changed;
            return Stream.Null;
        }
    }

    /// <summary>A Home Assistant with one TV remote.</summary>
    private sealed class HomeAssistant : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly BlockingCollection<string> _calls = [];
        private volatile string _state = "off";

        public HomeAssistant()
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            }
            _listener.Prefixes.Add(Address);
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public string Address { get; }
        public bool TurnsOn { get; set; } = true;
        public bool Refuses { get; set; }

        public Task<string> CalledAsync(string service) => Task.Run(() =>
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return _calls.GetConsumingEnumerable(limit.Token).First(call => call == service);
        });

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException) { return; }
                string last = context.Request.Url!.Segments[^1];
                if (context.Request.HttpMethod == "POST")
                {
                    _calls.Add(last);
                    if (last == "turn_on" && TurnsOn) _state = "on";
                    if (last == "turn_off") _state = "off";
                    if (Refuses) context.Response.StatusCode = 500;
                }
                context.Response.Close(Encoding.UTF8.GetBytes(last == "states" ? "[]" : $$"""{"message":"ok","state":"{{_state}}"}"""), willBlock: false);
            }
        }

        public void Dispose() => _listener.Close();
    }
}
