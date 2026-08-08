using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(780, 520));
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

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (AllowClose) return;
        args.Cancel = true;
        sender.Hide();
    }
}
