using SteamStation.Core.Providers;

namespace SteamStation.GoogleTv;

public interface IRemoteKeySender { Task SendAsync(string key, CancellationToken cancellationToken); }

public sealed class GoogleTvInputProvider : IInputProvider
{
    private readonly IRemoteKeySender _sender;
    private readonly string[] _keys;
    public GoogleTvInputProvider(IRemoteKeySender sender, IEnumerable<string> keys)
    {
        _sender = sender; _keys = keys.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray();
        if (_keys.Length == 0) throw new ArgumentException("Configure at least one remote key.", nameof(keys));
    }
    public ProviderCapabilities Capabilities => ProviderCapabilities.CanSendRemoteKeys;
    public async Task<InputResult> SelectAsync(CancellationToken cancellationToken)
    {
        foreach (string key in _keys) await _sender.SendAsync(key, cancellationToken).ConfigureAwait(false);
        return new(true);
    }
    public static ProviderDescriptor Descriptor { get; } = new("google-tv-remote", "Google / Android TV remote keys", 1, ProviderCapabilities.CanSendRemoteKeys);
}
