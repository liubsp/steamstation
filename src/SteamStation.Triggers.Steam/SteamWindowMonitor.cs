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
    private readonly SteamMonitorStatus _status; private readonly TimeSpan _enterDelay; private readonly TimeSpan _exitDelay; private readonly TimeSpan _reconcileInterval; private readonly TimeSpan _captureInterval; private readonly ISteamWindowObservationSource _source;
    public SteamWindowMonitor(SteamMonitorStatus status, TimeSpan enterDelay, TimeSpan exitDelay, TimeSpan? reconcileInterval = null, ISteamWindowObservationSource? source = null, TimeSpan? captureInterval = null)
    { _status = status; _enterDelay = enterDelay; _exitDelay = exitDelay; _reconcileInterval = reconcileInterval ?? TimeSpan.FromSeconds(5); _source = source ?? new NativeSteamWindowObservationSource(); _captureInterval = captureInterval ?? TimeSpan.FromMilliseconds(250); }

    public IAsyncEnumerable<TriggerStateChanged> WatchAsync(CancellationToken cancellationToken) => WatchCoreAsync(initiallyActive: false, cancellationToken);

    public async Task WaitForInactiveAsync(CancellationToken cancellationToken)
    {
        await foreach (TriggerStateChanged change in WatchCoreAsync(initiallyActive: true, cancellationToken).ConfigureAwait(false))
            if (change.State == TriggerStableState.Inactive)
                return;
    }

    private async IAsyncEnumerable<TriggerStateChanged> WatchCoreAsync(bool initiallyActive, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var debouncer = new SteamDebouncer(_enterDelay, _exitDelay, initiallyActive);
        var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        using IDisposable subscription = _source.Subscribe(() => signals.Writer.TryWrite(true));
        bool pending = true;
        bool? candidate = null;
        DateTimeOffset? debounceAt = null;
        DateTimeOffset reconcileAt = DateTimeOffset.UtcNow;
        long? lastCapture = null;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                DateTimeOffset due = debounceAt is { } deadline && deadline < reconcileAt ? deadline : reconcileAt;
                TimeSpan wait = pending ? TimeSpan.Zero : due - now;
                if (lastCapture is { } timestamp)
                {
                    TimeSpan cadenceWait = _captureInterval - Stopwatch.GetElapsedTime(timestamp);
                    if (cadenceWait > wait) wait = cadenceWait;
                }
                if (wait > TimeSpan.Zero)
                {
                    if (pending)
                    {
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    waiting.CancelAfter(wait);
                    try
                    {
                        if (await signals.Reader.WaitToReadAsync(waiting.Token).ConfigureAwait(false))
                        {
                            signals.Reader.TryRead(out _);
                            pending = true;
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                    continue;
                }
                signals.Reader.TryRead(out _);
                pending = false;
                lastCapture = Stopwatch.GetTimestamp();
                IReadOnlyList<SteamWindowSnapshot> windows = _source.Capture();
                SteamWindowSnapshot? match = windows.FirstOrDefault(SteamWindowClassifier.IsBigPicture);
                bool raw = match is not null;
                string evidence = match is null ? $"No Big Picture match among {windows.Count} candidate windows" : $"{match.ProcessName}/{match.ClassName}/{match.Title}";
                now = DateTimeOffset.UtcNow;
                bool? changed = debouncer.Observe(raw, now);
                reconcileAt = now + _reconcileInterval;
                if (raw == debouncer.Stable) { candidate = null; debounceAt = null; }
                else if (candidate != raw)
                {
                    candidate = raw;
                    debounceAt = now + (raw ? _enterDelay : _exitDelay);
                }
                _status.Update(raw, debouncer.Stable, evidence);
                if (changed is not null) yield return new(changed.Value ? TriggerStableState.Active : TriggerStableState.Inactive, DateTimeOffset.UtcNow, evidence);
            }
        }
        finally
        {
            signals.Writer.TryComplete();
        }
    }
}

