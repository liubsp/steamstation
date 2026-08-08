using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SteamStation.Core.Configuration;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.Windows.Migration;
using global::Windows.Storage;
using global::Windows.Storage.Pickers;
using WinRT.Interop;

namespace SteamStation.App;

public sealed partial class MainPage : Page
{
    private readonly ISettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly IDiagnosticExporter _diagnosticExporter;
    private readonly ITransitionJournalStore _transitionJournal;
    private readonly IControlProviderService _controlProvider;
    private readonly ProviderCatalog _providerCatalog;
    private AppSettings _settings = new();

    public MainPage()
    {
        InitializeComponent();
        IServiceProvider services = ((App)Application.Current).Services;
        _settingsStore = services.GetRequiredService<ISettingsStore>();
        _secretStore = services.GetRequiredService<ISecretStore>();
        _diagnosticExporter = services.GetRequiredService<IDiagnosticExporter>();
        _transitionJournal = services.GetRequiredService<ITransitionJournalStore>();
        _controlProvider = services.GetRequiredService<IControlProviderService>();
        _providerCatalog = services.GetRequiredService<ProviderCatalog>();
        Loaded += OnLoaded;
        Navigation.SelectedItem = Navigation.MenuItems[0];
    }

    public void SelectDiagnostics() => Select("Diagnostics");

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _settings = await _settingsStore.LoadAsync();
        Show((Navigation.SelectedItem as NavigationViewItem)?.Tag as string ?? "General");
        if (_settingsStore.LastRecoveryMessage is not null) SetStatus(_settingsStore.LastRecoveryMessage);
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag) Show(tag);
    }

    private void Select(string tag)
    {
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, tag));
        Show(tag);
    }

    private void Show(string tag)
    {
        Heading.Text = tag switch { "Devices" => "Device control", "Input" => "Input selection", _ => tag };
        FormPanel.Children.Clear();
        StatusText.Text = string.Empty;
        switch (tag)
        {
            case "General": ShowGeneral(); break;
            case "Devices": ShowDeviceControl(); break;
            case "Diagnostics": ShowDiagnostics(); break;
            case "Displays": ShowPlaceholder("Display calibration and quality controls arrive with the Windows display provider."); break;
            case "Input": ShowInputProviders(); break;
        }
    }

    private void ShowGeneral()
    {
        Description.Text = "Core behavior and migration. Changes are stored per user.";
        var monitor = new CheckBox { Content = "Monitor Steam Big Picture automatically", IsChecked = _settings.General.MonitorSteamAutomatically };
        var notifications = new CheckBox { Content = "Show transition and error notifications", IsChecked = _settings.General.ShowNotifications };
        var enterDebounce = NumberField("Enter debounce (ms)", _settings.General.EnterDebounceMilliseconds);
        var exitDebounce = NumberField("Exit debounce (ms)", _settings.General.ExitDebounceMilliseconds);
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) =>
        {
            _settings = _settings with
            {
                General = _settings.General with
                {
                    MonitorSteamAutomatically = monitor.IsChecked == true,
                    ShowNotifications = notifications.IsChecked == true,
                    EnterDebounceMilliseconds = (int)enterDebounce.Value,
                    ExitDebounceMilliseconds = (int)exitDebounce.Value,
                },
            };
            await SaveSettingsAsync("Settings saved.");
        };
        var import = new Button { Content = "Import snapshot...", HorizontalAlignment = HorizontalAlignment.Left };
        import.Click += ImportSnapshotAsync;
        FormPanel.Children.Add(monitor);
        FormPanel.Children.Add(notifications);
        FormPanel.Children.Add(enterDebounce);
        FormPanel.Children.Add(exitDebounce);
        FormPanel.Children.Add(Row(save, import));
    }

    private void ShowDeviceControl()
    {
        Description.Text = "Home Assistant connection. The token is encrypted separately with Windows DPAPI.";
        var url = new TextBox { Header = "Base URL", Text = _settings.Control.BaseUrl, Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        var allowCertificate = new CheckBox { Content = "Allow an untrusted certificate for this configured host", IsChecked = _settings.Control.AllowUntrustedCertificate };
        var token = new PasswordBox { Header = "Replacement token", Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        var save = new Button { Content = "Save connection", HorizontalAlignment = HorizontalAlignment.Left };
        var delete = new Button { Content = "Remove token", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) =>
        {
            _settings = _settings with { Control = _settings.Control with { BaseUrl = url.Text.Trim(), AllowUntrustedCertificate = allowCertificate.IsChecked == true } };
            await _settingsStore.SaveAsync(_settings);
            if (!string.IsNullOrWhiteSpace(token.Password))
            {
                await _secretStore.SetHomeAssistantTokenAsync(token.Password);
                token.Password = string.Empty;
            }
            await UpdateTokenStatusAsync("Connection settings saved.");
        };
        delete.Click += async (_, _) =>
        {
            await _secretStore.DeleteHomeAssistantTokenAsync();
            await UpdateTokenStatusAsync("Token removed.");
        };
        FormPanel.Children.Add(url);
        FormPanel.Children.Add(allowCertificate);
        FormPanel.Children.Add(token);
        var choices = new ComboBox { Header = "TV or power controller", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Discover or enter an entity ID" };
        choices.IsEditable = true;
        choices.Text = _settings.Control.PowerEntityId ?? string.Empty;
        var test = new Button { Content = "Test connection", HorizontalAlignment = HorizontalAlignment.Left };
        var discover = new Button { Content = "Discover", HorizontalAlignment = HorizontalAlignment.Left };
        var testDevice = new Button { Content = "Test selected", HorizontalAlignment = HorizontalAlignment.Left };
        test.Click += async (_, _) =>
        {
            await SaveConnectionAsync(url, allowCertificate, token);
            ProviderTestResult result = await _controlProvider.TestAsync(CancellationToken.None);
            SetStatus(result.Message);
        };
        discover.Click += async (_, _) =>
        {
            await SaveConnectionAsync(url, allowCertificate, token);
            IReadOnlyList<EntitySuggestion> suggestions = await _controlProvider.DiscoverAsync(CancellationToken.None);
            choices.Items.Clear();
            foreach (EntitySuggestion item in suggestions) choices.Items.Add(new ComboBoxItem { Content = item.Entity.FriendlyName ?? item.Entity.EntityId, Tag = item.Entity.EntityId });
            SetStatus(suggestions.Count == 0 ? "No compatible TV controllers found. You can enter an entity ID manually." : "Select a recommendation or enter an entity ID to override it.");
        };
        testDevice.Click += async (_, _) =>
        {
            string entityId = choices.SelectedItem is ComboBoxItem selected && selected.Tag is string id ? id : choices.Text.Trim();
            if (string.IsNullOrWhiteSpace(entityId)) { SetStatus("Select or enter an entity ID first."); return; }
            _settings = _settings with { Control = _settings.Control with { PowerEntityId = entityId, StateEntityId = entityId } };
            await _settingsStore.SaveAsync(_settings);
            ProviderTestResult result = await _controlProvider.TestEntityAsync(entityId, CancellationToken.None);
            SetStatus(result.Message);
        };
        FormPanel.Children.Add(choices);
        FormPanel.Children.Add(Row(save, delete, test, discover, testDevice));
        _ = UpdateTokenStatusAsync();
    }

    private async Task SaveConnectionAsync(TextBox url, CheckBox allowCertificate, PasswordBox token)
    {
        _settings = _settings with { Control = _settings.Control with { BaseUrl = url.Text.Trim(), AllowUntrustedCertificate = allowCertificate.IsChecked == true } };
        await _settingsStore.SaveAsync(_settings);
        if (!string.IsNullOrWhiteSpace(token.Password))
        {
            await _secretStore.SetHomeAssistantTokenAsync(token.Password);
            token.Password = string.Empty;
        }
    }

    private void ShowInputProviders()
    {
        Description.Text = "Only input providers compatible with the installed Home Assistant transport are shown.";
        foreach (ProviderDescriptor provider in _providerCatalog.Compatible(ProviderCapabilities.CanSelectSource).Concat(_providerCatalog.Compatible(ProviderCapabilities.CanRunScript)))
            FormPanel.Children.Add(new RadioButton { Content = provider.DisplayName, GroupName = "InputProvider", IsEnabled = false });
        SetStatus("Choose and test an input after device discovery.");
    }
    private void ShowDiagnostics()
    {
        Description.Text = "Application running. Automation is not configured. Redacted logs, last operation, and support export.";
        var export = new Button { Content = "Export redacted diagnostics", HorizontalAlignment = HorizontalAlignment.Left };
        export.Click += async (_, _) =>
        {
            string path = await _diagnosticExporter.ExportAsync();
            SetStatus($"Exported to {path}");
        };
        FormPanel.Children.Add(export);
        if (_settingsStore.LastRecoveryMessage is not null) SetStatus(_settingsStore.LastRecoveryMessage);
        else _ = UpdateJournalStatusAsync();
    }

    private async Task UpdateJournalStatusAsync()
    {
        TransitionJournalEntry? entry = await _transitionJournal.LoadAsync();
        SetStatus(entry is null ? "No transition has been recorded." : $"Last operation: {entry.Intent}, stage {entry.Stage}, {entry.UpdatedAt.LocalDateTime:g}.");
    }

    private void ShowPlaceholder(string description)
    {
        Description.Text = description;
        FormPanel.Children.Add(new TextBlock { Text = "Not configured yet.", FontSize = 12, Opacity = 0.65 });
    }

    private async void ImportSnapshotAsync(object sender, RoutedEventArgs args)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, ViewMode = PickerViewMode.List };
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, ((App)Application.Current).WindowHandle);
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null) return;
        PrototypeImportPreview preview = await PrototypeSettingsImporter.PreviewAsync(file.Path);
        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Import this snapshot?",
            Content = preview.RedactedSummary,
            PrimaryButtonText = "Import",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
        _settings = preview.Settings;
        await SaveSettingsAsync("Snapshot imported. Display calibration is required before automation can be enabled.");
        ShowGeneral();
    }

    private async Task SaveSettingsAsync(string successMessage)
    {
        try
        {
            await _settingsStore.SaveAsync(_settings);
            SetStatus(successMessage);
        }
        catch (InvalidDataException exception)
        {
            SetStatus(exception.Message);
        }
    }

    private async Task UpdateTokenStatusAsync(string? prefix = null)
    {
        bool tokenStored = await _secretStore.HasHomeAssistantTokenAsync();
        SetStatus($"{prefix}{(prefix is null ? string.Empty : " ")}Protected token: {(tokenStored ? "stored" : "not stored")}.");
    }

    private static NumberBox NumberField(string header, int value) => new()
    {
        Header = header,
        Value = value,
        Minimum = 0,
        Maximum = 60000,
        SmallChange = 250,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        Width = 180,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    private static StackPanel Row(params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (UIElement child in children) panel.Children.Add(child);
        return panel;
    }

    private void SetStatus(string value) => StatusText.Text = value;
}
