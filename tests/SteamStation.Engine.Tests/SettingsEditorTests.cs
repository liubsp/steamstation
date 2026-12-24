using System.Text.Json;
using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Providers;
using SteamStation.Windows.Diagnostics;
using SteamStation.Windows.Storage;
using Xunit;

namespace SteamStation.Engine.Tests;

public sealed class SettingsEditorTests : IDisposable
{
    private static readonly DisplayQuality Uhd120 = new(3840, 2160, 120, true);
    private static readonly DisplayQuality Hd60 = new(1920, 1080, 60, true);
    private static readonly DisplayEndpoint Desk = new("desk", "Desk", true, true, [Hd60], Hd60);
    private static readonly DisplayEndpoint Tv = new("tv", "TV", true, false, [Uhd120, Hd60], Uhd120, HdrSupported: true);
    private static readonly AudioDevice Speakers = new("speakers", "Speakers");
    private static readonly AudioDevice Receiver = new("receiver", "Receiver");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SteamStation.Tests", Guid.NewGuid().ToString("N"));
    private readonly Fakes _fakes = new();
    private readonly SerializedSettingsStore _store;
    private readonly SettingsEditor _editor;

    public SettingsEditorTests()
    {
        var paths = new LocalAppDataPaths(_root);
        _store = new(new AtomicJsonSettingsStore(paths));
        _editor = new(_store, new DpapiSecretStore(paths), _fakes, _fakes, _fakes, _fakes, new SettingsObservationSink(_store), new TransitionJournalStore(paths),
            new DiagnosticExporter(paths), new RollingJsonLineLogger(paths), () => _fakes.Switching, () => { });
    }

    private EngineState State => StateProjection.Build(_editor, new TrayStateController(), null, string.Empty, null);
    private IEnumerable<Step> Open => State.Setup.Where(step => !step.Done).Select(step => step.Step);

    private async Task SetUpAsync()
    {
        await _editor.LoadAsync();
        await _editor.RefreshAsync();
        await _editor.SetScreenAsync("tv");
        await _editor.SetConnectionAsync("http://ha.example:8123", false);
        await _editor.SetTokenAsync("example-token");
        await _editor.SetRemoteAsync("remote.tv");
        await _editor.TestPowerAsync();
        await _editor.TestInputAsync();
    }

    [Fact]
    public async Task ANewInstallationIsReadyOnceEverythingIsChosenAndTested()
    {
        await _editor.LoadAsync();
        await _editor.RefreshAsync();
        Assert.Equal([Step.Screen, Step.Connection, Step.Remote, Step.Power, Step.Input], Open);
        await SetUpAsync();
        Assert.Empty(Open);
        Assert.True(Setup.IsReady(await _store.LoadAsync(), _editor.TokenStored));
        Assert.Equal([new Choice("remote.tv", "Living room"), new Choice("remote.den", "remote.den")], State.Tv.Remotes);
    }

    [Fact]
    public async Task ChangingWhatWasTestedAsksForTheTestAgain()
    {
        await SetUpAsync();
        await _editor.SetHdmiAsync(3);
        Assert.Equal([Step.Input], Open);
        await _editor.SetRemoteAsync("remote.den");
        Assert.Equal([Step.Power, Step.Input], Open);
        _fakes.Reachable = false;
        await _editor.SetConnectionAsync("http://other.example:8123", false);
        Assert.Equal([Step.Connection, Step.Power, Step.Input], Open);
        Assert.Equal(CheckState.Failed, State.Tv.Connection.State);
    }

    [Fact]
    public async Task AFailedCheckKeepsAWorkingSetupReady()
    {
        await SetUpAsync();
        _fakes.Reachable = false;
        await _editor.CheckConnectionAsync();
        await _editor.TestPowerAsync();
        await _editor.TestInputAsync();
        Assert.Equal((CheckState.Failed, CheckState.Failed, CheckState.Failed), (State.Tv.Connection.State, State.Tv.Power.State, State.Tv.Input.State));
        Assert.Empty(Open);
        Assert.Equal("remote.tv", State.Tv.Remote);
        Assert.Contains(new Choice("remote.tv", "Living room"), State.Tv.Remotes);
    }

