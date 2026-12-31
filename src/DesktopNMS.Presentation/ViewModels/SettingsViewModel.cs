using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Updates;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>A selectable device-naming option shown in the settings combo box.</summary>
public sealed class DeviceNameOption
{
    public DeviceNameOption(DeviceNameStyle value, string label, string description)
    {
        Value = value;
        Label = label;
        Description = description;
    }

    public DeviceNameStyle Value { get; }

    public string Label { get; }

    public string Description { get; }

    public override string ToString() => Label;
}

/// <summary>A selectable startup-tab option shown in the settings combo box.</summary>
public sealed class StartupTabOption
{
    public StartupTabOption(StartupTab value, string label)
    {
        Value = value;
        Label = label;
    }

    public StartupTab Value { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

/// <summary>A choice in Settings → Devices → Ports layout (#569): <see cref="AppSettings.PortsLayoutTable"/> or <see cref="AppSettings.PortsLayoutCards"/>.</summary>
public sealed record PortsLayoutOption(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A choice in Settings → Updates → Update channel (#620), with what choosing it means.</summary>
public sealed record UpdateChannelOption(UpdateChannel Value, string Label, string Description)
{
    public override string ToString() => Label;
}

/// <summary>A choice in Settings → Window and start-up → Default map.</summary>
public sealed record DefaultMapOption(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A selectable stickiness option shown in the settings combo boxes.</summary>
public sealed class PersistenceOption
{
    public PersistenceOption(ToastPersistence value, string label, string description)
    {
        Value = value;
        Label = label;
        Description = description;
    }

    public ToastPersistence Value { get; }

    public string Label { get; }

    public string Description { get; }

    public override string ToString() => Label;
}

/// <summary>One clickable accent swatch in Settings → Theme (#681).</summary>
public sealed class AccentSwatchViewModel : ObservableObject
{
    private bool _isSelected;

    public AccentSwatchViewModel(AccentSwatchOption option)
    {
        Name = option.Name;
        Hex = option.Hex;
        ButtonFillHex = AccentContrast.EnsureButtonFillHex(option.Hex);
        // Darken the checkmark glyph when white against the raw swatch is below WCAG AA (#681).
        CheckmarkForegroundHex = AccentContrast.ContrastRatioWithWhite(option.Hex) >= AccentContrast.MinimumAaContrast
            ? "#FFFFFF"
            : "#11141A";
        ToolTipText = string.Equals(Hex, ButtonFillHex, StringComparison.OrdinalIgnoreCase)
            ? $"{Name} ({Hex})"
            : $"{Name} ({Hex} · button fill {ButtonFillHex})";
    }

    public string Name { get; }

    public string Hex { get; }

    public string ButtonFillHex { get; }

    public string CheckmarkForegroundHex { get; }

    public string ToolTipText { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>One indexed settings page for the Settings sidebar search (#680).</summary>
public sealed record SettingsSearchEntry(SettingsSection Section, string Title, string Category, string Keywords)
{
    public bool Matches(string term)
    {
        var words = term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return false;
        }

        foreach (var word in words)
        {
            if (!Title.Contains(word, StringComparison.OrdinalIgnoreCase)
                && !Category.Contains(word, StringComparison.OrdinalIgnoreCase)
                && !Keywords.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Settings dialog. Edits a copy so Cancel really cancels.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IUnsavedChanges
{
    private readonly ISettingsStore _store;
    private readonly ICustomMapStore _customMaps;
    private readonly IStartupRegistration _startup;
    private readonly IAlertNotificationService _notifications;
    private readonly IUpdateCheckService _updates;
    private readonly IUiDispatcher _dispatcher = UiThread.Dispatcher;
    private readonly IWindowService _windows;
    private readonly ISessionService _session;
    private readonly ILibreNmsClient _client;
    private readonly IUnimusApi _unimus;
    private readonly IUnimusTokenProtector _unimusTokens;
    private readonly IUnimusDeviceResolver _unimusResolver;
    private readonly IGraylogApi _graylog;
    private readonly IGraylogPasswordProtector _graylogPasswords;
    private readonly AppSettings _draft;
    private AppSettings _savedBaseline;
    private readonly bool _demoMode;

    private SettingsSection _selectedSection = SettingsSection.Polling;
    private string _searchQuery = string.Empty;
    private bool _isReplacingServerToken;
    private string _serverTokenInput = string.Empty;
    private int _unsavedChangeCount;
    private bool _suppressDirtyRefresh;
    private bool _isCheckingForUpdates;
    private string _updateStatusText = "Checking for updates...";
    private GitHubRelease? _latestRelease;
    private bool _isNewerVersionAvailable;
    private SystemInfo? _serverInfo;
    private bool _isRefreshingServerInfo;
    private string? _serverInfoStatusText;

    private bool _hasStoredUnimusToken;
    private bool _isReplacingUnimusToken;
    private string _unimusTokenInput = string.Empty;
    private bool _isTestingUnimusConnection;
    private IntegrationTestResult _unimusTest = IntegrationTestResult.None;

    private bool _hasStoredGraylogPassword;
    private bool _isReplacingGraylogPassword;
    private string _graylogPasswordInput = string.Empty;
    private bool _isTestingGraylogConnection;
    private IntegrationTestResult _graylogTest = IntegrationTestResult.None;

    public SettingsViewModel(
        ISettingsStore store,
        IStartupRegistration startup,
        IAlertNotificationService notifications,
        IUpdateCheckService updates,
        IWindowService windows,
        ISessionService session,
        ILibreNmsClient client,
        IUnimusApi unimus,
        IUnimusTokenProtector unimusTokens,
        IUnimusDeviceResolver unimusResolver,
        IGraylogApi graylog,
        IGraylogPasswordProtector graylogPasswords,
        ICustomMapStore customMaps,
        IntelligenceViewModel intelligence,
        DesktopNMS.Core.Sensors.SensorDefinitionStore? sensorDefinitions = null,
        DesktopNMS.Diagnostics.ICrashReporter? crashReporter = null,
        DesktopNMS.Services.Intelligence.McpToolHost? versionTools = null,
        DesktopNMS.Demo.DemoMode? demo = null,
        DesktopNMS.Core.Services.Advisories.VulnerabilityDefinitionStore? vulnerabilityDefinitions = null,
        IAdvisoryNotificationPreferencesStore? advisoryNotificationPreferences = null,
        IAdvisoryService? advisories = null,
        DesktopNMS.Services.Intelligence.OtherAgents.OtherAgentTools? otherAgents = null)
    {
        _store = store;
        _demoMode = demo?.IsActive == true;
        IsCrashReportingAvailable = crashReporter?.IsAvailable == true;
        InitialiseSensorDefinitions(sensorDefinitions);
        InitialiseVulnerabilityDefinitions(vulnerabilityDefinitions);
        InitialiseAdvisoryNotifications(advisoryNotificationPreferences, advisories);
        Intelligence = intelligence;
        MobileSignIn = new MobileSignInViewModel(session, _demoMode);
        _customMaps = customMaps;
        _startup = startup;
        _notifications = notifications;
        _updates = updates;
        _windows = windows;
        _session = session;
        _client = client;
        _unimus = unimus;
        _unimusTokens = unimusTokens;
        _unimusResolver = unimusResolver;
        _graylog = graylog;
        _graylogPasswords = graylogPasswords;
        _serverInfo = session.ServerInfo;
        _draft = store.Current.Clone();
        _hasStoredUnimusToken = unimusTokens.HasStoredToken;
        _hasStoredGraylogPassword = graylogPasswords.HasStoredPassword;

        // The registry is the source of truth for auto-start, not the settings file.
        _draft.StartWithWindows = startup.IsEnabled;
        _savedBaseline = _draft.Clone();

        SaveCommand = new AsyncRelayCommand(p => SaveAsync(close: false), _ => HasUnsavedChanges && !IsTestingConnection && !IsSyncingDefinitions && !IsSyncingVulnerabilityDefinitions);
        RevertCommand = new RelayCommand(RevertChanges, () => HasUnsavedChanges && !IsTestingConnection && !IsSyncingDefinitions && !IsSyncingVulnerabilityDefinitions);
        CancelCommand = new RelayCommand(() => RequestClose?.Invoke(this, false));
        StartReplaceServerTokenCommand = new RelayCommand(() => IsReplacingServerToken = true);
        CancelReplaceServerTokenCommand = new RelayCommand(() =>
        {
            ServerTokenInput = string.Empty;
            IsReplacingServerToken = false;
        });
        SignOutCommand = new RelayCommand(() => SignOutRequested?.Invoke(this, EventArgs.Empty));
        ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);
        JumpToSearchResultCommand = new RelayCommand(p =>
        {
            if (p is SettingsSearchEntry entry)
            {
                JumpToSection(entry.Section);
            }
        });
        SearchResults = new System.Collections.ObjectModel.ObservableCollection<SettingsSearchEntry>();
        AccentSwatches = AccentContrast.Swatches.Select(o => new AccentSwatchViewModel(o)).ToList();
        SelectAccentSwatchCommand = new RelayCommand(p =>
        {
            if (p is AccentSwatchViewModel swatch)
            {
                AccentColorHex = swatch.Hex;
            }
        });
        UpdateSelectedSwatch();
        PreviewCriticalCommand = new RelayCommand(() => _notifications.ShowPreview(AlertSeverity.Critical));
        PreviewWarningCommand = new RelayCommand(() => _notifications.ShowPreview(AlertSeverity.Warning));

        SelectServerInformationSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.ServerInformation);
        SelectUpdatesSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Updates);
        SelectDiagnosticsSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Diagnostics);
        SelectPollingSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Polling);
        SelectAlertDisplaySectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.AlertDisplay);
        SelectHealthThresholdsSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.HealthThresholds);
        SelectNotificationsSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Notifications);
        SelectDevicesSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Devices);
        SelectWindowSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Window);
        SelectAppearanceSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Appearance);
        SelectServerSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Server);
        SelectIntegrationsSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Integrations);
        SelectGraylogSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Graylog);
        SelectIntelligenceSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Intelligence);
        SelectIntelligenceProvidersSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.IntelligenceProviders);
        SelectMapsSectionCommand = new RelayCommand(() => SelectedSection = SettingsSection.Maps);
        ResetMapTileUrlCommand = new RelayCommand(() => MapTileUrl = null);
        SelectAboutSectionCommand = new RelayCommand(() =>
        {
            SelectedSection = SettingsSection.About;
            _ = RefreshComponentVersionsAsync();
        });

        RefreshServerInfoCommand = new AsyncRelayCommand(RefreshServerInfoAsync, () => !IsRefreshingServerInfo);

        CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(notifyIfNewer: false));
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => CanInstallUpdate && !IsCheckingForUpdates && !_isInstallingUpdate);
        _updates.ReadyUpdateChanged += OnReadyUpdateChanged;
        Intelligence.Models.CollectionChanged += OnIntelligenceModelsChanged;
        IntelligenceProviders = new IntelligenceProvidersViewModel(Intelligence, _draft, _windows);
        OtherAgents = new OtherAgentsViewModel(otherAgents, store);
        IntelligenceProviders.DraftChanged += OnProvidersChanged;
        IntelligenceProviders.ListedChanged += OnProvidersListed;
        ViewLatestReleaseCommand = new RelayCommand(
            () => _windows.OpenUrl(new Uri(_latestRelease!.HtmlUrl!)),
            () => _latestRelease?.HtmlUrl is not null);
        ShowWhatsNewCommand = new RelayCommand(() => _windows.ShowWhatsNew(), () => HasWhatsNew);
        ShowLicencesCommand = new RelayCommand(() => _windows.ShowLicences());
        ViewReleasesPageCommand = new RelayCommand(
            () => _windows.OpenUrl(new Uri("https://github.com/DashyNMS/desktop/releases")));
        HelpCommand = new RelayCommand(() => _windows.ShowHelp(Services.Help.HelpTopics.For(SelectedSection)));
        OpenHelpHomeCommand = new RelayCommand(() => _windows.ShowHelp(Services.Help.HelpTopics.Home));
        ReportBugCommand = new RelayCommand(() => _windows.OpenUrl(ComponentBugReportLink()));
        InitialiseComponentVersions(versionTools);

        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);

        TestUnimusConnectionCommand = new AsyncRelayCommand(TestUnimusConnectionAsync, () => !IsTestingUnimusConnection && !string.IsNullOrWhiteSpace(UnimusUrl));
        ClearUnimusTokenCommand = new RelayCommand(ClearUnimusToken, () => HasStoredUnimusToken);
        StartReplaceUnimusTokenCommand = new RelayCommand(() => IsReplacingUnimusToken = true);
        CancelReplaceUnimusTokenCommand = new RelayCommand(() =>
        {
            UnimusTokenInput = string.Empty;
            IsReplacingUnimusToken = false;
        });
        TestGraylogConnectionCommand = new AsyncRelayCommand(TestGraylogConnectionAsync, () => !IsTestingGraylogConnection && !string.IsNullOrWhiteSpace(GraylogServer));
        ClearGraylogPasswordCommand = new RelayCommand(ClearGraylogPassword, () => HasStoredGraylogPassword);
        StartReplaceGraylogPasswordCommand = new RelayCommand(() => IsReplacingGraylogPassword = true);
        CancelReplaceGraylogPasswordCommand = new RelayCommand(() =>
        {
            GraylogPasswordInput = string.Empty;
            IsReplacingGraylogPassword = false;
        });

        _ = CheckForUpdatesAsync(notifyIfNewer: false);
        PropertyChanged += OnTrackingPropertyChanged;
    }

    public event EventHandler<bool>? RequestClose;

    /// <summary>Settings saved while the dialog remains open.</summary>
    public event EventHandler? Applied;

    public AsyncRelayCommand SaveCommand { get; }

    /// <summary>Discards all unsaved edits and restores the last saved settings (#680).</summary>
    public RelayCommand RevertCommand { get; }

    public RelayCommand StartReplaceServerTokenCommand { get; }

    public RelayCommand CancelReplaceServerTokenCommand { get; }

    public RelayCommand ClearSearchCommand { get; }

    public RelayCommand JumpToSearchResultCommand { get; }

    /// <summary>Number of top-level settings fields currently differing from the saved state (#680).</summary>
    public int UnsavedChangeCount
    {
        get => _unsavedChangeCount;
        private set
        {
            if (SetProperty(ref _unsavedChangeCount, value))
            {
                OnPropertyChanged(nameof(HasUnsavedChanges));
                OnPropertyChanged(nameof(UnsavedChangesText));
                SaveCommand.RaiseCanExecuteChanged();
                RevertCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasUnsavedChanges => _unsavedChangeCount > 0;

    bool IUnsavedChanges.IsSaving => IsTestingConnection || IsSyncingDefinitions;

    string IUnsavedChanges.UnsavedChangesSubject => "settings";

    public string UnsavedChangesText => _unsavedChangeCount switch
    {
        0 => "All changes saved",
        1 => "1 unsaved change",
        _ => $"{_unsavedChangeCount} unsaved changes",
    };

    /// <summary>Search query for filtering and jumping across all 18 settings pages (#680).</summary>
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsSearching));
                RebuildSearchResults();
            }
        }
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(_searchQuery);

    public System.Collections.ObjectModel.ObservableCollection<SettingsSearchEntry> SearchResults { get; }

    public bool HasNoSearchResults => IsSearching && SearchResults.Count == 0;

    /// <summary>Jumps to the first matching settings search result (Enter in the search box).</summary>
    public bool JumpToFirstSearchResult()
    {
        if (SearchResults.Count == 0)
        {
            return false;
        }

        JumpToSection(SearchResults[0].Section);
        return true;
    }

    /// <summary>Opens <paramref name="section"/>, clearing any active settings search and refreshing section data as needed.</summary>
    public void NavigateToSection(SettingsSection section, bool triggerUpdateCheck = false)
    {
        if (IsSearching)
        {
            SearchQuery = string.Empty;
        }

        JumpToSection(section);

        if (triggerUpdateCheck && section == SettingsSection.Updates && CheckForUpdatesCommand.CanExecute(null))
        {
            CheckForUpdatesCommand.Execute(null);
        }
    }

    private void JumpToSection(SettingsSection section)
    {
        VulnerabilityBrowser?.Close();
        SelectedSection = section;
        if (section == SettingsSection.About)
        {
            _ = RefreshComponentVersionsAsync();
        }
    }

    private void RebuildSearchResults()
    {
        SearchResults.Clear();
        var term = _searchQuery.Trim();
        if (term.Length > 0)
        {
            foreach (var entry in SettingsSearchIndex)
            {
                if (entry.Section == SettingsSection.SensorDefinitions && !HasSensorDefinitions)
                {
                    continue;
                }

                if (entry.Section == SettingsSection.VulnerabilityDefinitions && !HasVulnerabilityDefinitions)
                {
                    continue;
                }

                if (entry.Matches(term))
                {
                    SearchResults.Add(entry);
                }
            }
        }

        OnPropertyChanged(nameof(HasNoSearchResults));
    }

    private static readonly IReadOnlyList<SettingsSearchEntry> SettingsSearchIndex = new SettingsSearchEntry[]
    {
        new(SettingsSection.Polling, "Polling", "Connection", "refresh interval timeout recovered alerts utc certificate self-signed"),
        new(SettingsSection.Server, "Server", "Connection", "server address url backup failover api token replace qr code mobile sign in sign out log out leave demo"),
        new(SettingsSection.AlertDisplay, "Alert display", "Alerts & health", "alert count badge acknowledged device name hostname sysname faults bulk confirm"),
        new(SettingsSection.HealthThresholds, "Health thresholds", "Alerts & health", "sensor limits dbm optical signal temperature voltage warning critical"),
        new(SettingsSection.Notifications, "Notifications", "Alerts & health", "toast desktop sound critical warning recovery rules persistent advisory advisories cve vulnerability kev privacy lock screen"),
        new(SettingsSection.Appearance, "Theme", "Appearance", "dark light system accent colour color hex rgb device logos"),
        new(SettingsSection.Window, "Window and start-up", "Appearance", "startup tab default log default map tray minimise minimize sign-in"),
        new(SettingsSection.Devices, "Devices", "Appearance", "ports layout table cards recent pinned mac address format"),
        new(SettingsSection.Maps, "Maps", "Appearance", "map tiles url geographical custom"),
        new(SettingsSection.Graylog, "Graylog", "Integrations", "graylog server url password stream level timezone match address"),
        new(SettingsSection.Integrations, "Unimus", "Integrations", "unimus url token backup config"),
        new(SettingsSection.Intelligence, "Intelligence", "Integrations", "ai assistant chat model personality single chat other agents mcp server network tools claude desktop codex copilot cursor vs code vscode antigravity"),
        new(SettingsSection.IntelligenceProviders, "Providers", "Integrations", "chatgpt codex claude agent executable models local ollama lm studio server address api key"),
        new(SettingsSection.SensorDefinitions, "Sensor definitions", "Integrations", "repository catalogue sync state readings"),
        new(SettingsSection.VulnerabilityDefinitions, "Vulnerability definitions", "Integrations", "cve nvd cpe firmware mappings override feed repository browse caveats covered operating systems try version"),
        new(SettingsSection.About, "About", "Application", "version component what's new release notes licences"),
        new(SettingsSection.ServerInformation, "Server information", "Application", "librenms version php database commit branch"),
        new(SettingsSection.Updates, "Updates", "Application", "update channel stable nightly edge automatic download"),
        new(SettingsSection.Diagnostics, "Diagnostics", "Application", "log folder bug report crash reports usage metrics privacy sentry"),
    };

    private static readonly HashSet<string> NonSettingProperties = new(StringComparer.Ordinal)
    {
        nameof(SelectedSection),
        nameof(IsPollingSectionSelected),
        nameof(IsServerSectionSelected),
        nameof(IsAlertDisplaySectionSelected),
        nameof(IsHealthThresholdsSectionSelected),
        nameof(IsNotificationsSectionSelected),
        nameof(IsAppearanceSectionSelected),
        nameof(IsWindowSectionSelected),
        nameof(IsDevicesSectionSelected),
        nameof(IsMapsSectionSelected),
        nameof(IsGraylogSectionSelected),
        nameof(IsIntegrationsSectionSelected),
        nameof(IsIntelligenceSectionSelected),
        nameof(IsIntelligenceProvidersSectionSelected),
        nameof(IsSensorDefinitionsSectionSelected),
        nameof(IsVulnerabilityDefinitionsSectionSelected),
        nameof(IsAboutSectionSelected),
        nameof(IsServerInformationSectionSelected),
        nameof(IsUpdatesSectionSelected),
        nameof(IsDiagnosticsSectionSelected),
        nameof(SearchQuery),
        nameof(IsSearching),
        nameof(HasNoSearchResults),
        nameof(UnsavedChangeCount),
        nameof(HasUnsavedChanges),
        nameof(UnsavedChangesText),
        nameof(IsTestingConnection),
        nameof(ConnectionError),
        nameof(HasConnectionError),
        nameof(IsReplacingServerToken),
        nameof(ShowServerTokenInput),
        nameof(ShowSavedServerTokenState),
        nameof(IsCheckingForUpdates),
        nameof(UpdateStatusText),
        nameof(IsNewerVersionAvailable),
        nameof(IsRefreshingServerInfo),
        nameof(ServerInfoStatusText),
        nameof(IsReplacingUnimusToken),
        nameof(ShowUnimusTokenInput),
        nameof(ShowSavedUnimusTokenState),
        nameof(IsTestingUnimusConnection),
        nameof(UnimusTest),
        nameof(IsReplacingGraylogPassword),
        nameof(ShowGraylogPasswordInput),
        nameof(ShowSavedGraylogPasswordState),
        nameof(IsTestingGraylogConnection),
        nameof(GraylogTest),
    };

    /// <summary>What a Unimus test tried. Changing any of these makes its result out of date.</summary>
    private static readonly HashSet<string> UnimusTestInputs = new(StringComparer.Ordinal)
    {
        nameof(UnimusUrl),
        nameof(UnimusTokenInput),
        nameof(UnimusAllowUntrustedCertificate),
    };

    /// <summary>What a Graylog test tried. Changing any of these makes its result out of date.</summary>
    private static readonly HashSet<string> GraylogTestInputs = new(StringComparer.Ordinal)
    {
        nameof(GraylogServer),
        nameof(GraylogPortText),
        nameof(SelectedGraylogVersion),
        nameof(GraylogBaseUri),
        nameof(GraylogUsername),
        nameof(GraylogPasswordInput),
        nameof(GraylogAllowUntrustedCertificate),
    };

    private void OnTrackingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A tag saying "Connected" must not outlive the details it was about.
        // An empty name is Revert, which can change any of them. Saving empties the
        // secret boxes too, but the secret that was tested is then the stored one.
        if (!_suppressDirtyRefresh)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || UnimusTestInputs.Contains(e.PropertyName)) UnimusTest = IntegrationTestResult.None;
            if (string.IsNullOrEmpty(e.PropertyName) || GraylogTestInputs.Contains(e.PropertyName)) GraylogTest = IntegrationTestResult.None;
        }

        if (_suppressDirtyRefresh || (e.PropertyName is not null && NonSettingProperties.Contains(e.PropertyName)))
        {
            return;
        }

        RefreshDirtyState();
    }

    private void RefreshDirtyState()
    {
        var changes = CountChangedSettings(_savedBaseline, _draft);
        if (!string.IsNullOrWhiteSpace(_serverTokenInput)) changes++;
        if (!string.IsNullOrWhiteSpace(_unimusTokenInput)) changes++;
        if (!string.IsNullOrWhiteSpace(_graylogPasswordInput)) changes++;
        if (IntelligenceProviders?.HasUnsavedKey == true) changes++;
        if (HasPendingVulnerabilityDefinitionChanges) changes++;
        changes += CountPendingAdvisoryNotificationChanges();
        UnsavedChangeCount = changes;
    }

    private static int CountChangedSettings(AppSettings baseline, AppSettings draft)
    {
        var a = NormalizeForDiff(baseline);
        var b = NormalizeForDiff(draft);
        var nodeA = System.Text.Json.JsonSerializer.SerializeToNode(a);
        var nodeB = System.Text.Json.JsonSerializer.SerializeToNode(b);
        return CountJsonLeafDifferences(nodeA, nodeB);
    }

    private static int CountJsonLeafDifferences(System.Text.Json.Nodes.JsonNode? a, System.Text.Json.Nodes.JsonNode? b)
    {
        if (a is System.Text.Json.Nodes.JsonObject objA && b is System.Text.Json.Nodes.JsonObject objB)
        {
            var keys = new HashSet<string>(objA.Select(kv => kv.Key), StringComparer.Ordinal);
            foreach (var kv in objB) keys.Add(kv.Key);
            var total = 0;
            foreach (var key in keys)
            {
                objA.TryGetPropertyValue(key, out var va);
                objB.TryGetPropertyValue(key, out var vb);
                total += CountJsonLeafDifferences(va, vb);
            }

            return total;
        }

        return string.Equals(a?.ToJsonString(), b?.ToJsonString(), StringComparison.Ordinal) ? 0 : 1;
    }

    private static AppSettings NormalizeForDiff(AppSettings source)
    {
        var copy = source.Clone();
        copy.Window = new();
        copy.Filter = new();
        copy.Dashboards = new();
        copy.DefaultDashboardId = null;
        copy.DashboardWidgets = new();
        copy.RecentlyViewedDevices = new();
        copy.PinnedDevices = new();
        copy.CollapsedDeviceNavGroups = new();
        foreach (var (id, provider) in copy.IntelligenceProviders.ToArray())
        {
            if (provider is { Added: null, Connection: null, Model: null, Effort: null, ExecutablePath: null, Endpoint: null, HiddenModels.Count: 0 })
                copy.IntelligenceProviders.Remove(id);

            // Hidden models are a set: showing one and hiding it again changes only their order.
            else provider.HiddenModels = provider.HiddenModels.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        }
        return copy;
    }

    private void RevertChanges()
    {
        _suppressDirtyRefresh = true;
        try
        {
            var restored = _savedBaseline.Clone();
            var json = System.Text.Json.JsonSerializer.Serialize(restored);
            var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json) ?? _savedBaseline.Clone();
            CopyDraftFrom(copy);
            RevertVulnerabilityDefinitions();
            RevertAdvisoryNotifications();
            IntelligenceProviders.Revert();
            _serverTokenInput = string.Empty;
            _isReplacingServerToken = false;
            _unimusTokenInput = string.Empty;
            _isReplacingUnimusToken = false;
            _graylogPasswordInput = string.Empty;
            _isReplacingGraylogPassword = false;
            ConnectionError = null;
        }
        finally
        {
            _suppressDirtyRefresh = false;
        }

        OnPropertyChanged(string.Empty);
        UpdateSelectedSwatch();
        RefreshDirtyState();
    }

    private void CopyDraftFrom(AppSettings source)
    {
        foreach (var prop in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (prop.CanRead && prop.CanWrite)
            {
                prop.SetValue(_draft, prop.GetValue(source));
            }
        }
    }

    public bool IsCrashReportingAvailable { get; }

    public bool SendCrashReports
    {
        get => _draft.DiagnosticsSharing is DiagnosticsSharingPreference.ErrorsOnly or DiagnosticsSharingPreference.ErrorsAndUsage;
        set => SetDiagnosticsSharing(value, DesktopNMS.Diagnostics.DiagnosticsConsent.Launches(_draft));
    }

    public bool SendUsageStatistics
    {
        get => DesktopNMS.Diagnostics.DiagnosticsConsent.Launches(_draft);
        set
        {
            if (!DesktopNMS.Diagnostics.DiagnosticsConsent.ChangeUsageChoice(_draft, value)) return;
            OnPropertyChanged(nameof(SendUsageStatistics));
            OnPropertyChanged(nameof(HasLegacyUsageConsent));
            OnPropertyChanged(nameof(HasPendingSessionConsent));
        }
    }

    public bool HasPendingSessionConsent => SendUsageStatistics && _draft.DiagnosticsConsentVersion == 1;

    public bool HasLegacyUsageConsent => SendUsageStatistics && !DesktopNMS.Diagnostics.DiagnosticsConsent.Metrics(_draft);

    private void SetDiagnosticsSharing(bool errors, bool usage)
    {
        var preference = (errors, usage) switch
        {
            (true, true) => DiagnosticsSharingPreference.ErrorsAndUsage,
            (true, false) => DiagnosticsSharingPreference.ErrorsOnly,
            (false, true) => DiagnosticsSharingPreference.UsageOnly,
            _ => DiagnosticsSharingPreference.None
        };
        if (_draft.DiagnosticsSharing == preference) return;
        _draft.DiagnosticsSharing = preference;
        OnPropertyChanged(nameof(SendCrashReports));
        OnPropertyChanged(nameof(SendUsageStatistics));
        OnPropertyChanged(nameof(HasLegacyUsageConsent));
        OnPropertyChanged(nameof(HasPendingSessionConsent));
    }

    public RelayCommand CancelCommand { get; }

    public RelayCommand PreviewCriticalCommand { get; }

    public RelayCommand PreviewWarningCommand { get; }

    // --------------------------------------------------------------- sections

    public RelayCommand SelectPollingSectionCommand { get; }

    public RelayCommand SelectAlertDisplaySectionCommand { get; }

    public RelayCommand SelectHealthThresholdsSectionCommand { get; }

    public RelayCommand SelectNotificationsSectionCommand { get; }

    public RelayCommand SelectDevicesSectionCommand { get; }

    public RelayCommand SelectWindowSectionCommand { get; }

    public RelayCommand SelectAppearanceSectionCommand { get; }

    public RelayCommand SelectServerSectionCommand { get; }

    public RelayCommand SelectIntegrationsSectionCommand { get; }

    public RelayCommand SelectGraylogSectionCommand { get; }

    public RelayCommand SelectIntelligenceSectionCommand { get; }

    public RelayCommand SelectIntelligenceProvidersSectionCommand { get; }

    public RelayCommand SelectMapsSectionCommand { get; }

    public RelayCommand SelectAboutSectionCommand { get; }
    public RelayCommand SelectServerInformationSectionCommand { get; }
    public RelayCommand SelectUpdatesSectionCommand { get; }
    public RelayCommand SelectDiagnosticsSectionCommand { get; }

    public SettingsSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (SetProperty(ref _selectedSection, value))
            {
                OnPropertyChanged(nameof(IsPollingSectionSelected));
                OnPropertyChanged(nameof(IsAlertDisplaySectionSelected));
                OnPropertyChanged(nameof(IsHealthThresholdsSectionSelected));
                OnPropertyChanged(nameof(IsNotificationsSectionSelected));
                OnPropertyChanged(nameof(IsDevicesSectionSelected));
                OnPropertyChanged(nameof(IsWindowSectionSelected));
                OnPropertyChanged(nameof(IsAppearanceSectionSelected));
                OnPropertyChanged(nameof(IsServerSectionSelected));
                OnPropertyChanged(nameof(IsIntegrationsSectionSelected));
                OnPropertyChanged(nameof(IsGraylogSectionSelected));
                OnPropertyChanged(nameof(IsIntelligenceSectionSelected));
                OnPropertyChanged(nameof(IsIntelligenceProvidersSectionSelected));
                OnPropertyChanged(nameof(IsMapsSectionSelected));
                OnPropertyChanged(nameof(IsAboutSectionSelected));
                OnPropertyChanged(nameof(IsServerInformationSectionSelected));
                OnPropertyChanged(nameof(IsUpdatesSectionSelected));
                OnPropertyChanged(nameof(IsDiagnosticsSectionSelected));
                OnPropertyChanged(nameof(IsSensorDefinitionsSectionSelected));
                OnPropertyChanged(nameof(IsVulnerabilityDefinitionsSectionSelected));

                VulnerabilityBrowser?.Close();

                if (value == SettingsSection.Notifications)
                {
                    _ = LoadNotificationRuleChoicesAsync();
                }

                if (value == SettingsSection.Intelligence)
                {
                    _ = OtherAgents.RefreshAsync();
                }

                if (value != SettingsSection.Server)
                {
                    MobileSignIn.Hide();
                }
            }
        }
    }

    public bool IsPollingSectionSelected => SelectedSection == SettingsSection.Polling;

    public bool IsAlertDisplaySectionSelected => SelectedSection == SettingsSection.AlertDisplay;

    public bool IsHealthThresholdsSectionSelected => SelectedSection == SettingsSection.HealthThresholds;

    public bool IsNotificationsSectionSelected => SelectedSection == SettingsSection.Notifications;

    public bool IsDevicesSectionSelected => SelectedSection == SettingsSection.Devices;

    public bool IsWindowSectionSelected => SelectedSection == SettingsSection.Window;

    public bool IsAppearanceSectionSelected => SelectedSection == SettingsSection.Appearance;

    /// <summary>Settings → Server's Sign out, which left the sidebar in #49. The window's owner carries it out, asking first.</summary>
    public RelayCommand SignOutCommand { get; }

    public event EventHandler? SignOutRequested;

    /// <summary>In the demo there's no sign-in to remove, so it's named for what it does there.</summary>
    public string SignOutLabel => _demoMode ? "Leave the demo" : "Sign out";

    public string SignOutText => _demoMode
        ? "DashyNMS restarts, ready for you to sign in to your own LibreNMS. Nothing from the demo is kept."
        : "Removes everything DashyNMS has saved on this computer, including your settings and dashboards, then restarts ready for you to sign in again. You're asked to confirm first.";

    public bool IsServerSectionSelected => SelectedSection == SettingsSection.Server;

    public bool IsIntegrationsSectionSelected => SelectedSection == SettingsSection.Integrations;

    public bool IsGraylogSectionSelected => SelectedSection == SettingsSection.Graylog;

    public bool IsIntelligenceSectionSelected => SelectedSection == SettingsSection.Intelligence;

    public bool IsIntelligenceProvidersSectionSelected => SelectedSection == SettingsSection.IntelligenceProviders;

    public bool IsMapsSectionSelected => SelectedSection == SettingsSection.Maps;

    public bool IsServerInformationSectionSelected => SelectedSection == SettingsSection.ServerInformation;
    public bool IsUpdatesSectionSelected => SelectedSection == SettingsSection.Updates;
    public bool IsDiagnosticsSectionSelected => SelectedSection == SettingsSection.Diagnostics;
    public bool IsAboutSectionSelected => SelectedSection == SettingsSection.About;

    // ------------------------------------------------------------- appearance

    public bool IsDarkTheme
    {
        get => _draft.Theme == AppTheme.Dark;
        set
        {
            if (value)
            {
                SetDraftTheme(AppTheme.Dark);
            }
        }
    }

    public bool IsLightTheme
    {
        get => _draft.Theme == AppTheme.Light;
        set
        {
            if (value)
            {
                SetDraftTheme(AppTheme.Light);
            }
        }
    }

    /// <summary>"Match Windows" (#81) - resolved each time DashyNMS starts.</summary>
    public bool IsSystemTheme
    {
        get => _draft.Theme == AppTheme.System;
        set
        {
            if (value)
            {
                SetDraftTheme(AppTheme.System);
            }
        }
    }

    /// <summary>
    /// Only true when the palette the draft would give differs from the one
    /// running - so the notice doesn't show before anything has changed, or
    /// for switching to "Match Windows" when Windows already matches.
    /// </summary>
    public bool ThemeChangeRequiresRestart => _draft.Theme.Resolve(UiPlatform.Theme.SystemUsesLightTheme()) != UiPlatform.Theme.Effective;

    private void SetDraftTheme(AppTheme theme)
    {
        if (_draft.Theme == theme)
        {
            return;
        }

        _draft.Theme = theme;
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(ThemeChangeRequiresRestart));
    }

    /// <summary>"#RRGGBB" - kept in sync with <see cref="AccentRed"/>/<see cref="AccentGreen"/>/<see cref="AccentBlue"/> and the live preview swatch.</summary>
    public string AccentColorHex
    {
        get => _draft.AccentColor;
        set
        {
            if (RgbColour.TryParse(value, out var color))
            {
                SetDraftAccentColor(color);
            }

            // An unparsable in-progress value (e.g. "#3B") is left alone
            // rather than reverted, so the text box does not fight someone
            // mid-keystroke.
        }
    }

    public byte AccentRed
    {
        get => CurrentAccentColor.R;
        set => SetDraftAccentColor(CurrentAccentColor with { R = value });
    }

    public byte AccentGreen
    {
        get => CurrentAccentColor.G;
        set => SetDraftAccentColor(CurrentAccentColor with { G = value });
    }

    public byte AccentBlue
    {
        get => CurrentAccentColor.B;
        set => SetDraftAccentColor(CurrentAccentColor with { B = value });
    }

    /// <summary>
    /// Typed-entry counterpart to <see cref="AccentRed"/>/<see cref="AccentGreen"/>/
    /// <see cref="AccentBlue"/> for the text box next to each slider - same
    /// "leave an unparsable in-progress value alone" behaviour as
    /// <see cref="AccentColorHex"/>, rather than fighting someone mid-keystroke
    /// or throwing on an out-of-range number.
    /// </summary>
    public string AccentRedText
    {
        get => AccentRed.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (TryParseChannel(value, out var channel))
            {
                AccentRed = channel;
            }
        }
    }

    public string AccentGreenText
    {
        get => AccentGreen.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (TryParseChannel(value, out var channel))
            {
                AccentGreen = channel;
            }
        }
    }

    public string AccentBlueText
    {
        get => AccentBlue.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (TryParseChannel(value, out var channel))
            {
                AccentBlue = channel;
            }
        }
    }

    private static bool TryParseChannel(string? text, out byte value)
        => byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>A live swatch for the settings dialog itself - the rest of the app only repaints once Save applies the draft.</summary>
    public string AccentPreviewColour => CurrentAccentColor.ToHex();

    /// <summary>Curated preset accent swatches (#681).</summary>
    public IReadOnlyList<AccentSwatchViewModel> AccentSwatches { get; }

    public RelayCommand SelectAccentSwatchCommand { get; }

    /// <summary>AA-compliant button fill derived from the chosen accent so white text always meets >= 4.5:1 (#681).</summary>
    public string AccentButtonFillHex => AccentContrast.EnsureButtonFillHex(AccentPreviewColour);

    public double AccentButtonContrastRatio => AccentContrast.ContrastRatioWithWhite(AccentButtonFillHex);

    public bool AccentWasDarkened => !string.Equals(AccentPreviewColour, AccentButtonFillHex, StringComparison.OrdinalIgnoreCase);

    public string AccentContrastBadgeText => AccentButtonContrastRatio >= AccentContrast.MinimumAaaContrast
        ? string.Create(CultureInfo.InvariantCulture, $"{AccentButtonContrastRatio:0.0}:1 AAA")
        : string.Create(CultureInfo.InvariantCulture, $"{AccentButtonContrastRatio:0.0}:1 AA");

    public string AccentContrastNote => AccentWasDarkened
        ? $"Button fills automatically darken to {AccentButtonFillHex} so white button text stays readable ({AccentContrastBadgeText})."
        : $"White button text reads cleanly at {AccentContrastBadgeText}.";

    private RgbColour CurrentAccentColor =>
        RgbColour.TryParse(_draft.AccentColor, out var color) ? color : RgbColour.DefaultAccent;

    private void UpdateSelectedSwatch()
    {
        var current = AccentPreviewColour;
        foreach (var swatch in AccentSwatches)
        {
            swatch.IsSelected = string.Equals(swatch.Hex, current, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SetDraftAccentColor(RgbColour color)
    {
        var hex = color.ToHex();
        if (string.Equals(_draft.AccentColor, hex, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _draft.AccentColor = hex;
        UpdateSelectedSwatch();
        OnPropertyChanged(nameof(AccentColorHex));
        OnPropertyChanged(nameof(AccentRed));
        OnPropertyChanged(nameof(AccentGreen));
        OnPropertyChanged(nameof(AccentBlue));
        OnPropertyChanged(nameof(AccentRedText));
        OnPropertyChanged(nameof(AccentGreenText));
        OnPropertyChanged(nameof(AccentBlueText));
        OnPropertyChanged(nameof(AccentPreviewColour));
        OnPropertyChanged(nameof(AccentButtonFillHex));
        OnPropertyChanged(nameof(AccentButtonContrastRatio));
        OnPropertyChanged(nameof(AccentWasDarkened));
        OnPropertyChanged(nameof(AccentContrastBadgeText));
        OnPropertyChanged(nameof(AccentContrastNote));
    }

    // ----------------------------------------------------------------- server

    public AsyncRelayCommand RefreshServerInfoCommand { get; }

    public string ServerUrlText => _session.Connection?.WebRoot.ToString() ?? "-";

    /// <summary>Another IP or name for the same server, used once the main address stops answering - see <see cref="Core.Api.ServerFailover"/>. Applied to the live connection on Save.</summary>
    public string BackupServerAddress
    {
        get => _draft.BackupServerAddress ?? string.Empty;
        set
        {
            var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_draft.BackupServerAddress == text)
            {
                return;
            }

            _draft.BackupServerAddress = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BackupServerAddressError));
            OnPropertyChanged(nameof(HasBackupServerAddressError));
        }
    }

    public string? BackupServerAddressError => Services.SessionService.TryParseBackup(_draft.BackupServerAddress, out _, out var error) ? null : error;

    public bool HasBackupServerAddressError => BackupServerAddressError is not null;

    /// <summary>The LibreNMS server's address - changing it (or anything else about the connection) reconnects on Save.</summary>
    public string ServerAddress
    {
        get => _draft.ServerUrl ?? string.Empty;
        set
        {
            if (_draft.ServerUrl != value)
            {
                _draft.ServerUrl = value;
                OnPropertyChanged();
                ConnectionError = null;
            }
        }
    }

    public bool ServerAllowUntrustedCertificate
    {
        get => _draft.AllowUntrustedCertificate;
        set
        {
            if (_draft.AllowUntrustedCertificate != value)
            {
                _draft.AllowUntrustedCertificate = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>True when a saved or session API token is currently in use (#680).</summary>
    public bool HasSavedServerToken => _session.IsConnected || _store.Current.RememberToken;

    public string ServerTokenStatusBadge => _store.Current.RememberToken ? "Saved" : "In use";

    public string ServerTokenStatusText => _store.Current.RememberToken
        ? "API token is saved and in use."
        : "API token is in use for this session.";

    /// <summary>True when the user clicked Replace to enter a new API token (#680).</summary>
    public bool IsReplacingServerToken
    {
        get => _isReplacingServerToken;
        set
        {
            if (SetProperty(ref _isReplacingServerToken, value))
            {
                OnPropertyChanged(nameof(ShowSavedServerTokenState));
                OnPropertyChanged(nameof(ShowServerTokenInput));
            }
        }
    }

    public bool ShowSavedServerTokenState => HasSavedServerToken && !IsReplacingServerToken;

    public bool ShowServerTokenInput => !HasSavedServerToken || IsReplacingServerToken;

    /// <summary>A new API token, from the PasswordBox - blank keeps the one in use.</summary>
    public string ServerTokenInput
    {
        get => _serverTokenInput;
        set
        {
            if (SetProperty(ref _serverTokenInput, value ?? string.Empty))
            {
                ConnectionError = null;
            }
        }
    }

    /// <summary>Why the connection couldn't be saved - neither the server address nor the backup answered, say.</summary>
    public string? ConnectionError
    {
        get => _connectionError;
        private set
        {
            if (SetProperty(ref _connectionError, value))
            {
                OnPropertyChanged(nameof(HasConnectionError));
            }
        }
    }

    private string? _connectionError;

    public bool HasConnectionError => !string.IsNullOrEmpty(_connectionError);

    /// <summary>Save is checking the new connection details - the server address first, then the backup.</summary>
    public bool IsTestingConnection
    {
        get => _isTestingConnection;
        private set
        {
            if (SetProperty(ref _isTestingConnection, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
                RevertCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private bool _isTestingConnection;

    /// <summary>Whether a LibreNMS session is active; server connection fields require an active session to validate before saving.</summary>
    public bool IsConnectedToServer => _session.IsConnected;

    /// <summary>The session connected or ended while Settings was open, as when it's opened during sign-in at launch.</summary>
    public void OnSessionStateChanged() => OnPropertyChanged(nameof(IsConnectedToServer));

    private bool ConnectionChanged =>
        !string.Equals(_draft.ServerUrl?.Trim(), _store.Current.ServerUrl?.Trim(), StringComparison.OrdinalIgnoreCase)
        || _draft.AllowUntrustedCertificate != _store.Current.AllowUntrustedCertificate
        || !string.Equals(_draft.BackupServerAddress, _store.Current.BackupServerAddress, StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(ServerTokenInput);

    /// <summary>
    /// False only if the very first fetch (at sign-in) somehow never
    /// completed - Settings can still be opened while signed out, and this
    /// keeps the section from showing a wall of "-" in that case.
    /// </summary>
    public bool HasServerInfo => _serverInfo is not null;

    public string ServerVersionText => Blank(_serverInfo?.LocalVersion);

    public string ServerBranchText => Blank(_serverInfo?.LocalBranch);

    /// <summary>Shortened to the first 10 characters, matching how GitHub and most git tooling abbreviate a commit SHA.</summary>
    public string ServerCommitText
    {
        get
        {
            var sha = _serverInfo?.LocalCommit;
            return string.IsNullOrWhiteSpace(sha) ? "-" : sha.Length > 10 ? sha[..10] : sha;
        }
    }

    public string ServerDateText => Blank(_serverInfo?.LocalDate);

    public string DatabaseVersionText => Blank(_serverInfo?.DatabaseVersion);

    public string DatabaseSchemaText => Blank(_serverInfo?.DatabaseSchema);

    public string PhpVersionText => Blank(_serverInfo?.PhpVersion);

    public string PythonVersionText => Blank(_serverInfo?.PythonVersion);

    public string RrdToolVersionText => Blank(_serverInfo?.RrdToolVersion);

    public string NetSnmpVersionText => Blank(_serverInfo?.NetSnmpVersion);

    public bool IsRefreshingServerInfo
    {
        get => _isRefreshingServerInfo;
        private set
        {
            if (SetProperty(ref _isRefreshingServerInfo, value))
            {
                RefreshServerInfoCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Only ever an error - a successful refresh just updates the fields above silently, matching how the rest of this dialog does not narrate its own successes.</summary>
    public string? ServerInfoStatusText
    {
        get => _serverInfoStatusText;
        private set => SetProperty(ref _serverInfoStatusText, value);
    }

    public bool HasServerInfoStatus => ServerInfoStatusText is not null;

    /// <summary>
    /// Settings resolves as a fresh instance every time the dialog opens
    /// (see App.xaml.cs), so this section already shows whatever
    /// ISessionService captured at sign-in without needing a live call of
    /// its own - this exists for the case that matters: confirming a server
    /// upgrade without having to close Settings, sign out, and back in.
    /// </summary>
    private async Task RefreshServerInfoAsync()
    {
        IsRefreshingServerInfo = true;
        ServerInfoStatusText = null;

        try
        {
            _serverInfo = await _client.System.GetAsync().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            ServerInfoStatusText = ex.ToUserMessage();
        }
        catch (Exception)
        {
            ServerInfoStatusText = "Could not refresh the server's info. Check your connection.";
        }
        finally
        {
            IsRefreshingServerInfo = false;
        }

        OnPropertyChanged(nameof(HasServerInfo));
        OnPropertyChanged(nameof(ServerVersionText));
        OnPropertyChanged(nameof(ServerBranchText));
        OnPropertyChanged(nameof(ServerCommitText));
        OnPropertyChanged(nameof(ServerDateText));
        OnPropertyChanged(nameof(DatabaseVersionText));
        OnPropertyChanged(nameof(DatabaseSchemaText));
        OnPropertyChanged(nameof(PhpVersionText));
        OnPropertyChanged(nameof(PythonVersionText));
        OnPropertyChanged(nameof(RrdToolVersionText));
        OnPropertyChanged(nameof(NetSnmpVersionText));
        OnPropertyChanged(nameof(HasServerInfoStatus));
    }

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value!;

    // ------------------------------------------------------------------ integrations (Unimus, issue #115)

    public bool UnimusEnabled
    {
        get => _draft.Unimus.Enabled;
        set
        {
            if (_draft.Unimus.Enabled == value)
            {
                return;
            }

            _draft.Unimus.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string? UnimusUrl
    {
        get => _draft.Unimus.Url;
        set
        {
            if (_draft.Unimus.Url == value)
            {
                return;
            }

            _draft.Unimus.Url = value;
            OnPropertyChanged();
            TestUnimusConnectionCommand.RaiseCanExecuteChanged();
        }
    }

    public bool UnimusAllowUntrustedCertificate
    {
        get => _draft.Unimus.AllowUntrustedCertificate;
        set
        {
            if (_draft.Unimus.AllowUntrustedCertificate == value)
            {
                return;
            }

            _draft.Unimus.AllowUntrustedCertificate = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// LibreNMS's own discovery domain suffix - see
    /// <see cref="UnimusSettings.MyDomain"/> for why this has to be entered
    /// here rather than read from LibreNMS itself.
    /// </summary>
    public string? UnimusMyDomain
    {
        get => _draft.Unimus.MyDomain;
        set
        {
            if (_draft.Unimus.MyDomain == value)
            {
                return;
            }

            _draft.Unimus.MyDomain = value;
            OnPropertyChanged();
        }
    }

    public decimal MaxBackupOverdueDays => AppSettings.MaxBackupOverdueDays;

    /// <summary>How old a device's last backup can be before the Backups page calls it overdue (#870). A decimal, as the box's own value is; one left empty keeps the last number.</summary>
    public decimal? BackupOverdueDays
    {
        get => _draft.BackupOverdueDays;
        set
        {
            if (value is not { } days || _draft.BackupOverdueDays == (int)days)
            {
                return;
            }

            _draft.BackupOverdueDays = (int)days;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Fed by the token PasswordBox's code-behind (PasswordBox has no
    /// bindable Password, the same reason ConnectionWindow's own token field
    /// works this way). Left blank on save keeps whatever token is already
    /// stored - see <see cref="Save"/> - so reopening Settings never forces
    /// re-entering a token that's already working.
    /// </summary>
    public string UnimusTokenInput
    {
        get => _unimusTokenInput;
        set => SetProperty(ref _unimusTokenInput, value ?? string.Empty);
    }

    public bool HasStoredUnimusToken
    {
        get => _hasStoredUnimusToken;
        private set
        {
            if (SetProperty(ref _hasStoredUnimusToken, value))
            {
                OnPropertyChanged(nameof(ShowSavedUnimusTokenState));
                OnPropertyChanged(nameof(ShowUnimusTokenInput));
                ClearUnimusTokenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True once Replace is chosen, until the new token is saved or the stored one is kept (#822).</summary>
    public bool IsReplacingUnimusToken
    {
        get => _isReplacingUnimusToken;
        private set
        {
            if (SetProperty(ref _isReplacingUnimusToken, value))
            {
                OnPropertyChanged(nameof(ShowSavedUnimusTokenState));
                OnPropertyChanged(nameof(ShowUnimusTokenInput));
            }
        }
    }

    public bool ShowSavedUnimusTokenState => HasStoredUnimusToken && !IsReplacingUnimusToken;

    public bool ShowUnimusTokenInput => !ShowSavedUnimusTokenState;

    public RelayCommand StartReplaceUnimusTokenCommand { get; }

    public RelayCommand CancelReplaceUnimusTokenCommand { get; }

    public RelayCommand ClearUnimusTokenCommand { get; }

    private void ClearUnimusToken()
    {
        if (!_windows.Confirm("Clear Unimus token", $"Remove the saved Unimus API token from this computer? {Confirmations.CannotBeUndone} You'll need to enter it again to use Unimus.", "Clear", destructive: true))
        {
            return;
        }

        UnimusTokenInput = string.Empty;
        HasStoredUnimusToken = false;
        IsReplacingUnimusToken = false;
        _unimusTokens.Clear();
        OtherAgents.Refresh();
        _unimus.Clear();
        _unimusResolver.Clear();
        UnimusTest = IntegrationTestResult.None;
    }

    public AsyncRelayCommand TestUnimusConnectionCommand { get; }

    public bool IsTestingUnimusConnection
    {
        get => _isTestingUnimusConnection;
        private set
        {
            if (SetProperty(ref _isTestingUnimusConnection, value))
            {
                TestUnimusConnectionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>What the last test found, for the tag beside the button. Cleared when the details it tried change.</summary>
    public IntegrationTestResult UnimusTest
    {
        get => _unimusTest;
        private set => SetProperty(ref _unimusTest, value);
    }

    /// <summary>
    /// Tries the URL/token currently in the form - whatever is typed in
    /// <see cref="UnimusTokenInput"/>, or the already-stored token if that's
    /// blank - without touching the live <see cref="IUnimusApi"/> singleton
    /// until Save is actually clicked.
    /// </summary>
    private async Task TestUnimusConnectionAsync()
    {
        UnimusTest = IntegrationTestResult.None;

        if (!UnimusConnection.TryParseWebRoot(UnimusUrl, out var webRoot, out var urlError) || webRoot is null)
        {
            UnimusTest = IntegrationTestResult.Failed(urlError);
            return;
        }

        var token = string.IsNullOrEmpty(UnimusTokenInput) ? _unimusTokens.Load() : UnimusTokenInput;
        if (string.IsNullOrWhiteSpace(token))
        {
            UnimusTest = IntegrationTestResult.Failed("Enter an API token first.");
            return;
        }

        IsTestingUnimusConnection = true;
        UnimusTest = IntegrationTestResult.Running;

        try
        {
            // Twice at most: once as configured, and once more if the user
            // accepts a certificate it turned down (#189).
            for (var attempt = 0; ; attempt++)
            {
                using var probe = new UnimusApi(Microsoft.Extensions.Logging.Abstractions.NullLogger<UnimusApi>.Instance);
                probe.Configure(new UnimusConnection(webRoot, token, UnimusAllowUntrustedCertificate, trustedCertificates: _draft.Unimus.TrustedCertificates));

                try
                {
                    await probe.TestConnectionAsync().ConfigureAwait(true);
                    FinishUnimusTest(IntegrationTestResult.Passed("Connected"));
                    return;
                }
                catch (UnimusApiException ex)
                {
                    // Not once the details have changed: the certificate would be trusted for, and
                    // the retry sent to, a server this test never tried.
                    if (attempt == 0 && UnimusTest.State == IntegrationTestState.Running && TryTrustCertificate("Unimus", ex.UntrustedCertificate, _draft.Unimus.TrustedCertificates))
                    {
                        continue;
                    }

                    FinishUnimusTest(IntegrationTestResult.Failed(ex.ToUserMessage()));
                    return;
                }
            }
        }
        finally
        {
            // Still running here means it ended without an answer worth showing.
            FinishUnimusTest(IntegrationTestResult.None);
            IsTestingUnimusConnection = false;
        }
    }

    /// <summary>Shows a test's answer, unless the details changed while it ran: then it's about something no longer on the page.</summary>
    private void FinishUnimusTest(IntegrationTestResult result)
    {
        if (UnimusTest.State == IntegrationTestState.Running) UnimusTest = result;
    }

    // ------------------------------------------------------------------ integrations (Graylog, issue #114)

    /// <summary>LibreNMS's <c>graylog.version</c> choices, with its own labels.</summary>
    public IReadOnlyList<DefaultMapOption> GraylogVersionOptions { get; } = new[]
    {
        new DefaultMapOption(GraylogSettings.Version21, "2.1 or newer"),
        new DefaultMapOption(GraylogSettings.Version20, "Less than 2.1"),
        new DefaultMapOption(GraylogSettings.VersionOther, "Other"),
    };

    /// <summary>LibreNMS's <c>graylog.device-page.loglevel</c> choices - each includes every more severe level.</summary>
    public IReadOnlyList<GraylogLevelOption> GraylogLogLevelOptions { get; } = GraylogLevelOption.All;

    public bool GraylogEnabled
    {
        get => _draft.Graylog.Enabled;
        set
        {
            if (_draft.Graylog.Enabled == value)
            {
                return;
            }

            _draft.Graylog.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string? GraylogServer
    {
        get => _draft.Graylog.Server;
        set
        {
            if (_draft.Graylog.Server == value)
            {
                return;
            }

            _draft.Graylog.Server = value;
            OnPropertyChanged();
            TestGraylogConnectionCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Text so it can be blank (the scheme's default port); anything that isn't a whole number counts as blank.</summary>
    public string GraylogPortText
    {
        get => _draft.Graylog.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        set
        {
            int? port = int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            if (_draft.Graylog.Port == port)
            {
                return;
            }

            _draft.Graylog.Port = port;
            OnPropertyChanged();
        }
    }

    public DefaultMapOption SelectedGraylogVersion
    {
        get => GraylogVersionOptions.FirstOrDefault(o => o.Value == _draft.Graylog.Version) ?? GraylogVersionOptions[0];
        set
        {
            if (value is null || _draft.Graylog.Version == value.Value)
            {
                return;
            }

            _draft.Graylog.Version = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGraylogBaseUriVisible));
        }
    }

    /// <summary>LibreNMS only shows Base URI when the version is "Other".</summary>
    public bool IsGraylogBaseUriVisible => _draft.Graylog.Version == GraylogSettings.VersionOther;

    public string? GraylogBaseUri
    {
        get => _draft.Graylog.BaseUri;
        set
        {
            if (_draft.Graylog.BaseUri == value)
            {
                return;
            }

            _draft.Graylog.BaseUri = value;
            OnPropertyChanged();
        }
    }

    public string? GraylogUsername
    {
        get => _draft.Graylog.Username;
        set
        {
            if (_draft.Graylog.Username == value)
            {
                return;
            }

            _draft.Graylog.Username = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Fed by the password PasswordBox's code-behind, like <see cref="UnimusTokenInput"/>; blank on save keeps the stored password.</summary>
    public string GraylogPasswordInput
    {
        get => _graylogPasswordInput;
        set => SetProperty(ref _graylogPasswordInput, value ?? string.Empty);
    }

    public bool HasStoredGraylogPassword
    {
        get => _hasStoredGraylogPassword;
        private set
        {
            if (SetProperty(ref _hasStoredGraylogPassword, value))
            {
                OnPropertyChanged(nameof(ShowSavedGraylogPasswordState));
                OnPropertyChanged(nameof(ShowGraylogPasswordInput));
                ClearGraylogPasswordCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True once Replace is chosen, until the new password is saved or the stored one is kept (#822).</summary>
    public bool IsReplacingGraylogPassword
    {
        get => _isReplacingGraylogPassword;
        private set
        {
            if (SetProperty(ref _isReplacingGraylogPassword, value))
            {
                OnPropertyChanged(nameof(ShowSavedGraylogPasswordState));
                OnPropertyChanged(nameof(ShowGraylogPasswordInput));
            }
        }
    }

    public bool ShowSavedGraylogPasswordState => HasStoredGraylogPassword && !IsReplacingGraylogPassword;

    public bool ShowGraylogPasswordInput => !ShowSavedGraylogPasswordState;

    public RelayCommand StartReplaceGraylogPasswordCommand { get; }

    public RelayCommand CancelReplaceGraylogPasswordCommand { get; }

    public RelayCommand ClearGraylogPasswordCommand { get; }

    private void ClearGraylogPassword()
    {
        if (!_windows.Confirm("Clear Graylog password", $"Remove the saved Graylog password from this computer? {Confirmations.CannotBeUndone} You'll need to enter it again to use Graylog.", "Clear", destructive: true))
        {
            return;
        }

        GraylogPasswordInput = string.Empty;
        HasStoredGraylogPassword = false;
        IsReplacingGraylogPassword = false;
        _graylogPasswords.Clear();
        OtherAgents.Refresh();
        _graylog.Clear();
        GraylogTest = IntegrationTestResult.None;
    }

    public bool GraylogAllowUntrustedCertificate
    {
        get => _draft.Graylog.AllowUntrustedCertificate;
        set
        {
            if (_draft.Graylog.AllowUntrustedCertificate == value)
            {
                return;
            }

            _draft.Graylog.AllowUntrustedCertificate = value;
            OnPropertyChanged();
        }
    }

    public string? GraylogTimezone
    {
        get => _draft.Graylog.Timezone;
        set
        {
            if (_draft.Graylog.Timezone == value)
            {
                return;
            }

            _draft.Graylog.Timezone = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GraylogTimezoneStatusText));
            OnPropertyChanged(nameof(IsGraylogTimezoneInvalid));
        }
    }

    public bool IsGraylogTimezoneInvalid =>
        !string.IsNullOrWhiteSpace(_draft.Graylog.Timezone) && GraylogQuery.FindTimeZone(_draft.Graylog.Timezone) is null;

    public string GraylogTimezoneStatusText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_draft.Graylog.Timezone))
            {
                return "Blank shows times in this PC's own time zone.";
            }

            var zone = GraylogQuery.FindTimeZone(_draft.Graylog.Timezone);
            return zone is null
                ? "Not a time zone Windows recognises - times will show in this PC's own time zone."
                : $"Times will show in {zone.DisplayName}.";
        }
    }

    public GraylogLevelOption SelectedGraylogLogLevel
    {
        get => GraylogLevelOption.For(_draft.Graylog.DeviceLogLevel);
        set
        {
            if (value is null || _draft.Graylog.DeviceLogLevel == value.Level)
            {
                return;
            }

            _draft.Graylog.DeviceLogLevel = value.Level ?? GraylogSettings.DefaultLogLevel;
            OnPropertyChanged();
        }
    }

    /// <summary>Text for the same reason as <see cref="GraylogPortText"/>; anything that isn't a positive whole number keeps the previous value.</summary>
    public string GraylogRowCountText
    {
        get => _draft.Graylog.DeviceRowCount.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (!int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rows) || rows < 1)
            {
                return;
            }

            rows = Math.Min(rows, GraylogSettings.MaxRowCount);
            if (_draft.Graylog.DeviceRowCount == rows)
            {
                return;
            }

            _draft.Graylog.DeviceRowCount = rows;
            OnPropertyChanged();
        }
    }

    public string? GraylogQueryField
    {
        get => _draft.Graylog.QueryField;
        set
        {
            var queryField = string.IsNullOrWhiteSpace(value) ? GraylogSettings.DefaultQueryField : value.Trim();
            if (_draft.Graylog.QueryField == queryField)
            {
                return;
            }

            _draft.Graylog.QueryField = queryField;
            OnPropertyChanged();
        }
    }

    public bool GraylogMatchAnyAddress
    {
        get => _draft.Graylog.MatchAnyAddress;
        set
        {
            if (_draft.Graylog.MatchAnyAddress == value)
            {
                return;
            }

            _draft.Graylog.MatchAnyAddress = value;
            OnPropertyChanged();
        }
    }

    public AsyncRelayCommand TestGraylogConnectionCommand { get; }

    public bool IsTestingGraylogConnection
    {
        get => _isTestingGraylogConnection;
        private set
        {
            if (SetProperty(ref _isTestingGraylogConnection, value))
            {
                TestGraylogConnectionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>What the last test found, for the tag beside the button. Cleared when the details it tried change.</summary>
    public IntegrationTestResult GraylogTest
    {
        get => _graylogTest;
        private set => SetProperty(ref _graylogTest, value);
    }

    /// <summary>
    /// Shows a certificate a connection test turned down and asks whether to
    /// trust it. On yes, adds it to <paramref name="trustedCertificates"/> (part of
    /// this draft, saved with it) and returns true, so the caller tests again (#189).
    /// </summary>
    private bool TryTrustCertificate(string service, CertificateDetails? certificate, List<string> trustedCertificates)
    {
        if (certificate is null || !_windows.ConfirmTrustCertificate(service, certificate))
        {
            return false;
        }

        if (!trustedCertificates.Any(f => CertificateTrust.SameFingerprint(f, certificate.Fingerprint)))
        {
            trustedCertificates.Add(certificate.Fingerprint);

            // No property carries this list, so nothing else would offer to save it.
            RefreshDirtyState();
        }

        return true;
    }

    /// <summary>Tries what's in the form without touching the live <see cref="IGraylogApi"/> until Save - the same approach as <see cref="TestUnimusConnectionAsync"/>.</summary>
    private async Task TestGraylogConnectionAsync()
    {
        GraylogTest = IntegrationTestResult.None;

        var password = string.IsNullOrEmpty(GraylogPasswordInput) ? _graylogPasswords.Load() : GraylogPasswordInput;
        var connection = GraylogConnection.FromSettings(_draft.Graylog, password, out var error);
        if (connection is null)
        {
            GraylogTest = IntegrationTestResult.Failed(error);
            return;
        }

        IsTestingGraylogConnection = true;
        GraylogTest = IntegrationTestResult.Running;

        try
        {
            // Twice at most: once as configured, and once more if the user
            // accepts a certificate it turned down (#189).
            for (var attempt = 0; ; attempt++)
            {
                using var probe = new GraylogApi(Microsoft.Extensions.Logging.Abstractions.NullLogger<GraylogApi>.Instance);
                probe.Configure(connection);

                try
                {
                    var streams = await probe.TestConnectionAsync().ConfigureAwait(true);
                    FinishGraylogTest(IntegrationTestResult.Passed(streams == 1 ? "Connected · 1 stream" : $"Connected · {streams} streams"));
                    return;
                }
                catch (GraylogApiException ex)
                {
                    // Not once the details have changed: the certificate would be trusted for, and
                    // the retry sent to, a server this test never tried.
                    if (attempt == 0 && GraylogTest.State == IntegrationTestState.Running && TryTrustCertificate("Graylog", ex.UntrustedCertificate, _draft.Graylog.TrustedCertificates))
                    {
                        connection = GraylogConnection.FromSettings(_draft.Graylog, password, out _) ?? connection;
                        continue;
                    }

                    FinishGraylogTest(IntegrationTestResult.Failed(ex.ToUserMessage()));
                    return;
                }
            }
        }
        finally
        {
            // Still running here means it ended without an answer worth showing.
            FinishGraylogTest(IntegrationTestResult.None);
            IsTestingGraylogConnection = false;
        }
    }

    /// <summary>Shows a test's answer, unless the details changed while it ran: then it's about something no longer on the page.</summary>
    private void FinishGraylogTest(IntegrationTestResult result)
    {
        if (GraylogTest.State == IntegrationTestState.Running) GraylogTest = result;
    }

    /// <summary>Saves a newly-typed password and reconfigures the live <see cref="IGraylogApi"/> - mirrors <c>App.ConfigureGraylogIfEnabled</c> for the running app.</summary>
    private void ApplyGraylogConfiguration()
    {
        if (!string.IsNullOrEmpty(GraylogPasswordInput))
        {
            _graylogPasswords.Save(GraylogPasswordInput);
        }

        if (!GraylogEnabled)
        {
            _graylog.Clear();
            return;
        }

        var password = string.IsNullOrEmpty(GraylogPasswordInput) ? _graylogPasswords.Load() : GraylogPasswordInput;
        var connection = GraylogConnection.FromSettings(_draft.Graylog, password, out _);
        if (connection is null)
        {
            _graylog.Clear();
            return;
        }

        _graylog.Configure(connection);
    }

    // ------------------------------------------------------------------ about

    public AsyncRelayCommand CheckForUpdatesCommand { get; }

    public RelayCommand ViewLatestReleaseCommand { get; }

    public RelayCommand ViewReleasesPageCommand { get; }

    /// <summary>Opens a new GitHub issue with the app, Windows and LibreNMS versions filled in (#149) - see <see cref="BugReportLink"/>.</summary>
    public RelayCommand ReportBugCommand { get; }

    /// <summary>The guide's page about the section that's showing (#604).</summary>
    public RelayCommand HelpCommand { get; }

    /// <summary>The guide's home page (#855), for the macOS Help menu on Settings.</summary>
    public RelayCommand OpenHelpHomeCommand { get; }

    /// <summary>Opens the log folder in File Explorer (#273).</summary>
    public RelayCommand OpenLogFolderCommand { get; }

    private void OpenLogFolder()
    {
        try
        {
            var folder = AppPaths.LogDirectory;
            System.IO.Directory.CreateDirectory(folder);
            // The OS opens a folder in its own file manager: Explorer, Finder, or xdg-open on Linux.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _windows.ShowError("Open log folder", "Couldn't open the log folder: " + ex.Message);
        }
    }

    public string CurrentVersionText => $"Version {_updates.CurrentVersion}";

    public IReadOnlyList<UpdateChannelOption> UpdateChannelOptions { get; } = new[]
    {
        new UpdateChannelOption(UpdateChannel.Stable, "Stable (recommended)", "Finished releases. Best for most people."),
        new UpdateChannelOption(UpdateChannel.Nightly, "Nightly", "A build each night there are changes, as well as releases. Newer features, and sometimes new problems."),
        new UpdateChannelOption(UpdateChannel.Edge, "Edge (testing builds)", "A build of every change, as well as releases. Choose Stable for everyday use."),
    };

    /// <summary>
    /// Which builds count as an available update. Re-checks immediately on
    /// change - like the accent colour swatch above, this does not wait for
    /// Save so choosing one and seeing the effect is one action, not two.
    /// </summary>
    public UpdateChannelOption SelectedUpdateChannel
    {
        get => UpdateChannelOptions.FirstOrDefault(o => o.Value == _draft.UpdateChannel) ?? UpdateChannelOptions[0];
        set
        {
            if (value is null || _draft.UpdateChannel == value.Value)
            {
                return;
            }

            _draft.UpdateChannel = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UpdateChannelDescription));
            OnPropertyChanged(nameof(IsTestingUpdateChannel));
            _ = CheckForUpdatesAsync(notifyIfNewer: false);
        }
    }

    public string UpdateChannelDescription => SelectedUpdateChannel.Description;

    /// <summary>The chosen channel offers builds nobody has tried yet, so the page warns beside it.</summary>
    public bool IsTestingUpdateChannel => SelectedUpdateChannel.Value == UpdateChannel.Edge;

    public bool DownloadUpdatesAutomatically
    {
        get => _draft.DownloadUpdatesAutomatically;
        set
        {
            if (_draft.DownloadUpdatesAutomatically == value) return;
            _draft.DownloadUpdatesAutomatically = value;
            OnPropertyChanged();
        }
    }

    public bool CanDownloadUpdates => _updates.CanInstallUpdate;

    public string DownloadUpdatesDescription => CanDownloadUpdates
        ? "Download updates in the background. You choose when to install. Turn off for notifications only. Apply to save this preference."
        : "Updates for this installation are managed by your package manager. DashyNMS only checks for updates and notifies you.";

    public bool IsCheckingForUpdates
    {
        get => _isCheckingForUpdates;
        private set => SetProperty(ref _isCheckingForUpdates, value);
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public bool IsNewerVersionAvailable
    {
        get => _isNewerVersionAvailable;
        private set
        {
            if (SetProperty(ref _isNewerVersionAvailable, value))
            {
                ViewLatestReleaseCommand.RaiseCanExecuteChanged();
                RaiseUpdateReadyChanged();
            }
        }
    }

    private WhatsNewNotes? CurrentNotes => BundledWhatsNew.ForVersion(_updates.CurrentVersion);

    /// <summary>This exact release has offline notes to reopen.</summary>
    public bool HasWhatsNew => !_demoMode && CurrentNotes is not null;

    public string WhatsNewTitle => "DashyNMS " + CurrentNotes?.Version;

    /// <summary>e.g. "Maps, Neighbours, Graylog integration and 14 more changes".</summary>
    public string WhatsNewSummary => CurrentNotes?.Summary() ?? string.Empty;

    public RelayCommand ShowWhatsNewCommand { get; }

    /// <summary>About's open-source licences (#266).</summary>
    public RelayCommand ShowLicencesCommand { get; }

    /// <summary>About's trademark line - Core's, so both apps say the same.</summary>
    public string Trademarks => DesktopNMS.Core.Licences.OpenSourceNotices.Trademarks;

    private int _updateCheck;

    private async Task CheckForUpdatesAsync(bool notifyIfNewer)
    {
        // Choosing another channel starts a check without waiting for the last
        // one, whose answer is then about a channel that's no longer chosen.
        var check = ++_updateCheck;
        IsCheckingForUpdates = true;
        InstallUpdateCommand.RaiseCanExecuteChanged();
        UpdateStatusText = "Checking for updates...";

        var result = await _updates.CheckAsync(notifyIfNewer, SelectedUpdateChannel.Value).ConfigureAwait(true);
        if (check != _updateCheck)
        {
            return;
        }

        _latestRelease = result.LatestRelease;
        IsNewerVersionAvailable = result.IsNewerVersionAvailable;

        UpdateStatusText = !result.Succeeded
            ? "Could not check for updates. Check your internet connection."
            : DescribeNewerVersion() ?? "You're up to date.";

        ViewLatestReleaseCommand.RaiseCanExecuteChanged();
        RaiseUpdateReadyChanged();

        IsCheckingForUpdates = false;
        InstallUpdateCommand.RaiseCanExecuteChanged();
    }

    /// <summary>"Version v1.2.0 is downloading..." / "... is ready to install." - null when there's no newer version.</summary>
    private string? DescribeNewerVersion()
    {
        if (!IsNewerVersionAvailable || _latestRelease is not { } release)
        {
            return null;
        }

        var what = ReleaseVersion.ChannelOf(release.TagName) switch
        {
            UpdateChannel.Edge => $"Edge build {release.TagName}",
            UpdateChannel.Nightly => $"Nightly build {release.TagName}",
            _ => $"Version {release.TagName}",
        };
        return IsUpdateReady
            ? $"{what} is downloaded and ready to install."
            : _updates.InstallationError is { Length: > 0 } reason ? reason
            : _updates.IsDownloading ? $"{what} is downloading in the background."
            : CanDownloadUpdates ? $"{what} is available. Download it when you're ready to update."
            : $"{what} is available. View the release for installation options.";
    }

    private bool _isInstallingUpdate;

    /// <summary>The newest version found is downloaded and verified - "Restart to update" shows.</summary>
    public bool IsUpdateReady => _updates.ReadyUpdate is { } ready
                                 && (_latestRelease is null || ready.Version == _latestRelease.TagName);
    public bool CanInstallUpdate => _updates.CanInstallUpdate && (IsNewerVersionAvailable || IsUpdateReady);
    public string UpdateActionText => IsUpdateReady ? _updates.UpdateActionText
        : "Download and " + _updates.UpdateActionText.ToLowerInvariant();

    /// <summary>DashyNMS closes, installs the update and reopens on it - unsaved changes here are discarded.</summary>
    public AsyncRelayCommand InstallUpdateCommand { get; }

    private async Task InstallUpdateAsync()
    {
        _isInstallingUpdate = true;
        InstallUpdateCommand.RaiseCanExecuteChanged();
        try
        {
            // On success the app shuts down from under this (InstallStarted).
            if (!await _updates.InstallAsync().ConfigureAwait(true))
            {
                _windows.ShowError("Update", _updates.InstallationError ?? "The update couldn't be started. Check again, or download it from the release page.");
            }
        }
        finally
        {
            _isInstallingUpdate = false;
            InstallUpdateCommand.RaiseCanExecuteChanged();
        }
    }

    private void OnReadyUpdateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        RaiseUpdateReadyChanged();
        if (!IsCheckingForUpdates && DescribeNewerVersion() is { } text)
        {
            UpdateStatusText = text;
        }
    });

    private void RaiseUpdateReadyChanged()
    {
        OnPropertyChanged(nameof(IsUpdateReady));
        OnPropertyChanged(nameof(CanInstallUpdate));
        OnPropertyChanged(nameof(UpdateActionText));
        InstallUpdateCommand.RaiseCanExecuteChanged();
    }

    /// <summary>The dialog has closed - stop listening for the update download and the model list.</summary>
    public void Detach()
    {
        PropertyChanged -= OnTrackingPropertyChanged;
        DetachSensorDefinitions();
        DetachVulnerabilityDefinitions();
        DetachComponentVersions();
        MobileSignIn.Detach();
        _updates.ReadyUpdateChanged -= OnReadyUpdateChanged;
        Intelligence.Models.CollectionChanged -= OnIntelligenceModelsChanged;
        IntelligenceProviders.DraftChanged -= OnProvidersChanged;
        IntelligenceProviders.ListedChanged -= OnProvidersListed;
        IntelligenceProviders.Detach(_store.Current);
        OtherAgents.Detach();
    }

    /// <summary>
    /// The account's models arrive (or are refreshed) after Settings opens:
    /// the default model is offered again, so the dropdown shows the saved
    /// model - or the first - rather than staying blank.
    /// </summary>
    private void OnIntelligenceModelsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(IntelligenceModel));

    /// <summary>0-23, for the quiet-hours pickers.</summary>
    public IReadOnlyList<int> Hours { get; } = Enumerable.Range(0, 24).ToArray();

    public IReadOnlyList<StartupTabOption> StartupTabOptions { get; } = new[]
    {
        new StartupTabOption(StartupTab.Dashboard, "Dashboard"),
        new StartupTabOption(StartupTab.Devices, "Devices"),
        new StartupTabOption(StartupTab.Health, "Health"),
        new StartupTabOption(StartupTab.Alerts, "Alerts"),
        new StartupTabOption(StartupTab.Groups, "Device Groups"),
        new StartupTabOption(StartupTab.Locations, "Locations"),
    };

    public IReadOnlyList<DeviceNameOption> DeviceNameOptions { get; } = new[]
    {
        new DeviceNameOption(
            DeviceNameStyle.Hostname,
            "Hostname",
            "The polling address LibreNMS uses. Always available, because the alerts endpoint returns it."),
        new DeviceNameOption(
            DeviceNameStyle.SysName,
            "sysName",
            "The name the device reports over SNMP. Needs the device list, which DashyNMS fetches in the background."),
        new DeviceNameOption(
            DeviceNameStyle.DisplayName,
            "LibreNMS display name",
            "The display name configured in LibreNMS, falling back to sysName then hostname."),
    };

    public IReadOnlyList<PersistenceOption> PersistenceOptions { get; } = new[]
    {
        new PersistenceOption(
            ToastPersistence.Transient,
            "Fade after a few seconds",
            "Standard Windows behaviour: the toast shows briefly, then waits in the notification centre."),
        new PersistenceOption(
            ToastPersistence.UntilDismissed,
            "Stay on screen until dismissed",
            "The toast stays put until you act on it or close it."),
        new PersistenceOption(
            ToastPersistence.UntilDismissedWithAlarm,
            "Stay on screen with a repeating sound",
            "As above, plus a looping alarm tone. Hard to miss, and hard to ignore."),
    };

    // ------------------------------------------------------------- connection

    public int PollIntervalSeconds
    {
        get => _draft.PollIntervalSeconds;
        set
        {
            if (_draft.PollIntervalSeconds == value)
            {
                return;
            }

            _draft.PollIntervalSeconds = value;
            OnPropertyChanged();
        }
    }

    public int TimeoutSeconds
    {
        get => _draft.TimeoutSeconds;
        set
        {
            if (_draft.TimeoutSeconds == value)
            {
                return;
            }

            _draft.TimeoutSeconds = value;
            OnPropertyChanged();
        }
    }

    public bool AllowUntrustedCertificate
    {
        get => _draft.AllowUntrustedCertificate;
        set
        {
            if (_draft.AllowUntrustedCertificate == value)
            {
                return;
            }

            _draft.AllowUntrustedCertificate = value;
            OnPropertyChanged();
        }
    }

    public bool ServerTimestampsAreUtc
    {
        get => _draft.ServerTimestampsAreUtc;
        set
        {
            if (_draft.ServerTimestampsAreUtc == value)
            {
                return;
            }

            _draft.ServerTimestampsAreUtc = value;
            OnPropertyChanged();
        }
    }

    public DeviceNameOption DeviceName
    {
        get => FindDeviceName(_draft.DeviceNameStyle);
        set
        {
            if (value is null || _draft.DeviceNameStyle == value.Value)
            {
                return;
            }

            _draft.DeviceNameStyle = value.Value;
            OnPropertyChanged();
        }
    }

    public bool LoadAlertFaults
    {
        get => _draft.LoadAlertFaults;
        set
        {
            if (_draft.LoadAlertFaults == value)
            {
                return;
            }

            _draft.LoadAlertFaults = value;
            OnPropertyChanged();
        }
    }

    public bool IncludeRecoveredAlerts
    {
        get => _draft.IncludeRecoveredAlerts;
        set
        {
            if (_draft.IncludeRecoveredAlerts == value)
            {
                return;
            }

            _draft.IncludeRecoveredAlerts = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Inverted from <see cref="AppSettings.SuppressBulkAlertActionConfirmation"/>
    /// so the checkbox reads as "on" by default - that flag only becomes true
    /// once someone ticks "don't ask me again" on the prompt itself, and this
    /// is where it gets turned back on.
    /// </summary>
    public bool ConfirmBulkAlertActions
    {
        get => !_draft.SuppressBulkAlertActionConfirmation;
        set
        {
            var suppress = !value;
            if (_draft.SuppressBulkAlertActionConfirmation == suppress)
            {
                return;
            }

            _draft.SuppressBulkAlertActionConfirmation = suppress;
            OnPropertyChanged();
        }
    }

    /// <summary>See <see cref="AppSettings.ShowAlertTabBadge"/>.</summary>
    /// <summary>Settings, Appearance: map nodes wobble when dragged (#207).</summary>
    public bool JigglePhysicsOnMaps
    {
        get => _draft.JigglePhysicsOnMaps;
        set
        {
            if (_draft.JigglePhysicsOnMaps == value)
            {
                return;
            }

            _draft.JigglePhysicsOnMaps = value;
            OnPropertyChanged();
        }
    }

    public bool ShowAlertTabBadge
    {
        get => _draft.ShowAlertTabBadge;
        set
        {
            if (_draft.ShowAlertTabBadge == value)
            {
                return;
            }

            _draft.ShowAlertTabBadge = value;
            OnPropertyChanged();
        }
    }

    /// <summary>See <see cref="AppSettings.AlertTabBadgeIncludesAcknowledged"/>.</summary>
    public bool AlertTabBadgeIncludesAcknowledged
    {
        get => _draft.AlertTabBadgeIncludesAcknowledged;
        set
        {
            if (_draft.AlertTabBadgeIncludesAcknowledged == value)
            {
                return;
            }

            _draft.AlertTabBadgeIncludesAcknowledged = value;
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------ health thresholds

    /// <summary>
    /// When true, reverts to the app-only "current deciding system": these
    /// thresholds always win and a sensor's own LibreNMS-configured limit is
    /// ignored. When false (default), a sensor's own limit wins per-boundary
    /// wherever it sets one, and these values only fill the gaps.
    /// </summary>
    public bool OverrideSensorLimitsWithAppThresholds
    {
        get => _draft.OverrideSensorLimitsWithAppThresholds;
        set
        {
            if (_draft.OverrideSensorLimitsWithAppThresholds == value)
            {
                return;
            }

            _draft.OverrideSensorLimitsWithAppThresholds = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Summary band shown on the collapsed dBm sensors expander header (#681).</summary>
    public string DbmThresholdSummary => string.Create(
        CultureInfo.CurrentCulture,
        $"Warn ≤ {DbmWarningThreshold:0.##} · Crit ≤ {DbmCriticalThreshold:0.##} dBm");

    /// <summary>Summary band shown on the collapsed Signal sensors expander header (#681).</summary>
    public string SignalThresholdSummary => string.Create(
        CultureInfo.CurrentCulture,
        $"Warn ≤ {SignalWarningThreshold:0.##} · Crit ≤ {SignalCriticalThreshold:0.##}");

    /// <summary>Summary band shown on the collapsed Temperature sensors expander header (#681).</summary>
    public string TemperatureThresholdSummary => string.Create(
        CultureInfo.CurrentCulture,
        $"Healthy {TemperatureLowWarning:0.##}–{TemperatureHighWarning:0.##} °C · Crit < {TemperatureLowCritical:0.##} / > {TemperatureHighCritical:0.##} °C");

    /// <summary>Summary band shown on the collapsed Fan speed sensors expander header (#681).</summary>
    public string FanSpeedThresholdSummary => string.Create(
        CultureInfo.CurrentCulture,
        $"Healthy {FanSpeedLowWarning:0.##}–{FanSpeedHighWarning:0.##} · Crit < {FanSpeedLowCritical:0.##} / > {FanSpeedHighCritical:0.##} RPM");

    public double DbmWarningThreshold
    {
        get => _draft.DbmThresholds.WarningThreshold;
        set
        {
            if (_draft.DbmThresholds.WarningThreshold == value)
            {
                return;
            }

            _draft.DbmThresholds.WarningThreshold = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DbmThresholdSummary));
        }
    }

    public double DbmCriticalThreshold
    {
        get => _draft.DbmThresholds.CriticalThreshold;
        set
        {
            if (_draft.DbmThresholds.CriticalThreshold == value)
            {
                return;
            }

            _draft.DbmThresholds.CriticalThreshold = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DbmThresholdSummary));
        }
    }

    public double DbmIgnoreAtOrAbove
    {
        get => _draft.DbmThresholds.IgnoreAtOrAbove;
        set
        {
            if (_draft.DbmThresholds.IgnoreAtOrAbove == value)
            {
                return;
            }

            _draft.DbmThresholds.IgnoreAtOrAbove = value;
            OnPropertyChanged();
        }
    }

    public double DbmIgnoreAtOrBelow
    {
        get => _draft.DbmThresholds.IgnoreAtOrBelow;
        set
        {
            if (_draft.DbmThresholds.IgnoreAtOrBelow == value)
            {
                return;
            }

            _draft.DbmThresholds.IgnoreAtOrBelow = value;
            OnPropertyChanged();
        }
    }

    public double SignalWarningThreshold
    {
        get => _draft.SignalThresholds.WarningThreshold;
        set => SetThreshold(value, _draft.SignalThresholds.WarningThreshold, v => _draft.SignalThresholds.WarningThreshold = v);
    }

    public double SignalCriticalThreshold
    {
        get => _draft.SignalThresholds.CriticalThreshold;
        set => SetThreshold(value, _draft.SignalThresholds.CriticalThreshold, v => _draft.SignalThresholds.CriticalThreshold = v);
    }

    public double SignalIgnoreAtOrAbove
    {
        get => _draft.SignalThresholds.IgnoreAtOrAbove;
        set => SetThreshold(value, _draft.SignalThresholds.IgnoreAtOrAbove, v => _draft.SignalThresholds.IgnoreAtOrAbove = v);
    }

    public double SignalIgnoreAtOrBelow
    {
        get => _draft.SignalThresholds.IgnoreAtOrBelow;
        set => SetThreshold(value, _draft.SignalThresholds.IgnoreAtOrBelow, v => _draft.SignalThresholds.IgnoreAtOrBelow = v);
    }

    public double TemperatureLowCritical
    {
        get => _draft.TemperatureThresholds.LowCritical;
        set => SetThreshold(value, _draft.TemperatureThresholds.LowCritical, v => _draft.TemperatureThresholds.LowCritical = v);
    }

    public double TemperatureLowWarning
    {
        get => _draft.TemperatureThresholds.LowWarning;
        set => SetThreshold(value, _draft.TemperatureThresholds.LowWarning, v => _draft.TemperatureThresholds.LowWarning = v);
    }

    public double TemperatureHighWarning
    {
        get => _draft.TemperatureThresholds.HighWarning;
        set => SetThreshold(value, _draft.TemperatureThresholds.HighWarning, v => _draft.TemperatureThresholds.HighWarning = v);
    }

    public double TemperatureHighCritical
    {
        get => _draft.TemperatureThresholds.HighCritical;
        set => SetThreshold(value, _draft.TemperatureThresholds.HighCritical, v => _draft.TemperatureThresholds.HighCritical = v);
    }

    public double FanSpeedLowCritical
    {
        get => _draft.FanSpeedThresholds.LowCritical;
        set => SetThreshold(value, _draft.FanSpeedThresholds.LowCritical, v => _draft.FanSpeedThresholds.LowCritical = v);
    }

    public double FanSpeedLowWarning
    {
        get => _draft.FanSpeedThresholds.LowWarning;
        set => SetThreshold(value, _draft.FanSpeedThresholds.LowWarning, v => _draft.FanSpeedThresholds.LowWarning = v);
    }

    public double FanSpeedHighWarning
    {
        get => _draft.FanSpeedThresholds.HighWarning;
        set => SetThreshold(value, _draft.FanSpeedThresholds.HighWarning, v => _draft.FanSpeedThresholds.HighWarning = v);
    }

    public double FanSpeedHighCritical
    {
        get => _draft.FanSpeedThresholds.HighCritical;
        set => SetThreshold(value, _draft.FanSpeedThresholds.HighCritical, v => _draft.FanSpeedThresholds.HighCritical = v);
    }

    private void SetThreshold(double value, double current, Action<double> setter, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (current == value)
        {
            return;
        }

        setter(value);
        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(SignalThresholdSummary));
        OnPropertyChanged(nameof(TemperatureThresholdSummary));
        OnPropertyChanged(nameof(FanSpeedThresholdSummary));
    }

    // -------------------------------------------------------------- devices

    public bool ShowRecentlyViewedDevices
    {
        get => _draft.ShowRecentlyViewedDevices;
        set
        {
            if (_draft.ShowRecentlyViewedDevices == value)
            {
                return;
            }

            _draft.ShowRecentlyViewedDevices = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The device's own logo in the device details header, from the LibreNMS server (#555); off fetches nothing.</summary>
    public bool ShowDeviceLogos
    {
        get => _draft.ShowDeviceLogos;
        set
        {
            if (_draft.ShowDeviceLogos == value)
            {
                return;
            }

            _draft.ShowDeviceLogos = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Settings, Devices, Ports layout (#569): how Device Details' Ports tab shows its ports.</summary>
    public IReadOnlyList<PortsLayoutOption> PortsLayoutOptions { get; } = new[]
    {
        new PortsLayoutOption(AppSettings.PortsLayoutTable, "Table"),
        new PortsLayoutOption(AppSettings.PortsLayoutCards, "Cards"),
    };

    /// <summary>The table unless the draft says cards - an unknown value reads as the table, as Core loads it.</summary>
    public PortsLayoutOption SelectedPortsLayout
    {
        get => PortsLayoutOptions.FirstOrDefault(o => o.Value == _draft.PortsLayout) ?? PortsLayoutOptions[0];
        set
        {
            if (value is null || _draft.PortsLayout == value.Value)
            {
                return;
            }

            _draft.PortsLayout = value.Value;
            OnPropertyChanged();
        }
    }

    /// <summary>Settings, Devices, MAC addresses (#57): how Network Search writes MAC addresses.</summary>
    public IReadOnlyList<MacFormatOption> MacFormatOptions => MacFormatOption.All;

    /// <summary>Colons unless the draft names another known format, as Core loads it.</summary>
    public MacFormatOption SelectedMacFormat
    {
        get => MacFormatOptions.First(o => o.Format == _draft.NetworkSearchMacFormatValue);
        set
        {
            if (value is null || _draft.NetworkSearchMacFormatValue == value.Format)
            {
                return;
            }

            _draft.NetworkSearchMacFormat = value.Format.ToString();
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>> IntelligenceDetailOptions => ViewModels.IntelligenceDetailOptions.All;

    /// <summary>The detail level new chats start with (#329).</summary>
    public string IntelligenceDetail
    {
        get => Core.Intelligence.IntelligenceDetail.Normalize(_draft.IntelligenceReplyStyle);
        set
        {
            if (value is null) return;
            var style = Core.Intelligence.IntelligenceDetail.Normalize(value);
            if (_draft.IntelligenceReplyStyle == style) return;
            _draft.IntelligenceReplyStyle = style;
            OnPropertyChanged();
        }
    }

    public bool IntelligenceWebSearchEnabled
    {
        get => _draft.IntelligenceWebSearchEnabled;
        set
        {
            if (_draft.IntelligenceWebSearchEnabled == value)
            {
                return;
            }
            _draft.IntelligenceWebSearchEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Use the custom personality below (#608); off keeps the text.</summary>
    public bool IntelligencePersonalityEnabled
    {
        get => _draft.IntelligencePersonalityEnabled;
        set
        {
            if (_draft.IntelligencePersonalityEnabled == value) return;
            _draft.IntelligencePersonalityEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>How Dashy should sound, as typed - cleaned only when it's sent.</summary>
    public string IntelligencePersonality
    {
        get => _draft.IntelligencePersonality;
        set
        {
            value ??= string.Empty;
            if (value.Length > Core.Intelligence.IntelligencePersonality.MaxLength) value = value[..Core.Intelligence.IntelligencePersonality.MaxLength];
            if (_draft.IntelligencePersonality == value) return;
            _draft.IntelligencePersonality = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IntelligencePersonalityCount));
        }
    }

    public int IntelligencePersonalityLimit => Core.Intelligence.IntelligencePersonality.MaxLength;

    public string IntelligencePersonalityCount => $"{IntelligencePersonality.Length} / {IntelligencePersonalityLimit}";

    public bool IntelligenceColourStatusIndicators
    {
        get => _draft.IntelligenceColourStatusIndicators;
        set
        {
            if (_draft.IntelligenceColourStatusIndicators == value) return;
            _draft.IntelligenceColourStatusIndicators = value;
            OnPropertyChanged();
        }
    }

    /// <summary>See <see cref="AppSettings.IntelligenceMascotEnabled"/>.</summary>
    public bool IntelligenceMascotEnabled
    {
        get => _draft.IntelligenceMascotEnabled;
        set
        {
            if (_draft.IntelligenceMascotEnabled == value)
            {
                return;
            }
            _draft.IntelligenceMascotEnabled = value;
            OnPropertyChanged();
        }
    }

    public bool IntelligenceSingleChatMode
    {
        get => _draft.IntelligenceSingleChatMode;
        set
        {
            if (_draft.IntelligenceSingleChatMode == value) return;
            _draft.IntelligenceSingleChatMode = value;
            OnPropertyChanged();
        }
    }

    /// <summary>See <see cref="AppSettings.IntelligenceEnabled"/>.</summary>
    public bool IntelligenceEnabled
    {
        get => _draft.IntelligenceEnabled;
        set
        {
            if (_draft.IntelligenceEnabled == value)
            {
                return;
            }

            _draft.IntelligenceEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>How much config text the agent's tools return - see <see cref="AppSettings.IntelligenceConfigText"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> IntelligenceConfigTextOptions { get; } = new[]
    {
        new KeyValuePair<string, string>(AppSettings.IntelligenceConfigTextSummary, "Summary - when it changed and by how much"),
        new KeyValuePair<string, string>(AppSettings.IntelligenceConfigTextFull, "Full - the config text, with secrets redacted"),
        new KeyValuePair<string, string>(AppSettings.IntelligenceConfigTextOff, "Off - nothing from Unimus"),
    };

    public string IntelligenceConfigText
    {
        get => _draft.IntelligenceConfigText;
        set
        {
            if (_draft.IntelligenceConfigText != value && value is not null)
            {
                _draft.IntelligenceConfigText = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The model new conversations start with - from the signed-in account's list.</summary>
    public string? IntelligenceModel
    {
        get => _draft.IntelligenceModel ?? Intelligence.Models.FirstOrDefault()?.Slug;
        set
        {
            if (_draft.IntelligenceModel != value)
            {
                _draft.IntelligenceModel = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Settings › Providers (#316): the provider list and the chosen provider's details.</summary>
    public IntelligenceProvidersViewModel IntelligenceProviders { get; }

    /// <summary>Settings › Intelligence › Other agents (#333). Takes effect at once, so it's no part of the draft.</summary>
    public OtherAgentsViewModel OtherAgents { get; }

    /// <summary>
    /// The provider new chats start with, as the list shows it - the saved
    /// choice while it's listed, else the first listed (#759). Choosing the one
    /// already shown saves nothing, so an unset preference stays unset.
    /// </summary>
    public string DefaultProvider
    {
        // Null only while the constructor is still building the providers page.
        get => IntelligenceProviders?.EffectiveDefault(_draft.IntelligenceProvider) ?? _draft.IntelligenceProvider;
        set
        {
            if (value is null || value == DefaultProvider) return;
            _draft.IntelligenceProvider = value;

            // Chosen here: adding back a removed provider mustn't take it over again.
            IntelligenceProviders.ForgetHandover();
            RaiseDefaultProvider();
        }
    }

    /// <summary>
    /// The default shown is only where new chats happen to start: nothing usable
    /// is saved. Choosing it in the list changes nothing, so it can be kept with
    /// <see cref="KeepDefaultProviderCommand"/> (#829).
    /// </summary>
    public bool IsDefaultProviderAutomatic => DefaultProvider is { Length: > 0 } shown && shown != _draft.IntelligenceProvider;

    public RelayCommand KeepDefaultProviderCommand => _keepDefaultProvider ??= new RelayCommand(() =>
    {
        if (!IsDefaultProviderAutomatic) return;
        _draft.IntelligenceProvider = DefaultProvider;
        IntelligenceProviders.ForgetHandover();
        RaiseDefaultProvider();
    });

    private RelayCommand? _keepDefaultProvider;

    private void RaiseDefaultProvider()
    {
        OnPropertyChanged(nameof(DefaultProvider));
        OnPropertyChanged(nameof(IsDefaultProviderAutomatic));
    }

    private void OnProvidersChanged()
    {
        RefreshDirtyState();
        RaiseDefaultProvider();
    }

    private void OnProvidersListed() => RaiseDefaultProvider();

    /// <summary>The Intelligence page's account controls - the live ChatGPT connection, not part of the draft.</summary>
    public IntelligenceViewModel Intelligence { get; }

    /// <summary>Server's "Sign in DashyNMS Mobile" QR code (#263).</summary>
    public MobileSignInViewModel MobileSignIn { get; }

    /// <summary>See <see cref="AppSettings.EnablePinnedDevices"/> (#98).</summary>
    public bool EnablePinnedDevices
    {
        get => _draft.EnablePinnedDevices;
        set
        {
            if (_draft.EnablePinnedDevices == value)
            {
                return;
            }

            _draft.EnablePinnedDevices = value;
            OnPropertyChanged();
        }
    }

    public int RecentlyViewedDeviceCount
    {
        get => _draft.RecentlyViewedDeviceCount;
        set
        {
            if (_draft.RecentlyViewedDeviceCount == value)
            {
                return;
            }

            _draft.RecentlyViewedDeviceCount = value;
            OnPropertyChanged();
        }
    }

    // --------------------------------------------------------------- window

    public bool MinimiseToTrayOnClose
    {
        get => _draft.MinimiseToTrayOnClose;
        set
        {
            if (_draft.MinimiseToTrayOnClose == value)
            {
                return;
            }

            _draft.MinimiseToTrayOnClose = value;
            OnPropertyChanged();
        }
    }

    public bool StartMinimised
    {
        get => _draft.StartMinimised;
        set
        {
            if (_draft.StartMinimised == value)
            {
                return;
            }

            _draft.StartMinimised = value;
            OnPropertyChanged();
        }
    }

    public bool StartWithWindows
    {
        get => _draft.StartWithWindows;
        set
        {
            if (_draft.StartWithWindows == value)
            {
                return;
            }

            _draft.StartWithWindows = value;
            OnPropertyChanged();
        }
    }

    public StartupTabOption SelectedStartupTab
    {
        get => FindStartupTab(_draft.StartupTab);
        set
        {
            if (value is null || _draft.StartupTab == value.Value)
            {
                return;
            }

            _draft.StartupTab = value.Value;
            OnPropertyChanged();
        }
    }

    // ----------------------------------------------------------------- maps

    private IReadOnlyList<DefaultMapOption>? _defaultMapOptions;

    /// <summary>What the Maps tab opens on: Network, Geographical, Dependencies, or any saved custom map (as "custom:{id}").</summary>
    public IReadOnlyList<DefaultMapOption> DefaultMapOptions => _defaultMapOptions ??= new[]
        {
            new DefaultMapOption(AppSettings.DefaultMapNetwork, "Network"),
            new DefaultMapOption(AppSettings.DefaultMapGeographical, "Geographical"),
            new DefaultMapOption(AppSettings.DefaultMapDependencies, "Dependencies"),
        }
        .Concat(_customMaps.List().Select(m => new DefaultMapOption(AppSettings.DefaultMapCustomPrefix + m.Id, "Custom: " + m.Name)))
        .ToList();

    public DefaultMapOption SelectedDefaultMap
    {
        get => DefaultMapOptions.FirstOrDefault(o => o.Value == _draft.DefaultMap) ?? DefaultMapOptions[0];
        set
        {
            if (value is null || _draft.DefaultMap == value.Value)
            {
                return;
            }

            _draft.DefaultMap = value.Value;
            OnPropertyChanged();
        }
    }

    /// <summary>What clicking Logs opens (#287) - the same option shape as the Default map.</summary>
    public IReadOnlyList<DefaultMapOption> DefaultLogOptions { get; } = new[]
    {
        new DefaultMapOption(AppSettings.DefaultLogEvents, "Event log"),
        new DefaultMapOption(AppSettings.DefaultLogAlerts, "Alert log"),
        new DefaultMapOption(AppSettings.DefaultLogGraylog, "Graylog"),
    };

    public DefaultMapOption SelectedDefaultLog
    {
        get => DefaultLogOptions.FirstOrDefault(o => o.Value == _draft.DefaultLog) ?? DefaultLogOptions[0];
        set
        {
            if (value is null || _draft.DefaultLog == value.Value)
            {
                return;
            }

            _draft.DefaultLog = value.Value;
            OnPropertyChanged();
        }
    }

    /// <summary>Blank means OpenStreetMap's standard tiles - LibreNMS's own default.</summary>
    public string? MapTileUrl
    {
        get => _draft.MapTileUrl;
        set
        {
            var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_draft.MapTileUrl == trimmed)
            {
                return;
            }

            _draft.MapTileUrl = trimmed;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MapTileUrlStatusText));
            OnPropertyChanged(nameof(MapTileUrlIsInvalid));
        }
    }

    public bool MapTileUrlIsInvalid =>
        _draft.MapTileUrl is not null && Core.Topology.TileUrlTemplate.Normalise(_draft.MapTileUrl) is null;

    /// <summary>What the setting resolves to, so a LibreNMS-style host-only value visibly becomes a full address.</summary>
    public string MapTileUrlStatusText =>
        _draft.MapTileUrl is null
            ? $"Using OpenStreetMap: {Core.Topology.TileUrlTemplate.Default}"
            : Core.Topology.TileUrlTemplate.Normalise(_draft.MapTileUrl) is { } template
                ? $"Tiles will load from: {template}"
                : "Not a usable tile address - it needs {z}, {x} and {y} (or just a host, like LibreNMS's leaflet.tile_url). OpenStreetMap will be used instead.";

    public RelayCommand ResetMapTileUrlCommand { get; }

    // -------------------------------------------------------- notifications

    public bool NotificationsEnabled
    {
        get => _draft.Notifications.Enabled;
        set
        {
            if (_draft.Notifications.Enabled == value)
            {
                return;
            }

            _draft.Notifications.Enabled = value;
            OnPropertyChanged();
        }
    }

    public bool CriticalEnabled
    {
        get => _draft.Notifications.Critical.Enabled;
        set
        {
            if (_draft.Notifications.Critical.Enabled == value)
            {
                return;
            }

            _draft.Notifications.Critical.Enabled = value;
            OnPropertyChanged();
        }
    }

    public PersistenceOption CriticalPersistence
    {
        get => Find(_draft.Notifications.Critical.Persistence);
        set
        {
            if (value is null || _draft.Notifications.Critical.Persistence == value.Value)
            {
                return;
            }

            _draft.Notifications.Critical.Persistence = value.Value;
            OnPropertyChanged();
        }
    }

    public bool CriticalPlaySound
    {
        get => _draft.Notifications.Critical.PlaySound;
        set
        {
            if (_draft.Notifications.Critical.PlaySound == value)
            {
                return;
            }

            _draft.Notifications.Critical.PlaySound = value;
            OnPropertyChanged();
        }
    }

    public bool WarningEnabled
    {
        get => _draft.Notifications.Warning.Enabled;
        set
        {
            if (_draft.Notifications.Warning.Enabled == value)
            {
                return;
            }

            _draft.Notifications.Warning.Enabled = value;
            OnPropertyChanged();
        }
    }

    public PersistenceOption WarningPersistence
    {
        get => Find(_draft.Notifications.Warning.Persistence);
        set
        {
            if (value is null || _draft.Notifications.Warning.Persistence == value.Value)
            {
                return;
            }

            _draft.Notifications.Warning.Persistence = value.Value;
            OnPropertyChanged();
        }
    }

    public bool WarningPlaySound
    {
        get => _draft.Notifications.Warning.PlaySound;
        set
        {
            if (_draft.Notifications.Warning.PlaySound == value)
            {
                return;
            }

            _draft.Notifications.Warning.PlaySound = value;
            OnPropertyChanged();
        }
    }

    public bool NotifyOnRecovery
    {
        get => _draft.Notifications.NotifyOnRecovery;
        set
        {
            if (_draft.Notifications.NotifyOnRecovery == value)
            {
                return;
            }

            _draft.Notifications.NotifyOnRecovery = value;
            OnPropertyChanged();
        }
    }

    public bool NotifyOnAcknowledge
    {
        get => _draft.Notifications.NotifyOnAcknowledge;
        set
        {
            if (_draft.Notifications.NotifyOnAcknowledge == value)
            {
                return;
            }

            _draft.Notifications.NotifyOnAcknowledge = value;
            OnPropertyChanged();
        }
    }

    public bool SuppressOnFirstPoll
    {
        get => _draft.Notifications.SuppressOnFirstPoll;
        set
        {
            if (_draft.Notifications.SuppressOnFirstPoll == value)
            {
                return;
            }

            _draft.Notifications.SuppressOnFirstPoll = value;
            OnPropertyChanged();
        }
    }

    public int MaxToastsPerPoll
    {
        get => _draft.Notifications.MaxToastsPerPoll;
        set
        {
            if (_draft.Notifications.MaxToastsPerPoll == value)
            {
                return;
            }

            _draft.Notifications.MaxToastsPerPoll = value;
            OnPropertyChanged();
        }
    }

    public bool QuietHoursEnabled
    {
        get => _draft.Notifications.QuietHoursEnabled;
        set
        {
            if (_draft.Notifications.QuietHoursEnabled == value)
            {
                return;
            }

            _draft.Notifications.QuietHoursEnabled = value;
            OnPropertyChanged();
        }
    }

    public int QuietHoursStartHour
    {
        get => _draft.Notifications.QuietHoursStartHour;
        set
        {
            if (_draft.Notifications.QuietHoursStartHour == value)
            {
                return;
            }

            _draft.Notifications.QuietHoursStartHour = value;
            OnPropertyChanged();
        }
    }

    public int QuietHoursEndHour
    {
        get => _draft.Notifications.QuietHoursEndHour;
        set
        {
            if (_draft.Notifications.QuietHoursEndHour == value)
            {
                return;
            }

            _draft.Notifications.QuietHoursEndHour = value;
            OnPropertyChanged();
        }
    }

    public bool QuietHoursAllowCritical
    {
        get => _draft.Notifications.QuietHoursAllowCritical;
        set
        {
            if (_draft.Notifications.QuietHoursAllowCritical == value)
            {
                return;
            }

            _draft.Notifications.QuietHoursAllowCritical = value;
            OnPropertyChanged();
        }
    }

    private StartupTabOption FindStartupTab(StartupTab value)
    {
        foreach (var option in StartupTabOptions)
        {
            if (option.Value == value)
            {
                return option;
            }
        }

        return StartupTabOptions[0];
    }

    private DeviceNameOption FindDeviceName(DeviceNameStyle value)
    {
        foreach (var option in DeviceNameOptions)
        {
            if (option.Value == value)
            {
                return option;
            }
        }

        return DeviceNameOptions[0];
    }

    private PersistenceOption Find(ToastPersistence value)
    {
        foreach (var option in PersistenceOptions)
        {
            if (option.Value == value)
            {
                return option;
            }
        }

        return PersistenceOptions[0];
    }

    private async Task SaveAsync(bool close)
    {
        // The error shows by the field; nothing's saved until it's fixed.
        if (HasBackupServerAddressError)
        {
            SelectedSection = SettingsSection.Server;
            return;
        }

        // New connection details are tried before anything's saved: the
        // server address, then the backup address if it doesn't answer. If
        // neither does, the dialog stays open on Server with the reason.
        // While signed out, non-connection settings (such as Theme or Updates)
        // still save without triggering a LibreNMS sign-in behind the sign-in window.
        if (_session.IsConnected && ConnectionChanged && !await TryReconnectAsync().ConfigureAwait(true))
        {
            SelectedSection = SettingsSection.Server;
            return;
        }

        try
        {
            // Don't rewrite a registration the user hasn't changed.
            if (_startup.IsEnabled != _draft.StartWithWindows) _startup.SetEnabled(_draft.StartWithWindows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _windows.ShowError("Start at sign-in", ex.Message);
            return;
        }

        if (!_session.IsConnected)
        {
            _draft.ServerUrl = _store.Current.ServerUrl;
            _draft.BackupServerAddress = _store.Current.BackupServerAddress;
            _draft.AllowUntrustedCertificate = _store.Current.AllowUntrustedCertificate;
        }

        // Keep the window placement, filter chips, dashboards (#93),
        // recently-viewed list and pinned devices the running app has, rather
        // than the copies taken when this dialog opened - a device viewed or
        // pinned while Settings was open would otherwise be silently
        // discarded on save.
        _draft.Window = _store.Current.Window;
        _draft.Filter = _store.Current.Filter;
        _draft.Dashboards = _store.Current.Dashboards;
        _draft.DefaultDashboardId = _store.Current.DefaultDashboardId;
        _draft.RecentlyViewedDevices = _store.Current.RecentlyViewedDevices;
        _draft.PinnedDevices = _store.Current.PinnedDevices;
        _draft.CollapsedDeviceNavGroups = _store.Current.CollapsedDeviceNavGroups;

        if (!await ApplySensorDefinitionsAsync()) return;
        if (!await ApplyVulnerabilityDefinitionsAsync()) return;
        ApplyAdvisoryNotifications();
        ApplyUnimusConfiguration();
        ApplyGraylogConfiguration();

        // The Ports page switches its own layout too (#695), so only a choice
        // made in this dialog replaces the one in use. Read after
        // the awaits above, during which the page can still be used.
        if (_draft.PortsLayout == _savedBaseline.PortsLayout)
        {
            _draft.PortsLayout = _store.Current.PortsLayout;
            OnPropertyChanged(nameof(SelectedPortsLayout));
        }

        Intelligence.PrepareChatModeChange(_draft.IntelligenceSingleChatMode);
        // Shown as the default without being chosen - none is saved, or only the old default, ChatGPT: saved as the
        // choice it looks like, so an agent installed later doesn't start answering in the local model's place (#318).
        if (DefaultProvider == AppSettings.IntelligenceProviderLocal && _draft.IntelligenceProvider is null or "" or AppSettings.IntelligenceProviderChatGpt)
        {
            _draft.IntelligenceProvider = AppSettings.IntelligenceProviderLocal;
            RaiseDefaultProvider();
        }

        var recheckLocal = IntelligenceProviders.ApplyKeys();

        // The dialog stays editable after Apply. Never let later, unsaved
        // edits mutate the running app's settings through shared references.
        _store.Replace(_draft.Clone());
        IntelligenceProviders.AcceptChanges();
        if (recheckLocal) _ = Intelligence.Providers.First(p => p.IsLocal).CheckAsync(CancellationToken.None);
        _savedBaseline = _draft.Clone();
        _suppressDirtyRefresh = true;
        try
        {
            ServerTokenInput = string.Empty;
            IsReplacingServerToken = false;
            UnimusTokenInput = string.Empty;
            HasStoredUnimusToken = _unimusTokens.HasStoredToken;
            IsReplacingUnimusToken = false;
            GraylogPasswordInput = string.Empty;
            HasStoredGraylogPassword = _graylogPasswords.HasStoredPassword;
            IsReplacingGraylogPassword = false;
        }
        finally
        {
            _suppressDirtyRefresh = false;
        }

        OnPropertyChanged(nameof(HasSavedServerToken));
        OnPropertyChanged(nameof(ShowSavedServerTokenState));
        OnPropertyChanged(nameof(ShowServerTokenInput));
        RefreshDirtyState();
        if (IntelligenceProviders.KeyProblem is { } keyProblem)
        {
            // Everything else is saved. Settings stays open, as closing would lose the key that was typed.
            _windows.ShowError("Local model API key", keyProblem);
            close = false;
        }

        if (close) RequestClose?.Invoke(this, true);
        else Applied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Connects with the Server section's details - the server address
    /// first, then the backup address if that doesn't answer - and switches
    /// the running app over. False (with <see cref="ConnectionError"/> saying
    /// why) if neither answered or the details are wrong.
    /// </summary>
    private async Task<bool> TryReconnectAsync()
    {
        ConnectionError = null;
        IsTestingConnection = true;

        try
        {
            // One try at each address (see LibreNmsClient.TestAsync), each up
            // to the request timeout.
            var seconds = _store.Current.TimeoutSeconds + 5;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(string.IsNullOrWhiteSpace(_draft.BackupServerAddress) ? seconds : seconds * 2));

            var result = await _session
                .ReconnectAsync(_draft.ServerUrl ?? string.Empty, ServerTokenInput, _draft.AllowUntrustedCertificate, _draft.BackupServerAddress, timeout.Token)
                .ConfigureAwait(true);

            if (result.UntrustedCertificate is { } certificate && TryTrustCertificate("LibreNMS", certificate, _draft.TrustedCertificates))
            {
                // Saved straight away too: signing in reads the live settings,
                // not this draft.
                _session.TrustCertificate(certificate);
                using var retryTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
                result = await _session
                    .ReconnectAsync(_draft.ServerUrl ?? string.Empty, ServerTokenInput, _draft.AllowUntrustedCertificate, _draft.BackupServerAddress, retryTimeout.Token)
                    .ConfigureAwait(true);
            }

            if (!result.Succeeded)
            {
                ConnectionError = result.ErrorMessage;
                return false;
            }

            // Signing in saved the tidied-up address - keep that, not the typed one.
            _draft.ServerUrl = _store.Current.ServerUrl;
            _draft.BackupServerAddress = _store.Current.BackupServerAddress;
            _draft.RememberToken = _store.Current.RememberToken;
            OnPropertyChanged(nameof(ServerUrlText));
            return true;
        }
        catch (OperationCanceledException)
        {
            ConnectionError = "Neither the server address nor the backup address answered in time.";
            return false;
        }
        finally
        {
            IsTestingConnection = false;
        }
    }

    /// <summary>
    /// Persists a newly-typed token (if any) and reconfigures the live
    /// <see cref="IUnimusApi"/> singleton to match the saved settings -
    /// mirrors <c>App.ConfigureUnimusIfEnabled</c>'s logic for the
    /// already-running app, since that method only runs once at startup.
    /// </summary>
    private void ApplyUnimusConfiguration()
    {
        if (!string.IsNullOrEmpty(UnimusTokenInput))
        {
            _unimusTokens.Save(UnimusTokenInput);
        }

        // Whatever changed here (enabled/disabled, URL, token, mydomain) can
        // change matching outcomes - never leave a stale resolution behind.
        _unimusResolver.Clear();

        if (!UnimusEnabled
            || !UnimusConnection.TryParseWebRoot(UnimusUrl, out var webRoot, out _)
            || webRoot is null)
        {
            _unimus.Clear();
            return;
        }

        var token = string.IsNullOrEmpty(UnimusTokenInput) ? _unimusTokens.Load() : UnimusTokenInput;
        if (string.IsNullOrWhiteSpace(token))
        {
            _unimus.Clear();
            return;
        }

        _unimus.Configure(new UnimusConnection(webRoot, token, UnimusAllowUntrustedCertificate, trustedCertificates: _draft.Unimus.TrustedCertificates));
    }
}
