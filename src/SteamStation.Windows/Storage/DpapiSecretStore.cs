using System.Security.Cryptography;
using System.Text;
using SteamStation.Core.Configuration;

namespace SteamStation.Windows.Storage;

public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = "SteamStation.HomeAssistant.Token.v1"u8.ToArray();
    private readonly LocalAppDataPaths _paths;

    public DpapiSecretStore(LocalAppDataPaths paths) => _paths = paths;

    public Task<bool> HasHomeAssistantTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(File.Exists(_paths.HomeAssistantTokenFile));

    public async Task<string?> GetHomeAssistantTokenAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.HomeAssistantTokenFile)) return null;
        byte[] protectedBytes = await File.ReadAllBytesAsync(_paths.HomeAssistantTokenFile, cancellationToken).ConfigureAwait(false);
        byte[] clearBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clearBytes); }
        finally { CryptographicOperations.ZeroMemory(clearBytes); }
    }

    public async Task SetHomeAssistantTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        Directory.CreateDirectory(_paths.SecretsDirectory);
        byte[] clearBytes = Encoding.UTF8.GetBytes(token);
        byte[] protectedBytes;
        try { protectedBytes = ProtectedData.Protect(clearBytes, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clearBytes); }
        string temporary = _paths.HomeAssistantTokenFile + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temporary, protectedBytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _paths.HomeAssistantTokenFile, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public Task DeleteHomeAssistantTokenAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(_paths.HomeAssistantTokenFile)) File.Delete(_paths.HomeAssistantTokenFile);
        return Task.CompletedTask;
    }
}
