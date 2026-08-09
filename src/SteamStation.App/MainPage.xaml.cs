using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using SteamStation.Core.Configuration;
using SteamStation.Core.Automation;
using SteamStation.Core.Diagnostics;
using SteamStation.Core.Providers;
using SteamStation.Windows.Migration;
using SteamStation.Triggers.Steam;
using global::Windows.Storage;
using global::Windows.Storage.Pickers;
using global::Windows.System;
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
    private readonly SteamMonitorStatus _steamStatus;
    private readonly IDisplayController _displays;
    private readonly AutomationService _automation;
    private readonly AppAutomationNotifier _automationNotifier;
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
        _steamStatus = services.GetRequiredService<SteamMonitorStatus>();
        _displays = services.GetRequiredService<IDisplayController>();
        _automation = services.GetRequiredService<AutomationService>();
        _automationNotifier = services.GetRequiredService<AppAutomationNotifier>();
        Loaded += OnLoaded;
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, "General"));
    }

    public void SelectDiagnostics() => Select("Diagnostics");

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _settings = await _settingsStore.LoadAsync();
        if (!_settings.General.SetupCompleted) Select("Devices");
        else Show((Navigation.SelectedItem as NavigationViewItem)?.Tag as string ?? "General");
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
            case "Displays": _ = ShowDisplaysAsync(); break;
            case "Input": ShowInputProviders(); break;
        }
    }

    private void ShowGeneral()
    {
        string[] setupIssues = GetSetupIssues(_settings);
        Description.Text = setupIssues.Length == 0 ? "Setup complete. Changes are stored per user." : "Setup: " + string.Join(" • ", setupIssues);
        var monitor = new CheckBox { Content = "Monitor Steam Big Picture automatically", IsChecked = _settings.General.MonitorSteamAutomatically };
        var notifications = new CheckBox { Content = "Show transition and error notifications", IsChecked = _settings.General.ShowNotifications };
        var startup = new CheckBox { Content = "Start when I sign in", IsChecked = false };
        _ = LoadStartupStateAsync(startup);
        var enterDebounce = NumberField("Enter debounce (ms)", _settings.General.EnterDebounceMilliseconds);
        var exitDebounce = NumberField("Exit debounce (ms)", _settings.General.ExitDebounceMilliseconds);
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left };
        var startupSettings = new Button { Content = "Windows Startup apps", HorizontalAlignment = HorizontalAlignment.Left };
        startupSettings.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
        save.Click += async (_, _) =>
        {
            if (monitor.IsChecked == true && GetSetupIssues(_settings).Length > 0) { SetStatus("Finish Device control, Displays, and Input selection before enabling automatic switching."); return; }
            _settings = _settings with
            {
                General = _settings.General with
                {
                    MonitorSteamAutomatically = monitor.IsChecked == true,
                    ShowNotifications = notifications.IsChecked == true,
                    StartAutomaticallyWhenSignedIn = startup.IsChecked == true,
                    EnterDebounceMilliseconds = (int)enterDebounce.Value,
                    ExitDebounceMilliseconds = (int)exitDebounce.Value,
                },
            };
            await SaveSettingsAsync("Settings saved.");
            if (!await SetStartupStateAsync(startup.IsChecked == true)) SetStatus("Windows did not accept the startup change. Open Windows Startup apps for details.");
            await ((App)Application.Current).SetSteamMonitoringAsync(monitor.IsChecked == true);
        };
        var import = new Button { Content = "Import snapshot...", HorizontalAlignment = HorizontalAlignment.Left };
        import.Click += ImportSnapshotAsync;
        FormPanel.Children.Add(monitor);
        FormPanel.Children.Add(notifications);
        FormPanel.Children.Add(startup);
        FormPanel.Children.Add(enterDebounce);
        FormPanel.Children.Add(exitDebounce);
        FormPanel.Children.Add(Row(save, import, startupSettings));
    }

    private void ShowDeviceControl()
    {
        Description.Text = "Home Assistant connection. The token is encrypted separately with Windows DPAPI.";
        var url = new TextBox { Header = "Base URL", Text = _settings.Control.BaseUrl, Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        var allowCertificate = new CheckBox { Content = "Allow an untrusted certificate for this configured host", IsChecked = _settings.Control.AllowUntrustedCertificate };
        var token = new PasswordBox { Header = "Replacement token", Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        var save = new Button { Content = "Save connection", HorizontalAlignment = HorizontalAlignment.Left };
        var delete = new Button { Content = "Remove token", HorizontalAlignment = HorizontalAlignment.Left };
        var choices = new ComboBox { Header = "TV or power controller", Width = 420, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Refresh to load Home Assistant entities", IsEditable = false };
        var refresh = new Button { Content = "Refresh", HorizontalAlignment = HorizontalAlignment.Left };
        var test = new Button { Content = "Test connection", HorizontalAlignment = HorizontalAlignment.Left };
        var testDevice = new Button { Content = "Test selected", HorizontalAlignment = HorizontalAlignment.Left };
        void AddCurrentSelection()
        {
            if (string.IsNullOrWhiteSpace(_settings.Control.PowerEntityId)) return;
            var current = new ComboBoxItem { Content = _settings.Control.PowerEntityId, Tag = _settings.Control.PowerEntityId };
            choices.Items.Add(current); choices.SelectedItem = current;
        }
        async Task RefreshEntitiesAsync(bool saveFirst)
        {
            try
            {
                if (saveFirst) await SaveConnectionAsync(url, allowCertificate, token);
                string? selectedId = (choices.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Control.PowerEntityId;
                IReadOnlyList<EntitySuggestion> suggestions = await _controlProvider.DiscoverAsync(ProviderCapabilities.CanPowerOn | ProviderCapabilities.CanPowerOff, CancellationToken.None);
                choices.Items.Clear();
                foreach (EntitySuggestion item in suggestions)
                {
                    string id = item.Entity.EntityId;
                    choices.Items.Add(new ComboBoxItem { Content = $"{item.Entity.FriendlyName ?? id} ({id})", Tag = id });
                }
                choices.SelectedItem = choices.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selectedId));
                SetStatus(suggestions.Count == 0 ? "No compatible Home Assistant TV controllers were found." : $"Found {suggestions.Count} compatible Home Assistant entities.");
            }
            catch (Exception exception) { SetStatus("Entity refresh failed: " + exception.Message); }
        }
        save.Click += async (_, _) => { await SaveConnectionAsync(url, allowCertificate, token); await UpdateTokenStatusAsync("Connection settings saved."); };
        delete.Click += async (_, _) => { await _secretStore.DeleteHomeAssistantTokenAsync(); await UpdateTokenStatusAsync("Token removed."); };
        test.Click += async (_, _) => { await SaveConnectionAsync(url, allowCertificate, token); ProviderTestResult result = await _controlProvider.TestAsync(CancellationToken.None); SetStatus(result.Message); };
        refresh.Click += async (_, _) => await RefreshEntitiesAsync(true);
        testDevice.Click += async (_, _) =>
        {
            string? entityId = (choices.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrWhiteSpace(entityId)) { SetStatus("Select a discovered entity first."); return; }
            ProviderTestResult result = await _controlProvider.TestEntityAsync(entityId, CancellationToken.None);
            if (result.Success) { _settings = _settings with { Control = _settings.Control with { PowerEntityId = entityId, StateEntityId = entityId } }; await _settingsStore.SaveAsync(_settings); }
            SetStatus(result.Message);
        };
        AddCurrentSelection();
        FormPanel.Children.Add(url); FormPanel.Children.Add(allowCertificate); FormPanel.Children.Add(token); FormPanel.Children.Add(choices);
        FormPanel.Children.Add(Row(save, delete, test)); FormPanel.Children.Add(Row(refresh, testDevice));
        if (!_settings.General.SetupCompleted) { var next = WizardButton("Next"); next.Click += (_, _) => Select("Displays"); FormPanel.Children.Add(WizardRow(null, next)); }
        _ = UpdateTokenStatusAsync(); _ = RefreshEntitiesAsync(false);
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
        Description.Text = "Choose how the TV changes input. A choice is stored only after a successful test, unless you explicitly accept it untested.";
        var provider = new ComboBox { Header = "Method", Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        ProviderDescriptor[] choices = _providerCatalog.Compatible(ProviderCapabilities.CanSelectSource).Concat(_providerCatalog.Compatible(ProviderCapabilities.CanRunScript)).Concat(_providerCatalog.Compatible(ProviderCapabilities.CanSendRemoteKeys)).Append(_providerCatalog.Find("none")!).DistinctBy(item => item.Id).ToArray();
        foreach (ProviderDescriptor choice in choices) provider.Items.Add(new ComboBoxItem { Content = choice.DisplayName, Tag = choice.Id });
        provider.SelectedItem = provider.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _settings.Input.ProviderId)) ?? provider.Items[0];
        var entity = new ComboBox { Header = "Home Assistant entity", Width = 420, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Refresh to load entities", IsEditable = false };
        string? currentEntity = _settings.Input.RemoteEntityId ?? _settings.Input.SourceEntityId;
        if (!string.IsNullOrWhiteSpace(currentEntity)) { var current = new ComboBoxItem { Content = currentEntity, Tag = currentEntity }; entity.Items.Add(current); entity.SelectedItem = current; }
        var refresh = new Button { Content = "Refresh entities", HorizontalAlignment = HorizontalAlignment.Left };
        var value = new TextBox { Header = "Source, script, or comma-separated remote keys", Text = _settings.Input.SourceName ?? _settings.Input.ScriptService ?? _settings.Input.RemoteCommand ?? string.Empty, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var hdmi = NumberField("HDMI number", _settings.Input.TclHdmiNumber); hdmi.Minimum = 1; hdmi.Maximum = 4; hdmi.SmallChange = 1;
        void UpdateInputFields()
        {
            string id = ((provider.SelectedItem as ComboBoxItem)?.Tag as string) ?? "none";
            entity.Visibility = id is "home-assistant-source" or "google-tv-remote" or "tcl-google-tv" ? Visibility.Visible : Visibility.Collapsed;
            refresh.Visibility = entity.Visibility;
            value.Visibility = id is "home-assistant-source" or "home-assistant-script" or "google-tv-remote" ? Visibility.Visible : Visibility.Collapsed;
            hdmi.Visibility = id == "tcl-google-tv" ? Visibility.Visible : Visibility.Collapsed;
            entity.Header = id == "home-assistant-source" ? "Media player entity" : "Remote entity";
            value.Header = id switch { "home-assistant-source" => "Source name", "home-assistant-script" => "Script service", "google-tv-remote" => "Comma-separated remote keys", _ => string.Empty };
        }
        async Task RefreshEntitiesAsync()
        {
            try
            {
                string? selectedId = (entity.SelectedItem as ComboBoxItem)?.Tag as string;
                string providerId = ((provider.SelectedItem as ComboBoxItem)?.Tag as string) ?? "none";
                ProviderCapabilities required = providerId == "home-assistant-source" ? ProviderCapabilities.CanSelectSource : providerId is "google-tv-remote" or "tcl-google-tv" ? ProviderCapabilities.CanSendRemoteKeys : ProviderCapabilities.None;
                if (required == ProviderCapabilities.None) { entity.Items.Clear(); SetStatus("This input method does not use a Home Assistant entity."); return; }
                IReadOnlyList<EntitySuggestion> suggestions = await _controlProvider.DiscoverAsync(required, CancellationToken.None);
                entity.Items.Clear();
                foreach (EntitySuggestion item in suggestions) { string id = item.Entity.EntityId; entity.Items.Add(new ComboBoxItem { Content = $"{item.Entity.FriendlyName ?? id} ({id})", Tag = id }); }
                entity.SelectedItem = entity.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selectedId));
                SetStatus(suggestions.Count == 0 ? "No compatible Home Assistant entities were found." : $"Found {suggestions.Count} compatible Home Assistant entities.");
            }
            catch (Exception exception) { SetStatus("Entity refresh failed: " + exception.Message); }
        }
        provider.SelectionChanged += (_, _) => UpdateInputFields(); refresh.Click += async (_, _) => await RefreshEntitiesAsync(); UpdateInputFields();
        var accept = new CheckBox { Content = "Save without testing (I accept it may not work)" };
        var test = new Button { Content = "Test and save", HorizontalAlignment = HorizontalAlignment.Left };
        var save = new Button { Content = "Save untested", HorizontalAlignment = HorizontalAlignment.Left };
        AppSettings Candidate() { string id = ((provider.SelectedItem as ComboBoxItem)?.Tag as string) ?? "none"; string selectedEntity = (entity.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty; return _settings with { Input = _settings.Input with { ProviderId = id, RemoteEntityId = selectedEntity, SourceEntityId = selectedEntity, SourceName = value.Text.Trim(), ScriptService = value.Text.Trim(), RemoteCommand = value.Text.Trim(), TclHdmiNumber = (int)hdmi.Value } }; }
        test.Click += async (_, _) => { AppSettings candidate = Candidate(); InputResult result = await _automation.TestInputAsync(candidate); if (result.Success) { _settings = candidate; await SaveSettingsAsync("Input test passed and the choice was saved."); } else SetStatus(result.Error ?? "Input test failed."); };
        save.Click += async (_, _) => { if (accept.IsChecked != true) { SetStatus("Tick the explicit acceptance box or run the test first."); return; } _settings = Candidate(); await SaveSettingsAsync("Untested input choice saved by explicit acceptance."); };
        FormPanel.Children.Add(provider); FormPanel.Children.Add(entity); FormPanel.Children.Add(refresh); FormPanel.Children.Add(value); FormPanel.Children.Add(hdmi); FormPanel.Children.Add(accept); FormPanel.Children.Add(Row(test, save));
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("Displays"); var finish = WizardButton("Finish setup"); finish.Click += async (_, _) => await CompleteSetupAsync(); FormPanel.Children.Add(WizardRow(back, finish)); }
    }
    private async Task ShowDisplaysAsync()
    {
        Description.Text = "Choose which screen is used at the desk and which is used for play.";
        IReadOnlyList<DisplayEndpoint> found = await _displays.EnumerateAsync();
        var desk = new ComboBox { Header = "Desk screen", Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        var play = new ComboBox { Header = "Play screen", Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        var width = new ComboBox { Header = "Minimum width", Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        var height = new ComboBox { Header = "Minimum height", Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        var refresh = new ComboBox { Header = "Minimum refresh rate", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (DisplayEndpoint display in found) { desk.Items.Add(new ComboBoxItem { Content = display.FriendlyName, Tag = display.StableId }); play.Items.Add(new ComboBoxItem { Content = display.FriendlyName, Tag = display.StableId }); }
        desk.SelectedItem = desk.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _settings.Displays.DesktopDisplayId));
        play.SelectedItem = play.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _settings.Displays.TargetDisplayId));
        var hdr = new CheckBox { Content = "Require HDR when the play screen supports it", IsChecked = _settings.Displays.RequireHdrWhenAvailable };
        var keepWidth = new CheckBox { Content = "Never lower current width", IsChecked = _settings.Displays.NeverLowerWidth };
        var keepHeight = new CheckBox { Content = "Never lower current height", IsChecked = _settings.Displays.NeverLowerHeight };
        var keepRefresh = new CheckBox { Content = "Never lower current refresh rate", IsChecked = _settings.Displays.NeverLowerRefreshRate };
        var keepHdr = new CheckBox { Content = "Never disable current HDR", IsChecked = _settings.Displays.NeverDisableHdr };
        void Fill(ComboBox box, IEnumerable<int> values, int selected, string suffix = "")
        {
            box.Items.Clear();
            foreach (int value in values.Distinct().Order()) box.Items.Add(new ComboBoxItem { Content = $"{value}{suffix}", Tag = value });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selected)) ?? box.Items.FirstOrDefault();
        }
        void RefreshQuality()
        {
            string? id = (play.SelectedItem as ComboBoxItem)?.Tag as string; DisplayEndpoint? selected = found.SingleOrDefault(item => item.StableId == id);
            if (selected is null) { width.Items.Clear(); height.Items.Clear(); refresh.Items.Clear(); return; }
            Fill(width, selected.Modes.Select(item => item.Width), _settings.Displays.MinimumWidth, " px");
            Fill(height, selected.Modes.Select(item => item.Height), _settings.Displays.MinimumHeight, " px");
            Fill(refresh, selected.Modes.Select(item => item.RefreshRate), _settings.Displays.MinimumRefreshRate, " Hz");
            hdr.IsEnabled = selected.Modes.Any(item => item.Hdr); if (!hdr.IsEnabled) hdr.IsChecked = false;
        }
        play.SelectionChanged += (_, _) => RefreshQuality(); RefreshQuality();
        var save = new Button { Content = "Save calibration", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = found.Count == 2 };
        save.Click += async (_, _) =>
        {
            string? deskId = (desk.SelectedItem as ComboBoxItem)?.Tag as string; string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string;
            int? minimumWidth = (width.SelectedItem as ComboBoxItem)?.Tag as int?; int? minimumHeight = (height.SelectedItem as ComboBoxItem)?.Tag as int?; int? minimumRefresh = (refresh.SelectedItem as ComboBoxItem)?.Tag as int?;
            if (found.Count != 2 || deskId is null || playId is null || deskId == playId || minimumWidth is null || minimumHeight is null || minimumRefresh is null) { SetStatus("Choose two different screens and each minimum play setting."); return; }
            _settings = _settings with { Displays = _settings.Displays with { DesktopDisplayId = deskId, TargetDisplayId = playId, CalibrationRequired = false, MinimumWidth = minimumWidth.Value, MinimumHeight = minimumHeight.Value, MinimumRefreshRate = minimumRefresh.Value, RequireHdrWhenAvailable = hdr.IsChecked == true, NeverLowerWidth = keepWidth.IsChecked == true, NeverLowerHeight = keepHeight.IsChecked == true, NeverLowerRefreshRate = keepRefresh.IsChecked == true, NeverDisableHdr = keepHdr.IsChecked == true } };
            await SaveSettingsAsync("Display calibration saved. Press Win+P if you ever need standard Windows display recovery.");
        };
        FormPanel.Children.Add(desk); FormPanel.Children.Add(play); FormPanel.Children.Add(Row(width, height)); FormPanel.Children.Add(refresh); FormPanel.Children.Add(hdr); FormPanel.Children.Add(Row(keepWidth, keepHeight)); FormPanel.Children.Add(Row(keepRefresh, keepHdr)); FormPanel.Children.Add(save);
        if (found.Count != 2) SetStatus($"Exactly two connected screens are required; found {found.Count}.");
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("Devices"); var next = WizardButton("Next"); next.Click += (_, _) => Select("Input"); FormPanel.Children.Add(WizardRow(back, next)); }
    }
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string StartupValueName = "SteamStation";

    private static string StartupCommand
    {
        get
        {
            string executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SteamStation.exe");
            return $"\"{executable}\" --startup";
        }
    }

    private static Task LoadStartupStateAsync(CheckBox checkBox)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRunKey);
            checkBox.IsChecked = string.Equals(key?.GetValue(StartupValueName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            checkBox.IsEnabled = false;
            checkBox.Content = "Start when I sign in (unavailable for this installation)";
        }
        return Task.CompletedTask;
    }

    private static Task<bool> SetStartupStateAsync(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupRunKey, writable: true);
            if (enabled) key.SetValue(StartupValueName, StartupCommand, RegistryValueKind.String);
            else key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            using RegistryKey? approval = Registry.CurrentUser.OpenSubKey(StartupApprovedKey, writable: true);
            approval?.DeleteValue(StartupValueName, throwOnMissingValue: false);
            using RegistryKey? verification = Registry.CurrentUser.OpenSubKey(StartupRunKey);
            bool registered = string.Equals(verification?.GetValue(StartupValueName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
            return Task.FromResult(enabled == registered);
        }
        catch (Exception) { return Task.FromResult(false); }
    }

    private void ShowDiagnostics()
    {
        Description.Text = "Live Steam observation, last transition, redacted logs, and support export.";
        var export = new Button { Content = "Export redacted diagnostics", HorizontalAlignment = HorizontalAlignment.Left };
        export.Click += async (_, _) =>
        {
            string path = await _diagnosticExporter.ExportAsync();
            SetStatus($"Exported to {path}");
        };
        var refresh = new Button { Content = "Refresh subsystem status", HorizontalAlignment = HorizontalAlignment.Left };
        refresh.Click += async (_, _) => await UpdateSubsystemStatusAsync();
        FormPanel.Children.Add(Row(export, refresh));
        if (_settingsStore.LastRecoveryMessage is not null) SetStatus(_settingsStore.LastRecoveryMessage);
        else _ = UpdateJournalStatusAsync();
    }

    private async Task UpdateSubsystemStatusAsync()
    {
        IReadOnlyList<DisplayEndpoint> displays = await _displays.EnumerateAsync();
        DisplayEndpoint? active = displays.SingleOrDefault(display => display.Active);
        ProviderTestResult connection = await _controlProvider.TestAsync(CancellationToken.None);
        string device = "TV state not configured.";
        if (!string.IsNullOrWhiteSpace(_settings.Control.PowerEntityId)) device = (await _controlProvider.TestEntityAsync(_settings.Control.PowerEntityId, CancellationToken.None)).Message;
        string mode = active is not null && active.Modes.Count > 0 && active.Modes[0] is DisplayQuality quality ? $"{quality.Width}x{quality.Height}@{quality.RefreshRate}, HDR {(quality.Hdr ? "on" : "off")}" : "unknown";
        string timeline = _automationNotifier.History.Count == 0 ? "No transition stages in this session." : string.Join(Environment.NewLine, _automationNotifier.History);
        SetStatus($"Display: {active?.FriendlyName ?? "unknown"}, {mode}.{Environment.NewLine}Home Assistant: {connection.Message} {device}{Environment.NewLine}{timeline}");
    }
    private async Task UpdateJournalStatusAsync()
    {
        TransitionJournalEntry? entry = await _transitionJournal.LoadAsync();
        (bool raw, bool stable, string evidence) = _steamStatus.Snapshot;
        string journal = entry is null ? "No transition has been recorded." : $"Last operation: {entry.Intent}, stage {entry.Stage}, {entry.UpdatedAt.LocalDateTime:g}.";
        string timeline = _automationNotifier.History.Count == 0 ? "No transition stages in this session." : string.Join(Environment.NewLine, _automationNotifier.History);
        SetStatus($"Steam raw: {raw}; stable: {stable}. {evidence}{Environment.NewLine}{journal}{Environment.NewLine}{timeline}");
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

    private async Task CompleteSetupAsync()
    {
        string[] issues = GetSetupIssues(_settings);
        if (issues.Length > 0) { SetStatus("Finish these steps first: " + string.Join(", ", issues)); return; }
        _settings = _settings with { General = _settings.General with { SetupCompleted = true } };
        await _settingsStore.SaveAsync(_settings);
        var question = new ContentDialog { XamlRoot = XamlRoot, Title = "Start SteamStation when you sign in?", Content = "You can change this later in General settings or Windows Startup apps.", PrimaryButtonText = "Enable", SecondaryButtonText = "Not now", DefaultButton = ContentDialogButton.Secondary };
        if (await question.ShowAsync() == ContentDialogResult.Primary) await SetStartupStateAsync(true);
        Select("General"); SetStatus("Setup complete.");
    }
    private static string[] GetSetupIssues(AppSettings settings)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.Control.BaseUrl) || string.IsNullOrWhiteSpace(settings.Control.PowerEntityId)) issues.Add("test Device control");
        if (settings.Displays.CalibrationRequired) issues.Add("calibrate Displays");
        if (string.IsNullOrWhiteSpace(settings.Input.ProviderId)) issues.Add("choose Input selection");
        return [.. issues];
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

    private static Button WizardButton(string text, bool accent = true)
    {
        var button = new Button { Content = text, MinWidth = 88 };
        if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out object value) && value is Style style) button.Style = style;
        return button;
    }

    private static Grid WizardRow(Button? back, Button next)
    {
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (back is not null) { Grid.SetColumn(back, 1); grid.Children.Add(back); }
        Grid.SetColumn(next, 2);
        grid.Children.Add(next);
        return grid;
    }
    private static StackPanel Row(params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (UIElement child in children) panel.Children.Add(child);
        return panel;
    }

    private void SetStatus(string value) => StatusText.Text = value;
}
