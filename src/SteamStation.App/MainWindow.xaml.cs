using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using WinRT.Interop;
using SteamStation.Core;

namespace SteamStation.App;

public sealed partial class MainWindow : Window
{
    private readonly ApplicationLifetime _lifetime;
    private const int ScreenMargin = 32;
    private const int MinimumHeight = 640;
    private const int NavigationPaneWidth = 164;
    private const int PageMaxWidth = 660;
    private const int ContentPadding = 16;
    private Task? _fit;
    public bool AllowClose { get; set; }

    public MainWindow(ApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
        InitializeComponent();
        double scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        int width = Math.Min((int)Math.Round(860 * scale), area.WorkArea.Width - ScreenMargin);
        int height = Math.Min((int)Math.Round(1000 * scale), area.WorkArea.Height - ScreenMargin);
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(width, height));
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Closing += OnClosing;
        RootFrame.Navigate(typeof(MainPage));
    }

    public void ShowSettings() => _ = ShowSettingsAsync();

    public async Task ShowSettingsAsync()
    {
        if (_lifetime.IsStopping) return;
        _fit ??= FitToContentAsync();
        await _fit;
        if (_lifetime.IsStopping) return;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        BringToForeground(WindowNative.GetWindowHandle(this));
        if (RootFrame.Content is MainPage page) await page.OnSettingsOpenedAsync();
    }

    // Activate() alone is refused by Windows when another process owns the foreground, which leaves the window behind other windows. Sharing input state with the foreground thread lifts that restriction.
    private static void BringToForeground(IntPtr window)
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == window) return;
        uint currentThread = GetCurrentThreadId();
        uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        bool attached = foregroundThread != 0 && foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            SetWindowPos(window, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
            SetWindowPos(window, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    public async void ShowDiagnostics()
    {
        await ShowSettingsAsync();
        if (RootFrame.Content is MainPage page) page.SelectDiagnostics();
    }

    public async void ShowMessage(string message)
    {
        await ShowSettingsAsync();
        if (RootFrame.Content is MainPage page) page.ShowMessage(message);
    }

    // Sizes the still-hidden window once to the tallest settings page, never beyond the work area of the screen it is on, and moves it fully on-screen.
    private async Task FitToContentAsync()
    {
        try
        {
            if (RootFrame.Content is not MainPage page) return;
            double scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
            global::Windows.Graphics.RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            global::Windows.Graphics.SizeInt32 outer = AppWindow.Size, client = AppWindow.ClientSize;
            int width = Math.Min(outer.Width, work.Width - ScreenMargin);
            double pageWidth = Math.Min(PageMaxWidth, (width - (outer.Width - client.Width)) / scale - NavigationPaneWidth);
            double content = await page.MeasureTallestPageAsync(pageWidth);
            int chrome = outer.Height - client.Height;
            int desired = (int)Math.Ceiling((content + ContentPadding) * scale) + chrome;
            int height = Math.Min(Math.Max(desired, (int)Math.Round(MinimumHeight * scale)), work.Height - ScreenMargin);
            global::Windows.Graphics.PointInt32 position = AppWindow.Position;
            int x = Math.Clamp(position.X, work.X, work.X + work.Width - width);
            int y = Math.Clamp(position.Y, work.Y, work.Y + work.Height - height);
            AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, width, height));
        }
        catch (Exception) { }
    }

    public void UpdateSteamMonitoringPreference(bool enabled)
    {
        if (RootFrame.Content is MainPage page) page.UpdateSteamMonitoringPreference(enabled);
    }

    public void UpdateMessage(string message) { if (RootFrame.Content is MainPage page) page.ShowMessage(message); }

    public Task RefreshSetupStatusAsync() => RootFrame.Content is MainPage page ? page.RefreshSetupStatusAsync() : Task.CompletedTask;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool value);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (AllowClose) { (RootFrame.Content as IDisposable)?.Dispose(); return; }
        args.Cancel = true;
        if (RootFrame.Content is not MainPage page || await page.ConfirmPageChangeAsync()) sender.Hide();
    }
}