public sealed class NativeSteamWindowObservationSource : ISteamWindowObservationSource
{
    private const uint EventObjectCreate = 0x8000; private const uint EventObjectNameChange = 0x800C;
    private readonly Func<Action, IDisposable> _register;
    public NativeSteamWindowObservationSource() : this(Register) { }
    internal NativeSteamWindowObservationSource(Func<Action, IDisposable> register) => _register = register;
    public IReadOnlyList<SteamWindowSnapshot> Capture() => SteamWindowEnumerator.Capture();
    public IDisposable Subscribe(Action changed) => new ThreadBoundRegistration(() => _register(changed));
    private static IDisposable Register(Action changed)
    {
        WinEventDelegate callback = (_, eventType, window, objectId, childId, _, _) =>
        {
            if (SteamWindowObservationPolicy.ShouldSignal(eventType, window, objectId, childId, value => GetAncestor(value, 2))) changed();
        };
        uint[] eventTypes = [EventObjectCreate, 0x8001, 0x8002, 0x8003, EventObjectNameChange];
        IntPtr[] hooks = eventTypes.Select(eventType => SetWinEventHook(eventType, eventType, IntPtr.Zero, callback, 0, 0, 0)).ToArray();
        if (hooks.Any(hook => hook == IntPtr.Zero)) { foreach (IntPtr hook in hooks) if (hook != IntPtr.Zero) UnhookWinEvent(hook); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        return new Registration(hooks, callback);
    }
    private sealed class Registration : IDisposable
    {
        private IntPtr[] _hooks;
        private readonly WinEventDelegate _callback;
        public Registration(IntPtr[] hooks, WinEventDelegate callback) { _hooks = hooks; _callback = callback; }
        public void Dispose()
        {
            bool removed = true;
            foreach (IntPtr hook in _hooks) if (hook != IntPtr.Zero) removed &= UnhookWinEvent(hook);
            _hooks = [];
            GC.KeepAlive(_callback);
            if (!removed) throw new InvalidOperationException("Could not remove a Steam window event hook on its owning thread.");
        }
    }

    // Out-of-context hooks require a message loop and must be removed by their installing thread.
    private sealed class ThreadBoundRegistration : IDisposable
    {
        private readonly Thread _thread;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private uint _threadId;
        private int _disposed;
        private Exception? _failure;

        public ThreadBoundRegistration(Func<IDisposable> register)
        {
            _thread = new Thread(() => Run(register)) { IsBackground = true, Name = "Steam window events" };
            _thread.Start();
            try { _ready.Task.GetAwaiter().GetResult(); }
            catch { _thread.Join(); throw; }
        }

        private void Run(Func<IDisposable> register)
        {
            IDisposable? registration = null;
            try
            {
                _threadId = GetCurrentThreadId();
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                registration = register();
                _ready.SetResult();
                int result;
                while ((result = GetMessage(out _, IntPtr.Zero, 0, 0)) > 0) { }
                if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch (Exception exception)
            {
                _failure = exception;
                _ready.TrySetException(exception);
            }
            finally
            {
                try { registration?.Dispose(); }
                catch (Exception exception) { _failure = exception; }
                // Keep the managed callback rooted until unhooking and message pumping have ended.
                // Windows also removes any remaining hooks when this thread exits.
                GC.KeepAlive(registration);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (_thread.IsAlive && !PostThreadMessage(_threadId, 0x0012, UIntPtr.Zero, IntPtr.Zero) && _thread.IsAlive)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId) return;
            _thread.Join();
            if (_failure is not null) throw new InvalidOperationException("Steam window event subscription failed.", _failure);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window; public uint Message; public UIntPtr WParam; public IntPtr LParam;
        public uint Time; public int X; public int Y; public uint Private;
    }
    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint eventTime);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessage(uint threadId, uint message, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);
}
internal static class SteamWindowEnumerator
{
    public static IReadOnlyList<SteamWindowSnapshot> Capture()
    {
        var candidates = new List<SteamWindowCandidate>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            if (GetWindowThreadProcessId(window, out uint processId) == 0) return true;
            candidates.Add(new(processId, ReadText(window, GetClassName), ReadText(window, GetWindowText)));
            return true;
        }, IntPtr.Zero);
        return SteamWindowObservationPolicy.Capture(candidates, CaptureParents, ReadProcessName);
    }

    private static string? ReadProcessName(uint processId)
    {
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (Win32Exception) { return null; }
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