    [Fact]
    public async Task ATestWithoutAnAnswerFailsAndCanBeRepeated()
    {
        await SetUpAsync();
        _fakes.TimesOut = true;
        await _editor.TestPowerAsync();
        await _editor.TestInputAsync();
        Assert.Equal((CheckState.Failed, CheckState.Failed), (State.Tv.Power.State, State.Tv.Input.State));
        _fakes.TimesOut = false;
        await _editor.TestPowerAsync();
        await _editor.TestInputAsync();
        Assert.Equal((CheckState.Ok, CheckState.Ok), (State.Tv.Power.State, State.Tv.Input.State));
    }

    [Fact]
    public async Task TestsDoNotRunDuringASwitch()
    {
        await SetUpAsync();
        int before = _fakes.Tests;
        _fakes.Switching = true;
        await _editor.TestPowerAsync();
        await _editor.TestInputAsync();
        Assert.Equal(before, _fakes.Tests);
        Assert.False(State.Notice!.Ok);
    }

    [Fact]
    public async Task ARejectedAddressIsNotSaved()
    {
        await SetUpAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => _editor.SetConnectionAsync("ha.example", false));
        Assert.Equal("http://ha.example:8123", State.Tv.Url);
        Assert.Empty(Open);
    }

    [Fact]
    public async Task PinsFollowWhatTheScreenSupports()
    {
        await SetUpAsync();
        await _editor.SetPinsAsync(new(1920, 1080, 120, null));
        Assert.False(State.Notice!.Ok);
        Assert.Equal(new Pins(null, null, null, null), State.Screen.Pins);
        await _editor.PinCurrentAsync();
        Assert.Equal(new Pins(3840, 2160, 120, true), State.Screen.Pins);
    }

    [Fact]
    public async Task ThePictureModesStayKnownWhileTheScreenIsOff()
    {
        await SetUpAsync();
        Assert.Equal(ModeSource.Live, State.Screen.Source);
        _fakes.Screens = [Desk];
        await _editor.RefreshAsync();
        ScreenState screen = State.Screen;
        Assert.Equal((ModeSource.Saved, false, "tv"), (screen.Source, screen.Connected, screen.Selected));
        Assert.Equal([3840, 1920], screen.Resolutions.Select(size => size.Width));
        Assert.Contains(screen.Choices, choice => choice.Id == "tv");
        await _editor.SetPinsAsync(new(1920, 1080, 60, null));
        Assert.Equal(1920, State.Screen.Pins.Width);
    }

    [Fact]
    public async Task AnotherScreenStartsWithoutTheOldOnesPins()
    {
        await SetUpAsync();
        await _editor.PinCurrentAsync();
        await _editor.SetScreenAsync("desk");
        Assert.Equal(new Pins(null, null, null, null), State.Screen.Pins);
        Assert.Equal([1920], State.Screen.Resolutions.Select(size => size.Width));
    }

    [Fact]
    public async Task ASoundDeviceKeepsItsPlaceWhileUnpluggedAndCanBeForgotten()
    {
        await SetUpAsync();
        await _editor.AddSoundAsync("receiver");
        await _editor.AddSoundAsync("speakers");
        await _editor.MoveSoundAsync("speakers", -1);
        _fakes.Sounds = [Speakers];
        await _editor.RefreshAsync();
        Assert.Equal([new("speakers", "Speakers", true), new SoundDevice("receiver", "Receiver", false)], State.Sound.Priority);
        await _editor.RemoveSoundAsync("receiver");
        Assert.Equal([new SoundDevice("receiver", "Receiver", false)], State.Sound.Choices);
        await _editor.ForgetSoundAsync("receiver");
        Assert.Empty(State.Sound.Choices);
    }

    [Fact]
    public async Task ExportedSettingsImportWithTheScreenAndTestsOpenAgain()
    {
        await SetUpAsync();
        await _editor.AddSoundAsync("receiver");
        await _editor.PinCurrentAsync();
        await _editor.EditGeneralAsync(general => general with { MonitorSteamAutomatically = true });
        string file = Path.Combine(_root, "export.json");
        await _editor.ExportSettingsAsync(file);
        Assert.DoesNotContain("example-token", await File.ReadAllTextAsync(file), StringComparison.Ordinal);

        await _editor.RemoveSoundAsync("receiver");
        await _editor.SetConnectionAsync("http://other.example:8123", false);
        await _editor.PreviewImportAsync(file);
        Assert.NotNull(State.Import);
        Assert.Equal("http://other.example:8123", State.Tv.Url);
        await _editor.ApplyImportAsync();

        Assert.Null(State.Import);
        Assert.Equal("http://ha.example:8123", State.Tv.Url);
        Assert.Equal(["receiver"], State.Sound.Priority.Select(device => device.Id));
        Assert.False(State.Automatic);
        Assert.Null(State.Screen.Selected);
        Assert.Equal([Step.Screen, Step.Power, Step.Input], Open);
        await _editor.SetScreenAsync("tv");
        Assert.Equal(new Pins(3840, 2160, 120, true), State.Screen.Pins);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private sealed class Fakes : IDisplayController, IAudioOutputController, IControlProviderService, IDeviceTests
    {
        public bool Reachable { get; set; } = true;
        public bool Switching { get; set; }
        public bool TimesOut { get; set; }
        public int Tests { get; private set; }
        public IReadOnlyList<DisplayEndpoint> Screens { get; set; } = [Desk, Tv];
        public IReadOnlyList<AudioDevice> Sounds { get; set; } = [Speakers, Receiver];

        Task<IReadOnlyList<DisplayEndpoint>> IDisplayController.EnumerateAsync(CancellationToken cancellationToken) => Task.FromResult(Screens);
        Task<IReadOnlyList<AudioDevice>> IAudioOutputController.EnumerateAsync(CancellationToken cancellationToken) => Task.FromResult(Sounds);
        public Task SwitchAsync(StationMode mode, string expectedDisplayId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DisplayQuality> EnsurePinnedQualityAsync(string displayId, DisplayQualityPin pins, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ParkPointerAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> GetDefaultIdAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetDefaultAsync(string deviceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ProviderDescriptor Descriptor => throw new NotSupportedException();
        public ProviderValidationResult Validate(AppSettings settings) => throw new NotSupportedException();
        public Task<ProviderTestResult> TestEntityAsync(string entityId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ProviderTestResult> TestAsync(CancellationToken cancellationToken) => Task.FromResult(new ProviderTestResult(Reachable, Reachable ? "Connected" : "Unreachable"));
        public Task<IReadOnlyList<EntitySuggestion>> DiscoverAsync(ProviderCapabilities required, CancellationToken cancellationToken)
        {
            static EntitySuggestion Remote(string id, string? name) => new(new(id, "off", name, null, 4, [], default(JsonElement)), 1, ProviderCapabilities.CanSendRemoteKeys, string.Empty);
            return Task.FromResult<IReadOnlyList<EntitySuggestion>>([Remote("remote.tv", "Living room"), Remote("remote.den", null)]);
        }

        public Task<PowerResult> TestPowerAsync(AppSettings settings, CancellationToken token = default) { Tests++; return TimesOut ? Task.FromException<PowerResult>(new TaskCanceledException()) : Task.FromResult(new PowerResult(Reachable, "off")); }
        public Task<InputResult> TestInputAsync(AppSettings settings, CancellationToken token = default) { Tests++; return TimesOut ? Task.FromException<InputResult>(new TaskCanceledException()) : Task.FromResult(new InputResult(Reachable)); }
    }
}
