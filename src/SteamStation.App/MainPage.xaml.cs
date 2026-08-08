using Microsoft.UI.Xaml.Controls;

namespace SteamStation.App;

public sealed partial class MainPage : Page
{
    public MainPage()
    {
        InitializeComponent();
        Navigation.SelectedItem = Navigation.MenuItems[0];
    }

    public void SelectDiagnostics() => Select("Diagnostics");

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag) Show(tag);
    }

    private void Select(string tag)
    {
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>()
            .Single(item => Equals(item.Tag, tag));
        Show(tag);
    }

    private void Show(string tag)
    {
        Heading.Text = tag switch { "Devices" => "Device control", "Input" => "Input selection", _ => tag };
        Description.Text = tag == "Diagnostics"
            ? "Application and provider diagnostics will appear here. Logs are stored under LocalAppData without secrets."
            : "This capability-driven page will show only settings supplied by providers included in this build.";
    }
}
