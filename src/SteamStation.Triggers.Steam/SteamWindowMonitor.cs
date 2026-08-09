using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using SteamStation.Core.Triggers;

namespace SteamStation.Triggers.Steam;

public interface ISteamWindowObservationSource
{
    IReadOnlyList<SteamWindowSnapshot> Capture();
    IDisposable Subscribe(Action changed);
}

public sealed class SteamWindowMonitor : IAutomationTriggerProvider
{
    private readonly SteamMonitorStatus _status; private readonly TimeSpan _enterDelay; private readonly TimeSpan _exitDelay; private readonly TimeSpan _reconcileInterval; private readonly SteamDebouncer _debouncer; private readonly ISteamWindowObservationSource _source;
    public SteamWindowMonitor(SteamMonitorStatus status, TimeSpan enterDelay, TimeSpan exitDelay, TimeSpan? reconcileInterval = null, ISteamWindowObservationSource? source = null)
    { _status = status; _enterDelay = enterDelay; _exitDelay = exitDelay; _debouncer = new(enterDelay, exitDelay); _reconcileInterval = reconcileInterval ?? TimeSpan.FromSeconds(5); _source = source ?? new NativeSteamWindowObservationSource(); }

    public async IAsyncEnumerable<TriggerStateChanged> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        using IDisposable subscription = _source.Subscribe(() => signals.Writer.TryWrite(true));
        using var timerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task timerTask = PumpTimerAsync(signals.Writer, timerCancellation.Token);
        signals.Writer.TryWrite(true);
        try
        {
            await foreach (bool signal in signals.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                IReadOnlyList<SteamWindowSnapshot> windows = _source.Capture();
                SteamWindowSnapshot? match = windows.FirstOrDefault(SteamWindowClassifier.IsBigPicture);
                bool raw = match is not null;
                string evidence = match is null ? $"No match among {windows.Count} visible windows" : $"{match.ProcessName}/{match.ClassName}/{match.Title}";
                bool? changed = _debouncer.Observe(raw, DateTimeOffset.UtcNow);
                _status.Update(raw, _debouncer.Stable, evidence);
                if (changed is null && raw != _debouncer.Stable) _ = SignalAfterAsync(signals.Writer, raw ? _enterDelay : _exitDelay, cancellationToken);
                if (changed is not null) yield return new(changed.Value ? TriggerStableState.Active : TriggerStableState.Inactive, DateTimeOffset.UtcNow, evidence);
            }
        }
        finally
        {
            timerCancellation.Cancel();
            try { await timerTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private static async Task SignalAfterAsync(ChannelWriter<bool> writer, TimeSpan delay, CancellationToken cancellationToken)
    {
        try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); writer.TryWrite(true); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task PumpTimerAsync(ChannelWriter<bool> writer, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_reconcileInterval);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false)) writer.TryWrite(true);
    }
}

public sealed class NativeSteamWindowObservationSource : ISteamWindowObservationSource
{
    private const uint EventObjectCreate = 0x8000; private const uint EventObjectNameChange = 0x800C;
    public IReadOnlyList<SteamWindowSnapshot> Capture() => SteamWindowEnumerator.Capture();
    public IDisposable Subscribe(Action changed)
    {
        WinEventDelegate callback = (_, _, _, _, _, _, _) => changed();
        uint[] eventTypes = [EventObjectCreate, 0x8001, 0x8002, 0x8003, EventObjectNameChange];
        IntPtr[] hooks = eventTypes.Select(eventType => SetWinEventHook(eventType, eventType, IntPtr.Zero, callback, 0, 0, 0)).ToArray();
        if (hooks.Any(hook => hook == IntPtr.Zero)) { foreach (IntPtr hook in hooks) if (hook != IntPtr.Zero) UnhookWinEvent(hook); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        return new Registration(hooks, callback);
    }
    private sealed class Registration : IDisposable
    {
        private IntPtr[] _hooks;
        private readonly WinEventDelegate _callback;
        private GCHandle _callbackHandle;
        public Registration(IntPtr[] hooks, WinEventDelegate callback) { _hooks = hooks; _callback = callback; _callbackHandle = GCHandle.Alloc(callback, GCHandleType.Normal); }
        public void Dispose() { foreach (IntPtr hook in _hooks) if (hook != IntPtr.Zero) UnhookWinEvent(hook); _hooks = []; if (_callbackHandle.IsAllocated) _callbackHandle.Free(); GC.KeepAlive(_callback); }
    }
    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint eventTime);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(IntPtr hook);
}
internal static class SteamWindowEnumerator
{
    public static IReadOnlyList<SteamWindowSnapshot> Capture()
    {
        Dictionary<uint, uint> parents = CaptureParents();
        var result = new List<SteamWindowSnapshot>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            if (GetWindowThreadProcessId(window, out uint processId) == 0) return true;
            string processName;
            try { processName = Process.GetProcessById((int)processId).ProcessName; } catch (ArgumentException) { return true; }
            string title = ReadText(window, GetWindowText);
            if (!processName.Equals("steam", StringComparison.OrdinalIgnoreCase) && !processName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase) && !title.Contains("Big Picture", StringComparison.OrdinalIgnoreCase)) return true;
            var ancestors = new List<string>(); uint current = processId;
            for (int depth = 0; depth < 4 && parents.TryGetValue(current, out uint parent) && parent != 0; depth++, current = parent)
                try { ancestors.Add(Process.GetProcessById((int)parent).ProcessName); } catch (ArgumentException) { break; }
            result.Add(new(processName, ancestors, ReadText(window, GetClassName), title, true));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static Dictionary<uint, uint> CaptureParents()
    {
        var values = new Dictionary<uint, uint>(); IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return values;
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32First(snapshot, ref entry)) do { values[entry.ProcessId] = entry.ParentProcessId; } while (Process32Next(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        return values;
    }

    private static string ReadText(IntPtr window, WindowTextReader reader)
    {
        IntPtr buffer = Marshal.AllocHGlobal(1024);
        try { int length = reader(window, buffer, 512); return length > 0 ? Marshal.PtrToStringUni(buffer, length) : string.Empty; }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private delegate bool EnumWindowsDelegate(IntPtr window, IntPtr parameter); private delegate int WindowTextReader(IntPtr window, IntPtr text, int count);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ProcessEntry32 { public uint Size; public uint Usage; public uint ProcessId; public IntPtr DefaultHeapId; public uint ModuleId; public uint Threads; public uint ParentProcessId; public int PriorityBase; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExecutableFile; }
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsDelegate callback, IntPtr parameter);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, IntPtr text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, IntPtr text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
}
