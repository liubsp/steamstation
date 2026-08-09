using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using System.Text.Json;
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
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ISettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly IDiagnosticExporter _diagnosticExporter;
    private readonly IControlProviderService _controlProvider;
    private readonly SteamMonitorStatus _steamStatus;
    private readonly IDisplayController _displays;
    private readonly AutomationService _automation;
    private AppSettings _settings = new();
    private bool _pageDirty;
    private bool _suppressNavigation;
    private string _currentTag = "General";
    private Func<Task<bool>>? _saveCurrentPage;
    private CheckBox? _monitorSteamAutomatically;

    public MainPage()
    {
        InitializeComponent();
        IServiceProvider services = ((App)Application.Current).Services;
        _settingsStore = services.GetRequiredService<ISettingsStore>();
        _secretStore = services.GetRequiredService<ISecretStore>();
        _diagnosticExporter = services.GetRequiredService<IDiagnosticExporter>();
        _controlProvider = services.GetRequiredService<IControlProviderService>();
        _steamStatus = services.GetRequiredService<SteamMonitorStatus>();
        _displays = services.GetRequiredService<IDisplayController>();
        _automation = services.GetRequiredService<AutomationService>();
        Loaded += OnLoaded;
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, "General"));
    }

    public void SelectDiagnostics() => Select("General");

    public Task<bool> ConfirmPageChangeAsync() => ConfirmPageChangeCoreAsync();

    public void ShowMessage(string message) => SetStatus(message);

    public void UpdateSteamMonitoringPreference(bool enabled)
    {
        _settings = _settings with { General = _settings.General with { MonitorSteamAutomatically = enabled } };
        if (_currentTag == "General" && _monitorSteamAutomatically is not null)
        {
            bool wasDirty = _pageDirty;
            _monitorSteamAutomatically.IsChecked = enabled;
            _pageDirty = wasDirty;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _settings = await _settingsStore.LoadAsync();
        if (!_settings.General.SetupCompleted) Select("Displays");
        else Show((Navigation.SelectedItem as NavigationViewItem)?.Tag as string ?? "General");
        if (_settingsStore.LastRecoveryMessage is not null) SetStatus(_settingsStore.LastRecoveryMessage);
    }

    private async void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNavigation || args.SelectedItemContainer?.Tag is not string tag || tag == _currentTag) return;
        if (!await ConfirmPageChangeCoreAsync())
        {
            _suppressNavigation = true;
            Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, _currentTag));
            _suppressNavigation = false;
            return;
        }
        Show(tag);
    }

    private void Select(string tag)
    {
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, tag));
    }

    private void Show(string tag)
    {
        _currentTag = tag; _pageDirty = false; _saveCurrentPage = null; _monitorSteamAutomatically = null;
        Heading.Text = tag switch { "Devices" => "Play screen control", "Input" => "Input selection", _ => tag };
        FormPanel.Children.Clear();
        StatusText.Text = string.Empty;
        switch (tag)
        {
            case "General": ShowGeneral(); break;
            case "Devices": ShowDeviceControl(); break;
            case "Displays": _ = ShowDisplaysAsync(); break;
        }
    }

    private async Task<bool> ConfirmPageChangeCoreAsync()
    {
        if (!_pageDirty) return true;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Save your changes?", Content = "This page has changes that have not been saved.", PrimaryButtonText = "Save", SecondaryButtonText = "Discard", CloseButtonText = "Keep editing", DefaultButton = ContentDialogButton.Primary };
        ContentDialogResult choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.Primary) return _saveCurrentPage is not null && await _saveCurrentPage();
        if (choice == ContentDialogResult.Secondary) { _pageDirty = false; return true; }
        return false;
    }

    private void MarkDirty() => _pageDirty = true;
    private void MarkSaved() => _pageDirty = false;

    private void ShowGeneral()
    {
        string[] setupIssues = GetSetupIssues(_settings);
        Description.Text = setupIssues.Length == 0 ? "Setup complete. Changes are stored for your Windows account." : "Setup: " + string.Join(" • ", setupIssues);
        var monitor = new CheckBox { Content = "Monitor Steam Big Picture automatically", IsChecked = _settings.General.MonitorSteamAutomatically };
        _monitorSteamAutomatically = monitor;
        var steamState = InfoText($"Current Steam detection: {(_steamStatus.Snapshot.Stable ? "Big Picture active" : "inactive")}.");
        var notifications = new CheckBox { Content = "Show transition and error notifications", IsChecked = _settings.General.ShowNotifications };
        var startup = new CheckBox { Content = "Start when I sign in", IsChecked = false };
        _ = LoadStartupStateAsync(startup);
        async Task<bool> SavePageAsync()
        {
            if (monitor.IsChecked == true && GetSetupIssues(_settings).Length > 0) { SetStatus("Finish Displays and Play screen control before enabling automatic switching."); return false; }
            _settings = _settings with { General = _settings.General with { MonitorSteamAutomatically = monitor.IsChecked == true, ShowNotifications = notifications.IsChecked == true, StartAutomaticallyWhenSignedIn = startup.IsChecked == true } };
            if (!await SaveSettingsAsync("General settings saved.")) return false;
            await ((App)Application.Current).SetSteamMonitoringAsync(monitor.IsChecked == true);
            if (!await SetStartupStateAsync(startup.IsChecked == true)) { SetStatus("General settings saved, but Windows did not accept the startup change."); }
            MarkSaved(); return true;
        }
        _saveCurrentPage = SavePageAsync;
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) => await SavePageAsync();
        var startupSettings = new Button { Content = "Windows Startup apps", HorizontalAlignment = HorizontalAlignment.Left };
        startupSettings.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
        var startPlay = new Button { Content = "Enter Play mode", HorizontalAlignment = HorizontalAlignment.Left };
        startPlay.Click += async (_, _) => await ((App)Application.Current).StartPlayModeAsync();
        var returnDesktop = new Button { Content = "Enter Desktop mode", HorizontalAlignment = HorizontalAlignment.Left };
        returnDesktop.Click += async (_, _) => await ((App)Application.Current).ReturnToDesktopAsync();
        var exportSettings = new Button { Content = "Export settings snapshot...", HorizontalAlignment = HorizontalAlignment.Left };
        exportSettings.Click += ExportSettingsSnapshotAsync;
        var import = new Button { Content = "Import settings snapshot...", HorizontalAlignment = HorizontalAlignment.Left };
        import.Click += async (sender, args) => { if (await ConfirmPageChangeCoreAsync()) ImportSnapshotAsync(sender, args); };
        var export = new Button { Content = "Export redacted diagnostics...", HorizontalAlignment = HorizontalAlignment.Left };
        export.Click += ExportDiagnosticsAsync;
        monitor.Checked += (_, _) => MarkDirty(); monitor.Unchecked += (_, _) => MarkDirty(); notifications.Checked += (_, _) => MarkDirty(); notifications.Unchecked += (_, _) => MarkDirty(); startup.Checked += (_, _) => MarkDirty(); startup.Unchecked += (_, _) => MarkDirty();
        FormPanel.Children.Add(Row(monitor, HelpButton("Automatic Steam monitoring", "When enabled, SteamStation watches visible Steam windows. A stable Big Picture window enters play mode; leaving Big Picture restores the desktop.")));
        FormPanel.Children.Add(steamState); FormPanel.Children.Add(notifications); FormPanel.Children.Add(startup);
        FormPanel.Children.Add(Row(save, startupSettings));
        FormPanel.Children.Add(InfoText("Quick actions"));
        FormPanel.Children.Add(Row(startPlay, returnDesktop));
        FormPanel.Children.Add(InfoText("Play mode opens Steam Big Picture and switches to the Play screen. Desktop mode closes Big Picture and restores every other screen."));
        FormPanel.Children.Add(InfoText("Support and migration"));
        FormPanel.Children.Add(Row(exportSettings, import, HelpButton("Settings snapshots", "A snapshot is a portable JSON backup of SteamStation settings. Export one before major changes or to move configuration to another PC. Import never includes a Home Assistant token, shows a redacted confirmation preview, and requires display calibration afterward.")));
        FormPanel.Children.Add(Row(export, HelpButton("Redacted diagnostics", "Creates a ZIP containing settings, recent logs, transition state, and a non-sensitive system summary. Tokens and credential-like values are excluded or redacted. You choose the save location each time.")));
        MarkSaved();
    }
    private void ShowDeviceControl()
    {
        Description.Text = "Connect Home Assistant, then configure the selected Play-screen control method.";
        var url = new TextBox { Header = RequiredHeader("Home Assistant URL"), Text = _settings.Control.BaseUrl, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var allowCertificate = new CheckBox { Content = "Allow an untrusted certificate only for this Home Assistant host", IsChecked = _settings.Control.AllowUntrustedCertificate };
        var token = new PasswordBox { Header = RequiredHeader("Home Assistant access token"), Width = 420, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Paste a token only to store or replace it" };
        var tokenStatus = InfoText("Checking protected token status...");
        var connectionStatus = InfoText("Connection has not been tested in this session.");
        var method = new ComboBox { Header = RequiredHeader("Play screen control method"), Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        method.Items.Add(new ComboBoxItem { Content = "Google TV (TCL)", Tag = "tcl-google-tv" }); method.SelectedIndex = 0;
        var remote = new ComboBox { Header = RequiredHeader("Google TV remote"), Width = 520, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Refresh to load compatible remote entities", IsEditable = false };
        var hdmi = NumberField("HDMI input number", _settings.Input.TclHdmiNumber); hdmi.Minimum = 1; hdmi.Maximum = 4; hdmi.SmallChange = 1;
        if (!string.IsNullOrWhiteSpace(_settings.Input.RemoteEntityId)) { var current = new ComboBoxItem { Content = _settings.Input.RemoteEntityId, Tag = _settings.Input.RemoteEntityId }; remote.Items.Add(current); remote.SelectedItem = current; }
        async Task UpdateTokenStatusLocalAsync() => tokenStatus.Text = $"Protected token: {(await _secretStore.HasHomeAssistantTokenAsync() ? "stored for this Windows account" : "not stored")}.";
        async Task RefreshAsync()
        {
            try
            {
                if (_pageDirty) { connectionStatus.Text = "Save Home Assistant changes before refreshing entities."; return; }
                string? selectedId = (remote.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Input.RemoteEntityId;
                IReadOnlyList<EntitySuggestion> items = await _controlProvider.DiscoverAsync(ProviderCapabilities.CanSendRemoteKeys, CancellationToken.None);
                FillEntitySelector(remote, items, selectedId);
                connectionStatus.Text = $"Found {items.Count} compatible Google TV remote(s).";
                await UpdateTokenStatusLocalAsync();
            }
            catch (Exception exception) { connectionStatus.Text = "Refresh failed: " + exception.Message; }
        }
        async Task<bool> SavePageAsync()
        {
            string? remoteId = (remote.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrWhiteSpace(remoteId)) { SetStatus("Select a Google TV remote from Home Assistant."); return false; }
            await SaveConnectionAsync(url, allowCertificate, token);
            _settings = _settings with { Control = _settings.Control with { PowerEntityId = remoteId, StateEntityId = remoteId }, Input = _settings.Input with { ProviderId = "tcl-google-tv", RemoteEntityId = remoteId, TclHdmiNumber = (int)hdmi.Value } };
            if (!await SaveSettingsAsync("Play screen control saved.")) return false;
            await UpdateTokenStatusLocalAsync(); MarkSaved(); return true;
        }
        _saveCurrentPage = SavePageAsync;
        var refresh = new Button { Content = "Refresh remotes", HorizontalAlignment = HorizontalAlignment.Left };
        refresh.Click += async (_, _) => await RefreshAsync();
        var testConnection = new Button { Content = "Test Home Assistant", HorizontalAlignment = HorizontalAlignment.Left };
        testConnection.Click += async (_, _) => { if (_pageDirty) { connectionStatus.Text = "Save Home Assistant changes before testing."; return; } ProviderTestResult result = await _controlProvider.TestAsync(CancellationToken.None); connectionStatus.Text = result.Message; await UpdateTokenStatusLocalAsync(); };
        var testInput = new Button { Content = "Test HDMI selection", HorizontalAlignment = HorizontalAlignment.Left };
        testInput.Click += async (_, _) => { string? remoteId = (remote.SelectedItem as ComboBoxItem)?.Tag as string; if (remoteId is null) { SetStatus("Select a Google TV remote first."); return; } AppSettings candidate = _settings with { Control = _settings.Control with { PowerEntityId = remoteId, StateEntityId = remoteId }, Input = _settings.Input with { ProviderId = "tcl-google-tv", RemoteEntityId = remoteId, TclHdmiNumber = (int)hdmi.Value } }; InputResult result = await _automation.TestInputAsync(candidate); SetStatus(result.Success ? "HDMI selection test completed." : result.Error ?? "HDMI selection failed."); };
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) => await SavePageAsync();
        var removeToken = new Button { Content = "Remove stored token", HorizontalAlignment = HorizontalAlignment.Left };
        removeToken.Click += async (_, _) => { await _secretStore.DeleteHomeAssistantTokenAsync(); await UpdateTokenStatusLocalAsync(); SetStatus("Stored Home Assistant token removed."); };
        url.TextChanged += (_, _) => MarkDirty(); token.PasswordChanged += (_, _) => MarkDirty(); allowCertificate.Checked += (_, _) => MarkDirty(); allowCertificate.Unchecked += (_, _) => MarkDirty(); remote.SelectionChanged += (_, _) => MarkDirty(); hdmi.ValueChanged += (_, _) => MarkDirty();

        FormPanel.Children.Add(SectionHeader("Home Assistant"));
        FormPanel.Children.Add(Row(url, HelpButton("Home Assistant URL", "The address SteamStation uses for Home Assistant REST requests, for example https://homeassistant.local:8123. Credentials embedded in the URL are rejected.")));
        FormPanel.Children.Add(allowCertificate);
        FormPanel.Children.Add(Row(token, HelpButton("Home Assistant access token", "Create a Long-Lived Access Token at the bottom of your Home Assistant user Profile, then paste it here once. SteamStation protects it with your Windows account and excludes it from settings and diagnostics.")));
        FormPanel.Children.Add(tokenStatus); FormPanel.Children.Add(Row(testConnection, removeToken)); FormPanel.Children.Add(connectionStatus);
        FormPanel.Children.Add(SectionHeader("Play screen control"));
        FormPanel.Children.Add(Row(method, HelpButton("Control method", "Google TV (TCL) is the only currently verified method. Future verified methods can provide their own configuration below this selector.")));
        FormPanel.Children.Add(InfoText("Google TV (TCL) uses one Home Assistant remote entity for power, readiness, and HDMI navigation."));
        FormPanel.Children.Add(Row(remote, refresh));
        FormPanel.Children.Add(Row(hdmi, HelpButton("HDMI input", "The HDMI socket used by this PC. Selection sends HOME, opens TCL's source menu, moves to this HDMI number, and confirms.")));
        FormPanel.Children.Add(testInput); FormPanel.Children.Add(save);
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("Displays"); var finish = WizardButton("Finish setup"); finish.Click += async (_, _) => { if (await SavePageAsync()) await CompleteSetupAsync(); }; FormPanel.Children.Add(WizardRow(back, finish)); }
        _ = UpdateTokenStatusLocalAsync(); MarkSaved();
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

    private async Task ShowDisplaysAsync()
    {
        Description.Text = "Select the Play screen. Play mode uses only that screen; desktop mode uses every other connected screen.";
        IReadOnlyList<DisplayEndpoint> found = await _displays.EnumerateAsync();
        var play = new ComboBox { Header = RequiredHeader("Play screen"), Width = 340, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Select a play screen" };
        foreach (DisplayEndpoint display in found)
            play.Items.Add(new ComboBoxItem { Content = display.FriendlyName, Tag = display.StableId });
        if (!string.IsNullOrWhiteSpace(_settings.Displays.TargetDisplayId))
        {
            ComboBoxItem? saved = play.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _settings.Displays.TargetDisplayId));
            if (saved is null)
            {
                saved = new ComboBoxItem { Content = "Saved play screen (not connected)", Tag = _settings.Displays.TargetDisplayId };
                play.Items.Add(saved);
            }
            play.SelectedItem = saved;
        }

        var screenStatus = InfoText(string.Empty);
        var resolution = new ComboBox { Header = "Pinned resolution", Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var refresh = new ComboBox { Header = "Pinned refresh rate", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var hdr = new ComboBox { Header = "Pinned HDR", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var useCurrent = new Button { Content = "Pin current settings", HorizontalAlignment = HorizontalAlignment.Left };
        var refreshScreens = new Button { Content = "Refresh screens", HorizontalAlignment = HorizontalAlignment.Left };
        bool loadingPins = false;
        DisplayEndpoint? selectedEndpoint = null;

        static ComboBoxItem Option(string text, object? value) => new() { Content = text, Tag = value ?? "unset" };
        static bool IsUnset(ComboBox box) => Equals((box.SelectedItem as ComboBoxItem)?.Tag, "unset");
        void SelectValue(ComboBox box, object value) => box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
        void LoadRefreshOptions(int? preferred)
        {
            bool wasLoading = loadingPins; loadingPins = true; refresh.Items.Clear(); refresh.Items.Add(Option("Not pinned", null));
            IEnumerable<DisplayQuality> modes = selectedEndpoint?.Modes ?? [];
            if (!IsUnset(resolution) && (resolution.SelectedItem as ComboBoxItem)?.Tag is ValueTuple<int, int> size) modes = modes.Where(mode => mode.Width == size.Item1 && mode.Height == size.Item2);
            foreach (int rate in modes.Select(mode => mode.RefreshRate).Distinct().OrderByDescending(value => value)) refresh.Items.Add(Option($"{rate} Hz", rate));
            if (preferred is int value) SelectValue(refresh, value);
            if (refresh.SelectedItem is null) refresh.SelectedIndex = 0;
            refresh.IsEnabled = selectedEndpoint is not null && refresh.Items.Count > 1; loadingPins = wasLoading;
        }
        void LoadPins(bool preferSaved)
        {
            loadingPins = true;
            string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string;
            selectedEndpoint = found.FirstOrDefault(item => string.Equals(item.StableId, playId, StringComparison.OrdinalIgnoreCase));
            resolution.Items.Clear(); hdr.Items.Clear();
            resolution.Items.Add(Option("Not pinned", null)); hdr.Items.Add(Option("Not pinned", null));
            if (selectedEndpoint is null)
            {
                resolution.SelectedIndex = refresh.SelectedIndex = hdr.SelectedIndex = 0;
                resolution.IsEnabled = refresh.IsEnabled = hdr.IsEnabled = useCurrent.IsEnabled = false;
                screenStatus.Text = string.IsNullOrWhiteSpace(playId) ? "Required: select a Play screen." : "The saved Play screen is not connected. Its selection and saved pins will be retained.";
                screenStatus.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                loadingPins = false;
                return;
            }
            foreach (var size in selectedEndpoint.Modes.Select(mode => (mode.Width, mode.Height)).Distinct().OrderByDescending(size => size.Width * size.Height))
                resolution.Items.Add(Option($"{size.Width} x {size.Height}", size));
            if (selectedEndpoint.HdrSupported) { hdr.Items.Add(Option("On", true)); hdr.Items.Add(Option("Off", false)); }
            resolution.IsEnabled = resolution.Items.Count > 1; hdr.IsEnabled = selectedEndpoint.HdrSupported; useCurrent.IsEnabled = selectedEndpoint.Current is not null;
            DisplayQuality? current = selectedEndpoint.Current;
            if (preferSaved && _settings.Displays.PinnedWidth is int width && _settings.Displays.PinnedHeight is int height) SelectValue(resolution, (width, height));
            else if (current is not null) SelectValue(resolution, (current.Width, current.Height));
            if (resolution.SelectedItem is null) resolution.SelectedIndex = 0;
            int? preferredRate = preferSaved ? _settings.Displays.PinnedRefreshRate : current?.RefreshRate;
            LoadRefreshOptions(preferredRate);
            if (preferSaved && _settings.Displays.PinnedHdr is bool savedHdr) SelectValue(hdr, savedHdr);
            else if (current is not null && selectedEndpoint.HdrSupported) SelectValue(hdr, current.Hdr);
            if (hdr.SelectedItem is null) hdr.SelectedIndex = 0;
            screenStatus.ClearValue(TextBlock.ForegroundProperty);
            screenStatus.Text = current is null ? "Current settings are unavailable while the Play screen is inactive. They will be detected automatically when it is active." : $"Detected current: {current.Width}x{current.Height} at {current.RefreshRate} Hz; HDR {(current.Hdr ? "on" : "off")}.";
            loadingPins = false;
        }
        LoadPins(preferSaved: true);
        refreshScreens.Click += async (_, _) => { if (_pageDirty) { SetStatus("Save or discard changes before refreshing screens."); return; } FormPanel.Children.Clear(); await ShowDisplaysAsync(); };
        useCurrent.Click += (_, _) => { if (selectedEndpoint?.Current is not DisplayQuality current) return; loadingPins = true; SelectValue(resolution, (current.Width, current.Height)); SelectValue(refresh, current.RefreshRate); if (selectedEndpoint.HdrSupported) SelectValue(hdr, current.Hdr); loadingPins = false; MarkDirty(); };
        play.SelectionChanged += (_, _) => { LoadPins(preferSaved: false); MarkDirty(); };
        resolution.SelectionChanged += (_, _) => { if (!loadingPins) { int? preferred = IsUnset(refresh) ? null : (int?)(refresh.SelectedItem as ComboBoxItem)?.Tag; LoadRefreshOptions(preferred); MarkDirty(); } };
        refresh.SelectionChanged += (_, _) => { if (!loadingPins) MarkDirty(); };
        hdr.SelectionChanged += (_, _) => { if (!loadingPins) MarkDirty(); };

        async Task<bool> SavePageAsync()
        {
            string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrWhiteSpace(playId)) { SetStatus("Play screen is required."); return false; }
            if (selectedEndpoint is null)
            {
                _settings = _settings with { Displays = _settings.Displays with { TargetDisplayId = playId, CalibrationRequired = false } };
            }
            else
            {
                (int Width, int Height)? size = IsUnset(resolution) ? null : ((int Width, int Height)?)(resolution.SelectedItem as ComboBoxItem)?.Tag;
                int? rate = IsUnset(refresh) ? null : (int?)(refresh.SelectedItem as ComboBoxItem)?.Tag;
                bool? hdrValue = IsUnset(hdr) ? null : (bool?)(hdr.SelectedItem as ComboBoxItem)?.Tag;
                if (size is not null && rate is not null && !selectedEndpoint.Modes.Any(mode => mode.Width == size.Value.Width && mode.Height == size.Value.Height && mode.RefreshRate == rate)) { SetStatus("That resolution and refresh-rate combination is not supported by the Play screen."); return false; }
                _settings = _settings with { Displays = _settings.Displays with { DesktopDisplayId = null, TargetDisplayId = playId, CalibrationRequired = false, PinnedWidth = size?.Width, PinnedHeight = size?.Height, PinnedRefreshRate = rate, PinnedHdr = hdrValue } };
            }
            if (!await SaveSettingsAsync("Play screen and optional pins saved.")) return false; MarkSaved(); return true;
        }
        _saveCurrentPage = SavePageAsync;
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += async (_, _) => await SavePageAsync();
        FormPanel.Children.Add(Row(play, HelpButton("Play screen", "Required. SteamStation shows only this screen during play mode and all other connected screens during desktop mode. A saved disconnected screen remains remembered until it returns or you select another."), refreshScreens));
        FormPanel.Children.Add(screenStatus);
        FormPanel.Children.Add(InfoText("Pins are optional. Each list contains only values reported by the selected Play screen. Current settings are selected automatically; choose Not pinned to leave a value unchanged."));
        FormPanel.Children.Add(Row(useCurrent, HelpButton("Pin current settings", "Resets all supported pin selectors to the Play screen settings detected while it is active. Pins are still saved only when you choose Save.")));
        FormPanel.Children.Add(Row(resolution, refresh)); FormPanel.Children.Add(hdr); FormPanel.Children.Add(save);
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("General"); var next = WizardButton("Next"); next.Click += (_, _) => Select("Devices"); FormPanel.Children.Add(WizardRow(back, next)); }
        MarkSaved();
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

    private async void ExportSettingsSnapshotAsync(object sender, RoutedEventArgs args)
    {
        if (_pageDirty) { SetStatus("Save or discard current changes before exporting a settings snapshot."); return; }
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = $"SteamStation-settings-{DateTimeOffset.Now:yyyyMMdd-HHmmss}" };
        picker.FileTypeChoices.Add("JSON settings", [".json"]);
        InitializeWithWindow.Initialize(picker, ((App)Application.Current).WindowHandle);
        StorageFile? destination = await picker.PickSaveFileAsync();
        if (destination is null) return;
        await FileIO.WriteTextAsync(destination, JsonSerializer.Serialize(_settings, SnapshotJsonOptions));
        SetStatus($"Settings snapshot saved as {destination.Name}. Home Assistant tokens are not included.");
    }
    private async void ExportDiagnosticsAsync(object sender, RoutedEventArgs args)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = $"SteamStation-diagnostics-{DateTimeOffset.Now:yyyyMMdd-HHmmss}" };
        picker.FileTypeChoices.Add("ZIP archive", [".zip"]);
        InitializeWithWindow.Initialize(picker, ((App)Application.Current).WindowHandle);
        StorageFile? destination = await picker.PickSaveFileAsync();
        if (destination is null) return;
        string generatedPath = await _diagnosticExporter.ExportAsync();
        try
        {
            StorageFile generated = await StorageFile.GetFileFromPathAsync(generatedPath);
            await generated.CopyAndReplaceAsync(destination);
            SetStatus($"Diagnostics saved as {destination.Name}.");
        }
        finally { if (File.Exists(generatedPath)) File.Delete(generatedPath); }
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
        if (string.IsNullOrWhiteSpace(settings.Control.BaseUrl) || string.IsNullOrWhiteSpace(settings.Control.PowerEntityId) || string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) || settings.Input.ProviderId != "tcl-google-tv") issues.Add("configure Play screen control");
        if (settings.Displays.CalibrationRequired) issues.Add("calibrate Displays");
        return [.. issues];
    }

    private async Task<bool> SaveSettingsAsync(string successMessage)
    {
        try
        {
            await _settingsStore.SaveAsync(_settings);
            SetStatus(successMessage);
            return true;
        }
        catch (InvalidDataException exception)
        {
            SetStatus(exception.Message);
            return false;
        }
    }

    private static void FillEntitySelector(ComboBox box, IReadOnlyList<EntitySuggestion> suggestions, string? selectedId)
    {
        box.Items.Clear();
        foreach (EntitySuggestion item in suggestions) { string id = item.Entity.EntityId; box.Items.Add(new ComboBoxItem { Content = $"{item.Entity.FriendlyName ?? id} ({id})", Tag = id }); }
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, selectedId));
    }

    private static TextBlock InfoText(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.72, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };

    private static StackPanel SectionHeader(string text)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 14, 0, 4) };
        panel.Children.Add(new Border { Height = 1, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray), Opacity = 0.45 });
        panel.Children.Add(new TextBlock { Text = text, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        return panel;
    }

    private static StackPanel RequiredHeader(string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 3,
        Children = { new TextBlock { Text = text }, new TextBlock { Text = "*", Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red) } }
    };

    private Button HelpButton(string title, string detail)
    {
        var button = new Button { Content = "?", Width = 30, Height = 30, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(button, title);
        button.Click += async (_, _) => await new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 }, CloseButtonText = "Close" }.ShowAsync();
        return button;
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
