using SteamStation.Core.Audio;
using SteamStation.Core.Automation;
using SteamStation.Core.Configuration;
using Xunit;

namespace SteamStation.Core.Tests;

public sealed class SettingsObservationSinkTests
{
    private static readonly AudioDevice Dac = new("dac", "Desk interface");
    private static readonly AudioDevice Tv = new("tv", "Screen speakers");

    [Fact]
    public async Task KnownDevicesUnionByIdRefreshNamesAndNeverRemoveAbsentOnes()
    {
        var store = new MemoryStore(new() { Audio = new() { Priority = [Tv], Known = [Tv, Dac with { Name = "Old name" }] } });
        var sink = new SettingsObservationSink(new SerializedSettingsStore(store));
        await sink.ObserveAudioDevicesAsync([Dac, new("new", "New device")], default);
        AudioSettings audio = store.Current.Audio;
        Assert.Equal(["tv", "dac", "new"], audio.Known.Select(device => device.Id));
        Assert.Equal("Desk interface", audio.Known.Single(device => device.Id == "dac").Name);
        Assert.Equal([Tv], audio.Priority);
    }

    [Fact]
    public async Task DisplaySnapshotReplacesThePreviousOneButNeverWithAnEmptyMode()
    {
        var store = new MemoryStore(new() { Displays = new() { KnownModes = [new(1280, 720, 30, false)] } });
        var sink = new SettingsObservationSink(new SerializedSettingsStore(store));
        await sink.ObserveDisplayAsync(new("play", "Play", true, false, [new(3840, 2160, 120, true)], HdrSupported: true), default);
        Assert.Equal([new DisplayQuality(3840, 2160, 120, true)], store.Current.Displays.KnownModes);
        Assert.True(store.Current.Displays.KnownHdrSupported);
        await sink.ObserveDisplayAsync(new("play", "Play", true, false, []), default);
        Assert.Single(store.Current.Displays.KnownModes);
    }

    [Fact]
    public async Task ObservationsPreserveConcurrentUiEditsAndAreNotLostThemselves()
    {
        var store = new MemoryStore(new()) { Delay = true };
        var serialized = new SerializedSettingsStore(store);
        var sink = new SettingsObservationSink(serialized);
        Task[] work =
        [
            serialized.UpdateAsync(settings => settings with { General = settings.General with { SetupCompleted = true } }),
            sink.SetPendingAudioRestoreAsync("previous", default),
            sink.ObserveAudioDevicesAsync([Dac], default),
        ];
        await Task.WhenAll(work);
        Assert.True(store.Current.General.SetupCompleted);
        Assert.Equal("previous", store.Current.Audio.PendingRestoreDeviceId);
        Assert.Equal([Dac], store.Current.Audio.Known);
    }

    [Fact]
    public async Task ObservationsThatChangeNothingWriteNothing()
    {
        var store = new MemoryStore(new() { Audio = new() { Known = [Dac], PendingRestoreDeviceId = "p" }, Displays = new() { KnownModes = [new(1920, 1080, 60, false)] } });
        var sink = new SettingsObservationSink(new SerializedSettingsStore(store));
        await sink.ObserveAudioDevicesAsync([Dac], default);
        await sink.SetPendingAudioRestoreAsync("p", default);
        await sink.ObserveDisplayAsync(new("play", "Play", true, false, [new(1920, 1080, 60, false)]), default);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void TakeObservationsKeepsPageEditsButUsesStoredObservationFields()
    {
        AppSettings page = new() { General = new() { SetupCompleted = true }, Audio = new() { Priority = [Tv], Known = [], PendingRestoreDeviceId = "stale" }, Displays = new() { PinnedWidth = 1920, KnownModes = [] } };
        AppSettings stored = new() { Audio = new() { Priority = [], Known = [Dac], PendingRestoreDeviceId = "fresh" }, Displays = new() { KnownModes = [new(3840, 2160, 120, true)], KnownHdrSupported = true } };
        AppSettings merged = SettingsMerge.TakeObservations(page, stored);
        Assert.True(merged.General.SetupCompleted);
        Assert.Equal([Tv], merged.Audio.Priority);
        Assert.Equal(1920, merged.Displays.PinnedWidth);
        Assert.Equal([Dac], merged.Audio.Known);
        Assert.Equal("fresh", merged.Audio.PendingRestoreDeviceId);
        Assert.Equal(stored.Displays.KnownModes, merged.Displays.KnownModes);
        Assert.True(merged.Displays.KnownHdrSupported);
    }
    private sealed class MemoryStore(AppSettings initial) : ISettingsStore
    {
        public AppSettings Current { get; private set; } = initial;
        public bool Delay { get; init; }
        public string? LastRecoveryMessage => null;
        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) { AppSettings snapshot = Current; if (Delay) await Task.Delay(20, cancellationToken); return snapshot; }
        public int Saves { get; private set; }
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) { Current = settings; Saves++; return Task.CompletedTask; }
    }
}
