using System.Runtime.InteropServices;
using SteamStation.Core.Audio;

namespace SteamStation.Windows.Audio;

public sealed class WindowsAudioOutputController : IAudioOutputController
{
    private const uint DeviceStateActive = 1;
    private const ushort VtLpwstr = 31;
    private static readonly ERole[] AllRoles = [ERole.Console, ERole.Multimedia, ERole.Communications];
    private static readonly PropertyKey FriendlyNameKey = new() { FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), PropertyId = 14 };

    public Task<IReadOnlyList<AudioDevice>> EnumerateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run<IReadOnlyList<AudioDevice>>(() => Enumerate(cancellationToken), cancellationToken);
    }

    public Task<string?> GetDefaultIdAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(GetDefaultId, cancellationToken);
    }

    public Task SetDefaultAsync(string deviceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => SetDefault(deviceId), cancellationToken);
    }

    private static List<AudioDevice> Enumerate(CancellationToken cancellationToken)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        IMMDeviceCollection? collection = null;
        try
        {
            Check(enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out collection), "list audio outputs");
            Check(collection.GetCount(out uint count), "count audio outputs");
            var devices = new List<AudioDevice>((int)count);
            for (uint index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IMMDevice? device = null;
                try
                {
                    Check(collection.Item(index, out device), "read an audio output");
                    Check(device.GetId(out string id), "read an audio output id");
                    devices.Add(new AudioDevice(id, ReadFriendlyName(device) ?? id));
                }
                finally { Release(device); }
            }
            return devices;
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
    }

    private static string? GetDefaultId()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        IMMDevice? device = null;
        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out device);
            if (hr == unchecked((int)0x80070490)) return null;
            Check(hr, "read the default audio output");
            Check(device.GetId(out string id), "read the default audio output id");
            return id;
        }
        finally
        {
            Release(device);
            Release(enumerator);
        }
    }

    private static void SetDefault(string deviceId)
    {
        var policy = (IPolicyConfig)new PolicyConfigClientClass();
        try
        {
            foreach (ERole role in AllRoles)
                Check(policy.SetDefaultEndpoint(deviceId, role), $"set the default audio output ({role})");
        }
        finally { Release(policy); }
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(0, out store) < 0) return null;
            PropertyKey key = FriendlyNameKey;
            if (store.GetValue(ref key, out PropVariant value) < 0) return null;
            try { return value.Type == VtLpwstr && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { _ = CoreAudioNative.PropVariantClear(ref value); }
        }
        finally { Release(store); }
    }

    private static void Check(int hr, string action)
    {
        if (hr < 0) throw new InvalidOperationException($"Windows could not {action} (0x{hr:X8}).", Marshal.GetExceptionForHR(hr));
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }
}
