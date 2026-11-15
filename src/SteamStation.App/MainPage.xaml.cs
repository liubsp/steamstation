using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using System.Text.Json;
using SteamStation.Core;
using SteamStation.Core.Audio;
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

public sealed partial class MainPage : Page, IDisposable
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ISettingsStore _settingsStore;
    private readonly SerializedSettingsStore _serializedStore;
    private readonly ISecretStore _secretStore;
    private readonly IDiagnosticExporter _diagnosticExporter;
    private readonly IControlProviderService _controlProvider;
    private readonly SteamMonitorStatus _steamStatus;
    private readonly IDisplayController _displays;
    private readonly AutomationService _automation;
    private readonly HealthMonitor _health;
    private readonly TrayStateController _trayState;
    private readonly IAudioOutputController _audioOutput;
    private bool? _playScreenConnected;
    private bool? _pinnedAudioConnected;
    private AppSettings _settings = new();
    private bool _pageDirty;
    private bool _suppressNavigation;
    private string _currentTag = "General";
    private Func<Task<bool>>? _saveCurrentPage;
    private Action? _discardCurrentPage;
    private CheckBox? _monitorSteamAutomatically;
    private readonly SemaphoreSlim _settingsSaveGate = new(1, 1);
    private readonly SemaphoreSlim _pageGate = new(1, 1);
    private bool _measuring;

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
        _serializedStore = services.GetRequiredService<SerializedSettingsStore>();
        _health = services.GetRequiredService<HealthMonitor>();
        _trayState = services.GetRequiredService<TrayStateController>();
        _audioOutput = services.GetRequiredService<IAudioOutputController>();
        ((App)Application.Current).StatusChanged += UpdateSetupStatus;
        Loaded += OnLoaded;
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, "General"));
    }

    public void SelectDiagnostics() => Select("General");

    public Task<bool> ConfirmPageChangeAsync() => ConfirmPageChangeCoreAsync();

    public void ShowMessage(string message) => SetStatus(message);
    public async Task RefreshSetupStatusAsync() { _settings = await _settingsStore.LoadAsync(); UpdateSetupStatus(); }

    public void Dispose() { ((App)Application.Current).StatusChanged -= UpdateSetupStatus; _settingsSaveGate.Dispose(); _pageGate.Dispose(); }

    // Builds each page without showing it and returns the tallest content height in DIPs at the given width; page builds that talk to Home Assistant are skipped while measuring.
    public async Task<double> MeasureTallestPageAsync(double width)
    {
        await _pageGate.WaitAsync();
        string original = _currentTag;
        _measuring = true;
        try
        {
            _settings = await _settingsStore.LoadAsync();
            double tallest = 0;
            foreach (string tag in new[] { "General", "Displays", "Devices" })
            {
                await ShowCoreAsync(tag);
                PageContent.Measure(new global::Windows.Foundation.Size(width, double.PositiveInfinity));
                tallest = Math.Max(tallest, PageContent.DesiredSize.Height);
            }
            return tallest;
        }
        finally
        {
            _measuring = false;
            await ShowCoreAsync(original);
            _pageGate.Release();
        }
    }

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

    private void Show(string tag) => _ = ShowAsync(tag);

    private async Task ShowAsync(string tag)
    {
        await _pageGate.WaitAsync();
        try { await ShowCoreAsync(tag); }
        finally { _pageGate.Release(); }
    }

    private Task ShowCoreAsync(string tag)
    {
        _currentTag = tag; _pageDirty = false; _saveCurrentPage = null; _discardCurrentPage = null; _monitorSteamAutomatically = null;
        Heading.Text = tag switch { "Devices" => "Play screen control", "Input" => "Input selection", _ => tag };
        FormPanel.Children.Clear();
        StatusText.Text = string.Empty;
        UpdateSetupStatus();
        if (!_measuring) _ = RefreshLocalStatusAsync();
        switch (tag)
        {
            case "General": ShowGeneral(); break;
            case "Devices": ShowDeviceControl(); break;
            case "Displays": return ShowDisplaysAsync();
        }
        return Task.CompletedTask;
    }

    private async Task<bool> ConfirmPageChangeCoreAsync()
    {
        if (!_pageDirty) return true;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Store the entered token?", Content = "A Home Assistant token has been entered but is not stored yet.", PrimaryButtonText = "Store token", SecondaryButtonText = "Discard", CloseButtonText = "Keep editing", DefaultButton = ContentDialogButton.Primary };
        ContentDialogResult choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.Primary) return _saveCurrentPage is not null && await _saveCurrentPage();
        if (choice == ContentDialogResult.Secondary) { _discardCurrentPage?.Invoke(); _pageDirty = false; return true; }
        return false;
    }

    private void MarkDirty() => _pageDirty = true;
    private void MarkSaved() => _pageDirty = false;

    private void ShowGeneral()
    {
        Description.Text = "Choose how SteamStation runs, starts, and reports transitions. Changes are saved automatically.";
        var monitor = new CheckBox { Content = "Monitor Steam Big Picture automatically", IsChecked = _settings.General.MonitorSteamAutomatically };
        _monitorSteamAutomatically = monitor;
        var steamState = InfoText($"Current Steam detection: {(_steamStatus.Snapshot.Stable ? "Big Picture active" : "inactive")}.");
        var notifications = new CheckBox { Content = "Show transition and error notifications", IsChecked = _settings.General.ShowNotifications };
        var startup = new CheckBox { Content = "Start when I sign in", IsChecked = false };
        var startMinimized = new CheckBox { Content = "Start minimized to tray", IsChecked = _settings.General.StartMinimizedToTray };
        _ = LoadStartupStateAsync(startup);
        bool updating = false;
        async Task PersistGeneralAsync(bool startupChanged = false)
        {
            if (updating) return;
            if (monitor.IsChecked == true && GetSetupIssues(_settings).Length > 0)
            {
                updating = true; monitor.IsChecked = false; updating = false;
                SetStatus("Finish Displays and Play screen control before enabling automatic switching.", false);
                return;
            }
            _settings = _settings with { General = _settings.General with { MonitorSteamAutomatically = monitor.IsChecked == true, ShowNotifications = notifications.IsChecked == true, StartAutomaticallyWhenSignedIn = startup.IsChecked == true, StartMinimizedToTray = startMinimized.IsChecked == true } };
            if (!await SaveSettingsAsync("Saved automatically.")) return;
            await ((App)Application.Current).SetSteamMonitoringAsync(monitor.IsChecked == true);
            if (startupChanged && !await SetStartupStateAsync(startup.IsChecked == true)) SetStatus("Settings were saved, but Windows did not accept the startup change.", false);
        }
        var startupSettings = new Button { Content = "Windows Startup apps", HorizontalAlignment = HorizontalAlignment.Left };
        startupSettings.VerticalAlignment = VerticalAlignment.Center;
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
        monitor.Checked += async (_, _) => await PersistGeneralAsync(); monitor.Unchecked += async (_, _) => await PersistGeneralAsync();
        notifications.Checked += async (_, _) => await PersistGeneralAsync(); notifications.Unchecked += async (_, _) => await PersistGeneralAsync();
        startup.Checked += async (_, _) => await PersistGeneralAsync(startupChanged: true); startup.Unchecked += async (_, _) => await PersistGeneralAsync(startupChanged: true);
        startMinimized.Checked += async (_, _) => await PersistGeneralAsync(); startMinimized.Unchecked += async (_, _) => await PersistGeneralAsync();
        FormPanel.Children.Add(Row(monitor, HelpButton("Automatic Steam monitoring", "When enabled, SteamStation watches visible Steam windows. A stable Big Picture window enters play mode; leaving Big Picture restores the desktop.")));
        FormPanel.Children.Add(steamState); FormPanel.Children.Add(notifications); FormPanel.Children.Add(Row(startup, startMinimized, startupSettings));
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
        Description.Text = "Connect SteamStation to Home Assistant, then choose how it controls the Play screen during mode transitions.";
        var url = new TextBox { Header = RequiredHeader("Home Assistant URL"), Text = _settings.Control.BaseUrl, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var allowCertificate = new CheckBox { Content = "Allow an untrusted certificate only for this Home Assistant host", IsChecked = _settings.Control.AllowUntrustedCertificate };
        var token = new PasswordBox { Header = RequiredHeader("Home Assistant access token"), Width = 300, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Paste a long-lived access token" };
        var tokenStatus = InfoText("Checking protected token status...");
        var tokenPending = InfoText(string.Empty);
        var connectionStatus = InfoText("Connection has not been checked in this session.");
        var method = new ComboBox { Header = RequiredHeader("Play screen control method"), Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        method.Items.Add(new ComboBoxItem { Content = "Google TV (TCL)", Tag = "tcl-google-tv" }); method.SelectedIndex = 0;
        var remote = new ComboBox { Header = RequiredHeader("Google TV remote"), Width = 460, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "Refresh to load compatible remote entities", IsEditable = false };
        var hdmi = NumberField("HDMI input number", _settings.Input.TclHdmiNumber); hdmi.Minimum = 1; hdmi.Maximum = 4; hdmi.SmallChange = 1;
        if (!string.IsNullOrWhiteSpace(_settings.Input.RemoteEntityId))
        {
            string label = string.IsNullOrWhiteSpace(_settings.Input.RemoteEntityName) ? _settings.Input.RemoteEntityId : $"{_settings.Input.RemoteEntityName} ({_settings.Input.RemoteEntityId})";
            var current = new ComboBoxItem { Content = label, Tag = _settings.Input.RemoteEntityId }; remote.Items.Add(current); remote.SelectedItem = current;
        }
        var tokenAction = new Button { Content = "Store token", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out object accent) && accent is Style accentStyle) tokenAction.Style = accentStyle;
        var removeToken = new Button { Content = "Remove stored token", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        bool tokenStored = false;
        bool loadingControls = true;
        int connectionEditVersion = 0;
        int methodEditVersion = 0;
        async Task UpdateTokenStatusLocalAsync()
        {
            tokenStored = await _secretStore.HasHomeAssistantTokenAsync();
            tokenAction.Content = tokenStored ? "Replace token" : "Store token";
            removeToken.IsEnabled = tokenStored;
            SetInlineStatus(tokenStatus, tokenStored ? "Protected token is stored for this Windows account." : "No Home Assistant token is stored.", tokenStored);
            if (tokenStored && Uri.TryCreate(_settings.Control.BaseUrl, UriKind.Absolute, out _)) await VerifyConnectionAsync();
        }
        async Task VerifyConnectionAsync()
        {
            int testedVersion = connectionEditVersion;
            ProviderTestResult result = await _controlProvider.TestAsync(CancellationToken.None);
            if (testedVersion != connectionEditVersion) return;
            _settings = _settings with { Control = _settings.Control with { ConnectionVerified = result.Success } };
            await SaveSettingsAsync(string.Empty);
            SetInlineStatus(connectionStatus, result.Message, result.Success);
            UpdateSetupStatus();
        }
        async Task<bool> StoreTokenAsync()
        {
            if (string.IsNullOrWhiteSpace(token.Password)) return true;
            try
            {
                _settings = _settings with { Control = _settings.Control with { ConnectionVerified = false, PowerVerified = false } };
                if (!await SaveSettingsAsync(string.Empty)) return false;
                await _secretStore.SetHomeAssistantTokenAsync(token.Password);
                connectionEditVersion++;
                token.Password = string.Empty;
                MarkSaved();
                await UpdateTokenStatusLocalAsync();
                SetInlineStatus(tokenPending, "Token stored securely for this Windows account.", true);
                return true;
            }
            catch (Exception exception)
            {
                SetInlineStatus(tokenPending, "Token could not be stored: " + exception.Message, false);
                return false;
            }
        }
        async Task PersistConnectionAsync(int version, bool immediate = false)
        {
            if (!immediate) await Task.Delay(400);
            if (version != connectionEditVersion) return;
            _settings = _settings with { Control = _settings.Control with { BaseUrl = url.Text.Trim(), AllowUntrustedCertificate = allowCertificate.IsChecked == true, ConnectionVerified = false, PowerVerified = false } };
            if (!await SaveSettingsAsync("Home Assistant settings saved automatically.")) return;
            UpdateSetupStatus();
            if (tokenStored && Uri.TryCreate(_settings.Control.BaseUrl, UriKind.Absolute, out _)) await VerifyConnectionAsync();
        }
        void QueueConnectionSave()
        {
            if (loadingControls) return;
            int version = ++connectionEditVersion;
            _ = PersistConnectionAsync(version);
        }
        async Task PersistMethodSettingsAsync()
        {
            if (loadingControls) return;
            methodEditVersion++;
            string? remoteId = (remote.SelectedItem as ComboBoxItem)?.Tag as string;
            string? remoteName = remote.SelectedItem is ComboBoxItem selected && selected.Content is string content && remoteId is not null
                ? content.EndsWith($" ({remoteId})", StringComparison.Ordinal) ? content[..^(remoteId.Length + 3)] : null
                : null;
            _settings = _settings with
            {
                Control = _settings.Control with { PowerEntityId = remoteId, StateEntityId = remoteId, PowerVerified = false },
                Input = _settings.Input with { ProviderId = "tcl-google-tv", RemoteEntityId = remoteId, RemoteEntityName = remoteName, TclHdmiNumber = (int)hdmi.Value, SelectionVerified = false }
            };
            await SaveSettingsAsync("Play screen control saved automatically.");
            UpdateSetupStatus();
        }
        async Task RefreshAsync()
        {
            try
            {
                string? selectedId = (remote.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Input.RemoteEntityId;
                IReadOnlyList<EntitySuggestion> items = await _controlProvider.DiscoverAsync(ProviderCapabilities.CanSendRemoteKeys, CancellationToken.None);
                loadingControls = true;
                FillEntitySelector(remote, items, selectedId);
                loadingControls = false;
                EntitySuggestion? selected = items.FirstOrDefault(item => string.Equals(item.Entity.EntityId, selectedId, StringComparison.Ordinal));
                if (selected is not null)
                {
                    _settings = _settings with { Input = _settings.Input with { RemoteEntityName = selected.Entity.FriendlyName } };
                    await SaveSettingsAsync(string.Empty);
                }
                SetInlineStatus(connectionStatus, $"Found {items.Count} compatible Google TV remote(s).", items.Count > 0);
                await UpdateTokenStatusLocalAsync();
            }
            catch (Exception exception) { loadingControls = false; SetInlineStatus(connectionStatus, "Refresh failed: " + exception.Message, false); }
        }
        _saveCurrentPage = StoreTokenAsync;
        _discardCurrentPage = () => token.Password = string.Empty;
        var refresh = new Button { Content = "Refresh remotes", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        refresh.Click += async (_, _) => await RefreshAsync();
        var testConnection = new Button { Content = "Test Home Assistant", HorizontalAlignment = HorizontalAlignment.Left };
        testConnection.Click += async (_, _) => await VerifyConnectionAsync();
        var testInput = new Button { Content = "Test HDMI selection", HorizontalAlignment = HorizontalAlignment.Left };
        var testPower = new Button { Content = "Test power on/off", HorizontalAlignment = HorizontalAlignment.Left };
        testPower.Click += async (_, _) => { int testedVersion = methodEditVersion; testPower.IsEnabled = false; SetStatus("Testing Play screen power on, then off…", true); PowerResult result = await _automation.TestPowerAsync(_settings); testPower.IsEnabled = true; if (testedVersion != methodEditVersion) return; _settings = _settings with { Control = _settings.Control with { ConnectionVerified = result.Success, PowerVerified = result.Success } }; await SaveSettingsAsync(string.Empty); SetStatus(result.Success ? "Play screen power on/off verified." : result.Error ?? "Power on/off verification failed.", result.Success); UpdateSetupStatus(); };
        testInput.Click += async (_, _) => { string? remoteId = (remote.SelectedItem as ComboBoxItem)?.Tag as string; if (remoteId is null) { SetStatus("Select a Google TV remote first.", false); return; } int testedVersion = methodEditVersion; AppSettings candidate = _settings with { Control = _settings.Control with { PowerEntityId = remoteId, StateEntityId = remoteId }, Input = _settings.Input with { ProviderId = "tcl-google-tv", RemoteEntityId = remoteId, TclHdmiNumber = (int)hdmi.Value } }; InputResult result = await _automation.TestInputAsync(candidate); if (testedVersion != methodEditVersion) return; _settings = _settings with { Input = _settings.Input with { SelectionVerified = result.Success } }; await SaveSettingsAsync(string.Empty); SetStatus(result.Success ? "HDMI selection test completed." : result.Error ?? "HDMI selection failed.", result.Success); UpdateSetupStatus(); };
        tokenAction.Click += async (_, _) => await StoreTokenAsync();
        removeToken.Click += async (_, _) => { await _secretStore.DeleteHomeAssistantTokenAsync(); connectionEditVersion++; _settings = _settings with { Control = _settings.Control with { ConnectionVerified = false, PowerVerified = false } }; await SaveSettingsAsync(string.Empty); await UpdateTokenStatusLocalAsync(); UpdateSetupStatus(); SetInlineStatus(tokenPending, "Stored Home Assistant token removed.", true); };
        url.TextChanged += (_, _) => QueueConnectionSave();
        allowCertificate.Checked += (_, _) => QueueConnectionSave(); allowCertificate.Unchecked += (_, _) => QueueConnectionSave();
        token.PasswordChanged += (_, _) =>
        {
            bool pending = !string.IsNullOrWhiteSpace(token.Password);
            tokenAction.IsEnabled = pending;
            if (pending) { MarkDirty(); SetInlineStatus(tokenPending, tokenStored ? "A replacement token is entered but not stored yet." : "A token is entered but not stored yet.", false); }
            else if (_pageDirty) { MarkSaved(); tokenPending.Text = string.Empty; }
        };
        remote.SelectionChanged += async (_, _) => await PersistMethodSettingsAsync();
        hdmi.ValueChanged += async (_, _) => await PersistMethodSettingsAsync();

        FormPanel.Children.Add(SectionHeader("Home Assistant"));
        FormPanel.Children.Add(InfoText("Home Assistant lets SteamStation securely power the Play screen, verify that it is ready, and send the control commands required by the selected method."));
        FormPanel.Children.Add(Row(url, HelpButton("Home Assistant URL", "The address SteamStation uses for Home Assistant REST requests, for example https://homeassistant.local:8123. Credentials embedded in the URL are rejected.")));
        FormPanel.Children.Add(allowCertificate);
        FormPanel.Children.Add(Row(token, tokenAction, HelpButton("Home Assistant access token", "A Long-Lived Access Token is the credential SteamStation uses to call your Home Assistant API. In Home Assistant, open your user profile, scroll to Long-Lived Access Tokens, create one for SteamStation, copy it once, and paste it here. Prefer a separate non-administrator Home Assistant user with access only to the required TV entity. Treat the token like a password and revoke it from that profile if this PC or token is compromised."), removeToken));
        FormPanel.Children.Add(tokenPending); FormPanel.Children.Add(tokenStatus); FormPanel.Children.Add(testConnection); FormPanel.Children.Add(connectionStatus);
        FormPanel.Children.Add(SectionHeader("HDMI input selection"));
        FormPanel.Children.Add(InfoText("This method controls the selected Play screen around display switching: it powers the TV on, waits until it responds, selects the PC's HDMI input, and powers it off after the desktop is restored."));
        FormPanel.Children.Add(Row(method, HelpButton("Control method", "Google TV (TCL) is the only currently verified method. Future verified methods can provide their own configuration below this selector.")));
        FormPanel.Children.Add(InfoText("Google TV (TCL) uses one Home Assistant remote entity for power, readiness, and HDMI navigation."));
        FormPanel.Children.Add(Row(remote, refresh));
        FormPanel.Children.Add(Row(hdmi, HelpButton("HDMI input", "The HDMI socket used by this PC. Selection sends HOME, opens TCL's source menu, moves to this HDMI number, and confirms.")));
        FormPanel.Children.Add(Row(testPower, testInput, HelpButton("Control verification", "Test power on/off verifies that Home Assistant can turn on the Play screen, observe it becoming ready, then turn it off and confirm the off state. Test HDMI selection verifies the configured TCL input navigation. A successful Enter Play or Desktop mode also verifies both controls.")));
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("Displays"); var finish = WizardButton("Finish setup"); finish.Click += async (_, _) => { await PersistConnectionAsync(++connectionEditVersion, immediate: true); await PersistMethodSettingsAsync(); if (_pageDirty) { SetInlineStatus(tokenPending, "Store or discard the entered token before finishing setup.", false); return; } await CompleteSetupAsync(); }; FormPanel.Children.Add(WizardRow(back, finish)); }
        loadingControls = false;
        if (!_measuring) _ = UpdateTokenStatusLocalAsync();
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
        var useCurrent = new Button { Content = "Pin detected settings", HorizontalAlignment = HorizontalAlignment.Left };
        var activatePlay = new Button { Content = "Enable Play screen and detect settings", HorizontalAlignment = HorizontalAlignment.Left };
        var refreshScreens = new Button { Content = "Refresh screens", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        bool loadingPins = false;
        DisplayEndpoint? selectedEndpoint = null;
        bool offline = false;

        static ComboBoxItem Option(string text, object? value) => new() { Content = text, Tag = value ?? "unset" };
        static bool IsUnset(ComboBox box) => Equals((box.SelectedItem as ComboBoxItem)?.Tag, "unset");
        void SelectValue(ComboBox box, object value) => box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
        IEnumerable<DisplayQuality> ActiveModes() => offline ? _settings.Displays.KnownModes : selectedEndpoint?.Modes ?? [];
        void LoadRefreshOptions(int? preferred)
        {
            bool wasLoading = loadingPins; loadingPins = true; refresh.Items.Clear(); refresh.Items.Add(Option("Not pinned", null));
            IEnumerable<DisplayQuality> modes = ActiveModes();
            if (!IsUnset(resolution) && (resolution.SelectedItem as ComboBoxItem)?.Tag is ValueTuple<int, int> size) modes = modes.Where(mode => mode.Width == size.Item1 && mode.Height == size.Item2);
            foreach (int rate in modes.Select(mode => mode.RefreshRate).Distinct().OrderByDescending(value => value)) refresh.Items.Add(Option($"{rate} Hz", rate));
            if (preferred is int value) SelectValue(refresh, value);
            if (refresh.SelectedItem is null) refresh.SelectedIndex = 0;
            refresh.IsEnabled = (selectedEndpoint is not null || offline) && refresh.Items.Count > 1; loadingPins = wasLoading;
        }
        void LoadPins(bool preferSaved)
        {
            loadingPins = true;
            string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string;
            selectedEndpoint = found.FirstOrDefault(item => string.Equals(item.StableId, playId, StringComparison.OrdinalIgnoreCase));
            resolution.Items.Clear(); refresh.Items.Clear(); hdr.Items.Clear();
            resolution.Items.Add(Option("Not pinned", null)); refresh.Items.Add(Option("Not pinned", null)); hdr.Items.Add(Option("Not pinned", null));
            bool capabilitiesAvailable = selectedEndpoint is { Active: true, Current: not null } && selectedEndpoint.Modes.Count > 0;
            offline = false;
            if (!capabilitiesAvailable)
            {
                if (!string.IsNullOrWhiteSpace(playId) && _settings.Displays.KnownModes.Count > 0)
                {
                    offline = true;
                    foreach (var size in _settings.Displays.KnownModes.Select(mode => (mode.Width, mode.Height)).Distinct().OrderByDescending(size => size.Width * size.Height)) resolution.Items.Add(Option($"{size.Width} x {size.Height}", size));
                    if (_settings.Displays.KnownHdrSupported) { hdr.Items.Add(Option("On", true)); hdr.Items.Add(Option("Off", false)); }
                    if (preferSaved && _settings.Displays.PinnedWidth is int offlineWidth && _settings.Displays.PinnedHeight is int offlineHeight)
                    {
                        if (resolution.Items.OfType<ComboBoxItem>().All(item => !Equals(item.Tag, (offlineWidth, offlineHeight)))) resolution.Items.Add(Option($"{offlineWidth} x {offlineHeight}", (offlineWidth, offlineHeight)));
                        SelectValue(resolution, (offlineWidth, offlineHeight));
                    }
                    if (resolution.SelectedItem is null) resolution.SelectedIndex = 0;
                    LoadRefreshOptions(preferSaved ? _settings.Displays.PinnedRefreshRate : null);
                    if (preferSaved && _settings.Displays.PinnedRefreshRate is int offlineRate && refresh.Items.OfType<ComboBoxItem>().All(item => !Equals(item.Tag, offlineRate))) { refresh.Items.Add(Option($"{offlineRate} Hz", offlineRate)); SelectValue(refresh, offlineRate); }
                    if (preferSaved && _settings.Displays.PinnedHdr is bool offlineHdr)
                    {
                        if (hdr.Items.OfType<ComboBoxItem>().All(item => !Equals(item.Tag, offlineHdr))) hdr.Items.Add(Option(offlineHdr ? "On" : "Off", offlineHdr));
                        SelectValue(hdr, offlineHdr);
                    }
                    if (hdr.SelectedItem is null) hdr.SelectedIndex = 0;
                    resolution.IsEnabled = true; refresh.IsEnabled = refresh.Items.Count > 1; hdr.IsEnabled = hdr.Items.Count > 1; useCurrent.IsEnabled = false;
                    activatePlay.IsEnabled = selectedEndpoint is not null && !selectedEndpoint.Active;
                    SetInlineStatus(screenStatus, "The Play screen cannot be read right now. These options come from the last time it was readable; enable it to detect its current settings.", false);
                    loadingPins = false;
                    return;
                }
                if (_settings.Displays.PinnedWidth is int savedWidth && _settings.Displays.PinnedHeight is int savedHeight) { resolution.Items.Add(Option($"{savedWidth} x {savedHeight}", (savedWidth, savedHeight))); resolution.SelectedIndex = 1; } else resolution.SelectedIndex = 0;
                if (_settings.Displays.PinnedRefreshRate is int savedRate) { refresh.Items.Add(Option($"{savedRate} Hz", savedRate)); refresh.SelectedIndex = 1; } else refresh.SelectedIndex = 0;
                if (_settings.Displays.PinnedHdr is bool inactiveSavedHdr) { hdr.Items.Add(Option(inactiveSavedHdr ? "On" : "Off", inactiveSavedHdr)); hdr.SelectedIndex = 1; } else hdr.SelectedIndex = 0;
                resolution.IsEnabled = refresh.IsEnabled = hdr.IsEnabled = useCurrent.IsEnabled = false;
                activatePlay.IsEnabled = selectedEndpoint is not null && !selectedEndpoint.Active;
                string message = string.IsNullOrWhiteSpace(playId) ? "Select a Play screen before configuring pins." : selectedEndpoint is null ? "The saved Play screen is not connected. Pins cannot be read until it returns." : "The Play screen is inactive, so its supported settings cannot be read. Enable it, then refresh screens.";
                SetInlineStatus(screenStatus, message, false);
                loadingPins = false;
                return;
            }
            DisplayEndpoint activeEndpoint = selectedEndpoint!;
            foreach (var size in activeEndpoint.Modes.Select(mode => (mode.Width, mode.Height)).Distinct().OrderByDescending(size => size.Width * size.Height))
                resolution.Items.Add(Option($"{size.Width} x {size.Height}", size));
            if (activeEndpoint.HdrSupported) { hdr.Items.Add(Option("On", true)); hdr.Items.Add(Option("Off", false)); }
            resolution.IsEnabled = resolution.Items.Count > 1; hdr.IsEnabled = activeEndpoint.HdrSupported; useCurrent.IsEnabled = true; activatePlay.IsEnabled = false;
            DisplayQuality? current = activeEndpoint.Current;
            if (preferSaved && _settings.Displays.PinnedWidth is int width && _settings.Displays.PinnedHeight is int height) SelectValue(resolution, (width, height));
            if (resolution.SelectedItem is null) resolution.SelectedIndex = 0;
            int? preferredRate = preferSaved ? _settings.Displays.PinnedRefreshRate : null;
            LoadRefreshOptions(preferredRate);
            if (preferSaved && _settings.Displays.PinnedHdr is bool savedHdr) SelectValue(hdr, savedHdr);
            if (hdr.SelectedItem is null) hdr.SelectedIndex = 0;
            SetInlineStatus(screenStatus, $"Detected current: {current!.Width}x{current.Height} at {current.RefreshRate} Hz; HDR {(current.Hdr ? "on" : "off")}.", true);
            loadingPins = false;
        }
        LoadPins(preferSaved: true);
        async Task PersistDisplaysAsync()
        {
            string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrWhiteSpace(playId)) return;
            if (selectedEndpoint is null && !offline)
            {
                _settings = _settings with { Displays = _settings.Displays with { TargetDisplayId = playId, CalibrationRequired = false } };
            }
            else
            {
                (int Width, int Height)? size = IsUnset(resolution) ? null : ((int Width, int Height)?)(resolution.SelectedItem as ComboBoxItem)?.Tag;
                int? rate = IsUnset(refresh) ? null : (int?)(refresh.SelectedItem as ComboBoxItem)?.Tag;
                bool? hdrValue = IsUnset(hdr) ? null : (bool?)(hdr.SelectedItem as ComboBoxItem)?.Tag;
                if (size is not null && rate is not null && !ActiveModes().Any(mode => mode.Width == size.Value.Width && mode.Height == size.Value.Height && mode.RefreshRate == rate)) { SetStatus("That resolution and refresh-rate combination is not supported by the Play screen.", false); return; }
                _settings = _settings with { Displays = _settings.Displays with { DesktopDisplayId = null, TargetDisplayId = playId, CalibrationRequired = false, PinsInitialized = offline ? _settings.Displays.PinsInitialized : selectedEndpoint!.Current is not null, PinnedWidth = size?.Width, PinnedHeight = size?.Height, PinnedRefreshRate = rate, PinnedHdr = hdrValue } };
            }
            await SaveSettingsAsync("Displays saved automatically.");
            UpdateSetupStatus();
        }
        refreshScreens.Click += async (_, _) => { FormPanel.Children.Clear(); await ShowDisplaysAsync(); };
        activatePlay.Click += async (_, _) => { string? playId = (play.SelectedItem as ComboBoxItem)?.Tag as string; if (playId is null) return; await _displays.EnableAsync(playId, CancellationToken.None); FormPanel.Children.Clear(); await ShowDisplaysAsync(); };
        useCurrent.Click += async (_, _) => { if (selectedEndpoint?.Current is not DisplayQuality current) return; loadingPins = true; SelectValue(resolution, (current.Width, current.Height)); LoadRefreshOptions(current.RefreshRate); if (selectedEndpoint.HdrSupported) SelectValue(hdr, current.Hdr); loadingPins = false; await PersistDisplaysAsync(); };
        play.SelectionChanged += async (_, _) => { if (loadingPins) return; LoadPins(preferSaved: false); await PersistDisplaysAsync(); };
        resolution.SelectionChanged += async (_, _) => { if (!loadingPins) { int? preferred = IsUnset(refresh) ? null : (int?)(refresh.SelectedItem as ComboBoxItem)?.Tag; LoadRefreshOptions(preferred); await PersistDisplaysAsync(); } };
        refresh.SelectionChanged += async (_, _) => { if (!loadingPins) await PersistDisplaysAsync(); };
        hdr.SelectionChanged += async (_, _) => { if (!loadingPins) await PersistDisplaysAsync(); };

        FormPanel.Children.Add(SectionHeader("Play screen"));
        FormPanel.Children.Add(InfoText("Choose the one screen used for gaming. Play mode shows only this screen; Desktop mode restores every other connected screen. SteamStation remembers a disconnected selection until it returns."));
        FormPanel.Children.Add(Row(play, HelpButton("Play screen", "Required. SteamStation never selects a Play screen automatically. Choose it explicitly; the stable selection remains saved when the screen is unplugged or powered off."), refreshScreens));
        FormPanel.Children.Add(SectionHeader("Pinned Play-screen settings"));
        FormPanel.Children.Add(InfoText("Pins keep selected Play-screen quality settings consistent when entering Play mode. Options come from the active Play screen, or from the last time it was readable while it is off or disconnected; unsupported settings stay disabled. Choose Not pinned to leave a setting unchanged."));
        FormPanel.Children.Add(screenStatus);
        FormPanel.Children.Add(Row(useCurrent, activatePlay, HelpButton("Pin detected settings", "Pins the resolution, refresh rate, and HDR state currently reported by the active Play screen. Enable the screen first if it is inactive. Changes are saved automatically.")));
        FormPanel.Children.Add(Row(resolution, refresh)); FormPanel.Children.Add(hdr);
        FormPanel.Children.Add(await CreateAudioSectionAsync());
        if (!_settings.General.SetupCompleted) { var back = WizardButton("Back", false); back.Click += (_, _) => Select("General"); var next = WizardButton("Next"); next.Click += (_, _) => Select("Devices"); FormPanel.Children.Add(WizardRow(back, next)); }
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
        if (_pageDirty) { SetStatus("Store or discard the entered Home Assistant token before exporting a settings snapshot.", false); return; }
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
        _settings = await _serializedStore.UpdateAsync(current => SettingsMerge.TakeObservations(_settings, current));
        var question = new ContentDialog { XamlRoot = XamlRoot, Title = "Start SteamStation when you sign in?", Content = "You can change this later in General settings or Windows Startup apps.", PrimaryButtonText = "Enable", SecondaryButtonText = "Not now", DefaultButton = ContentDialogButton.Secondary };
        if (await question.ShowAsync() == ContentDialogResult.Primary) await SetStartupStateAsync(true);
        Select("General"); SetStatus("Setup complete.");
    }
    private static string[] GetSetupIssues(AppSettings settings)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.Control.BaseUrl) || string.IsNullOrWhiteSpace(settings.Control.PowerEntityId) || string.IsNullOrWhiteSpace(settings.Input.RemoteEntityId) || settings.Input.ProviderId != "tcl-google-tv") issues.Add("configure Play screen control");
        else
        {
            if (!settings.Control.ConnectionVerified) issues.Add("verify Home Assistant");
            if (!settings.Control.PowerVerified) issues.Add("verify Play screen power");
            if (!settings.Input.SelectionVerified) issues.Add("verify HDMI selection");
        }
        if (settings.Displays.CalibrationRequired) issues.Add("calibrate Displays");
        return [.. issues];
    }

    private void UpdateSetupStatus()
    {
        IReadOnlyList<StatusLine> lines = StatusPanel.Build(new(_settings, _health.LatestResult, _trayState.FailureReason, _trayState.LastSwitchSuccess, _playScreenConnected, _pinnedAudioConnected));
        StatusList.Children.Clear();
        StatusList.Children.Add(new TextBlock { Text = "Status", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Opacity = 0.7 });
        foreach (StatusLine line in lines)
        {
            var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right };
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "● ", Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(StatusColor(line.Severity)) });
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{line.Name}: {line.Text}" });
            StatusList.Children.Add(text);
        }
    }

    private static global::Windows.UI.Color StatusColor(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Ok => Microsoft.UI.Colors.ForestGreen,
        StatusSeverity.Attention => Microsoft.UI.Colors.DarkOrange,
        StatusSeverity.Problem => Microsoft.UI.Colors.Red,
        _ => Microsoft.UI.Colors.Gray,
    };

    // Whether the play screen and a pinned audio device are connected comes from local enumeration, never from Home Assistant.
    private async Task RefreshLocalStatusAsync()
    {
        _playScreenConnected = null;
        _pinnedAudioConnected = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.Displays.TargetDisplayId))
                _playScreenConnected = (await _displays.EnumerateAsync()).Any(endpoint => endpoint.StableId == _settings.Displays.TargetDisplayId);
        }
        catch (Exception) { }
        try
        {
            if (_settings.Audio.Priority.Count > 0)
                _pinnedAudioConnected = AudioOutputPlanner.ChoosePinned(_settings.Audio.Priority, await _audioOutput.EnumerateAsync(CancellationToken.None)) is not null;
        }
        catch (Exception) { }
        UpdateSetupStatus();
    }

    public async Task OnSettingsOpenedAsync()
    {
        UpdateSetupStatus();
        _ = RefreshLocalStatusAsync();
        await ((App)Application.Current).EnsureFreshHealthAsync();
    }
    private async Task<bool> SaveSettingsAsync(string successMessage)
    {
        await _settingsSaveGate.WaitAsync();
        try
        {
            _settings = await _serializedStore.UpdateAsync(current => SettingsMerge.TakeObservations(_settings, current));
            if (!string.IsNullOrWhiteSpace(successMessage)) SetStatus(successMessage);
            return true;
        }
        catch (InvalidDataException exception)
        {
            SetStatus(exception.Message);
            return false;
        }
        finally { _settingsSaveGate.Release(); }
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
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 14, 0, 4), Width = 620, HorizontalAlignment = HorizontalAlignment.Left };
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

    private static void SetInlineStatus(TextBlock target, string value, bool? success = null)
    {
        target.Text = value;
        if (success is null) target.ClearValue(TextBlock.ForegroundProperty);
        else target.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(success.Value ? Microsoft.UI.Colors.ForestGreen : Microsoft.UI.Colors.Red);
    }

    private void SetStatus(string value, bool? success = null) => SetInlineStatus(StatusText, value, success);
}
