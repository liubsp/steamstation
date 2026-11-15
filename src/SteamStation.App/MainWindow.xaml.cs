using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using WinRT.Interop;
using SteamStation.Core;

namespace SteamStation.App;

public sealed partial class MainWindow : Window
{
    private readonly ApplicationLifetime _lifetime;
    public bool AllowClose { get; set; }

    public MainWindow(ApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
        InitializeComponent();
        double scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        int width = Math.Min((int)Math.Round(860 * scale), area.WorkArea.Width - 32);
        int height = Math.Min((int)Math.Round(1000 * scale), area.WorkArea.Height - 32);
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(width, height));
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Closing += OnClosing;
        RootFrame.Navigate(typeof(MainPage));
    }

    public void ShowSettings()
    {
        if (_lifetime.IsStopping) return;
        AppWindow.Show();
        Activate();
    }

    public void ShowDiagnostics()
    {
        ShowSettings();
        if (RootFrame.Content is MainPage page) page.SelectDiagnostics();
    }

    public void ShowMessage(string message)
    {
        ShowSettings();
        if (RootFrame.Content is MainPage page) page.ShowMessage(message);
    }

    public void UpdateSteamMonitoringPreference(bool enabled)
    {
        if (RootFrame.Content is MainPage page) page.UpdateSteamMonitoringPreference(enabled);
    }

    public void UpdateMessage(string message) { if (RootFrame.Content is MainPage page) page.ShowMessage(message); }

    public Task RefreshSetupStatusAsync() => RootFrame.Content is MainPage page ? page.RefreshSetupStatusAsync() : Task.CompletedTask;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (AllowClose) { (RootFrame.Content as IDisposable)?.Dispose(); return; }
        args.Cancel = true;
        if (RootFrame.Content is not MainPage page || await page.ConfirmPageChangeAsync()) sender.Hide();
    }
}
