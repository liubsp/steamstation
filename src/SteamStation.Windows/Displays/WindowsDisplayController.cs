using System.ComponentModel;
using System.Runtime.InteropServices;
using SteamStation.Core.Automation;

namespace SteamStation.Windows.Displays;

public sealed class WindowsDisplayController : IDisplayController
{
    private readonly Dictionary<string, DisplayQuality> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _snapshotLock = new();
    public Task<IReadOnlyList<DisplayEndpoint>> EnumerateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<DisplayEndpoint> result = QueryDisplays().Where(display => display.Connected).Select(display => new DisplayEndpoint(display.StableId, display.FriendlyName, display.Active, display.Primary, display.Modes, display.Current, display.HdrSupported)).ToArray();
        return Task.FromResult(result);
    }

    public async Task SwitchAsync(StationMode mode, string expectedDisplayId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NativeDisplay[] before = QueryDisplays().Where(display => display.Active).ToArray();
        lock (_snapshotLock)
            foreach (NativeDisplay display in before)
                if (display.Current is DisplayQuality quality) _snapshots[display.StableId] = quality;

        DisplayTopology topology = QueryTopology();
        NativeDisplay[] connected = QueryDisplays().Where(display => display.Connected).ToArray();
        NativeDisplay play = connected.SingleOrDefault(display => string.Equals(display.StableId, expectedDisplayId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The selected play screen is not connected.");
        NativeDisplay[] desiredDisplays = mode == StationMode.Target ? [play] : connected.Where(display => !string.Equals(display.StableId, expectedDisplayId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var enabledPaths = new HashSet<int>();
        var usedSources = new HashSet<(Native.LUID AdapterId, uint SourceId)>();
        foreach (NativeDisplay display in desiredDisplays.OrderByDescending(display => display.Active))
        {
            int pathIndex = Enumerable.Range(0, topology.Paths.Length)
                .Where(index => PathMatches(topology.Paths[index], display))
                .OrderByDescending(index => (topology.Paths[index].flags & 1) != 0)
                .FirstOrDefault(index => usedSources.Add((topology.Paths[index].sourceInfo.adapterId, topology.Paths[index].sourceInfo.id)), -1);
            if (pathIndex >= 0) enabledPaths.Add(pathIndex);
            else throw new InvalidOperationException($"Windows has no independent display path available for {display.FriendlyName}.");
        }
        if (enabledPaths.Count == 0) throw new InvalidOperationException(mode == StationMode.Target ? "The selected play screen has no usable Windows display path." : "No desktop screen is connected besides the selected play screen.");
        for (int index = 0; index < topology.Paths.Length; index++)
        {
            Native.DISPLAYCONFIG_PATH_INFO path = topology.Paths[index];
            path.flags = enabledPaths.Contains(index) ? 1u : 0u;
            topology.Paths[index] = path;
        }
        var expectedActiveIds = desiredDisplays.Select(display => display.StableId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int result = Native.SetDisplayConfig((uint)topology.Paths.Length, topology.Paths, (uint)topology.Modes.Length, topology.Modes, 0x20u | 0x80u | 0x200u | 0x400u);
        if (result != 0) throw new Win32Exception(result, "Windows display switching failed.");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeDisplay[] active = QueryDisplays().Where(display => display.Active).ToArray();
            bool settled = active.Select(display => display.StableId).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expectedActiveIds);
            if (settled)
            {
                foreach (NativeDisplay display in active) await RestoreSnapshotAsync(display, cancellationToken).ConfigureAwait(false);
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Windows did not settle on the requested display layout. Press Win+P to recover manually.");
    }

    public async Task EnableAsync(string displayId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DisplayTopology topology = QueryTopology();
        NativeDisplay[] connected = QueryDisplays().Where(display => display.Connected).ToArray();
        NativeDisplay requested = connected.SingleOrDefault(display => string.Equals(display.StableId, displayId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The selected play screen is not connected.");
        NativeDisplay[] desiredDisplays = connected.Where(display => display.Active || string.Equals(display.StableId, displayId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var enabledPaths = new HashSet<int>();
        var usedSources = new HashSet<(Native.LUID AdapterId, uint SourceId)>();
        foreach (NativeDisplay display in desiredDisplays.OrderByDescending(display => display.Active))
        {
            int pathIndex = Enumerable.Range(0, topology.Paths.Length)
                .Where(index => PathMatches(topology.Paths[index], display))
                .OrderByDescending(index => (topology.Paths[index].flags & 1) != 0)
                .FirstOrDefault(index => usedSources.Add((topology.Paths[index].sourceInfo.adapterId, topology.Paths[index].sourceInfo.id)), -1);
            if (pathIndex < 0) throw new InvalidOperationException($"Windows has no independent display path available for {display.FriendlyName}.");
            enabledPaths.Add(pathIndex);
        }
        for (int index = 0; index < topology.Paths.Length; index++)
        {
            Native.DISPLAYCONFIG_PATH_INFO path = topology.Paths[index];
            path.flags = enabledPaths.Contains(index) ? 1u : 0u;
            topology.Paths[index] = path;
        }
        int result = Native.SetDisplayConfig((uint)topology.Paths.Length, topology.Paths, (uint)topology.Modes.Length, topology.Modes, 0x20u | 0x80u | 0x200u | 0x400u);
        if (result != 0) throw new Win32Exception(result, "The Play screen could not be enabled alongside the active screens.");
        var expected = desiredDisplays.Select(display => display.StableId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (QueryDisplays().Where(display => display.Active).Select(display => display.StableId).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected)) return;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The Play screen did not become active alongside the existing screens.");
    }
    private async Task RestoreSnapshotAsync(NativeDisplay display, CancellationToken cancellationToken)
    {
        DisplayQuality? snapshot; lock (_snapshotLock) _snapshots.TryGetValue(display.StableId, out snapshot);
        if (snapshot is null || display.Current is null) return;
        if (display.Current.Width != snapshot.Width || display.Current.Height != snapshot.Height || display.Current.RefreshRate != snapshot.RefreshRate)
        {
            var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>(), dmPelsWidth = snapshot.Width, dmPelsHeight = snapshot.Height, dmDisplayFrequency = (uint)snapshot.RefreshRate, dmFields = 0x80000 | 0x100000 | 0x400000 };
            int result = Native.ChangeDisplaySettingsEx(display.DeviceName, ref mode, IntPtr.Zero, 1, IntPtr.Zero);
            if (result != 0) throw new Win32Exception(result, "The previous display mode could not be restored.");
        }
        if (display.HdrSupported && display.HdrEnabled != snapshot.Hdr) SetHdr(display, snapshot.Hdr);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeDisplay actual = QueryDisplays().Single(item => item.Active && string.Equals(item.StableId, display.StableId, StringComparison.OrdinalIgnoreCase));
            if (actual.Current is not null && actual.Current.Width == snapshot.Width && actual.Current.Height == snapshot.Height && actual.Current.RefreshRate == snapshot.RefreshRate && (!actual.HdrSupported || actual.HdrEnabled == snapshot.Hdr)) return;
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The previous display quality could not be restored after switching screens.");
    }
    public async Task<DisplayQuality> EnsurePinnedQualityAsync(string displayId, DisplayQualityPin pins, CancellationToken cancellationToken)
    {
        NativeDisplay display = QueryDisplays().Single(item => string.Equals(item.StableId, displayId, StringComparison.OrdinalIgnoreCase));
        if (!display.Active || display.Current is null) throw new InvalidOperationException("The calibrated play screen is not active.");
        DisplayQuality current = display.Current;
        if (pins.IsEmpty) return current;
        int width = pins.Width ?? current.Width;
        int height = pins.Height ?? current.Height;
        int refreshRate = pins.RefreshRate ?? current.RefreshRate;
        if (pins.Hdr == true && !display.HdrSupported) throw new InvalidOperationException("HDR is pinned on, but the play screen does not currently report HDR support.");
        DisplayQuality requested = display.Modes.FirstOrDefault(mode => mode.Width == width && mode.Height == height && mode.RefreshRate == refreshRate)
            ?? throw new InvalidOperationException($"The pinned play-screen mode {width}x{height} at {refreshRate} Hz is not currently available.");
        if (current.Width != width || current.Height != height || current.RefreshRate != refreshRate)
        {
            var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>(), dmPelsWidth = width, dmPelsHeight = height, dmDisplayFrequency = (uint)refreshRate, dmFields = 0x80000 | 0x100000 | 0x400000 };
            int result = Native.ChangeDisplaySettingsEx(display.DeviceName, ref mode, IntPtr.Zero, 1, IntPtr.Zero);
            if (result != 0) throw new Win32Exception(result, "The pinned play-screen mode could not be applied.");
        }
        if (pins.Hdr is bool hdr && display.HdrSupported && display.HdrEnabled != hdr) SetHdr(display, hdr);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeDisplay actual = QueryDisplays().Single(item => string.Equals(item.StableId, displayId, StringComparison.OrdinalIgnoreCase));
            if (actual.Current is not null && actual.Current.Width == width && actual.Current.Height == height && actual.Current.RefreshRate == refreshRate && (pins.Hdr is null || actual.HdrEnabled == pins.Hdr)) return actual.Current with { Hdr = actual.HdrEnabled };
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The play screen did not settle at its pinned settings.");
    }
    public Task ParkPointerAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NativeDisplay active = QueryDisplays().Single(display => display.Active);
        var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
        if (!Native.EnumDisplaySettings(active.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref mode)) throw new Win32Exception();
        int x = mode.dmPositionX + mode.dmPelsWidth - 2;
        int y = mode.dmPositionY + mode.dmPelsHeight - 2;
        if (!Native.SetCursorPos(x, y)) throw new Win32Exception();
        return Task.CompletedTask;
    }

    private static List<NativeDisplay> QueryDisplays()
    {
        DisplayTopology topology = QueryTopology();
        var result = new List<NativeDisplay>();
        foreach (Native.DISPLAYCONFIG_PATH_INFO path in topology.Paths)
        {
            var target = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME { header = Native.Header(2, path.targetInfo.adapterId, path.targetInfo.id, Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>()) };
            if (Native.DisplayConfigGetDeviceInfo(ref target) != 0 || string.IsNullOrWhiteSpace(target.monitorDevicePath)) continue;
            var source = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME { header = Native.Header(1, path.sourceInfo.adapterId, path.sourceInfo.id, Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>()) };
            if (Native.DisplayConfigGetDeviceInfo(ref source) != 0) continue;
            bool active = (path.flags & 1) != 0;
            var modes = new List<DisplayQuality>(); DisplayQuality? current = null;
            var currentMode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
            if (active && Native.EnumDisplaySettings(source.viewGdiDeviceName, Native.ENUM_CURRENT_SETTINGS, ref currentMode)) { current = new(currentMode.dmPelsWidth, currentMode.dmPelsHeight, (int)currentMode.dmDisplayFrequency, false); modes.Add(current); }
            // An inactive QDC_ALL_PATHS target can share the active source's GDI name.
            // Enumerating that source would incorrectly expose another monitor's modes.
            for (int index = 0; active; index++)
            {
                var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
                if (!Native.EnumDisplaySettings(source.viewGdiDeviceName, index, ref mode)) break;
                var quality = new DisplayQuality(mode.dmPelsWidth, mode.dmPelsHeight, (int)mode.dmDisplayFrequency, false);
                if (!modes.Contains(quality)) modes.Add(quality);
            }
            (bool supported, bool enabled) = GetHdr(path.targetInfo.adapterId, path.targetInfo.id);
            modes = modes.Select(item => item with { Hdr = supported }).ToList(); if (current is not null) current = current with { Hdr = enabled };
            bool primary = currentMode.dmPositionX == 0 && currentMode.dmPositionY == 0;
            result.Add(new(source.viewGdiDeviceName, target.monitorDevicePath, string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName) ? source.viewGdiDeviceName : target.monitorFriendlyDeviceName, path.targetInfo.targetAvailable != 0, active, primary, modes, current, supported, enabled, path.targetInfo.adapterId, path.targetInfo.id));
        }
        return result.GroupBy(display => display.StableId, StringComparer.OrdinalIgnoreCase)
            .Select(paths => paths.OrderByDescending(display => display.Active).First())
            .ToList();
    }

    private static DisplayTopology QueryTopology()
    {
        int result = Native.GetDisplayConfigBufferSizes(1, out uint pathCount, out uint modeCount); if (result != 0) throw new Win32Exception(result);
        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pathCount]; var modes = new Native.DISPLAYCONFIG_MODE_INFO[modeCount]; for (int index = 0; index < modes.Length; index++) modes[index].value = new byte[48];
        result = Native.QueryDisplayConfig(1, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero); if (result != 0) throw new Win32Exception(result);
        return new(paths.Take((int)pathCount).ToArray(), modes.Take((int)modeCount).ToArray());
    }

    private static bool PathMatches(Native.DISPLAYCONFIG_PATH_INFO path, NativeDisplay display) => path.targetInfo.adapterId == display.AdapterId && path.targetInfo.id == display.TargetId;
    private static (bool Supported, bool Enabled) GetHdr(Native.LUID adapterId, uint targetId)
    {
        var info = new Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO { header = Native.Header(9, adapterId, targetId, Marshal.SizeOf<Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>()) };
        if (Native.DisplayConfigGetDeviceInfo(ref info) != 0) return (false, false);
        return ((info.value & 1) != 0, (info.value & 2) != 0);
    }
    private static void SetHdr(NativeDisplay display, bool enabled)
    {
        var state = new Native.DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE { header = Native.Header(10, display.AdapterId, display.TargetId, Marshal.SizeOf<Native.DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>()), enable = enabled ? 1u : 0u };
        int result = Native.DisplayConfigSetDeviceInfo(ref state); if (result != 0) throw new Win32Exception(result, "HDR could not be enabled on the play screen.");
    }

    private sealed record NativeDisplay(string DeviceName, string StableId, string FriendlyName, bool Connected, bool Active, bool Primary, IReadOnlyList<DisplayQuality> Modes, DisplayQuality? Current, bool HdrSupported, bool HdrEnabled, Native.LUID AdapterId, uint TargetId);
    private sealed record DisplayTopology(Native.DISPLAYCONFIG_PATH_INFO[] Paths, Native.DISPLAYCONFIG_MODE_INFO[] Modes);

    private static class Native
    {
        internal const int ENUM_CURRENT_SETTINGS = -1;
        internal static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(uint type, LUID adapterId, uint id, int size) => new() { type = type, size = (uint)size, adapterId = adapterId, id = id };
        [DllImport("user32.dll")] internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] internal static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topologyId);
        [DllImport("user32.dll")] internal static extern int SetDisplayConfig(uint pathCount, [In] DISPLAYCONFIG_PATH_INFO[] paths, uint modeCount, [In] DISPLAYCONFIG_MODE_INFO[] modes, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);
        [DllImport("user32.dll")] internal static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO request);
        [DllImport("user32.dll")] internal static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE request);
        [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE value);
        [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)] internal static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE value, IntPtr hwnd, uint flags, IntPtr parameters);
        [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetCursorPos(int x, int y);

        [StructLayout(LayoutKind.Sequential)] internal readonly record struct LUID(uint LowPart, int HighPart);
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id, modeInfoIdx, statusFlags; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_PATH_TARGET_INFO { public LUID adapterId; public uint id, modeInfoIdx, outputTechnology, rotation, scaling; public uint refreshNumerator, refreshDenominator, scanLineOrdering; public int targetAvailable; public uint statusFlags; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_MODE_INFO { public uint infoType, id; public LUID adapterId; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] value; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type, size; public LUID adapterId; public uint id; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct DISPLAYCONFIG_TARGET_DEVICE_NAME { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public uint flags, outputTechnology; public ushort edidManufactureId, edidProductCodeId; public uint connectorInstance; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct DISPLAYCONFIG_SOURCE_DEVICE_NAME { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public uint value, colorEncoding, bitsPerColorChannel; }
        [StructLayout(LayoutKind.Sequential)] internal struct DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public uint enable; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct DEVMODE { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName; public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput; public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName; public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight; public int dmDisplayFlags; public uint dmDisplayFrequency; public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight; }
    }
}
