using SteamStation.Core;
using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;

namespace SteamStation.Engine;

/// <summary>Builds what the tray app shows from what the engine knows.</summary>
internal static class StateProjection
{
    public static EngineState Build(SettingsEditor editor, TrayStateController station, StationMode? switchingTo, string message, HealthStatus? health)
    {
        AppSettings settings = editor.Settings;
        return new(
            station.Settled == ApplicationVisualState.TargetActive ? Mode.Play : Mode.Desktop,
            switchingTo switch { StationMode.Target => Mode.Play, StationMode.Desktop => Mode.Desktop, _ => null },
            message,
            station.FailureReason,
            station.HealthReason,
            settings.General.MonitorSteamAutomatically,
            settings.General.ShowNotifications,
            settings.General.StartMinimizedToTray,
            Setup.Steps(settings, editor.TokenStored),
            StatusPanel.Build(new(settings, health, station.PlayOutcome, station.DesktopOutcome, editor.PlayScreenConnected, editor.Journal, null, station.IsTransitioning)),
            Screen(editor),
            Sound(editor),
            Tv(editor),
            editor.ImportSummary,
            editor.Notice);
    }

    /// <summary>The picture modes to choose from: the play screen's own while it can be read, else those last seen.</summary>
    public static (ModeSource Source, IReadOnlyList<DisplayQuality> Modes, bool Hdr) PlayModes(SettingsEditor editor)
    {
        DisplaySettings saved = editor.Settings.Displays;
        return editor.PlayScreen is { Active: true, Current: not null, Modes.Count: > 0 } screen ? (ModeSource.Live, screen.Modes, screen.HdrSupported)
            : saved.KnownModes.Count > 0 ? (ModeSource.Saved, saved.KnownModes, saved.KnownHdrSupported)
            : (ModeSource.None, [], false);
    }

    private static ScreenState Screen(SettingsEditor editor)
    {
        DisplaySettings saved = editor.Settings.Displays;
        string? selected = saved.CalibrationRequired || string.IsNullOrWhiteSpace(saved.TargetDisplayId) ? null : saved.TargetDisplayId;
        DisplayEndpoint? screen = selected is null ? null : editor.PlayScreen;
        var choices = editor.Displays.Select(display => new Choice(display.StableId, display.FriendlyName)).ToList();
        if (selected is not null && screen is null) choices.Add(new(selected, "Saved play screen (not connected)"));
        (ModeSource source, IReadOnlyList<DisplayQuality> modes, bool hdr) = selected is null ? (ModeSource.None, [], false) : PlayModes(editor);
        return new(
            choices,
            screen?.StableId ?? selected,
            screen is not null,
            screen?.Active == true,
            source,
            [.. modes.GroupBy(mode => (mode.Width, mode.Height)).OrderByDescending(size => (long)size.Key.Width * size.Key.Height)
                .Select(size => new Resolution(size.Key.Width, size.Key.Height, [.. size.Select(mode => mode.RefreshRate).Distinct().OrderDescending()]))],
            hdr,
            source == ModeSource.Live && screen!.Current is { } now ? new(now.Width, now.Height, now.RefreshRate, now.Hdr) : null,
            new(saved.PinnedWidth, saved.PinnedHeight, saved.PinnedRefreshRate, saved.PinnedHdr));
    }

    private static SoundState Sound(SettingsEditor editor)
    {
        AudioSettings saved = editor.Settings.Audio;
        static SoundDevice[] Devices(IReadOnlyList<AudioChoice> list) => [.. list.Select(choice => new SoundDevice(choice.Device.Id, choice.Device.Name, choice.Connected))];
        return new(Devices(AudioDeviceLists.Annotate(saved.Priority, editor.Sounds)), Devices(AudioDeviceLists.AddChoices(editor.Sounds, saved.Known, saved.Priority)), editor.SoundError);
    }

    private static TvState Tv(SettingsEditor editor)
    {
        AppSettings settings = editor.Settings;
        string? remote = settings.Input.ProviderId == Setup.ControlProvider && !string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) ? settings.Input.RemoteEntityId : null;
        IReadOnlyList<Choice> remotes = remote is null || editor.Remotes.Any(item => item.Id == remote) ? editor.Remotes : [.. editor.Remotes, new(remote, settings.Input.RemoteEntityName ?? remote)];
        // Two integrations of one TV can give it the same name twice.
        remotes = [.. remotes.Select(item => remotes.Count(other => other.Name == item.Name) > 1 ? item with { Name = $"{item.Name} ({item.Id})" } : item)];
        return new(settings.Control.BaseUrl, settings.Control.AllowUntrustedCertificate, editor.TokenStored, remotes, remote, settings.Input.TclHdmiNumber, editor.Connection, editor.Power, editor.Input);
    }
}
