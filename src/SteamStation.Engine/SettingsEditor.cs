using System.Text.Json;
using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.Windows.Migration;

namespace SteamStation.Engine;

/// <summary>The device tests, which switch the real TV.</summary>
internal interface IDeviceTests
{
    Task<PowerResult> TestPowerAsync(AppSettings settings, CancellationToken token = default);
    Task<InputResult> TestInputAsync(AppSettings settings, CancellationToken token = default);
}

/// <summary>Carries out the commands that change settings, and keeps what Settings shows about this PC and the TV.</summary>
internal sealed class SettingsEditor(
    SerializedSettingsStore store,
    ISecretStore secrets,
    IDisplayController displays,
    IAudioOutputController audio,
    IControlProviderService control,
    IDeviceTests tests,
    IStationObservations observations,
    ITransitionJournalStore journal,
    IDiagnosticExporter diagnostics,
    IAppLogger logger,
    Func<bool> isSwitching,
    Action changed)
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private AppSettings? _import;
    private int _notices;
    private int _connectionVersion;
    private int _testVersion;

    public AppSettings Settings { get; private set; } = new();
    public bool TokenStored { get; private set; }
    public IReadOnlyList<DisplayEndpoint> Displays { get; private set; } = [];
    /// <summary>Null when the displays could not be read.</summary>
    public bool? PlayScreenConnected { get; private set; }
    public IReadOnlyList<AudioDevice>? Sounds { get; private set; }
    public string? SoundError { get; private set; }
    public TransitionJournal? Journal { get; private set; }
    public IReadOnlyList<Choice> Remotes { get; private set; } = [];
    public Check Connection { get; private set; } = Check.Idle;
    public Check Power { get; private set; } = Check.Idle;
    public Check Input { get; private set; } = Check.Idle;
    public string? ImportSummary { get; private set; }
    public Notice? Notice { get; private set; }

    public async Task LoadAsync()
    {
        Settings = await store.LoadAsync();
        TokenStored = await secrets.HasHomeAssistantTokenAsync();
        if (store.LastRecoveryMessage is { } recovered) Notify(false, recovered);
    }

    /// <summary>Reads again everything that can change without a command: screens, sound devices, the last results.</summary>
    public async Task RefreshAsync()
    {
        Settings = await store.LoadAsync();
        TokenStored = await secrets.HasHomeAssistantTokenAsync();
        try
        {
            Displays = await displays.EnumerateAsync();
            DisplayEndpoint? play = PlayScreen;
            PlayScreenConnected = play is not null;
            if (play is { Active: true, Current: not null })
            {
                await observations.ObserveDisplayAsync(play, CancellationToken.None);
                Settings = await store.LoadAsync();
            }
        }
        catch (Exception exception)
        {
            PlayScreenConnected = null;
            logger.LogError("DisplayReadFailed", exception);
        }
        try
        {
            Sounds = await audio.EnumerateAsync(CancellationToken.None);
            SoundError = null;
        }
        catch (Exception exception) { (Sounds, SoundError) = (null, exception.Message); }
        try { Journal = await journal.LoadAsync(); }
        catch (Exception exception) { logger.LogError("JournalReadFailed", exception); }
        changed();
    }

    /// <summary>Checks Home Assistant when Settings opens, so that the page shows what works now.</summary>
    public Task CheckConnectionIfConfiguredAsync() =>
        TokenStored && Settings.Control.BaseUrl.Length > 0 && Connection.State is not (CheckState.Ok or CheckState.Running) ? CheckConnectionAsync() : Task.CompletedTask;

    public DisplayEndpoint? PlayScreen => Displays.FirstOrDefault(display => SameId(display.StableId, Settings.Displays.TargetDisplayId));

    public void Notify(bool ok, string text)
    {
        Notice = new(++_notices, ok, text);
        changed();
    }

    public async Task EditAsync(Func<AppSettings, AppSettings> edit)
    {
        Settings = await store.UpdateAsync(edit);
        changed();
    }

    public Task EditGeneralAsync(Func<GeneralSettings, GeneralSettings> edit) => EditAsync(settings => settings with { General = edit(settings.General) });

    // Screen

    public async Task SetScreenAsync(string id)
    {
        await EditAsync(settings => settings with
        {
            // What was pinned and seen belongs to the screen it came from.
            Displays = SameId(settings.Displays.TargetDisplayId, id)
                ? settings.Displays with { CalibrationRequired = false }
                : new DisplaySettings { TargetDisplayId = id, CalibrationRequired = false },
        });
        await RefreshAsync();
    }

    public Task SetPinsAsync(Pins pins)
    {
        IReadOnlyList<DisplayQuality> modes = StateProjection.PlayModes(this).Modes;
        bool sized = pins.Width is not null && pins.Height is not null;
        // A size or rate already pinned may stay, even if the screen no longer lists it.
        DisplaySettings current = Settings.Displays;
        bool unchanged = pins.Width == current.PinnedWidth && pins.Height == current.PinnedHeight && pins.Rate == current.PinnedRefreshRate;
        if (!unchanged && (sized || pins.Rate is not null) &&
            !modes.Any(mode => (!sized || mode.Width == pins.Width && mode.Height == pins.Height) && (pins.Rate is null || mode.RefreshRate == pins.Rate)))
        {
            Notify(false, "The play screen does not support that resolution and refresh rate together.");
            return Task.CompletedTask;
        }
        return EditAsync(settings => settings with
        {
            Displays = settings.Displays with { PinnedWidth = pins.Width, PinnedHeight = pins.Height, PinnedRefreshRate = pins.Rate, PinnedHdr = pins.Hdr },
        });
    }

    public Task PinCurrentAsync() => PlayScreen?.Current is { } picture
        ? SetPinsAsync(new(picture.Width, picture.Height, picture.RefreshRate, PlayScreen.HdrSupported ? picture.Hdr : null))
        : Task.CompletedTask;

    public async Task EnableScreenAsync()
    {
        if (PlayScreen is not { Active: false } screen || Refuse()) return;
        await displays.EnableAsync(screen.StableId, CancellationToken.None);
        await RefreshAsync();
    }

    // Sound

    public Task AddSoundAsync(string id)
    {
        AudioDevice? device = (Sounds ?? []).Concat(Settings.Audio.Known).FirstOrDefault(device => SameId(device.Id, id));
        if (device is null) return Task.CompletedTask;
        bool connected = Sounds?.Contains(device) == true;
        return EditAudioAsync(sound => sound with
        {
            Priority = AudioDeviceLists.Append(sound.Priority, device),
            Known = connected ? AudioDeviceLists.Append(sound.Known, device) : sound.Known,
        });
    }

    public Task RemoveSoundAsync(string id) => EditAudioAsync(sound => sound with { Priority = AudioDeviceLists.Remove(sound.Priority, id) });

    public Task MoveSoundAsync(string id, int by) => EditAudioAsync(sound =>
        sound with { Priority = AudioDeviceLists.Move(sound.Priority, sound.Priority.ToList().FindIndex(device => SameId(device.Id, id)), by) });

    public Task ForgetSoundAsync(string id) => EditAudioAsync(sound => sound with { Known = AudioDeviceLists.Remove(sound.Known, id) });

    private Task EditAudioAsync(Func<AudioSettings, AudioSettings> edit) => EditAsync(settings => settings with { Audio = edit(settings.Audio) });

    // TV control

    public async Task SetConnectionAsync(string url, bool allowUntrusted)
    {
        url = url.Trim();
        if (url == Settings.Control.BaseUrl && allowUntrusted == Settings.Control.AllowUntrustedCertificate) return;
        await EditAsync(settings => settings with { Control = settings.Control with { BaseUrl = url, AllowUntrustedCertificate = allowUntrusted, ConnectionVerified = false, PowerVerified = false } });
        await ConnectionChangedAsync();
    }

    public async Task SetTokenAsync(string token)
    {
        await EditAsync(settings => settings with { Control = settings.Control with { ConnectionVerified = false, PowerVerified = false } });
        await secrets.SetHomeAssistantTokenAsync(token.Trim());
        TokenStored = true;
        Notify(true, "Access token stored for this Windows account.");
        await ConnectionChangedAsync();
    }

    public async Task RemoveTokenAsync()
    {
        await secrets.DeleteHomeAssistantTokenAsync();
        TokenStored = false;
        await EditAsync(settings => settings with { Control = settings.Control with { ConnectionVerified = false } });
        await ConnectionChangedAsync();
    }

    private Task ConnectionChangedAsync()
    {
        _connectionVersion++;
        Connection = Check.Idle;
        Remotes = [];
        changed();
        return CheckConnectionIfConfiguredAsync();
    }

    /// <summary>Checks the connection and lists the remotes it offers.</summary>
    public async Task CheckConnectionAsync()
    {
        int version = ++_connectionVersion;
        Connection = Check.Running("Connecting to Home Assistant…");
        changed();
        Check outcome;
        IReadOnlyList<Choice> remotes = [];
        try
        {
            ProviderTestResult result = await control.TestAsync(CancellationToken.None);
            if (result.Success)
            {
                IReadOnlyList<EntitySuggestion> found = await control.DiscoverAsync(ProviderCapabilities.CanSendRemoteKeys, CancellationToken.None);
                remotes = [.. found.Select(item => new Choice(item.Entity.EntityId, item.Entity.FriendlyName ?? item.Entity.EntityId))];
            }
            outcome = Check.Finished(result.Success, !result.Success ? result.Message : remotes.Count switch
            {
                0 => "Connected, but Home Assistant has no compatible TV remote.",
                1 => "Connected. 1 TV remote found.",
                int count => $"Connected. {count} TV remotes found.",
            });
        }
        catch (Exception exception) { outcome = Check.Finished(false, exception.Message); }
        if (version != _connectionVersion) return;
        Connection = outcome;
        Remotes = remotes;
        string? name = remotes.FirstOrDefault(remote => remote.Id == Settings.Input.RemoteEntityId)?.Name;
        if (outcome.State == CheckState.Ok)
            await EditAsync(settings => settings with
            {
                Control = settings.Control with { ConnectionVerified = true },
                Input = name is null ? settings.Input : settings.Input with { RemoteEntityName = name },
            });
        changed();
    }

    public async Task SetRemoteAsync(string id)
    {
        if (id == Settings.Input.RemoteEntityId && Settings.Input.ProviderId == Setup.ControlProvider) return;
        string? name = Remotes.FirstOrDefault(remote => remote.Id == id)?.Name;
        ForgetTests();
        await EditAsync(settings => settings with
        {
            Control = settings.Control with { PowerEntityId = id, StateEntityId = id, PowerVerified = false },
            Input = settings.Input with { ProviderId = Setup.ControlProvider, RemoteEntityId = id, RemoteEntityName = name, SelectionVerified = false },
        });
    }

    public async Task SetHdmiAsync(int number)
    {
        if (number is < 1 or > 4 || number == Settings.Input.TclHdmiNumber) return;
        ForgetTests();
        await EditAsync(settings => settings with { Input = settings.Input with { TclHdmiNumber = number, SelectionVerified = false } });
    }

    // Nothing cancels a test, so a cancellation is Home Assistant's own time limit.
    private const string TestTimedOut = "Home Assistant did not answer in time.";

    private void ForgetTests()
    {
        _testVersion++;
        Power = Input = Check.Idle;
    }

    public async Task TestPowerAsync()
    {
        if (Refuse()) return;
        int version = _testVersion;
        Power = Check.Running("Turning the TV on and off again. This takes about a minute…");
        changed();
        PowerResult result;
        try { result = await tests.TestPowerAsync(Settings); }
        catch (OperationCanceledException) { result = new(false, "unknown", TestTimedOut); }
        if (version != _testVersion) return;
        Power = Check.Finished(result.Success, result.Success ? "The TV turned on and off as asked." : result.Error ?? "The TV did not respond as expected.");
        // A failure now does not undo what has worked before: the TV may only be out of reach for a moment.
        if (result.Success) await EditAsync(settings => settings with { Control = settings.Control with { PowerVerified = true } });
        await RefreshAsync();
    }

    public async Task TestInputAsync()
    {
        if (Refuse()) return;
        int version = _testVersion;
        Input = Check.Running($"Selecting HDMI {Settings.Input.TclHdmiNumber}…");
        changed();
        InputResult result;
        try { result = await tests.TestInputAsync(Settings); }
        catch (OperationCanceledException) { result = new(false, TestTimedOut); }
        if (version != _testVersion) return;
        Input = Check.Finished(result.Success, result.Success ? $"HDMI {Settings.Input.TclHdmiNumber} was selected. Check that the TV shows this PC." : result.Error ?? "The TV did not take the HDMI selection.");
        if (result.Success) await EditAsync(settings => settings with { Input = settings.Input with { SelectionVerified = true } });
        changed();
    }

    // Two things driving the TV and the screens at once would undo each other.
    private bool Refuse()
    {
        if (isSwitching()) Notify(false, "Wait until the switch is finished.");
        else if (Power.State == CheckState.Running || Input.State == CheckState.Running) Notify(false, "Wait until the running test is finished.");
        else return false;
        return true;
    }

    /// <summary>A successful switch proves that everything it used works.</summary>
    public Task SwitchSucceededAsync() => EditAsync(settings => settings with
    {
        Control = settings.Control with { ConnectionVerified = true, PowerVerified = true },
        Input = settings.Input with { SelectionVerified = true },
    });

    // Files

    public async Task ExportSettingsAsync(string path)
    {
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(await store.LoadAsync(), SnapshotJson));
        Notify(true, "Settings saved. The Home Assistant token is not in the file.");
    }

    public async Task ExportDiagnosticsAsync(string path)
    {
        string generated = await diagnostics.ExportAsync();
        try { File.Copy(generated, path, overwrite: true); }
        finally { File.Delete(generated); }
        Notify(true, "Diagnostics saved. Tokens are left out.");
    }

    public async Task PreviewImportAsync(string path)
    {
        SettingsImport preview = await SettingsImporter.PreviewAsync(path);
        (_import, ImportSummary) = (preview.Settings, preview.Summary);
        changed();
    }

    public async Task ApplyImportAsync()
    {
        if (_import is not { } imported) return;
        await CancelImportAsync();
        await EditAsync(current => imported with { Audio = imported.Audio with { PendingRestoreDeviceId = current.Audio.PendingRestoreDeviceId } });
        ForgetTests();
        await RefreshAsync();
        Notify(true, "Settings imported. Choose the play screen and run the TV tests again.");
        await ConnectionChangedAsync();
    }

    public Task CancelImportAsync()
    {
        (_import, ImportSummary) = (null, null);
        changed();
        return Task.CompletedTask;
    }

    private static bool SameId(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
