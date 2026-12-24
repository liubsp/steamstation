using System.Text.Json;
using System.Text.Json.Serialization;
using SteamStation.Core;

namespace SteamStation.Engine;

/// <summary>
/// What the engine and the tray app say to each other, one JSON object per line: commands on the engine's standard
/// input, its whole state on standard output after each change. The other side is app/src/protocol.rs; the files in
/// tests/fixtures/engine hold both to the same shape.
/// </summary>
internal static class Protocol
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "do")]
[JsonDerivedType(typeof(Refresh), "refresh")]
[JsonDerivedType(typeof(SettingsOpened), "settingsOpened")]
[JsonDerivedType(typeof(EnterPlay), "enterPlay")]
[JsonDerivedType(typeof(EnterDesktop), "enterDesktop")]
[JsonDerivedType(typeof(ToggleAutomatic), "toggleAutomatic")]
[JsonDerivedType(typeof(SetAutomatic), "setAutomatic")]
[JsonDerivedType(typeof(SetNotifications), "setNotifications")]
[JsonDerivedType(typeof(SetStartMinimized), "setStartMinimized")]
[JsonDerivedType(typeof(SetScreen), "setScreen")]
[JsonDerivedType(typeof(SetPins), "setPins")]
[JsonDerivedType(typeof(PinCurrent), "pinCurrent")]
[JsonDerivedType(typeof(EnableScreen), "enableScreen")]
[JsonDerivedType(typeof(AddSound), "addSound")]
[JsonDerivedType(typeof(RemoveSound), "removeSound")]
[JsonDerivedType(typeof(MoveSound), "moveSound")]
[JsonDerivedType(typeof(ForgetSound), "forgetSound")]
[JsonDerivedType(typeof(SetConnection), "setConnection")]
[JsonDerivedType(typeof(SetToken), "setToken")]
[JsonDerivedType(typeof(RemoveToken), "removeToken")]
[JsonDerivedType(typeof(CheckConnection), "checkConnection")]
[JsonDerivedType(typeof(SetRemote), "setRemote")]
[JsonDerivedType(typeof(SetHdmi), "setHdmi")]
[JsonDerivedType(typeof(TestPower), "testPower")]
[JsonDerivedType(typeof(TestInput), "testInput")]
[JsonDerivedType(typeof(ExportSettings), "exportSettings")]
[JsonDerivedType(typeof(ExportDiagnostics), "exportDiagnostics")]
[JsonDerivedType(typeof(PreviewImport), "previewImport")]
[JsonDerivedType(typeof(ApplyImport), "applyImport")]
[JsonDerivedType(typeof(CancelImport), "cancelImport")]
internal abstract record Command;

internal sealed record Refresh : Command;
internal sealed record SettingsOpened : Command;
internal sealed record EnterPlay : Command;
internal sealed record EnterDesktop : Command;
internal sealed record ToggleAutomatic : Command;
internal sealed record SetAutomatic(bool On) : Command;
internal sealed record SetNotifications(bool On) : Command;
internal sealed record SetStartMinimized(bool On) : Command;
internal sealed record SetScreen(string Id) : Command;
internal sealed record SetPins(Pins Pins) : Command;
internal sealed record PinCurrent : Command;
internal sealed record EnableScreen : Command;
internal sealed record AddSound(string Id) : Command;
internal sealed record RemoveSound(string Id) : Command;
internal sealed record MoveSound(string Id, int By) : Command;
internal sealed record ForgetSound(string Id) : Command;
internal sealed record SetConnection(string Url, bool AllowUntrusted) : Command;
internal sealed record SetToken(string Token) : Command
{
    // The generated text would carry the token into any log it reaches.
    public override string ToString() => nameof(SetToken);
}
internal sealed record RemoveToken : Command;
internal sealed record CheckConnection : Command;
internal sealed record SetRemote(string Id) : Command;
internal sealed record SetHdmi(int Number) : Command;
internal sealed record TestPower : Command;
internal sealed record TestInput : Command;
internal sealed record ExportSettings(string Path) : Command;
internal sealed record ExportDiagnostics(string Path) : Command;
internal sealed record PreviewImport(string Path) : Command;
internal sealed record ApplyImport : Command;
internal sealed record CancelImport : Command;

internal enum Mode { Desktop, Play }
internal enum Step { Screen, Connection, Remote, Power, Input }
internal enum ModeSource { None, Live, Saved }
internal enum CheckState { Idle, Running, Ok, Failed }

internal sealed record EngineState(
    Mode Mode,
    Mode? SwitchingTo,
    string Message,
    string? Problem,
    string? Health,
    bool Automatic,
    bool Notifications,
    bool StartMinimized,
    IReadOnlyList<SetupStep> Setup,
    IReadOnlyList<StatusLine> Status,
    ScreenState Screen,
    SoundState Sound,
    TvState Tv,
    string? Import,
    Notice? Notice);

internal sealed record SetupStep(Step Step, bool Done);

internal sealed record Pins(int? Width, int? Height, int? Rate, bool? Hdr);
internal sealed record Picture(int Width, int Height, int Rate, bool Hdr);
internal sealed record Resolution(int Width, int Height, IReadOnlyList<int> Rates);
internal sealed record Choice(string Id, string Name);

/// <param name="Source">Whether the resolutions were read from the screen now, saved from the last time it could be read, or are unknown.</param>
internal sealed record ScreenState(
    IReadOnlyList<Choice> Choices,
    string? Selected,
    bool Connected,
    bool Active,
    ModeSource Source,
    IReadOnlyList<Resolution> Resolutions,
    bool HdrSupported,
    Picture? Current,
    Pins Pins);

/// <param name="Connected">Null when the connected devices could not be read.</param>
internal sealed record SoundDevice(string Id, string Name, bool? Connected);
internal sealed record SoundState(IReadOnlyList<SoundDevice> Priority, IReadOnlyList<SoundDevice> Choices, string? Error);

internal sealed record Check(CheckState State, string Text)
{
    public static Check Idle { get; } = new(CheckState.Idle, string.Empty);
    public static Check Running(string text) => new(CheckState.Running, text);
    public static Check Finished(bool ok, string text) => new(ok ? CheckState.Ok : CheckState.Failed, text);
}

internal sealed record TvState(
    string Url,
    bool AllowUntrusted,
    bool TokenStored,
    IReadOnlyList<Choice> Remotes,
    string? Remote,
    int Hdmi,
    Check Connection,
    Check Power,
    Check Input);

/// <summary>The outcome of the last command that has one; a new <paramref name="Id"/> means it is new.</summary>
internal sealed record Notice(int Id, bool Ok, string Text);
