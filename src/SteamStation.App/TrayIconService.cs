using System.ComponentModel;
using System.Runtime.InteropServices;
using SteamStation.Core;

namespace SteamStation.App;

internal sealed class TrayIconService : IDisposable
{
    private const int GwlWndProc = -4;
    private const uint WmApp = 0x8000;
    private const uint CallbackMessage = WmApp + 42;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint NimAdd = 0;
    private const uint NimDelete = 2;
    private const uint NimModify = 1;
    private const uint NifMessage = 1;
    private const uint NifIcon = 2;
    private const uint NifTip = 4;
    private const uint MfString = 0;
    private const uint MfChecked = 8;
    private const uint MfDisabled = 2;
    private const uint MfSeparator = 0x800;
    private const uint TpmReturnCommand = 0x100;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x10;
    private const uint LrDefaultSize = 0x40;

    private readonly IntPtr _window;
    private readonly Action<ApplicationCommand> _dispatch;
    private readonly IAppLogger _logger;
    private readonly WindowProc _windowProc;
    private readonly uint _taskbarCreated;
    private IntPtr _previousWindowProc;
    private IntPtr _desktopIcon;
    private IntPtr _targetIcon;
    private IntPtr _transitionIcon;
    private IntPtr _errorIcon;
    private bool _started;
    private ApplicationVisualState _state = ApplicationVisualState.Desktop;
    private string _lastResult = "Ready";
    private string? _failureReason;
    private string? _healthReason;
    private bool _automaticMonitoringEnabled;

    public TrayIconService(IntPtr window, Action<ApplicationCommand> dispatch, IAppLogger logger)
    {
        _window = window;
        _dispatch = dispatch;
        _logger = logger;
        _windowProc = WndProc;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    }

    public void Start()
    {
        if (_started) return;
        _previousWindowProc = SetWindowLongPtr(_window, GwlWndProc, Marshal.GetFunctionPointerForDelegate(_windowProc));
        if (_previousWindowProc == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            _desktopIcon = LoadIconFile("AppIcon.ico");
            _targetIcon = LoadIconFile("AppIcon-Play.ico");
            _transitionIcon = LoadIconFile("AppIcon-Switching.ico");
            _errorIcon = LoadIconFile("AppIcon-Error.ico");
        }
        catch
        {
            DestroyIcons();
            throw;
        }

        AddOrUpdate(NimAdd);
        _started = true;
        _logger.Info("TrayIconStarted");
    }

    private static IntPtr LoadIconFile(string name)
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        IntPtr icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
        if (icon == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        return icon;
    }

    private void DestroyIcons()
    {
        foreach (IntPtr icon in new[] { _desktopIcon, _targetIcon, _transitionIcon, _errorIcon })
            if (icon != IntPtr.Zero) DestroyIcon(icon);
        _desktopIcon = _targetIcon = _transitionIcon = _errorIcon = IntPtr.Zero;
    }

    public void Update(ApplicationVisualState state, string lastResult, string? failureReason = null, string? healthReason = null)
    {
        _state = state;
        _lastResult = lastResult;
        _failureReason = failureReason;
        _healthReason = healthReason;
        if (_started) AddOrUpdate(NimModify);
    }

    public void SetAutomaticMonitoringEnabled(bool enabled) => _automaticMonitoringEnabled = enabled;

    private void AddOrUpdate(uint operation)
    {
        var data = CreateData();
        if (!ShellNotifyIcon(operation, ref data))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private string TipText()
    {
        string? reason = _failureReason ?? _healthReason;
        string tip = reason is not null && _state == ApplicationVisualState.Error ? $"SteamStation — {reason}" : $"SteamStation — {_state}: {_lastResult}";
        return tip[..Math.Min(127, tip.Length)];
    }

    private NotifyIconData CreateData() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(),
        Window = _window,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = CallbackMessage,
        Icon = ResolveIcon(),
        Tip = TipText(),
    };

    private IntPtr ResolveIcon() => _state switch
    {
        ApplicationVisualState.TargetActive => _targetIcon,
        ApplicationVisualState.Transition => _transitionIcon,
        ApplicationVisualState.Error => _errorIcon,
        _ => _desktopIcon,
    };
    private IntPtr WndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == _taskbarCreated)
            {
                AddOrUpdate(NimAdd);
                return IntPtr.Zero;
            }

            if (message == CallbackMessage)
            {
                uint notification = unchecked((uint)lParam.ToInt64());
                if (notification == WmLButtonUp) _dispatch(ApplicationCommand.OpenSettings);
                if (notification == WmRButtonUp) ShowMenu();
                return IntPtr.Zero;
            }
        }
        catch (Exception exception)
        {
            try { _logger.LogError("TrayWindowMessageFailed", exception); }
            catch { }
            return IntPtr.Zero;
        }

        return CallWindowProc(_previousWindowProc, window, message, wParam, lParam);
    }
    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (_failureReason is not null) AppendMenu(menu, MfString | MfDisabled, 0, _failureReason);
            if (_healthReason is not null) AppendMenu(menu, MfString | MfDisabled, 0, _healthReason);
            AppendMenu(menu, MfString | MfDisabled, 0, $"{_state} — {_lastResult}");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, 101, "Enter Play mode");
            AppendMenu(menu, MfString, 102, "Enter Desktop mode");
            AppendMenu(menu, MfString | (_automaticMonitoringEnabled ? MfChecked : 0), 103, "Monitor Steam Big Picture automatically");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, 104, "Settings");
            AppendMenu(menu, MfString, 105, "Diagnostics");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, 106, "Exit");
            GetCursorPos(out Point point);
            SetForegroundWindow(_window);
            uint selected = TrackPopupMenu(menu, TpmReturnCommand, point.X, point.Y, 0, _window, IntPtr.Zero);
            ApplicationCommand? command = selected switch
            {
                101 => ApplicationCommand.EnterTarget,
                102 => ApplicationCommand.ReturnToDesktop,
                103 => ApplicationCommand.ToggleAutomaticMonitoring,
                104 => ApplicationCommand.OpenSettings,
                105 => ApplicationCommand.OpenDiagnostics,
                106 => ApplicationCommand.Exit,
                _ => null,
            };
            if (command is not null) _dispatch(command.Value);
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (!_started) return;
        var data = CreateData();
        ShellNotifyIcon(NimDelete, ref data);
        SetWindowLongPtr(_window, GwlWndProc, _previousWindowProc);
        DestroyIcons();
        _started = false;
        _logger.Info("TrayIconStopped");
    }

    private delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size; public IntPtr Window; public uint Id; public uint Flags; public uint CallbackMessage; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State; public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(window, index, value) : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string value);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong32(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string? text);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr rectangle);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint load);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
}
