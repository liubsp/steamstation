using SteamStation.Core.Providers;
using SteamStation.GoogleTv;

namespace SteamStation.Tcl;

public sealed record TclInputTiming(TimeSpan StartDelay, TimeSpan OverlayDelay, TimeSpan KeyDelay);

public sealed class TclGoogleTvInputProvider : IInputProvider
{
    private readonly IRemoteKeySender _sender;
    private readonly int _hdmi;
    private readonly TclInputTiming _timing;
    private readonly TimeProvider _time;
    public TclGoogleTvInputProvider(IRemoteKeySender sender, int hdmi, TclInputTiming timing, TimeProvider? timeProvider = null)
    {
        if (hdmi is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(hdmi));
        (_sender, _hdmi, _timing, _time) = (sender, hdmi, timing, timeProvider ?? TimeProvider.System);
    }
    public ProviderCapabilities Capabilities => ProviderCapabilities.CanSendRemoteKeys | ProviderCapabilities.CanNavigateInputs;
    public async Task<InputResult> SelectAsync(CancellationToken cancellationToken)
    {
        // The first Home may be consumed while waking or leaving an external
        // input. After it settles, a second idempotent Home establishes the
        // launcher so the selector opens with its stable first-item selection.
        await _sender.SendAsync("HOME", cancellationToken).ConfigureAwait(false);
        if (_timing.StartDelay > TimeSpan.Zero) await Task.Delay(_timing.StartDelay, _time, cancellationToken).ConfigureAwait(false);
        await _sender.SendAsync("HOME", cancellationToken).ConfigureAwait(false);
        if (_timing.StartDelay > TimeSpan.Zero) await Task.Delay(_timing.StartDelay, _time, cancellationToken).ConfigureAwait(false);
        // F3 requests the input selector. The overlay delay starts only after
        // that request completes and is the sole wait before the first Right.
        await _sender.SendAsync("F3", cancellationToken).ConfigureAwait(false);
        if (_timing.OverlayDelay > TimeSpan.Zero) await Task.Delay(_timing.OverlayDelay, _time, cancellationToken).ConfigureAwait(false);
        int rights = 3 + (_hdmi - 1);
        for (int index = 0; index < rights; index++) await Send("DPAD_RIGHT", cancellationToken).ConfigureAwait(false);
        await Send("DPAD_CENTER", cancellationToken).ConfigureAwait(false);
        return new(true);
    }
    private async Task Send(string key, CancellationToken token)
    {
        await _sender.SendAsync(key, token).ConfigureAwait(false);
        if (_timing.KeyDelay > TimeSpan.Zero) await Task.Delay(_timing.KeyDelay, _time, token).ConfigureAwait(false);
    }
    public static ProviderDescriptor Descriptor { get; } = new("tcl-google-tv", "TCL Google TV", 1, ProviderCapabilities.CanSendRemoteKeys | ProviderCapabilities.CanNavigateInputs);
}
