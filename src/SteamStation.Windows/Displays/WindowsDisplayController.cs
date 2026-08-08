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
        IReadOnlyList<DisplayEndpoint> result = QueryDisplays().Where(display => display.Connected).Select(display => new DisplayEndpoint(display.StableId, display.FriendlyName, display.Active, display.Primary, display.Modes)).ToArray();
        return Task.FromResult(result);
    }

    public async Task SwitchAsync(StationMode mode, string expectedDisplayId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NativeDisplay? activeBefore = QueryDisplays().SingleOrDefault(display => display.Active);
        if (activeBefore?.Current is DisplayQuality beforeQuality) lock (_snapshotLock) _snapshots[activeBefore.StableId] = beforeQuality;
        DisplayTopology topology = QueryTopology();
        NativeDisplay[] connected = QueryDisplays().Where(display => display.Connected).ToArray();
        if (connected.Length != 2) throw new InvalidOperationException($"Exactly two connected screens are required; found {connected.Length}.");
        NativeDisplay selected = connected.SingleOrDefault(display => string.Equals(display.StableId, expectedDisplayId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The calibrated screen is no longer connected. Run display calibration again.");
        int selectedPath = Array.FindIndex(topology.Paths, path => PathMatches(path, selected));
        if (selectedPath < 0) throw new InvalidOperationException("Windows did not expose a usable path for the calibrated screen.");
        for (int index = 0; index < topology.Paths.Length; index++) { Native.DISPLAYCONFIG_PATH_INFO path = topology.Paths[index]; path.flags = index == selectedPath ? 1u : 0u; topology.Paths[index] = path; }
        int result = Native.SetDisplayConfig((uint)topology.Paths.Length, topology.Paths, (uint)topology.Modes.Length, topology.Modes, 0x20u | 0x80u | 0x200u | 0x400u);
        if (result != 0) throw new Win32Exception(result, "Windows display switching failed.");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeDisplay? active = QueryDisplays().SingleOrDefault(display => display.Active && string.Equals(display.StableId, expectedDisplayId, StringComparison.OrdinalIgnoreCase));
            if (active is not null) { await RestoreSnapshotAsync(active, cancellationToken).ConfigureAwait(false); return; }
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Windows did not activate the calibrated screen. Press Win+P to recover manually.");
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
    public async Task<DisplayQuality> EnsureMinimumQualityAsync(string displayId, DisplayQuality minimum, DisplayQualityPolicy policy, CancellationToken cancellationToken)
    {
        NativeDisplay display = QueryDisplays().Single(item => string.Equals(item.StableId, displayId, StringComparison.OrdinalIgnoreCase));
        if (!display.Active || display.Current is null) throw new InvalidOperationException("The calibrated play screen is not active.");
        DisplayQuality current = display.Current;
        DisplayQuality effectiveMinimum = DisplayQualitySelector.EffectiveMinimum(minimum, display.HdrSupported);
        bool mustEnableHdr = DisplayQualitySelector.MustEnableHdr(current, effectiveMinimum, policy, display.HdrSupported);
        DisplayQuality requested = current;
        if (!current.Meets(effectiveMinimum))
        {
            requested = DisplayQualitySelector.Select(current, display.Modes, effectiveMinimum, policy);
            var mode = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>(), dmPelsWidth = requested.Width, dmPelsHeight = requested.Height, dmDisplayFrequency = (uint)requested.RefreshRate, dmFields = 0x80000 | 0x100000 | 0x400000 };
            int result = Native.ChangeDisplaySettingsEx(display.DeviceName, ref mode, IntPtr.Zero, 1, IntPtr.Zero);
            if (result != 0) throw new Win32Exception(result, "The selected display quality could not be applied.");
        }
        if (mustEnableHdr && !display.HdrEnabled) SetHdr(display, true);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeDisplay actual = QueryDisplays().Single(item => string.Equals(item.StableId, displayId, StringComparison.OrdinalIgnoreCase));
            if (actual.Current is not null && actual.Current.Width >= requested.Width && actual.Current.Height >= requested.Height && actual.Current.RefreshRate >= requested.RefreshRate && (!effectiveMinimum.Hdr || actual.HdrEnabled) && (!policy.PreserveHdr || !current.Hdr || actual.HdrEnabled)) return actual.Current with { Hdr = actual.HdrEnabled };
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Display quality did not settle at the requested non-lowering values.");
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
            for (int index = 0; ; index++)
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
        return result.DistinctBy(display => display.StableId, StringComparer.OrdinalIgnoreCase).ToList();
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
