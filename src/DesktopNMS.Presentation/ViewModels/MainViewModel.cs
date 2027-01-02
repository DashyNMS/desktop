using DesktopNMS.Diagnostics;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Demo;
using DesktopNMS.Services;
using DesktopNMS.Services.Help;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>View model behind the main alert window.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ScreenLoadTiming _screenLoad;
    private readonly FeatureMetrics _featureMetrics;

    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly NotificationRuleService _notificationRules;
    private NotificationMenuItem? _notificationChoice;
    private readonly AlertMonitor _monitor;
    private readonly IDeviceCache _devices;
    private readonly IAlertRuleCache _rules;
    private readonly IDeviceGroupMembershipService _groupMembership;
    private readonly IWindowService _windows;
    private readonly DeviceListViewModel _deviceList;
    private readonly HealthViewModel _health;
    private readonly DashboardViewModel _dashboard;
    private readonly GroupsViewModel _groups;
    private readonly LocationsViewModel _locations;
    private readonly NeighboursViewModel _neighbours;
    private readonly RulesViewModel _rulesTab;
    private readonly TemplatesViewModel _templates;
    private readonly NetworkMapViewModel _networkMap;
    private readonly GeoMapViewModel _geoMap;
    private readonly CustomMapsViewModel _customMaps;
    private readonly LogsViewModel _logs;
    private readonly IGraylogApi _graylog;
    private readonly ISelfActionTracker _selfActions;
    private readonly IUpdateCheckService _updates;
    private readonly DemoMode _demo;
    private readonly ILogger<MainViewModel> _logger;
    private readonly IUiDispatcher _dispatcher;
    // One row per device and rule (#353), found by its key or by any fault in it.
    private readonly Dictionary<AlertGroupKey, AlertItemViewModel> _index = new();

    private AlertActions? _alertActions;

    /// <summary>Acknowledging and unmuting with the scope LibreNMS 26.10 applies (DashyNMS/core#6).</summary>
    private AlertActions Actions => _alertActions ??= new AlertActions(_client.Alerts, _client.Rules);
    private readonly IUiTimer _ageTimer;
    private readonly AutoRefreshTimer _refreshCountdown;
    private readonly Func<bool?> _loadNavPreference;
    private readonly Action<bool> _saveNavPreference;
    private bool? _explicitNavPreference;
    private bool _isNavExpanded;

    private AlertItemViewModel? _selectedAlert;
    private readonly List<AlertItemViewModel> _selectedAlerts = new();

    /// <summary>Alerts whose new state the filters hide, kept showing long enough to be seen changing (#833).</summary>
    private readonly HashSet<AlertItemViewModel> _lingering = new();
    private IUiTimer? _lingerTimer;

    /// <summary>What LibreNMS accepted while a poll was already on its way, which that poll may not know about yet.</summary>
    private readonly Dictionary<AlertKey, Alert> _acceptedMidPoll = new();
    private bool _hasLoadedAlerts;
    private int _alertBadgeBumps;
    private string _stateAnnouncement = string.Empty;
    private string _statusMessage = "Starting...";
    private string? _errorMessage;
    private bool _isBusy;
    private bool _isTokenRejected;
    private bool _isConnected;
    private bool _isSigningIn;
    private bool _isBulkUpdating;
    private DateTimeOffset? _lastUpdated;
    private string _searchText = string.Empty;
    private AlertRule? _filterRule;
    private int? _filterDeviceId;
    private string _filterDeviceName = string.Empty;
    private string _acknowledgeNote = string.Empty;
    private bool _suppressFilterPersistence;
    private bool _showAllFaultFields;
    private MainTab _selectedTab = MainTab.Alerts;

    /// <summary>Cancels the in-flight fault lookup when the selection moves on.</summary>
    private CancellationTokenSource? _detailCts;

    public MainViewModel(
        ILibreNmsClient client,
        ISessionService session,
        ISettingsStore settings,
        AlertMonitor monitor,
        IDeviceCache devices,
        IAlertRuleCache rules,
        IDeviceGroupMembershipService groupMembership,
        IWindowService windows,
        DeviceListViewModel deviceList,
        HealthViewModel health,
        IntelligenceViewModel intelligence,
        DashboardViewModel dashboard,
        GroupsViewModel groups,
        LocationsViewModel locations,
        NeighboursViewModel neighbours,
        RulesViewModel rulesTab,
        TemplatesViewModel templates,
        NetworkMapViewModel networkMap,
        GeoMapViewModel geoMap,
        CustomMapsViewModel customMaps,
        LogsViewModel logs,
        IGraylogApi graylog,
        ISelfActionTracker selfActions,
        IUpdateCheckService updates,
        DemoMode demo,
        NotificationRuleService notificationRules,
        ILogger<MainViewModel> logger, IAppMetrics? metrics = null, NetworkSearchViewModel? networkSearch = null, HelpViewModel? help = null,
        Func<bool?>? loadNavPreference = null, Action<bool>? saveNavPreference = null,
        VulnerabilitiesViewModel? vulnerabilities = null,
        PollerStatusViewModel? pollerStatus = null, PollerPerformanceViewModel? pollerPerformance = null,
        DependenciesViewModel? dependencies = null, DependencyMapViewModel? dependencyMap = null,
        FleetPortsViewModel? ports = null, FleetWirelessViewModel? wireless = null, BackupsViewModel? backups = null,
        DesktopNMS.Core.Backups.IConfigBackupSource? backupSource = null, RoutingPages? routing = null, PortGroupsViewModel? portGroups = null)
    {
        _loadNavPreference = loadNavPreference ?? (() => NavRailPreference.Load());
        _saveNavPreference = saveNavPreference ?? (expanded => NavRailPreference.Save(expanded));
        _featureMetrics = new FeatureMetrics(metrics);
        _screenLoad = new ScreenLoadTiming(metrics, MetricArea.Alerts);
        _notificationRules = notificationRules;
        _client = client;
        _session = session;
        _settings = settings;
        _monitor = monitor;
        _devices = devices;
        _rules = rules;
        _groupMembership = groupMembership;
        _windows = windows;
        _deviceList = deviceList;
        _health = health;
        Intelligence = intelligence;
        NetworkSearch = networkSearch;
        Help = help;
        Vulnerabilities = vulnerabilities;
        PollerStatus = pollerStatus;
        PollerPerformance = pollerPerformance;
        Dependencies = dependencies;
        DependencyMap = dependencyMap;
        Ports = ports;
        PortGroups = portGroups;
        Wireless = wireless;
        Backups = backups;
        _backupSource = backupSource;
        Routing = routing;
        _dashboard = dashboard;
        _groups = groups;
        _locations = locations;
        _neighbours = neighbours;
        _rulesTab = rulesTab;
        _templates = templates;
        _networkMap = networkMap;
        _geoMap = geoMap;
        _customMaps = customMaps;
        _logs = logs;
        _graylog = graylog;
        _graylog.ConfigurationChanged += OnGraylogConfigurationChanged;
        _selfActions = selfActions;
        _updates = updates;
        _demo = demo;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;

        _client.Failover.Changed += OnFailoverChanged;
        SwitchBackToMainAddressCommand = new RelayCommand(SwitchBackToMainAddress);
        _updates.ReadyUpdateChanged += OnReadyUpdateChanged;
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => IsUpdateReady && !_isInstallingUpdate);
        ViewUpdateNotesCommand = new RelayCommand(ViewUpdateNotes);
        _settings.Changed += OnBadgeSettingChanged;

        Alerts = new BatchObservableCollection<AlertItemViewModel>();
        AlertsView = new FilteredView(Alerts);
        AlertRuleGroups = new ObservableCollection<AlertRuleGroupViewModel>();
        AlertMotion = new ListMotion(() => AlertsView, ToneOf);
        RuleGroupMotion = new ListMotion(RuleGroupRows, ToneOf);
        GroupFilter = new FilterFacet(OnFilterChanged);
        GroupFilter.PropertyChanged += OnGroupFilterPropertyChanged;
        AlertFilterPopover = new AlertFilterPopoverViewModel(GroupFilter, OnFilterChanged);
        _groupMembership.Changed += OnGroupMembershipChanged;

        AlertsView.Filter = FilterAlert;

        RefreshCommand = new RelayCommand(RequestRefresh, () => _isConnected && !_isBusy);
        AcknowledgeCommand = new AsyncRelayCommand(AcknowledgeSelectedAsync, () => CanAcknowledge);
        UnacknowledgeCommand = new AsyncRelayCommand(UnacknowledgeSelectedAsync, () => CanUnacknowledge);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedCount > 0);
        ToggleSelectAllVisibleCommand = new RelayCommand(ToggleSelectAllVisible, () => VisibleCount > 0);
        OpenDeviceCommand = new RelayCommand(OpenSelectedDevice, () => SelectedAlert is not null);
        // The row's procedure icon passes its own alert as the parameter
        // (clicking it needn't select the row first); the context menu and
        // detail pane pass nothing and act on the selection.
        OpenProcedureCommand = new RelayCommand(OpenProcedure, p => (p as AlertItemViewModel ?? SelectedAlert)?.HasProcedure == true);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearRuleFilterCommand = new RelayCommand(() => FilterRule = null);
        ClearDeviceFilterCommand = new RelayCommand(() => SetDeviceFilter(null, null));
        FilterBySelectedRuleCommand = new RelayCommand(FilterBySelectedRule, () => SelectedAlert is not null);
        FilterBySelectedDeviceCommand = new RelayCommand(FilterBySelectedDevice, () => SelectedAlert is not null);
        CopyAlertsCsvCommand = new RelayCommand(CopyAlertsCsv);
        ExportAlertsCsvCommand = new RelayCommand(ExportAlertsCsv);
        ReloadDetailCommand = new RelayCommand(() => ReloadDetail(force: true), () => SelectedAlert is not null);
        OpenDeviceAlertHistoryCommand = new RelayCommand(() =>
        {
            if (SelectedAlert is { } alert)
            {
                _windows.ShowDeviceAlerts(alert.DeviceId);
            }
        });
        SelectDashboardTabCommand = new RelayCommand(() => SelectedTab = MainTab.Dashboard);
        SelectDevicesTabCommand = new RelayCommand(() => SelectedTab = MainTab.Devices);
        SelectHealthTabCommand = new RelayCommand(() => SelectedTab = MainTab.Health);
        SelectIntelligenceTabCommand = new RelayCommand(() => SelectedTab = MainTab.Intelligence);
        SelectNetworkSearchTabCommand = new RelayCommand(OpenNetworkSearch, () => NetworkSearch is not null);
        SelectHelpTabCommand = new RelayCommand(() => OpenHelp(null), () => Help is not null);
        HelpForTabCommand = new RelayCommand(() =>
        {
            // Already there: nobody's place in it is lost.
            if (SelectedTab != MainTab.Help)
            {
                _windows.ShowHelp(HelpTopics.For(SelectedTab));
            }
        }, () => Help is not null);
        SelectAlertsTabCommand = new RelayCommand(() => SelectedTab = MainTab.Alerts);
        SelectGroupsTabCommand = new RelayCommand(() => SelectedTab = MainTab.Groups);
        SelectLocationsTabCommand = new RelayCommand(() => SelectedTab = MainTab.Locations);
        SelectPortsTabCommand = new RelayCommand(() => SelectedTab = MainTab.Ports, () => Ports is not null);
        SelectPortGroupsTabCommand = new RelayCommand(() => SelectedTab = MainTab.PortGroups, () => PortGroups is not null);
        SelectRoutingTabCommand = new RelayCommand(() => SelectedTab = RoutingPages.Tabs.First(HasRoutingPage), () => ShowRouting);
        SelectBgpTabCommand = new RelayCommand(() => SelectedTab = MainTab.RoutingBgp, () => ShowBgp);
        SelectOspfTabCommand = new RelayCommand(() => SelectedTab = MainTab.RoutingOspf, () => ShowOspf);
        SelectVrfsTabCommand = new RelayCommand(() => SelectedTab = MainTab.RoutingVrfs, () => ShowVrfs);
        SelectWirelessTabCommand = new RelayCommand(() => SelectedTab = MainTab.Wireless, () => Wireless is not null);
        SelectDependenciesTabCommand = new RelayCommand(() => SelectedTab = MainTab.Dependencies, () => Dependencies is not null);
        SelectBackupsTabCommand = new RelayCommand(() => SelectedTab = MainTab.Backups, () => ShowBackups);
        SelectVulnerabilitiesTabCommand = new RelayCommand(() => SelectedTab = MainTab.Vulnerabilities, () => Vulnerabilities is not null);
        SelectPollerStatusTabCommand = new RelayCommand(() => SelectedTab = MainTab.ServerPollerStatus, () => PollerStatus is not null);
        SelectPollerPerformanceTabCommand = new RelayCommand(() => SelectedTab = MainTab.ServerPollerPerformance, () => PollerPerformance is not null);
        // The page itself opens on every neighbour; a neighbourhood is chosen there.
        SelectNeighboursTabCommand = new RelayCommand(() =>
        {
            SelectedTab = MainTab.Neighbours;
            _neighbours.ShowAll();
        });
        SelectRulesTabCommand = new RelayCommand(() => SelectedTab = MainTab.Rules);
        SelectTemplatesTabCommand = new RelayCommand(() => SelectedTab = MainTab.Templates);
        SelectMapsTabCommand = new RelayCommand(SelectDefaultMap);
        SelectNetworkMapTabCommand = new RelayCommand(() => SelectedTab = MainTab.MapsNetwork);
        SelectGeoMapTabCommand = new RelayCommand(() => SelectedTab = MainTab.MapsGeographical);
        SelectDependencyMapTabCommand = new RelayCommand(() => SelectedTab = MainTab.MapsDependencies, () => DependencyMap is not null);
        SelectCustomMapsTabCommand = new RelayCommand(() => SelectedTab = MainTab.MapsCustom);
        SelectLogsTabCommand = new RelayCommand(SelectDefaultLog);
        SelectEventLogTabCommand = new RelayCommand(() => SelectedTab = MainTab.LogsEvents);
        SelectAlertLogTabCommand = new RelayCommand(() => SelectedTab = MainTab.LogsAlerts);
        SelectGraylogTabCommand = new RelayCommand(() => SelectedTab = MainTab.LogsGraylog);
        RefreshCurrentTabCommand = new RelayCommand(RefreshCurrentTab);
        ClearCurrentTabFiltersCommand = new RelayCommand(ClearCurrentTabFilters);
        SettingsCommand = new RelayCommand(OpenSettings);
        SignOutCommand = new RelayCommand(SignOut, () => _isConnected);
        ExitCommand = new RelayCommand(() => _windows.Exit());

        LoadFilterFromSettings();

        // Set directly rather than through the SelectedTab property: the
        // property's OnShown side effect would be a no-op here anyway because
        // the session has not been restored yet (see OnConnected, which
        // re-triggers OnShown once a connection actually exists).
        _selectedTab = MapStartupTab(_settings.Current.StartupTab);

        _monitor.Polled += OnPolled;
        _monitor.PollStarted += OnPollStarted;
        _session.StateChanged += OnSessionStateChanged;
        _rulesTab.ShowAlertsRequested += (_, rule) => ShowAlertsForRule(rule);

        if (PollerStatus is not null)
        {
            PollerStatus.PropertyChanged += OnChildStatusPropertyChanged;
            PollerStatus.ShowOverdueRequested += OnShowOverdueRequested;
        }

        if (PollerPerformance is not null)
        {
            PollerPerformance.PropertyChanged += OnChildStatusPropertyChanged;
        }

        if (Ports is not null)
        {
            Ports.PropertyChanged += OnChildStatusPropertyChanged;
        }

        if (PortGroups is not null)
        {
            PortGroups.PropertyChanged += OnChildStatusPropertyChanged;
        }

        if (Wireless is not null)
        {
            Wireless.PropertyChanged += OnChildStatusPropertyChanged;
        }

        if (Routing is not null)
        {
            Routing.Bgp.PropertyChanged += OnChildStatusPropertyChanged;
            Routing.Ospf.PropertyChanged += OnChildStatusPropertyChanged;
            Routing.Vrfs.PropertyChanged += OnChildStatusPropertyChanged;
            Routing.Presence.Changed += OnRoutingPresenceChanged;
        }

        if (Backups is not null)
        {
            Backups.PropertyChanged += OnChildStatusPropertyChanged;
        }

        if (_backupSource is not null)
        {
            _backupSource.ConfigurationChanged += OnBackupSourceChanged;
        }

        if (Dependencies is not null)
        {
            Dependencies.PropertyChanged += OnChildStatusPropertyChanged;
            Dependencies.ShowOnMapRequested += OnShowOnDependencyMapRequested;
        }

        if (DependencyMap is not null)
        {
            DependencyMap.PropertyChanged += OnChildStatusPropertyChanged;
            DependencyMap.ManageRequested += OnManageDependenciesRequested;
        }

        // Ages are relative, so they have to be nudged even when nothing polls.
        _ageTimer = UiThread.CreateTimer(TimeSpan.FromSeconds(30), UiPriority.Background);
        _ageTimer.Tick += (_, _) => RefreshAges();
        _ageTimer.Start();

        // Always ticking (not gated behind a connection), same as the tab
        // itself always being visible; before a connection exists this just
        // shows a static default until AlertMonitor.StartedAt is set.
        _refreshCountdown = new AutoRefreshTimer(() =>
        {
            OnPropertyChanged(nameof(NextRefreshText));
            OnPropertyChanged(nameof(StatusBarFreshnessText));
        });
        _refreshCountdown.Start();

        _explicitNavPreference = _loadNavPreference();
        _isNavExpanded = _explicitNavPreference ?? _settings.Current.NavExpanded;

        _dashboard.PropertyChanged += OnChildStatusPropertyChanged;
        _deviceList.PropertyChanged += OnChildStatusPropertyChanged;
        _health.PropertyChanged += OnChildStatusPropertyChanged;
        _networkMap.PropertyChanged += OnChildStatusPropertyChanged;

        UpdateConnectionState();
    }

    public BatchObservableCollection<AlertItemViewModel> Alerts { get; }

    public FilteredView AlertsView { get; }

    /// <summary>Says when LibreNMS, not a filter, changed the flat list (#832).</summary>
    public ListMotion AlertMotion { get; }

    /// <summary>The same for the list grouped by rule: its cards, and the alerts in the open ones.</summary>
    public ListMotion RuleGroupMotion { get; }

    /// <summary>Visible alerts grouped by rule for the Alerts tab's "Group by rule" mode (#671).</summary>
    public ObservableCollection<AlertRuleGroupViewModel> AlertRuleGroups { get; }

    /// <summary>Draft-backed view model for the Alerts toolbar's Filters dropdown (#671, #722).</summary>
    public AlertFilterPopoverViewModel AlertFilterPopover { get; }

    public RelayCommand RefreshCommand { get; }

    public AsyncRelayCommand AcknowledgeCommand { get; }

    public AsyncRelayCommand UnacknowledgeCommand { get; }

    /// <summary>Clears the current alert selection from the bulk bar (#671).</summary>
    public RelayCommand ClearSelectionCommand { get; }

    /// <summary>Selects or deselects every visible alert from the table header checkbox (#671).</summary>
    public RelayCommand ToggleSelectAllVisibleCommand { get; }

    /// <summary>Raised when selection is changed from the view model (checkboxes, Clear selection, Group by rule) so the grid can sync SelectedItems.</summary>
    public event EventHandler? SelectionSyncRequested;

    /// <summary>Opens the alert's device in this app's own Device Details window (issue #158) - also what double-clicking a row does.</summary>
    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenProcedureCommand { get; }

    /// <summary>Right-click "Filter by this rule" (issue #163) - the same Rule chip the Rules tab's alert badge sets.</summary>
    public RelayCommand FilterBySelectedRuleCommand { get; }

    /// <summary>The alert details' "Device alert history" link (#270): Device Details, on its Alerts section.</summary>
    public RelayCommand OpenDeviceAlertHistoryCommand { get; }

    /// <summary>Right-click "Filter by this device" (issue #163) - a Device chip alongside the Rule one.</summary>
    public RelayCommand FilterBySelectedDeviceCommand { get; }

    public RelayCommand ClearDeviceFilterCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>Copies the currently-filtered/visible alerts to the clipboard as CSV (issue #27).</summary>
    public RelayCommand CopyAlertsCsvCommand { get; }

    /// <summary>Saves the currently-filtered/visible alerts as a CSV file (issue #27).</summary>
    public RelayCommand ExportAlertsCsvCommand { get; }

    /// <summary>Re-fetches the faults for the selected alert.</summary>
    public RelayCommand ReloadDetailCommand { get; }

    public RelayCommand SelectDashboardTabCommand { get; }

    public RelayCommand SelectDevicesTabCommand { get; }

    public RelayCommand SelectHealthTabCommand { get; }

    public RelayCommand SelectIntelligenceTabCommand { get; }

    /// <summary>The sidebar's compass and Ctrl/Cmd+Shift+F: Network Search, with the cursor in its box.</summary>
    public RelayCommand SelectNetworkSearchTabCommand { get; }

    public RelayCommand SelectHelpTabCommand { get; }

    /// <summary>F1: the guide's page about the tab that's showing (#604).</summary>
    public RelayCommand HelpForTabCommand { get; }

    public RelayCommand SelectAlertsTabCommand { get; }

    public RelayCommand SelectGroupsTabCommand { get; }

    public RelayCommand SelectLocationsTabCommand { get; }

    public RelayCommand SelectPortsTabCommand { get; }

    public RelayCommand SelectPortGroupsTabCommand { get; }

    /// <summary>The rail's Routing section opens on the first of its pages the network has (#132).</summary>
    public RelayCommand SelectRoutingTabCommand { get; }

    public RelayCommand SelectBgpTabCommand { get; }

    public RelayCommand SelectOspfTabCommand { get; }

    public RelayCommand SelectVrfsTabCommand { get; }

    public RelayCommand SelectWirelessTabCommand { get; }

    public RelayCommand SelectDependenciesTabCommand { get; }

    public RelayCommand SelectBackupsTabCommand { get; }

    /// <summary>Devices → Backups (#870).</summary>
    public BackupsViewModel? Backups { get; }

    private readonly DesktopNMS.Core.Backups.IConfigBackupSource? _backupSource;

    /// <summary>Backups is under Devices once there is a server to read them from.</summary>
    public bool ShowBackups => Backups is not null && _backupSource?.IsConfigured == true;

    public RelayCommand SelectVulnerabilitiesTabCommand { get; }

    public VulnerabilitiesViewModel? Vulnerabilities { get; }

    /// <summary>The rail's Server section opens on Poller Status, the first of its pages (#49).</summary>
    public RelayCommand SelectPollerStatusTabCommand { get; }

    public RelayCommand SelectPollerPerformanceTabCommand { get; }

    public PollerStatusViewModel? PollerStatus { get; }

    public PollerPerformanceViewModel? PollerPerformance { get; }

    /// <summary>Ports → All ports (#129).</summary>
    public FleetPortsViewModel? Ports { get; }

    /// <summary>Ports → Port groups (#837).</summary>
    public PortGroupsViewModel? PortGroups { get; }

    /// <summary>Routing's pages (#132).</summary>
    public RoutingPages? Routing { get; }

    /// <summary>Routing is in the sidebar when LibreNMS has found any, with the pages it has something for.</summary>
    public bool ShowRouting => ShowBgp || ShowOspf || ShowVrfs;

    public bool ShowBgp => HasRoutingPage(MainTab.RoutingBgp);

    public bool ShowOspf => HasRoutingPage(MainTab.RoutingOspf);

    public bool ShowVrfs => HasRoutingPage(MainTab.RoutingVrfs);

    private bool HasRoutingPage(MainTab tab) => Routing?.Presence.Has(tab) == true;

    /// <summary>Health → Wireless (#130).</summary>
    public FleetWirelessViewModel? Wireless { get; }

    /// <summary>Devices → Dependencies (#306).</summary>
    public DependenciesViewModel? Dependencies { get; }

    /// <summary>Maps → Dependencies (#308).</summary>
    public DependencyMapViewModel? DependencyMap { get; }

    public RelayCommand SelectNeighboursTabCommand { get; }

    public RelayCommand SelectRulesTabCommand { get; }

    public RelayCommand SelectTemplatesTabCommand { get; }

    /// <summary>Clicking Maps itself - opens whichever map Settings names as the default.</summary>
    public RelayCommand SelectMapsTabCommand { get; }

    public RelayCommand SelectNetworkMapTabCommand { get; }

    public RelayCommand SelectGeoMapTabCommand { get; }

    public RelayCommand SelectDependencyMapTabCommand { get; }

    public RelayCommand SelectCustomMapsTabCommand { get; }

    /// <summary>Logs' own click: the Default log from Settings (#287), as Maps opens the Default map.</summary>
    public RelayCommand SelectLogsTabCommand { get; }

    public RelayCommand SelectEventLogTabCommand { get; }

    public RelayCommand SelectAlertLogTabCommand { get; }

    public RelayCommand SelectGraylogTabCommand { get; }

    /// <summary>Graylog is in Logs' menu once it's set up.</summary>
    public bool ShowGraylogLog => _graylog.IsConfigured;

    private void SelectDefaultLog() => SelectedTab = _settings.Current.DefaultLog switch
    {
        AppSettings.DefaultLogAlerts => MainTab.LogsAlerts,
        AppSettings.DefaultLogGraylog when _graylog.IsConfigured => MainTab.LogsGraylog,
        _ => MainTab.LogsEvents,
    };

    /// <summary>F5: refreshes whichever tab is currently showing.</summary>
    public RelayCommand RefreshCurrentTabCommand { get; }

    // ------------------------------------------------------------------ backup address

    /// <summary>The server stopped answering at its own address and the app is talking to it through the backup address - see ServerFailover.</summary>
    public bool IsOnBackupAddress => _client.Failover.IsOnBackup;

    /// <summary>The main bar's backup address icon's tooltip and menu line: "Connected through the backup address 192.0.2.20 since 10:42 - nms.example.com stopped answering."</summary>
    public string BackupAddressStatusText
    {
        get
        {
            var failover = _client.Failover;
            if (!failover.IsOnBackup)
            {
                return string.Empty;
            }

            var since = failover.SwitchedAt is { } at ? " since " + at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
            var host = _client.Connection?.WebRoot.Host ?? "the server";
            return $"Connected through the backup address {failover.BackupAddress}{since} - {host} stopped answering.";
        }
    }

    /// <summary>Back to the server's own address, by hand - if it still doesn't answer, two failures move it to the backup again.</summary>
    public RelayCommand SwitchBackToMainAddressCommand { get; }

    // The refresh follows from the switch itself - see OnFailoverChanged.
    private void SwitchBackToMainAddress() => _client.Failover.FailBack();

    // ------------------------------------------------------------------ updates

    private bool _isInstallingUpdate;

    /// <summary>A newer version is downloaded and verified - the main bar's update icon shows.</summary>
    public bool IsUpdateReady => _updates.ReadyUpdate is not null;
    public string UpdateActionText => _updates.UpdateActionText;

    /// <summary>The update icon's tooltip and menu line: "DashyNMS v1.2.0 is ready to install (running 1.1.0)."</summary>
    public string UpdateReadyText => _updates.ReadyUpdate is { } ready
        ? $"DashyNMS {ready.Version} is ready to install (running {_updates.CurrentVersion})."
        : string.Empty;

    /// <summary>Installs the ready update: DashyNMS closes, updates, and reopens on the new version.</summary>
    public AsyncRelayCommand InstallUpdateCommand { get; }

    /// <summary>The ready update's release notes on GitHub.</summary>
    public RelayCommand ViewUpdateNotesCommand { get; }

    /// <summary>Also the update-ready toast's "Restart to update" - which may arrive before this process has fetched the update itself.</summary>
    public async Task InstallUpdateAsync()
    {
        if (_isInstallingUpdate)
        {
            return;
        }

        _isInstallingUpdate = true;
        InstallUpdateCommand.RaiseCanExecuteChanged();
        try
        {
            // On success the app shuts down from under this (InstallStarted).
            if (!await _updates.InstallAsync().ConfigureAwait(true))
            {
                _windows.ShowError(
                    "Update",
                    _updates.InstallationError ?? "The update couldn't be started. Check for updates again from Settings, Updates, or download it from the release page.");
            }
        }
        finally
        {
            _isInstallingUpdate = false;
            InstallUpdateCommand.RaiseCanExecuteChanged();
        }
    }

    private void ViewUpdateNotes()
    {
        var url = _updates.ReadyUpdate?.ReleaseUrl ?? UpdateReleases.ReleasePageUrl(_updates.CurrentVersion);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _windows.OpenUrl(uri);
        }
    }

    private void OnReadyUpdateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        OnPropertyChanged(nameof(IsUpdateReady));
        OnPropertyChanged(nameof(UpdateReadyText));
        OnPropertyChanged(nameof(UpdateActionText));
        InstallUpdateCommand.RaiseCanExecuteChanged();
    });

    private void OnFailoverChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        OnPropertyChanged(nameof(IsOnBackupAddress));
        OnPropertyChanged(nameof(BackupAddressStatusText));

        if (_isConnected)
        {
            RefreshAfterAddressChange();
        }
    });

    /// <summary>
    /// Switched to the backup address or back: whatever failed while the
    /// server wasn't answering would otherwise wait for its next poll - and
    /// the dashboard's graphs until it's refreshed by hand - so everything
    /// the app shows is fetched again now, through the new address.
    /// </summary>
    private void RefreshAfterAddressChange()
    {
        RequestRefresh();

        if (_dashboard.RefreshCommand.CanExecute(null))
        {
            _dashboard.RefreshCommand.Execute(null);
        }

        if (_deviceList.RefreshCommand.CanExecute(null))
        {
            _deviceList.RefreshCommand.Execute(null);
        }

        // Any other tab that's open, too.
        if (SelectedTab is not (MainTab.Dashboard or MainTab.Devices or MainTab.Alerts))
        {
            RefreshCurrentTab();
        }
    }

    /// <summary>Ctrl+L: clears the filters on whichever tab is currently showing.</summary>
    public RelayCommand ClearCurrentTabFiltersCommand { get; }

    public RelayCommand SettingsCommand { get; }

    public RelayCommand SignOutCommand { get; }

    /// <summary>The sidebar shows labels beside its icons - the toggle button flips it, remembered between runs (#669).</summary>
    public bool IsNavExpanded
    {
        get => _isNavExpanded;
        set
        {
            if (_isNavExpanded == value && _explicitNavPreference == value)
            {
                return;
            }

            _isNavExpanded = value;
            _explicitNavPreference = value;
            _settings.Current.NavExpanded = value;
            _settings.SaveQuietly();
            _saveNavPreference(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(NavToggleAccessibleName));
            OnPropertyChanged(nameof(NavToggleToolTip));
        }
    }

    /// <summary>
    /// Applies the responsive default expanded state on wide windows (&gt;= 1280 px)
    /// without overriding an explicit user choice from this or an earlier run (#669).
    /// </summary>
    public void ApplyInitialNavState(double windowWidth)
    {
        var resolved = NavRailPreference.ResolveInitial(_settings.Current.NavExpanded, _explicitNavPreference, windowWidth);
        if (_isNavExpanded == resolved)
        {
            return;
        }

        _isNavExpanded = resolved;
        OnPropertyChanged(nameof(IsNavExpanded));
        OnPropertyChanged(nameof(NavToggleAccessibleName));
        OnPropertyChanged(nameof(NavToggleToolTip));
    }

    /// <summary>Accessible name for the navigation rail toggle, reflecting its current state.</summary>
    public string NavToggleAccessibleName => IsNavExpanded ? "Collapse navigation" : "Expand navigation";

    /// <summary>Tooltip for the navigation rail toggle, matching its current action.</summary>
    public string NavToggleToolTip => IsNavExpanded ? "Collapse navigation" : "Expand navigation";

    public RelayCommand ToggleNavCommand => _toggleNavCommand ??= new RelayCommand(() => IsNavExpanded = !IsNavExpanded);

    private RelayCommand? _toggleNavCommand;

    public RelayCommand ExitCommand { get; }

    /// <summary>The device list, for the Devices tab's content to bind to.</summary>
    public DeviceListViewModel DeviceList => _deviceList;

    /// <summary>The sensor health list, for the Health tab's content to bind to.</summary>
    public HealthViewModel Health => _health;

    /// <summary>The Intelligence tab: questions about the network, answered with the user's ChatGPT plan.</summary>
    public IntelligenceViewModel Intelligence { get; }

    /// <summary>Network Search (#57). Null only in tests that build the window without it.</summary>
    public NetworkSearchViewModel? NetworkSearch { get; }

    public bool ShowNetworkSearchTab => NetworkSearch is not null;

    /// <summary>Shows Network Search from anywhere and puts the cursor in its box, ready to type.</summary>
    public void OpenNetworkSearch()
    {
        if (NetworkSearch is null)
        {
            return;
        }

        SelectedTab = MainTab.NetworkSearch;
        NetworkSearch.RequestFocus();
    }

    /// <summary>The user guide (#604). Null only in tests that build the window without it.</summary>
    public HelpViewModel? Help { get; }

    public bool ShowHelpTab => Help is not null;

    /// <summary>Shows Help at a page, or where it was left when null.</summary>
    public void OpenHelp(HelpTopic? topic)
    {
        if (Help is null)
        {
            return;
        }

        SelectedTab = MainTab.Help;
        if (topic is not null)
        {
            Help.Open(topic);
        }

        Help.OnShown();
    }

    /// <summary>The dashboard widgets, for the Dashboard tab's content to bind to.</summary>
    public DashboardViewModel Dashboard => _dashboard;

    /// <summary>The device group list, for the Groups tab's content to bind to.</summary>
    public GroupsViewModel Groups => _groups;

    /// <summary>The location list, for the Locations tab's content to bind to.</summary>
    public LocationsViewModel Locations => _locations;

    /// <summary>The Neighbours tab (#55).</summary>
    public NeighboursViewModel Neighbours => _neighbours;

    /// <summary>The alert rule list, for the Rules tab's content to bind to.</summary>
    public RulesViewModel Rules => _rulesTab;

    /// <summary>The alert template list, for the Templates tab's content to bind to.</summary>
    public TemplatesViewModel Templates => _templates;

    /// <summary>The network map, for the Map tab's content to bind to.</summary>
    public NetworkMapViewModel NetworkMap => _networkMap;

    /// <summary>The geographical map, for Maps → Geographical to bind to.</summary>
    public GeoMapViewModel GeoMap => _geoMap;

    /// <summary>The custom maps, for Maps → Custom Maps to bind to.</summary>
    public CustomMapsViewModel CustomMaps => _customMaps;

    public LogsViewModel Logs => _logs;

    /// <summary>The Logs tab only shows while Graylog - its only source so far - is set up.</summary>
    /// <summary>Always: the event and alert logs are there without Graylog (#287); Graylog joins them once it's set up.</summary>
    public bool ShowLogsTab => true;

    private void OnBadgeSettingChanged(object? sender, AppSettings settings)
    {
        RaiseAlertBadgeChanged();

        // Intelligence switched off in Settings: hide it, leave it if it's
        // showing, and stop its network tools.
        _dispatcher.InvokeAsync(async () =>
        {
            OnPropertyChanged(nameof(ShowIntelligenceTab));
            if (!settings.IntelligenceEnabled)
            {
                if (SelectedTab == MainTab.Intelligence)
                {
                    SelectedTab = MainTab.Dashboard;
                }

                await Intelligence.OnDisabledAsync().ConfigureAwait(true);
            }
        });
    }

    /// <summary>Settings › Intelligence's Show Intelligence.</summary>
    public bool ShowIntelligenceTab => _settings.Current.IntelligenceEnabled;

    public MainTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value == _selectedTab) return;
            var previousTab = _selectedTab;
            if (_selectedTab == MainTab.Dashboard) _dashboard.OnHidden();
            if (_selectedTab == MainTab.MapsCustom) _customMaps.OnHidden();
            if (_selectedTab == MainTab.Health) _health.OnHidden();
            if (_selectedTab == MainTab.Alerts) _screenLoad.Complete(MetricOutcome.Cancelled);
            if (SetProperty(ref _selectedTab, value))
            {
                _featureMetrics.Navigated(previousTab, value);
                if (value == MainTab.Alerts && _session.IsConnected) _screenLoad.Begin(_lastUpdated is not null);
                OnPropertyChanged(nameof(IsDashboardTabSelected));
                OnPropertyChanged(nameof(IsDevicesTabSelected));
                OnPropertyChanged(nameof(IsDevicesFamilyTabSelected));
                OnPropertyChanged(nameof(IsHealthTabSelected));
                OnPropertyChanged(nameof(IsHealthFamilyTabSelected));
                OnPropertyChanged(nameof(IsPortsFamilyTabSelected));
                OnPropertyChanged(nameof(IsIntelligenceTabSelected));
                OnPropertyChanged(nameof(IsNetworkSearchTabSelected));
                OnPropertyChanged(nameof(IsHelpTabSelected));
                OnPropertyChanged(nameof(IsAlertsTabSelected));
                OnPropertyChanged(nameof(IsAlertsFamilyTabSelected));
                OnPropertyChanged(nameof(IsGroupsTabSelected));
                OnPropertyChanged(nameof(IsLocationsTabSelected));
                OnPropertyChanged(nameof(IsPortsTabSelected));
                OnPropertyChanged(nameof(IsPortGroupsTabSelected));
                OnPropertyChanged(nameof(IsRoutingFamilyTabSelected));
                OnPropertyChanged(nameof(IsBgpTabSelected));
                OnPropertyChanged(nameof(IsOspfTabSelected));
                OnPropertyChanged(nameof(IsVrfsTabSelected));
                OnPropertyChanged(nameof(IsWirelessTabSelected));
                OnPropertyChanged(nameof(IsDependenciesTabSelected));
                OnPropertyChanged(nameof(IsBackupsTabSelected));
                OnPropertyChanged(nameof(IsVulnerabilitiesTabSelected));
                OnPropertyChanged(nameof(IsServerFamilyTabSelected));
                OnPropertyChanged(nameof(IsPollerStatusTabSelected));
                OnPropertyChanged(nameof(IsPollerPerformanceTabSelected));
                OnPropertyChanged(nameof(IsNeighboursTabSelected));
                OnPropertyChanged(nameof(IsRulesTabSelected));
                OnPropertyChanged(nameof(IsTemplatesTabSelected));
                OnPropertyChanged(nameof(IsMapsFamilyTabSelected));
                OnPropertyChanged(nameof(IsNetworkMapTabSelected));
                OnPropertyChanged(nameof(IsGeoMapTabSelected));
                OnPropertyChanged(nameof(IsDependencyMapTabSelected));
                OnPropertyChanged(nameof(IsCustomMapsTabSelected));
                OnPropertyChanged(nameof(IsLogsFamilyTabSelected));
                OnPropertyChanged(nameof(IsGraylogLogsTabSelected));
                OnPropertyChanged(nameof(IsEventLogTabSelected));
                OnPropertyChanged(nameof(IsAlertLogTabSelected));
                RaiseStatusBarChanged();

                // Loaded once, lazily, the first time a tab is actually looked at.
                if (value == MainTab.Devices)
                {
                    _deviceList.OnShown();
                }
                else if (value == MainTab.Health)
                {
                    _health.OnShown();
                }
                else if (value == MainTab.Dashboard)
                {
                    _dashboard.OnShown();
                }
                else if (value == MainTab.Groups)
                {
                    _groups.OnShown();
                }
                else if (value == MainTab.Locations)
                {
                    _locations.OnShown();
                }
                else if (value == MainTab.Dependencies)
                {
                    Dependencies?.OnShown();
                }
                else if (value == MainTab.Vulnerabilities)
                {
                    Vulnerabilities?.EnsureLoaded();
                }
                else if (value == MainTab.Neighbours && _isWindowVisible)
                {
                    _neighbours.OnShown();
                }
                else if (value == MainTab.Rules)
                {
                    _rulesTab.OnShown();
                }
                else if (value == MainTab.Templates)
                {
                    _templates.OnShown();
                }
                else if (value == MainTab.MapsNetwork)
                {
                    _networkMap.OnShown();
                }
                else if (value == MainTab.MapsGeographical)
                {
                    _geoMap.OnShown();
                }
                else if (value == MainTab.MapsDependencies)
                {
                    DependencyMap?.OnShown();
                }
                else if (value == MainTab.MapsCustom)
                {
                    _customMaps.OnShown();
                }

                UpdateRefreshingPages();

                // Unlike the others, Neighbours, Logs and the refreshing pages also
                // need telling when they're left - they only refresh while on screen.
                if (value != MainTab.Neighbours)
                {
                    _neighbours.OnHidden();
                }

                if (LogsSectionFor(value) is { } section)
                {
                    _logs.SelectedView = section;
                    if (_isWindowVisible)
                    {
                        _logs.OnShown();
                    }
                }
                else
                {
                    _logs.OnHidden();
                }
            }
        }
    }

    private static LogsSection? LogsSectionFor(MainTab tab) => tab switch
    {
        MainTab.LogsEvents => LogsSection.EventLog,
        MainTab.LogsAlerts => LogsSection.AlertLog,
        MainTab.LogsGraylog => LogsSection.Graylog,
        _ => null,
    };

    /// <summary>Graylog switched on or off in Settings: show or hide the Logs tab, leaving it first if it's the one showing.</summary>
    private void OnGraylogConfigurationChanged(object? sender, EventArgs e)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (!_graylog.IsConfigured && SelectedTab == MainTab.LogsGraylog)
            {
                SelectedTab = MainTab.LogsEvents;
            }

            OnPropertyChanged(nameof(ShowLogsTab));
            OnPropertyChanged(nameof(ShowGraylogLog));
        });
    }

    /// <summary>The backup server set up or turned off in Settings: show or hide Backups, leaving it first if it's the one showing.</summary>
    private void OnBackupSourceChanged(object? sender, EventArgs e)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (!ShowBackups && SelectedTab == MainTab.Backups)
            {
                SelectedTab = MainTab.Devices;
            }

            OnPropertyChanged(nameof(ShowBackups));
            SelectBackupsTabCommand.RaiseCanExecuteChanged();
        });
    }

    /// <summary>Routing pages came or went: list those there are, leaving one that has gone if it's the one showing.</summary>
    private void OnRoutingPresenceChanged(object? sender, EventArgs e)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (IsRoutingFamilyTabSelected && !HasRoutingPage(SelectedTab))
            {
                SelectedTab = MainTab.Ports;
            }

            OnPropertyChanged(nameof(ShowRouting));
            OnPropertyChanged(nameof(ShowBgp));
            OnPropertyChanged(nameof(ShowOspf));
            OnPropertyChanged(nameof(ShowVrfs));
            SelectRoutingTabCommand.RaiseCanExecuteChanged();
            SelectBgpTabCommand.RaiseCanExecuteChanged();
            SelectOspfTabCommand.RaiseCanExecuteChanged();
            SelectVrfsTabCommand.RaiseCanExecuteChanged();
        });
    }

    /// <summary>
    /// The main window was shown or hidden (to the tray, or minimised) -
    /// pauses or resumes anything that only runs while it's on screen (the
    /// Neighbours, Logs, poller, Ports, Port groups, Routing, Wireless and Backups tabs' auto-update).
    /// </summary>
    public void OnWindowVisibilityChanged(bool isVisible)
    {
        _isWindowVisible = isVisible;
        UpdateRefreshingPages();

        if (isVisible && SelectedTab == MainTab.Neighbours)
        {
            _neighbours.OnShown();
        }
        else
        {
            _neighbours.OnHidden();
        }

        if (isVisible && IsLogsFamilyTabSelected)
        {
            _logs.OnShown();
        }
        else
        {
            _logs.OnHidden();
        }
    }

    /// <summary>A tab opened, or a session connected, behind a hidden window waits for <see cref="OnWindowVisibilityChanged"/>.</summary>
    private bool _isWindowVisible = true;

    /// <summary>Tells each page with a refresh of its own whether it's on screen, as it refreshes only then (#49).</summary>
    private void UpdateRefreshingPages()
    {
        Update(PollerStatus, IsPollerStatusTabSelected);
        Update(PollerPerformance, IsPollerPerformanceTabSelected);
        Update(Ports, IsPortsTabSelected);
        Update(PortGroups, IsPortGroupsTabSelected);
        Update(Routing?.Bgp, IsBgpTabSelected);
        Update(Routing?.Ospf, IsOspfTabSelected);
        Update(Routing?.Vrfs, IsVrfsTabSelected);
        Update(Wireless, IsWirelessTabSelected);
        Update(Backups, IsBackupsTabSelected);

        void Update(RefreshingPageViewModel? page, bool isSelected)
        {
            if (_isWindowVisible && isSelected)
            {
                page?.OnShown();
            }
            else
            {
                page?.OnHidden();
            }
        }
    }

    /// <summary>A poller's "Show its overdue devices" link: Poller Performance, narrowed to the groups it serves.</summary>
    private void OnShowOverdueRequested(object? sender, PollerListItemViewModel poller)
    {
        if (PollerPerformance is { } performance)
        {
            performance.ShowOverdueIn(poller.GroupIds, poller.GroupsText);
            SelectedTab = MainTab.ServerPollerPerformance;
        }
    }

    /// <summary>The Dependencies page's "Show on map": the map, with the chosen device picked out if there is one.</summary>
    private void OnShowOnDependencyMapRequested(object? sender, int? deviceId)
    {
        if (DependencyMap is { } map)
        {
            SelectedTab = MainTab.MapsDependencies;
            if (deviceId is { } id)
            {
                map.Show(id);
            }
        }
    }

    /// <summary>The Dependencies map's "Manage dependencies": the table, where parents are changed, on the same device.</summary>
    private void OnManageDependenciesRequested(object? sender, int? deviceId)
    {
        if (Dependencies is { } page)
        {
            SelectedTab = MainTab.Dependencies;
            if (deviceId is { } id)
            {
                page.Show(id);
            }
        }
    }

    public bool IsDashboardTabSelected => SelectedTab == MainTab.Dashboard;

    public bool IsDevicesTabSelected => SelectedTab == MainTab.Devices;

    /// <summary>True for Devices itself or any of its hover-flyout sub-tabs (Groups, Locations, Dependencies, Backups, Vulnerabilities) - keeps the Devices nav button highlighted while browsing them.</summary>
    public bool IsDevicesFamilyTabSelected => SelectedTab is MainTab.Devices or MainTab.Groups or MainTab.Locations or MainTab.Dependencies or MainTab.Backups or MainTab.Vulnerabilities;

    /// <summary>True for either Health page: its sensors or Wireless - same "family" pattern as Devices.</summary>
    public bool IsHealthFamilyTabSelected => SelectedTab is MainTab.Health or MainTab.Wireless;

    /// <summary>True for any Ports page: every port, Port groups or Neighbours - same "family" pattern as Devices.</summary>
    public bool IsPortsFamilyTabSelected => SelectedTab is MainTab.Ports or MainTab.PortGroups or MainTab.Neighbours;

    /// <summary>True for any Routing page - same "family" pattern as Devices.</summary>
    public bool IsRoutingFamilyTabSelected => SelectedTab is MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs;

    public bool IsHealthTabSelected => SelectedTab == MainTab.Health;

    public bool IsIntelligenceTabSelected => SelectedTab == MainTab.Intelligence;

    public bool IsNetworkSearchTabSelected => SelectedTab == MainTab.NetworkSearch;

    public bool IsHelpTabSelected => SelectedTab == MainTab.Help;

    public bool IsAlertsTabSelected => SelectedTab == MainTab.Alerts;

    /// <summary>True for Alerts itself or either of its hover-flyout sub-tabs (Rules, Templates) - same "family" pattern as <see cref="IsDevicesFamilyTabSelected"/>.</summary>
    public bool IsAlertsFamilyTabSelected => SelectedTab is MainTab.Alerts or MainTab.Rules or MainTab.Templates;

    public bool IsGroupsTabSelected => SelectedTab == MainTab.Groups;

    public bool IsLocationsTabSelected => SelectedTab == MainTab.Locations;

    public bool IsPortsTabSelected => SelectedTab == MainTab.Ports;

    public bool IsPortGroupsTabSelected => SelectedTab == MainTab.PortGroups;

    public bool IsBgpTabSelected => SelectedTab == MainTab.RoutingBgp;

    public bool IsOspfTabSelected => SelectedTab == MainTab.RoutingOspf;

    public bool IsVrfsTabSelected => SelectedTab == MainTab.RoutingVrfs;

    public bool IsWirelessTabSelected => SelectedTab == MainTab.Wireless;

    public bool IsDependenciesTabSelected => SelectedTab == MainTab.Dependencies;

    public bool IsBackupsTabSelected => SelectedTab == MainTab.Backups;

    public bool IsVulnerabilitiesTabSelected => SelectedTab == MainTab.Vulnerabilities;

    /// <summary>True for any Server page - keeps the Server nav button highlighted, same "family" pattern as Devices.</summary>
    public bool IsServerFamilyTabSelected => SelectedTab is MainTab.ServerPollerStatus or MainTab.ServerPollerPerformance;

    public bool IsPollerStatusTabSelected => SelectedTab == MainTab.ServerPollerStatus;

    public bool IsPollerPerformanceTabSelected => SelectedTab == MainTab.ServerPollerPerformance;

    public bool IsNeighboursTabSelected => SelectedTab == MainTab.Neighbours;

    public bool IsRulesTabSelected => SelectedTab == MainTab.Rules;

    public bool IsTemplatesTabSelected => SelectedTab == MainTab.Templates;

    /// <summary>True for any of the maps - keeps the Maps nav button highlighted, same "family" pattern as Devices and Alerts.</summary>
    public bool IsMapsFamilyTabSelected => SelectedTab is MainTab.MapsNetwork or MainTab.MapsGeographical or MainTab.MapsDependencies or MainTab.MapsCustom;

    public bool IsNetworkMapTabSelected => SelectedTab == MainTab.MapsNetwork;

    public bool IsGeoMapTabSelected => SelectedTab == MainTab.MapsGeographical;

    public bool IsDependencyMapTabSelected => SelectedTab == MainTab.MapsDependencies;

    public bool IsCustomMapsTabSelected => SelectedTab == MainTab.MapsCustom;

    /// <summary>True for any Logs view - keeps the Logs nav button highlighted, same "family" pattern as Maps.</summary>
    public bool IsLogsFamilyTabSelected => SelectedTab is MainTab.LogsGraylog or MainTab.LogsEvents or MainTab.LogsAlerts;

    public bool IsGraylogLogsTabSelected => SelectedTab == MainTab.LogsGraylog;

    public bool IsEventLogTabSelected => SelectedTab == MainTab.LogsEvents;

    public bool IsAlertLogTabSelected => SelectedTab == MainTab.LogsAlerts;

    // -------------------------------------------------------------- filtering

    private bool _showCritical = true;
    private bool _showWarning = true;
    private bool _showUnknownSeverity = true;
    private bool _showAcknowledged = true;

    public bool ShowCritical
    {
        get => _showCritical;
        set { if (SetProperty(ref _showCritical, value)) OnFilterChanged(); }
    }

    public bool ShowWarning
    {
        get => _showWarning;
        set { if (SetProperty(ref _showWarning, value)) OnFilterChanged(); }
    }

    public bool ShowUnknownSeverity
    {
        get => _showUnknownSeverity;
        set { if (SetProperty(ref _showUnknownSeverity, value)) OnFilterChanged(); }
    }

    /// <summary>
    /// Active alerts always show; this adds acknowledged ones alongside them.
    /// Recovered alerts never show here regardless - there is no chip for them.
    /// </summary>
    public bool ShowAcknowledged
    {
        get => _showAcknowledged;
        set { if (SetProperty(ref _showAcknowledged, value)) OnFilterChanged(); }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) OnFilterChanged(); }
    }

    /// <summary>
    /// When set, only alerts raised by this rule show - the Rules tab's
    /// "alerts raised" badge sets it. Transient: not persisted with the other
    /// filters, and cleared by Clear like the rest.
    /// </summary>
    public AlertRule? FilterRule
    {
        get => _filterRule;
        set
        {
            if (SetProperty(ref _filterRule, value))
            {
                OnPropertyChanged(nameof(HasRuleFilter));
                OnPropertyChanged(nameof(FilterRuleName));
                OnFilterChanged();
            }
        }
    }

    public bool HasRuleFilter => _filterRule is not null;

    /// <summary>True when anything narrows the alert list - drives the toolbar's clear (✕) button, shown only when there's something to clear.</summary>
    public bool HasActiveFilters =>
        !ShowCritical || !ShowWarning || !ShowAcknowledged || HasRuleFilter || HasDeviceFilter
        || GroupFilter.HasActiveFilter || !string.IsNullOrWhiteSpace(SearchText);

    public string FilterRuleName => _filterRule?.Name ?? string.Empty;

    public RelayCommand ClearRuleFilterCommand { get; }

    /// <summary>
    /// When set, only alerts on this device show - the right-click "Filter by
    /// this device" action and Device Details' "Show alerts" both set it.
    /// A chip matching the Rule one, keyed by device id rather than text in
    /// the search box, so it can't also match other devices with similar
    /// names. Transient like <see cref="FilterRule"/>: not persisted.
    /// </summary>
    public bool HasDeviceFilter => _filterDeviceId is not null;

    public string FilterDeviceName => _filterDeviceName;

    /// <summary>
    /// Device group facet (issue #162) - same component as the Devices tab's
    /// Group filter, counting alerts rather than devices, fed by the shared
    /// <see cref="IDeviceGroupMembershipService"/>.
    /// </summary>
    public FilterFacet GroupFilter { get; }

    /// <summary>Drives the active-count pill on the Alerts toolbar's Filters button (#671).</summary>
    public bool IsGroupFilterActive => GroupFilter.HasActiveFilter;

    /// <summary>Number of checked device groups when the alert group filter is active (#671).</summary>
    public int ActiveGroupFilterCount => GroupFilter.HasActiveFilter
        ? Math.Max(1, GroupFilter.Options.Count(o => o.IsChecked))
        : 0;

    /// <summary>Accessible name for the Alerts toolbar's Filters button (#671).</summary>
    public string AlertFiltersButtonName => ActiveGroupFilterCount > 0
        ? $"Filters ({ActiveGroupFilterCount} active)"
        : "Filters";

    private bool _isGroupedByRule;
    private readonly HashSet<int> _expandedRuleGroupIds = new();

    /// <summary>True when the Alerts list shows collapsible per-rule groups instead of a flat table (#671).</summary>
    public bool IsGroupedByRule
    {
        get => _isGroupedByRule;
        set
        {
            if (SetProperty(ref _isGroupedByRule, value))
            {
                OnPropertyChanged(nameof(IsFlatView));
                if (value)
                {
                    RebuildRuleGroups();
                }
            }
        }
    }

    /// <summary>Complement of <see cref="IsGroupedByRule"/> for the Flat list / Group by rule segmented control (#671).</summary>
    public bool IsFlatView
    {
        get => !_isGroupedByRule;
        set => IsGroupedByRule = !value;
    }

    // ------------------------------------------------------------------ state

    public AlertItemViewModel? SelectedAlert
    {
        get => _selectedAlert;
        set
        {
            if (SetProperty(ref _selectedAlert, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(CanAcknowledge));
                OnPropertyChanged(nameof(CanUnacknowledge));
                RaiseCommandStates();
                ReloadDetail(force: false);
            }
        }
    }

    public bool HasSelection => SelectedAlert is not null;

    /// <summary>The right-click menu's notifications choice for the selected alert (#268) - built as the menu opens, see <see cref="RefreshNotificationMenu"/>.</summary>
    public NotificationMenuItem? NotificationChoice
    {
        get => _notificationChoice;
        private set => SetProperty(ref _notificationChoice, value);
    }

    /// <summary>Called as the alert's right-click menu opens, so it reflects what's already chosen.</summary>
    public void RefreshNotificationMenu() => NotificationChoice = SelectedAlert is { } alert
        ? _notificationRules.ChoiceFor(alert.RuleId, alert.RuleName, alert.DeviceId, alert.DeviceName)
        : null;

    /// <summary>
    /// Every row currently highlighted in the grid (Ctrl/Shift-click), kept in
    /// sync by the view's SelectionChanged handler since DataGrid.SelectedItems
    /// is not a bindable dependency property. Always contains
    /// <see cref="SelectedAlert"/> when exactly one row is selected.
    /// </summary>
    public IReadOnlyList<AlertItemViewModel> SelectedAlerts => _selectedAlerts;

    public int SelectedCount => _selectedAlerts.Count;

    public string SelectedCountText => $"{SelectedCount} selected";

    public bool HasMultipleSelection => SelectedCount > 1;

    /// <summary>Shows the bulk action bar when two or more alerts are selected (#671).</summary>
    public bool ShowBulkBar => HasMultipleSelection;

    /// <summary>Tri-state value for the Flat list header "select all" checkbox (#671).</summary>
    public bool? SelectAllState
    {
        get
        {
            var visible = AlertsView.Cast<AlertItemViewModel>().ToList();
            if (visible.Count == 0)
            {
                return false;
            }

            var selectedVisible = visible.Count(a => a.IsSelected);
            if (selectedVisible == 0)
            {
                return false;
            }

            return selectedVisible == visible.Count ? true : null;
        }
    }

    /// <summary>True when exactly one alert is selected, i.e. the single-alert detail view should show.</summary>
    public bool IsSingleSelection => SelectedCount == 1;

    /// <summary>Shows the note input above the primary button when the selection can be acknowledged (#671).</summary>
    public bool ShowAcknowledgeNoteInput => HasSelection && CanAcknowledge;

    /// <summary>Shows the Acknowledge button when at least one selected alert is not yet acknowledged (#671).</summary>
    public bool ShowAcknowledgeAction => HasSelection && CanAcknowledge;

    /// <summary>Shows the Return to active button when at least one selected alert is acknowledged (#671).</summary>
    public bool ShowUnacknowledgeAction => HasSelection && CanUnacknowledge;

    /// <summary>Promotes Return to active to the primary button when all selected alerts are already acknowledged (#671).</summary>
    public bool IsUnacknowledgePrimary => !CanAcknowledge && CanUnacknowledge;

    public string AcknowledgeButtonLabel => _bulkKind == AlertChangeKind.Acknowledged
        ? "Acknowledging…"
        : HasMultipleSelection ? $"Acknowledge {SelectedCount}" : "Acknowledge";

    public string UnacknowledgeButtonLabel => _bulkKind == AlertChangeKind.Unacknowledged
        ? "Returning…"
        : HasMultipleSelection ? $"Return {SelectedCount} to active" : "Return to active";

    // ------------------------------------------------------- action feedback

    private AlertChangeKind? _bulkKind;
    private string? _actionToastText;
    private bool _actionToastIsError;
    private IReadOnlyList<(AlertItemViewModel Item, AlertActionResult Result)> _actionToastUndo = Array.Empty<(AlertItemViewModel, AlertActionResult)>();
    private IUiTimer? _actionToastTimer;

    /// <summary>"Acknowledged core-sw-01 · Port down" - shown for a few seconds after acknowledging or returning to active.</summary>
    public string? ActionToastText
    {
        get => _actionToastText;
        private set
        {
            if (SetProperty(ref _actionToastText, value))
            {
                OnPropertyChanged(nameof(IsActionToastVisible));
            }
        }
    }

    public bool IsActionToastVisible => _actionToastText is not null;

    /// <summary>Some of them failed: the toast is red rather than green.</summary>
    public bool ActionToastIsError
    {
        get => _actionToastIsError;
        private set => SetProperty(ref _actionToastIsError, value);
    }

    /// <summary>An acknowledgement can be undone from its toast - the alerts go back to active.</summary>
    public bool ActionToastCanUndo => _actionToastUndo.Count > 0;

    public AsyncRelayCommand UndoAcknowledgeCommand => _undoAcknowledgeCommand ??= new AsyncRelayCommand(UndoAcknowledgeAsync, () => ActionToastCanUndo);

    private AsyncRelayCommand? _undoAcknowledgeCommand;

    public RelayCommand DismissActionToastCommand => _dismissActionToastCommand ??= new RelayCommand(HideActionToast);

    private RelayCommand? _dismissActionToastCommand;

    private void ShowActionToast(string text, bool isError, IReadOnlyList<(AlertItemViewModel Item, AlertActionResult Result)> undo)
    {
        _actionToastUndo = undo;
        ActionToastIsError = isError;
        ActionToastText = text;
        Announce(text);
        OnPropertyChanged(nameof(ActionToastCanUndo));
        UndoAcknowledgeCommand.RaiseCanExecuteChanged();

        _actionToastTimer?.Stop();
        _actionToastTimer = UiThread.CreateTimer(TimeSpan.FromSeconds(isError ? 10 : 6));
        _actionToastTimer.Tick += (_, _) => HideActionToast();
        _actionToastTimer.Start();
    }

    private void HideActionToast()
    {
        _actionToastTimer?.Stop();
        _actionToastUndo = Array.Empty<(AlertItemViewModel, AlertActionResult)>();
        ActionToastText = null;
        OnPropertyChanged(nameof(ActionToastCanUndo));
        UndoAcknowledgeCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Returns the alerts just acknowledged to active, from the toast.</summary>
    private async Task UndoAcknowledgeAsync()
    {
        var items = _actionToastUndo;
        HideActionToast();
        if (items.Count == 0)
        {
            return;
        }

        // Only what the acknowledgement verifiably changed goes back: the whole
        // group when nothing in it was acknowledged before, otherwise fault by fault.
        var results = items.ToDictionary(i => i.Item, i => i.Result);
        await RunAlertActionAsync(
            items.Select(i => i.Item).ToList(),
            "Could not undo",
            item => UndoAsync(item, results[item]),
            AlertChangeKind.Unacknowledged).ConfigureAwait(true);
    }

    private async Task<AlertActionResult> UndoAsync(AlertItemViewModel item, AlertActionResult acknowledged)
    {
        if (acknowledged.AlreadyDone.Count == 0 && acknowledged.Changed.Count >= item.FaultCount)
        {
            return await Actions.UnacknowledgeGroupAsync(item.Key, "Unacknowledged from DashyNMS").ConfigureAwait(true);
        }

        if (acknowledged.Changed.Count == 0)
        {
            return await Actions.UnacknowledgeGroupAsync(item.Key, "Unacknowledged from DashyNMS").ConfigureAwait(true);
        }

        var results = new List<AlertActionResult>();
        string? stopped = null;
        foreach (var fault in acknowledged.Changed)
        {
            try
            {
                results.Add(await Actions.UnacknowledgeFaultAsync(fault, "Unacknowledged from DashyNMS").ConfigureAwait(true));
            }
            catch (LibreNmsApiException ex) when (results.Count > 0)
            {
                // The ones before it did go back, so they still have to show it.
                _logger.LogWarning(ex, "Undo stopped part-way for {Group}", item.Key);
                stopped = ex.ToUserMessage();
                break;
            }

            if (results[^1].RefusedScope is not null)
            {
                break;
            }
        }

        return Combine(results, stopped);
    }

    /// <summary>One result for a group whose faults were acted on one at a time.</summary>
    private static AlertActionResult Combine(IReadOnlyList<AlertActionResult> results, string? error)
    {
        var changed = Faults(r => r.Changed);
        var done = changed.Select(f => f.Identity).ToHashSet();
        return new AlertActionResult(
            results[0].Kind,
            results[0].Source,
            changed,
            Faults(r => r.AlreadyDone).Where(f => !done.Contains(f.Identity)).ToList(),
            Faults(r => r.Unchanged).Where(f => !done.Contains(f.Identity)).ToList(),
            Faults(r => r.Gone),
            error ?? results.Select(r => r.Error).LastOrDefault(e => e is not null),
            results[^1].RefusedScope);

        List<Alert> Faults(Func<AlertActionResult, IEnumerable<Alert>> of) => results.SelectMany(of).DistinctBy(f => f.Identity).ToList();
    }

    /// <summary>"core-sw-01 · Port down" for one alert, "3 alerts" for several.</summary>
    private static string Describe(IReadOnlyList<AlertItemViewModel> items) => items.Count == 1
        ? $"{items[0].DeviceName} · {items[0].RuleName}"
        : $"{items.Count} alerts";

    /// <summary>A short "3 critical, 2 warning" breakdown of the current multi-selection.</summary>
    public string SelectionSummary
    {
        get
        {
            var critical = _selectedAlerts.Count(a => a.Severity == AlertSeverity.Critical);
            var warning = _selectedAlerts.Count(a => a.Severity == AlertSeverity.Warning);
            var other = SelectedCount - critical - warning;

            var parts = new List<string>();
            if (critical > 0) parts.Add($"{critical} critical");
            if (warning > 0) parts.Add($"{warning} warning");
            if (other > 0) parts.Add($"{other} other");

            return parts.Count > 0 ? string.Join(", ", parts) : string.Empty;
        }
    }

    /// <summary>
    /// Called by the view whenever the grid's multi-selection changes. A plain
    /// method rather than a bindable collection, since DataGrid.SelectedItems
    /// has no dependency-property binding path.
    /// </summary>
    public void UpdateSelectedAlerts(IEnumerable<AlertItemViewModel> alerts)
    {
        _selectedAlerts.Clear();
        _selectedAlerts.AddRange(alerts.Distinct());

        var selectedSet = new HashSet<AlertItemViewModel>(_selectedAlerts);
        foreach (var alert in Alerts)
        {
            alert.IsSelected = selectedSet.Contains(alert);
        }

        if (_selectedAlerts.Count == 0)
        {
            if (_selectedAlert is not null)
            {
                SelectedAlert = null;
            }
        }
        else if (_selectedAlert is null || !selectedSet.Contains(_selectedAlert))
        {
            SelectedAlert = _selectedAlerts[0];
        }

        RaiseSelectionChanged();
    }

    /// <summary>Toggles one alert's checkbox without disturbing other checked alerts (#671).</summary>
    public void SetAlertSelected(AlertItemViewModel alert, bool isSelected)
    {
        alert.IsSelected = isSelected;
        if (isSelected)
        {
            if (!_selectedAlerts.Contains(alert))
            {
                _selectedAlerts.Add(alert);
            }

            if (_selectedAlert is null)
            {
                SelectedAlert = alert;
            }
        }
        else
        {
            _selectedAlerts.Remove(alert);
            if (ReferenceEquals(_selectedAlert, alert))
            {
                SelectedAlert = _selectedAlerts.FirstOrDefault();
            }
        }

        RaiseSelectionChanged();
        SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects a single alert from the Group by rule list so its detail shows in the side pane (#671).</summary>
    public void SelectSingleAlert(AlertItemViewModel alert)
    {
        UpdateSelectedAlerts(new[] { alert });
        SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears every selected alert from the bulk bar or header checkbox (#671).</summary>
    public void ClearSelection()
    {
        if (_selectedAlerts.Count == 0 && _selectedAlert is null)
        {
            return;
        }

        UpdateSelectedAlerts(Array.Empty<AlertItemViewModel>());
        SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects every visible alert when not all are selected; otherwise clears selection (#671).</summary>
    public void ToggleSelectAllVisible()
    {
        var visible = AlertsView.Cast<AlertItemViewModel>().ToList();
        if (visible.Count == 0)
        {
            return;
        }

        var allSelected = visible.All(a => a.IsSelected);
        UpdateSelectedAlerts(allSelected ? Array.Empty<AlertItemViewModel>() : visible);
        SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedAlerts));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(HasMultipleSelection));
        OnPropertyChanged(nameof(ShowBulkBar));
        OnPropertyChanged(nameof(IsSingleSelection));
        OnPropertyChanged(nameof(SelectAllState));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(AcknowledgeButtonLabel));
        OnPropertyChanged(nameof(UnacknowledgeButtonLabel));
        RaiseSelectionActionsChanged();

        foreach (var group in AlertRuleGroups)
        {
            group.RefreshState();
        }
    }

    /// <summary>What can be done with the selected alerts, which changes with their state as well as with the selection.</summary>
    private void RaiseSelectionActionsChanged()
    {
        OnPropertyChanged(nameof(CanAcknowledge));
        OnPropertyChanged(nameof(CanUnacknowledge));
        OnPropertyChanged(nameof(ShowAcknowledgeNoteInput));
        OnPropertyChanged(nameof(ShowAcknowledgeAction));
        OnPropertyChanged(nameof(ShowUnacknowledgeAction));
        OnPropertyChanged(nameof(IsUnacknowledgePrimary));
        RaiseCommandStates();
    }

    public bool CanAcknowledge =>
        _isConnected && !_isBulkUpdating && SelectedAlerts.Count > 0
        && SelectedAlerts.Any(a => a.State != AlertState.Acknowledged);

    public bool CanUnacknowledge =>
        _isConnected && !_isBulkUpdating && SelectedAlerts.Count > 0
        && SelectedAlerts.Any(a => a.State == AlertState.Acknowledged || a.IsPartlyAcknowledged);

    public string AcknowledgeNote
    {
        get => _acknowledgeNote;
        set => SetProperty(ref _acknowledgeNote, value);
    }

    /// <summary>
    /// Expands each fault card from the columns the rule tests to the whole
    /// matched row. Session-only: it is a "let me dig in" gesture, not a setting.
    /// </summary>
    public bool ShowAllFaultFields
    {
        get => _showAllFaultFields;
        set => SetProperty(ref _showAllFaultFields, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(StatusBarSummaryText));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>The last refresh failed because the server turned the API token down - the tray says to sign in again (#232).</summary>
    public bool IsTokenRejected
    {
        get => _isTokenRejected;
        private set => SetProperty(ref _isTokenRejected, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseCommandStates();
                OnPropertyChanged(nameof(StatusBarIsBusy));
                OnPropertyChanged(nameof(CanRefreshCurrentTab));
            }
        }
    }

    /// <summary>At launch, while the saved session signs back in: the main window shows the beating mark instead of empty tabs (#228).</summary>
    public bool IsSigningIn
    {
        get => _isSigningIn;
        set => SetProperty(ref _isSigningIn, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(CanAcknowledge));
                OnPropertyChanged(nameof(CanUnacknowledge));
                OnPropertyChanged(nameof(CanRefreshCurrentTab));
                RaiseCommandStates();
            }
        }
    }

    /// <summary>When the last successful refresh finished - the tray's "Checked 12s ago" (#232).</summary>
    public DateTimeOffset? LastUpdatedAt => _lastUpdated;

    public string LastUpdatedText => _lastUpdated is null
        ? "never"
        : _lastUpdated.Value.LocalDateTime.ToString("HH:mm:ss");

    /// <summary>A short "45s" / "2:05" countdown to the next automatic refresh, aligned with every other tab's.</summary>
    public string NextRefreshText => PollAlignment.FormatRemaining(_monitor.SecondsUntilNextPoll());

    // --------------------------------------------------------- shell status bar

    /// <summary>Shown on monitoring and data tabs; hidden on Intelligence, Help, Network Search and Logs views (which carry their own sticky footer bar).</summary>
    public bool ShowShellStatusBar => SelectedTab is not (MainTab.Intelligence or MainTab.Help or MainTab.NetworkSearch or MainTab.LogsEvents or MainTab.LogsAlerts or MainTab.LogsGraylog);

    /// <summary>Whether the active tab is currently refreshing from LibreNMS.</summary>
    public bool StatusBarIsBusy => SelectedTab switch
    {
        MainTab.Dashboard => _dashboard.IsBusy,
        // Dependencies come with the device poll, so they refresh when it does.
        MainTab.Devices or MainTab.Dependencies or MainTab.MapsDependencies => _deviceList.IsBusy,
        MainTab.Health => _health.IsBusy,
        MainTab.Alerts => _isBusy,
        MainTab.Ports => Ports?.IsBusy == true,
        MainTab.PortGroups => PortGroups?.IsBusy == true,
        MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs => Routing?.For(SelectedTab)?.IsBusy == true,
        MainTab.Wireless => Wireless?.IsBusy == true,
        MainTab.Backups => Backups?.IsBusy == true,
        MainTab.ServerPollerStatus => PollerStatus?.IsBusy == true,
        MainTab.ServerPollerPerformance => PollerPerformance?.IsBusy == true,
        _ => false,
    };

    /// <summary>Short label beside the heartbeat indicator while refreshing.</summary>
    public string StatusBarRefreshingText => SelectedTab switch
    {
        MainTab.Dashboard => _dashboard.RefreshText,
        MainTab.Health => _health.RefreshText,
        _ => "Refreshing",
    };

    /// <summary>Left-hand summary in the shell status bar for the active tab (never borrows another tab's summary).</summary>
    public string StatusBarSummaryText => FormatStatusBarSummary(
        SelectedTab,
        _dashboard.StatusMessage,
        _deviceList.ShownSummaryText,
        _health.VisibleCount,
        _health.StatusMessage,
        VisibleCount,
        TotalCount,
        SelectedTab switch
        {
            MainTab.Ports => Ports?.StatusBarText,
            MainTab.PortGroups => PortGroups?.StatusBarText,
            MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs => Routing?.For(SelectedTab)?.StatusBarText,
            MainTab.Wireless => Wireless?.StatusBarText,
            MainTab.Backups => Backups?.StatusBarText,
            MainTab.Dependencies => Dependencies?.StatusBarText,
            MainTab.MapsDependencies => DependencyMap?.StatusBarText,
            _ => _networkMap.StatusBarText,
        } ?? string.Empty);

    internal static string FormatStatusBarSummary(
        MainTab tab,
        string dashboardStatus,
        string devicesSummary,
        int healthVisibleCount,
        string healthStatus,
        int alertsVisibleCount,
        int alertsTotalCount,
        string pageStatus = "")
    {
        return tab switch
        {
            MainTab.Dashboard => TrimTrailingPeriod(dashboardStatus),
            MainTab.Devices => TrimTrailingPeriod(devicesSummary),
            MainTab.Health => JoinNonEmpty($"{healthVisibleCount} shown", TrimTrailingPeriod(healthStatus)),
            MainTab.Alerts => alertsVisibleCount == alertsTotalCount
                ? $"{alertsVisibleCount} shown"
                : $"{alertsVisibleCount} of {alertsTotalCount} shown",
            MainTab.MapsNetwork or MainTab.Ports or MainTab.PortGroups or MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs or MainTab.Wireless or MainTab.Backups or MainTab.Dependencies or MainTab.MapsDependencies => TrimTrailingPeriod(pageStatus),
            MainTab.MapsGeographical => GeoMapViewModel.StatusBarHint,
            _ => string.Empty,
        };
    }

    /// <summary>Right-hand freshness text for tabs with their own polling timer; empty on tabs without one.</summary>
    public string StatusBarFreshnessText => SelectedTab switch
    {
        MainTab.Dashboard => FormatFreshness(_dashboard.LastUpdatedText, _dashboard.NextRefreshText),
        MainTab.Devices => FormatFreshness(_deviceList.LastUpdatedText, _deviceList.NextRefreshText),
        MainTab.Dependencies when Dependencies is { } page => FormatFreshness(page.LastUpdatedText, _deviceList.NextRefreshText),
        MainTab.MapsDependencies when DependencyMap is { } page => FormatFreshness(page.LastUpdatedText, _deviceList.NextRefreshText),
        MainTab.Health => FormatFreshness(_health.LastUpdatedText, _health.NextRefreshText),
        MainTab.Alerts => FormatFreshness(LastUpdatedText, NextRefreshText),
        MainTab.Ports when Ports is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.PortGroups when PortGroups is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs when Routing?.For(SelectedTab) is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.Wireless when Wireless is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.Backups when Backups is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.ServerPollerStatus when PollerStatus is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        MainTab.ServerPollerPerformance when PollerPerformance is { } page => FormatFreshness(page.LastUpdatedText, page.NextRefreshText),
        _ => string.Empty,
    };

    /// <summary>Whether the freshness text is shown for the active tab.</summary>
    public bool ShowStatusBarFreshness => !string.IsNullOrEmpty(StatusBarFreshnessText);

    internal static string FormatFreshness(string lastUpdatedText, string nextRefreshText)
    {
        var updated = string.Equals(lastUpdatedText, "never", StringComparison.OrdinalIgnoreCase)
            ? "Not updated yet"
            : $"Updated {lastUpdatedText}";
        return $"{updated} · next refresh in {nextRefreshText}";
    }

    private static string TrimTrailingPeriod(string? text)
        => string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim().TrimEnd('.');

    private static string JoinNonEmpty(params string?[] parts)
        => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>Whether the shell status bar's "Refresh now" button can run for the active tab.</summary>
    public bool CanRefreshCurrentTab => _isConnected && !StatusBarIsBusy && ShowShellStatusBar;

    private void OnChildStatusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsBusy)
            or nameof(DashboardViewModel.RefreshText)
            or nameof(StatusMessage)
            or nameof(DeviceListViewModel.ShownSummaryText)
            or nameof(VisibleCount)
            or nameof(LastUpdatedText)
            or nameof(NextRefreshText)
            or nameof(NetworkMapViewModel.StatusBarText))
        {
            RaiseStatusBarChanged();
        }
    }

    private void RaiseStatusBarChanged()
    {
        OnPropertyChanged(nameof(ShowShellStatusBar));
        OnPropertyChanged(nameof(StatusBarIsBusy));
        OnPropertyChanged(nameof(StatusBarRefreshingText));
        OnPropertyChanged(nameof(StatusBarSummaryText));
        OnPropertyChanged(nameof(StatusBarFreshnessText));
        OnPropertyChanged(nameof(ShowStatusBarFreshness));
        OnPropertyChanged(nameof(CanRefreshCurrentTab));
    }

    // ----------------------------------------------------------------- counts

    public int CriticalCount => Alerts.Count(a => a.Severity == AlertSeverity.Critical && a.State == AlertState.Active);

    public int WarningCount => Alerts.Count(a => a.Severity == AlertSeverity.Warning && a.State == AlertState.Active);

    public int AcknowledgedCount => Alerts.Count(a => a.State == AlertState.Acknowledged);

    public int TotalCount => Alerts.Count;

    /// <summary>Subtitle under the "Active alerts" page title (#671).</summary>
    public string AlertsSummaryText => $"{CriticalCount} critical · {WarningCount} warning · {AcknowledgedCount} acknowledged";

    /// <summary>
    /// What the Alerts tab's count badge and the tray count (#269): active
    /// alerts, plus acknowledged ones unless Settings says otherwise, of the
    /// severities Settings counts - never recovered ones, and regardless of
    /// the tab's own filters. Core's <see cref="AlertCounting"/> decides, so
    /// the tray and the badge always agree.
    /// </summary>
    private IEnumerable<AlertItemViewModel> BadgeAlerts => Alerts.Where(a => AlertCounting.Counts(
        a.Group,
        _settings.Current.Notifications.CountFrom,
        _settings.Current.AlertTabBadgeIncludesAcknowledged));

    public int AlertBadgeCount => BadgeAlerts.Count();

    /// <summary>Goes up each time the badge's count does, for the badge to bump once (#835). A fall, the first load and a change in Settings don't count.</summary>
    public int AlertBadgeBumps
    {
        get => _alertBadgeBumps;
        private set => SetProperty(ref _alertBadgeBumps, value);
    }

    /// <summary>Red while any counted alert is critical; orange otherwise.</summary>
    public bool AlertBadgeIsCritical => BadgeAlerts.Any(a => a.Severity == AlertSeverity.Critical);

    /// <summary>The severity the badge and tray count from - see <see cref="NotificationSettings.CountFrom"/>.</summary>
    public AlertSeverity CountFrom => _settings.Current.Notifications.CountFrom;

    /// <summary>"99+" past 99, so the badge stays small.</summary>
    public string AlertBadgeText => AlertBadgeCount > 99 ? "99+" : AlertBadgeCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public bool ShowAlertBadge => _settings.Current.ShowAlertTabBadge && AlertBadgeCount > 0;

    public string AlertBadgeToolTip
    {
        get
        {
            var critical = BadgeAlerts.Count(a => a.Severity == AlertSeverity.Critical);
            var others = AlertBadgeCount - critical;
            var scope = _settings.Current.AlertTabBadgeIncludesAcknowledged ? "active or acknowledged" : "active";
            var text = $"{AlertBadgeCount} {scope} alert{(AlertBadgeCount == 1 ? string.Empty : "s")}: {critical} critical, {others} other";
            return CountFrom == AlertSeverity.Ok ? text : $"{text} ({AlertCounting.Describe(CountFrom).ToLowerInvariant()})";
        }
    }

    /// <summary>Accessible name for the Alerts navigation button, including the badge count when shown (#669).</summary>
    public string AlertsNavAccessibleName => FormatAlertsNavAccessibleName(
        ShowAlertBadge,
        AlertBadgeCount,
        BadgeAlerts.Count(a => a.Severity == AlertSeverity.Critical),
        AlertBadgeText);

    internal static string FormatAlertsNavAccessibleName(bool showBadge, int totalCount, int criticalCount, string badgeText)
    {
        if (!showBadge || totalCount <= 0)
        {
            return "Alerts";
        }

        if (criticalCount > 0)
        {
            if (criticalCount == totalCount)
            {
                return $"Alerts, {badgeText} critical";
            }

            var critText = criticalCount > 99 ? "99+" : criticalCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
            return $"Alerts, {badgeText} alerts, {critText} critical";
        }

        return $"Alerts, {badgeText} {(totalCount == 1 ? "alert" : "alerts")}";
    }

    public int VisibleCount => AlertsView.Count;

    /// <summary>Drives the loading/empty/no-matches split on the Alerts grid (issue #16).</summary>
    public ListLoadState LoadState { get; } = new();

    // --------------------------------------------------------------- lifetime

    /// <summary>Called by the app once the session is established.</summary>
    public void OnConnected()
    {
        if (SelectedTab == MainTab.Alerts) _screenLoad.Begin(_lastUpdated is not null);
        UpdateConnectionState();
        StatusMessage = "Connected. Waiting for the first poll...";
        RequestRefresh();

        // The Alerts tab is always live (not just when shown), so its group
        // filter needs membership from the start too.
        _groupMembership.EnsureStarted();
        _ = Routing?.Presence.RefreshAsync();

        // The initial tab may have been set (from StartupTab) before the
        // session was restored, when OnShown would have found nothing to load.
        if (SelectedTab == MainTab.Devices)
        {
            _deviceList.OnShown();
        }
        else if (SelectedTab == MainTab.Health)
        {
            _health.OnShown();
        }
        else if (SelectedTab == MainTab.Dashboard)
        {
            _dashboard.OnShown();
        }
        else if (SelectedTab == MainTab.Groups)
        {
            _groups.OnShown();
        }
        else if (SelectedTab == MainTab.Locations)
        {
            _locations.OnShown();
        }
        else if (SelectedTab == MainTab.Dependencies)
        {
            Dependencies?.OnShown();
        }
        else if (SelectedTab == MainTab.Vulnerabilities)
        {
            Vulnerabilities?.EnsureLoaded();
        }
        else if (IsServerFamilyTabSelected || IsPortsTabSelected || IsPortGroupsTabSelected || IsRoutingFamilyTabSelected || IsWirelessTabSelected || IsBackupsTabSelected)
        {
            UpdateRefreshingPages();
        }
        else if (SelectedTab == MainTab.Neighbours && _isWindowVisible)
        {
            _neighbours.OnShown();
        }
        else if (SelectedTab == MainTab.Rules)
        {
            _rulesTab.OnShown();
        }
        else if (SelectedTab == MainTab.Templates)
        {
            _templates.OnShown();
        }
        else if (SelectedTab == MainTab.MapsNetwork)
        {
            _networkMap.OnShown();
        }
        else if (SelectedTab == MainTab.MapsGeographical)
        {
            _geoMap.OnShown();
        }
        else if (SelectedTab == MainTab.MapsDependencies)
        {
            DependencyMap?.OnShown();
        }
        else if (SelectedTab == MainTab.MapsCustom)
        {
            _customMaps.OnShown();
        }
        else if (IsLogsFamilyTabSelected && _isWindowVisible)
        {
            _logs.OnShown();
        }
    }

    private static MainTab MapStartupTab(StartupTab tab) => tab switch
    {
        StartupTab.Devices => MainTab.Devices,
        StartupTab.Health => MainTab.Health,
        StartupTab.Alerts => MainTab.Alerts,
        StartupTab.Groups => MainTab.Groups,
        StartupTab.Locations => MainTab.Locations,
        _ => MainTab.Dashboard,
    };

    public void RequestRefresh()
    {
        if (!_session.IsConnected)
        {
            StatusMessage = "Not connected.";
            return;
        }

        IsBusy = true;
        _monitor.RequestRefresh();
    }

    /// <summary>
    /// Switches to the Alerts tab showing every alert the given rule has
    /// raised - all severities, active and acknowledged - regardless of the
    /// filters that were set. Used by the Rules tab's alert badges.
    /// </summary>
    public void ShowAlertsForRule(AlertRule rule)
    {
        SelectedTab = MainTab.Alerts;
        _suppressFilterPersistence = true;

        ShowCritical = true;
        ShowWarning = true;
        ShowUnknownSeverity = true;
        ShowAcknowledged = true;
        SearchText = string.Empty;
        SetDeviceFilter(null, null);
        GroupFilter.SetAllChecked(true, notify: false);
        FilterRule = rule;

        _suppressFilterPersistence = false;
        OnFilterChanged();
    }

    /// <summary>
    /// Switches to the Alerts tab with every other filter cleared, showing one
    /// severity's unacknowledged alerts - or, for <paramref name="severity"/>
    /// null, every alert including acknowledged ones. Used by the Dashboard's
    /// Alerts gauge counts (#212).
    /// </summary>
    public void ShowAlertsWithSeverity(AlertSeverity? severity)
    {
        SelectedTab = MainTab.Alerts;
        _suppressFilterPersistence = true;

        ShowCritical = severity is null or AlertSeverity.Critical;
        ShowWarning = severity is null or AlertSeverity.Warning;
        ShowUnknownSeverity = severity is null;
        ShowAcknowledged = severity is null;
        SearchText = string.Empty;
        FilterRule = null;
        GroupFilter.SetAllChecked(true, notify: false);
        SetDeviceFilter(null, null);

        _suppressFilterPersistence = false;
        OnFilterChanged();
    }

    /// <summary>
    /// Clears every other filter and shows only this device's alerts via the
    /// Device chip, so every active or acknowledged alert against it is
    /// visible. Used by Device Details' and the Devices tab's "Show alerts".
    /// </summary>
    public void ShowAlertsForDevice(int deviceId, string deviceName)
    {
        SelectedTab = MainTab.Alerts;
        _suppressFilterPersistence = true;

        ShowCritical = true;
        ShowWarning = true;
        ShowUnknownSeverity = true;
        ShowAcknowledged = true;
        SearchText = string.Empty;
        FilterRule = null;
        GroupFilter.SetAllChecked(true, notify: false);
        SetDeviceFilter(deviceId, deviceName);

        _suppressFilterPersistence = false;
        OnFilterChanged();
    }

    private void SetDeviceFilter(int? deviceId, string? deviceName)
    {
        if (_filterDeviceId == deviceId)
        {
            return;
        }

        _filterDeviceId = deviceId;
        _filterDeviceName = deviceId is null ? string.Empty : deviceName ?? $"Device #{deviceId}";
        OnPropertyChanged(nameof(HasDeviceFilter));
        OnPropertyChanged(nameof(FilterDeviceName));
        OnFilterChanged();
    }

    /// <summary>
    /// Narrows to every alert raised by the same rule as the selected one.
    /// Builds the chip's rule from the alert row itself (id and name) rather
    /// than a rule-cache lookup - the chip only ever needs those two, and
    /// this way it works instantly and even if the rules list hasn't loaded.
    /// </summary>
    private void FilterBySelectedRule()
    {
        if (SelectedAlert is { } alert)
        {
            FilterRule = new AlertRule { Id = alert.RuleId, Name = alert.RuleName };
        }
    }

    private void FilterBySelectedDevice()
    {
        if (SelectedAlert is { } alert)
        {
            SetDeviceFilter(alert.DeviceId, alert.DeviceName);
        }
    }

    /// <summary>Rebuilds the rule-grouped alert list from the current filtered view (#671).</summary>
    private void RebuildRuleGroups()
    {
        var existing = AlertRuleGroups.ToDictionary(g => (g.RuleId, g.RuleName));
        var grouped = AlertsView.Cast<AlertItemViewModel>()
            .GroupBy(a => (a.RuleId, a.RuleName))
            .Select(g =>
            {
                if (existing.TryGetValue(g.Key, out var group))
                {
                    group.Update(g.ToList());
                    return group;
                }

                return new AlertRuleGroupViewModel(
                    g.Key.RuleId,
                    g.Key.RuleName,
                    g.ToList(),
                    isExpanded: _expandedRuleGroupIds.Contains(g.Key.RuleId),
                    onExpandedChanged: OnRuleGroupExpandedChanged,
                    onToggleSelectAll: ToggleRuleGroupSelection,
                    onFilterByRule: FilterToRuleGroup,
                    onAcknowledgeRule: AcknowledgeRuleGroupAsync,
                    canExecuteActions: () => _isConnected && !_isBulkUpdating);
            })
            .OrderBy(g => g.Severity switch
            {
                AlertSeverity.Critical => 0,
                AlertSeverity.Warning => 1,
                _ => 2,
            })
            .ThenByDescending(g => g.AlertCount)
            .ThenBy(g => g.RuleName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AlertRuleGroups.SyncTo(grouped);
    }

    private static MotionTone ToneOf(object item) => AlertItemViewModel.ToneOf(item switch
    {
        AlertItemViewModel alert => alert.Severity,
        AlertRuleGroupViewModel group => group.Severity,
        _ => AlertSeverity.Unknown,
    });

    /// <summary>The grouped list from the top as it's drawn: each card, then its alerts while it's open.</summary>
    private IEnumerable<object> RuleGroupRows() => AlertRuleGroups.SelectMany(g => g.IsExpanded ? g.Alerts.Prepend<object>(g) : new object[] { g });

    /// <summary>
    /// Runs a change that came from LibreNMS, so both lists can show it
    /// happening (#832) and the count on the navigation rail can nod to a rise (#835).
    /// </summary>
    private void ChangeAlerts(bool live, Action change)
    {
        var badge = AlertBadgeCount;
        var shown = AlertsView.ToHashSet();

        using (AlertMotion.Begin(live))
        using (RuleGroupMotion.Begin(live, added => RuleGroupTints(added, shown)))
        {
            change();

            // Before the views are told, since an empty list is hidden: the first alert has to have somewhere to open.
            LoadState.CompleteLoad(TotalCount, VisibleCount);
        }

        if (live && AlertBadgeCount > badge)
        {
            AlertBadgeBumps++;
        }
    }

    /// <summary>A new alert tints its own row, or its card when that's new too or closed over it.</summary>
    private Dictionary<object, MotionTone> RuleGroupTints(IReadOnlySet<object> added, HashSet<object> shown)
    {
        var tints = new Dictionary<object, MotionTone>();
        foreach (var group in AlertRuleGroups)
        {
            var arrived = group.Alerts.Where(a => !shown.Contains(a)).ToList();
            if (arrived.Count == 0)
            {
                continue;
            }

            if (!group.IsExpanded || added.Contains(group))
            {
                tints[group] = AlertItemViewModel.ToneOf(arrived.MaxBy(a => a.Severity)!.Severity);
                continue;
            }

            foreach (var alert in arrived)
            {
                tints[alert] = ToneOf(alert);
            }
        }

        return tints;
    }

    /// <summary>
    /// Updates one row from LibreNMS. One the filters now hide stays long
    /// enough to show its new state, instead of vanishing as if it had cleared (#833).
    /// </summary>
    private bool UpdateAlert(AlertItemViewModel item, AlertGroup group, AlertDisplayContext context, bool live)
    {
        var wasShown = FilterAlert(item);
        var changedState = item.Update(group, context, live);
        if (live && changedState && wasShown && item.State == AlertState.Acknowledged && !FilterAlert(item))
        {
            _lingering.Add(item);
            _lingerTimer ??= CreateLingerTimer();
            _lingerTimer.Stop();
            _lingerTimer.Start();
        }

        return changedState;
    }

    private IUiTimer CreateLingerTimer()
    {
        var timer = UiThread.CreateTimer(TimeSpan.FromMilliseconds(700));
        timer.Tick += (_, _) => EndLinger();
        return timer;
    }

    /// <summary>The acknowledged rows the filters hide have been seen changing, and now leave.</summary>
    internal void EndLinger()
    {
        _lingerTimer?.Stop();
        if (_lingering.Count == 0)
        {
            return;
        }

        ChangeAlerts(true, () =>
        {
            _lingering.Clear();
            AlertsView.Refresh();
            RaiseCountsChanged();
            RebuildRuleGroups();
        });
    }

    /// <summary>
    /// Shows what LibreNMS has just confirmed it did, rather than waiting for
    /// the next poll to say so (#833): every row, count and card together.
    /// </summary>
    private void ApplyAccepted(IEnumerable<(AlertItemViewModel Item, AlertActionResult Result)> results)
    {
        var accepted = results
            .Where(r => r.Result.Changed.Count > 0 && _index.TryGetValue(r.Item.Key, out var row) && ReferenceEquals(row, r.Item))
            .ToList();
        if (accepted.Count == 0)
        {
            return;
        }

        if (_isBusy)
        {
            foreach (var fault in accepted.SelectMany(r => r.Result.Changed))
            {
                _acceptedMidPoll[fault.Identity] = fault;
            }
        }

        var context = CreateDisplayContext();
        ChangeAlerts(true, () =>
        {
            var visibilityChanged = false;
            foreach (var (item, result) in accepted)
            {
                var wasShown = FilterAlert(item);
                var changed = result.Changed.ToDictionary(f => f.Identity);
                var faults = item.Group.Faults.Select(f => changed.GetValueOrDefault(f.Identity) ?? f);
                UpdateAlert(item, AlertGrouping.ByDeviceAndRule(faults)[0], context, live: true);
                visibilityChanged |= FilterAlert(item) != wasShown;
            }

            if (visibilityChanged)
            {
                AlertsView.Refresh();
            }

            RaiseCountsChanged();
            RebuildRuleGroups();
        });
        LoadState.UpdateVisibleCount(VisibleCount);
        RaiseSelectionActionsChanged();
    }

    /// <summary>A poll that was already on its way when an action was accepted mustn't show the alerts going back and forth.</summary>
    private IEnumerable<Alert> KeepAccepted(IEnumerable<Alert> alerts)
    {
        if (_acceptedMidPoll.Count == 0)
        {
            return alerts;
        }

        var kept = alerts.Select(a => _acceptedMidPoll.GetValueOrDefault(a.Identity) ?? a).ToList();
        _acceptedMidPoll.Clear();
        return kept;
    }

    /// <summary>What a screen reader is told when alerts change state, once per change (#833).</summary>
    public string StateAnnouncement
    {
        get => _stateAnnouncement;
        private set => SetProperty(ref _stateAnnouncement, value);
    }

    private void Announce(string text)
    {
        // The same words twice running are still two pieces of news.
        StateAnnouncement = string.Empty;
        StateAnnouncement = text;
    }

    private void AnnounceStates(IReadOnlyList<AlertItemViewModel> changed)
    {
        if (changed.Count > 0)
        {
            Announce(string.Join(". ", changed.GroupBy(a => a.StateText).Select(g => $"{Describe(g.ToList())}: {g.Key.ToLowerInvariant()}")));
        }
    }

    private void OnRuleGroupExpandedChanged(int ruleId, bool isExpanded)
    {
        if (isExpanded)
        {
            _expandedRuleGroupIds.Add(ruleId);
        }
        else
        {
            _expandedRuleGroupIds.Remove(ruleId);
        }
    }

    private void ToggleRuleGroupSelection(AlertRuleGroupViewModel group)
    {
        var allSelected = group.Alerts.All(a => a.IsSelected);
        var updated = new HashSet<AlertItemViewModel>(_selectedAlerts);
        foreach (var alert in group.Alerts)
        {
            if (allSelected)
            {
                updated.Remove(alert);
            }
            else
            {
                updated.Add(alert);
            }
        }

        UpdateSelectedAlerts(updated);
        SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    private void FilterToRuleGroup(AlertRuleGroupViewModel group)
    {
        FilterRule = new AlertRule { Id = group.RuleId, Name = group.RuleName };
        IsGroupedByRule = false;
    }

    private async Task AcknowledgeRuleGroupAsync(AlertRuleGroupViewModel group)
    {
        if (!_session.IsConnected)
        {
            return;
        }

        var items = group.Alerts.Where(a => a.State != AlertState.Acknowledged).ToList();
        if (items.Count == 0)
        {
            return;
        }

        if (items.Count > Confirmations.BulkThreshold && !_settings.Current.SuppressBulkAlertActionConfirmation)
        {
            var (title, message, confirmLabel) = BulkConfirmText(AlertChangeKind.Acknowledged, items.Count);
            var (confirmed, dontAskAgain) = _windows.ConfirmWithOptOut(title, message, confirmLabel);

            if (dontAskAgain)
            {
                _settings.Current.SuppressBulkAlertActionConfirmation = true;
                _settings.Save();
            }

            if (!confirmed)
            {
                return;
            }
        }

        var note = string.IsNullOrWhiteSpace(AcknowledgeNote) ? "Acknowledged from DashyNMS" : AcknowledgeNote.Trim();
        await RunAlertActionAsync(
            items,
            "Acknowledge failed",
            item => Actions.AcknowledgeGroupAsync(item.Key, note, untilClear: true),
            AlertChangeKind.Acknowledged,
            onAllSucceeded: () => AcknowledgeNote = string.Empty).ConfigureAwait(true);
    }

    /// <summary>
    /// Rebuilds the group facet's counts - one per alert that can appear in
    /// this list at all (recovered alerts never do), not per device - from
    /// the current alerts against whatever membership is currently known.
    /// Called after every poll and whenever membership itself changes.
    /// </summary>
    private void RebuildGroupFilter()
    {
        var counts = new Dictionary<string, int>();

        foreach (var alert in Alerts)
        {
            if (alert.State == AlertState.Recovered)
            {
                continue;
            }

            foreach (var group in GroupsOrNone(alert.DeviceId))
            {
                counts[group] = counts.TryGetValue(group, out var existing) ? existing + 1 : 1;
            }
        }

        GroupFilter.Apply(counts.Select(kv => (kv.Key, GroupDisplayText(kv.Key), kv.Value)));
    }

    /// <summary>The single key used for a device in no group at all, so "not in a group" is a filterable option of its own - same as the Devices tab.</summary>
    private static readonly IReadOnlyList<string> NoGroupKey = new[] { string.Empty };

    private IReadOnlyList<string> GroupsOrNone(int deviceId) =>
        _groupMembership.GroupsFor(deviceId) is { Count: > 0 } names ? names : NoGroupKey;

    private static string GroupDisplayText(string group) =>
        string.IsNullOrWhiteSpace(group) ? "Not in a group" : group;

    private void OnGroupMembershipChanged(object? sender, EventArgs e)
    {
        RebuildGroupFilter();

        // A background refresh, not a filter change the user made - re-apply
        // without re-saving the persisted filter settings (which would also
        // raise settings-changed app-wide every few minutes for nothing).
        _suppressFilterPersistence = true;
        OnFilterChanged();
        _suppressFilterPersistence = false;
    }

    /// <summary>Apply() can flip HasActiveFilter without a checkbox toggle (e.g. the last unchecked group disappearing), so relay it directly.</summary>
    private void OnGroupFilterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterFacet.HasActiveFilter))
        {
            OnPropertyChanged(nameof(IsGroupFilterActive));
            OnPropertyChanged(nameof(ActiveGroupFilterCount));
            OnPropertyChanged(nameof(AlertFiltersButtonName));
            OnPropertyChanged(nameof(HasActiveFilters));
        }
    }

    /// <summary>The row holding the alert or fault <paramref name="key"/>, if it's listed.</summary>
    private AlertItemViewModel? RowFor(AlertKey key) => Alerts.FirstOrDefault(a => a.Contains(key));

    /// <summary>Selects the given alert, bringing it into view. Used by toast activation.</summary>
    public void SelectAlert(AlertKey alert)
    {
        if (RowFor(alert) is { } item)
        {
            // A filter chip may be hiding the alert the user just clicked on.
            if (!FilterAlert(item))
            {
                ClearFilters();
            }

            SelectedAlert = item;
        }
    }

    /// <summary>
    /// Opens Devices › Vulnerabilities for a clicked advisory notification if
    /// the notification's account/connection scope still matches the active session (#750).
    /// </summary>
    public bool OpenAdvisoryFromNotification(string? scopeKey, int? deviceId, string? cveId)
    {
        if (Vulnerabilities is null || !Vulnerabilities.CanOpenNotification(scopeKey))
        {
            return false;
        }

        SelectedTab = MainTab.Vulnerabilities;
        return Vulnerabilities.OpenFromNotification(scopeKey, deviceId, cveId);
    }

    /// <summary>
    /// Acknowledges the device/rule group an alert or fault belongs to,
    /// regardless of what is currently selected in the grid. Used by the
    /// toast button, which acts on whichever alert the toast was about.
    /// </summary>
    public async Task AcknowledgeAsync(AlertKey alert)
    {
        if (RowFor(alert) is not { } item || !_session.IsConnected)
        {
            return;
        }

        item.IsUpdating = true;

        try
        {
            var result = await Actions.AcknowledgeGroupAsync(item.Key, "Acknowledged from DashyNMS", untilClear: true).ConfigureAwait(true);
            RecordSelfActions(result);
            ApplyAccepted(new[] { (item, result) });
            if (result.Changed.Count > 0)
            {
                AnnounceStates(new[] { item });
            }

            StatusMessage = result.Summary + ".";
            _logger.LogInformation("{Summary} for {Group}", result.Summary, item.Key);
            if (!result.Succeeded)
            {
                _windows.ShowError("Acknowledge failed", result.Summary);
            }

            RequestRefresh();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not acknowledge {Group}", item.Key);
            _windows.ShowError("Acknowledge failed", ex.ToUserMessage());
        }
        finally
        {
            item.IsUpdating = false;
        }
    }

    /// <summary>Tells the notification planner which changes were this app's own, so it doesn't announce them back.</summary>
    private void RecordSelfActions(AlertActionResult result)
    {
        var kind = result.Kind == AlertActionKind.Acknowledge ? AlertChangeKind.Acknowledged : AlertChangeKind.Unacknowledged;
        foreach (var fault in result.Changed)
        {
            _selfActions.Record(fault.Id, kind);
        }
    }

    // ---------------------------------------------------------------- polling

    private void OnPollStarted(object? sender, EventArgs e)
        => _dispatcher.InvokeAsync(() => IsBusy = true);

    private void OnPolled(object? sender, AlertPollResult result)
        => _dispatcher.InvokeAsync(() => ApplyPollResult(result));

    private void ApplyPollResult(AlertPollResult result)
    {
        try { ApplyPollResultCore(result); }
        catch { _screenLoad.Complete(MetricOutcome.Failed); throw; }
        _screenLoad.Complete(result.Succeeded ? MetricOutcome.Success : MetricOutcome.Failed);
    }

    private void ApplyPollResultCore(AlertPollResult result)
    {
        IsBusy = false;

        // Asks only every so often, whatever the refresh interval, and whether
        // or not the alerts could be read. A rejected token can't read routing either.
        if (!result.IsAuthenticationFailure)
        {
            _ = Routing?.Presence.RefreshAsync();
        }

        // Poller groups in maintenance (#881): their new alerts are acknowledged as they arrive.
        if (result.Succeeded)
        {
            _ = PollerStatus?.CheckMaintenanceAsync();
        }

        if (!result.Succeeded)
        {
            _acceptedMidPoll.Clear();
            IsTokenRejected = result.IsAuthenticationFailure;
            ErrorMessage = result.ErrorMessage;
            StatusMessage = "Last refresh failed.";

            if (result.IsAuthenticationFailure)
            {
                StatusMessage = "The API token was rejected. Sign in again.";
            }

            LoadState.CompleteLoad(TotalCount, VisibleCount);
            return;
        }

        IsTokenRejected = false;
        ErrorMessage = null;
        _lastUpdated = result.CompletedAt;

        ApplyAlerts(result.Alerts);

        StatusMessage = TotalCount == 0
            ? VisibleTotals.Describe(SourceOutcome.Empty, 0, "alerts") + "."
            : $"{CriticalCount} critical, {WarningCount} warning, {AcknowledgedCount} acknowledged.";

        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(NextRefreshText));
        OnPropertyChanged(nameof(StatusBarFreshnessText));
        LoadState.CompleteLoad(TotalCount, VisibleCount);
    }

    private void ApplyAlerts(IReadOnlyList<Alert> alerts)
    {
        var live = _hasLoadedAlerts;
        _hasLoadedAlerts = true;

        // One row per device and rule (#353) - a rule firing on eight cores is one row of eight faults.
        var groups = AlertGrouping.ByDeviceAndRule(KeepAccepted(CurrentAlertIncidents.Select(alerts)));

        // Most polls change nothing, and shouldn't cost the lists anything.
        if (groups.Select(g => (g.Key, g.State, g.Severity)).SequenceEqual(Alerts.Select(a => (a.Key, a.State, a.Severity))))
        {
            SyncAlerts(groups, live);
        }
        else
        {
            ChangeAlerts(live, () => SyncAlerts(groups, live));
        }

        // Drop any selected alerts that were removed by this refresh.
        if (_selectedAlerts.RemoveAll(a => !_index.ContainsKey(a.Key)) > 0)
        {
            RaiseSelectionChanged();
        }

        // The selected row may have been removed by this refresh.
        if (SelectedAlert is not null && !_index.ContainsKey(SelectedAlert.Key))
        {
            SelectedAlert = null;
        }
        else
        {
            OnPropertyChanged(nameof(CanAcknowledge));
            OnPropertyChanged(nameof(CanUnacknowledge));
            OnPropertyChanged(nameof(ShowAcknowledgeNoteInput));
            OnPropertyChanged(nameof(ShowAcknowledgeAction));
            OnPropertyChanged(nameof(ShowUnacknowledgeAction));
            OnPropertyChanged(nameof(IsUnacknowledgePrimary));
            RaiseCommandStates();

            // The alert may have moved on since the faults were fetched.
            ReloadDetail(force: false);
        }
    }

    private void SyncAlerts(IReadOnlyList<AlertGroup> groups, bool live)
    {
        var context = CreateDisplayContext();
        var incoming = groups.Select(g => g.Key).ToHashSet();
        var visibilityChanged = false;
        var changedState = new List<AlertItemViewModel>();

        // One Reset for the lot (#70, #832), so the list changes once. The
        // view raises a Reset for each change anyway, and the grid keeps its
        // selection and scroll position across one.
        using (Alerts.BeginBatch())
        {
            // Drop anything the server no longer reports.
            for (var i = Alerts.Count - 1; i >= 0; i--)
            {
                if (!incoming.Contains(Alerts[i].Key))
                {
                    _index.Remove(Alerts[i].Key);
                    _lingering.Remove(Alerts[i]);
                    Alerts.RemoveAt(i);
                }
            }

            // Align the collection with the server's ordering, updating in place so
            // the selection and scroll position survive a refresh.
            for (var target = 0; target < groups.Count; target++)
            {
                var group = groups[target];

                if (_index.TryGetValue(group.Key, out var existing))
                {
                    // The view only filters an item when it's added, so an alert
                    // updated in place - e.g. now acknowledged, with acknowledged
                    // alerts hidden - would otherwise stay showing until a filter
                    // is next changed.
                    var wasShown = FilterAlert(existing);
                    if (UpdateAlert(existing, group, context, live))
                    {
                        changedState.Add(existing);
                    }

                    visibilityChanged |= FilterAlert(existing) != wasShown;

                    var currentIndex = Alerts.IndexOf(existing, target);
                    if (currentIndex >= 0 && currentIndex != target && target < Alerts.Count)
                    {
                        Alerts.Move(currentIndex, target);
                    }
                }
                else
                {
                    var item = new AlertItemViewModel(group, context);
                    _index[group.Key] = item;
                    Alerts.Insert(Math.Min(target, Alerts.Count), item);
                }
            }
        }

        // Only when something's shown/hidden state actually changed - a
        // refresh on every poll would disturb the grid for nothing.
        if (visibilityChanged)
        {
            AlertsView.Refresh();
        }

        RaiseCountsChanged();
        RebuildGroupFilter();
        RebuildRuleGroups();

        if (live)
        {
            AnnounceStates(changedState);
        }
    }

    // ------------------------------------------------------- triggering faults

    private AlertDisplayContext CreateDisplayContext()
        => AlertDisplayContext.Create(_settings.Current, _session.Connection, _devices);

    /// <summary>Re-renders every row after a display setting changed.</summary>
    private void ReapplyDisplayContext()
    {
        var context = CreateDisplayContext();

        foreach (var alert in Alerts)
        {
            alert.ApplyContext(context);
        }
    }

    /// <summary>
    /// Fetches the rows the rule matched for the selected alert. LibreNMS keeps
    /// these on the alert log rather than the alert itself, so it is a separate
    /// request and is only made for the alert the user is actually looking at.
    /// </summary>
    private void ReloadDetail(bool force)
    {
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = null;

        ReloadDetailCommand.RaiseCanExecuteChanged();

        if (SelectedAlert is not { } item)
        {
            return;
        }

        if (!_session.IsConnected)
        {
            return;
        }

        var loadFaults = _settings.Current.LoadAlertFaults && (force || item.NeedsDetail);
        var loadHistory = force || item.NeedsHistory;
        if (!loadFaults && !loadHistory)
        {
            return;
        }

        _detailCts = new CancellationTokenSource();
        _ = LoadDetailThenHistoryAsync(item, loadFaults, loadHistory, _detailCts.Token);
    }

    /// <summary>The faults first, then (#270) the history - a slow alert log never holds up the details.</summary>
    private async Task LoadDetailThenHistoryAsync(AlertItemViewModel item, bool loadFaults, bool loadHistory, CancellationToken cancellationToken)
    {
        if (loadFaults)
        {
            await LoadDetailAsync(item, cancellationToken).ConfigureAwait(true);
        }

        if (loadHistory && !cancellationToken.IsCancellationRequested)
        {
            await LoadHistoryAsync(item, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>How often this rule has fired on this device in the last 30 days (#270), from the device's alert log.</summary>
    private async Task LoadHistoryAsync(AlertItemViewModel item, CancellationToken cancellationToken)
    {
        try
        {
            // The alert log filters by device but not by rule, so take a deep
            // window: a busy device can log a lot in 30 days.
            const int depth = 500;
            var entries = await _client.Logs.ListAlertLogAsync(item.DeviceId, limit: depth, cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var summary = AlertHistory.Summarise(
                entries,
                item.RuleId,
                item.DeviceId,
                DateTime.Now,
                _settings.Current.ServerTimestampsAreUtc,
                truncated: entries.Count >= depth);
            item.SetHistory(summary.Describe(DateTime.Now));
        }
        catch (OperationCanceledException)
        {
            // Another alert was selected.
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not load the alert history for alert {AlertId}", item.Id);
            item.SetHistory("Earlier alerts couldn't be loaded");
        }
    }

    private async Task LoadDetailAsync(AlertItemViewModel item, CancellationToken cancellationToken)
    {
        item.BeginLoadingDetail();

        try
        {
            // The rule tells us which columns matter; the alert log tells us
            // what their values were. Both are needed to make sense of a fault.
            var conditionFields = await _rules
                .GetConditionFieldsAsync(item.RuleId, cancellationToken)
                .ConfigureAwait(true);

            // LibreNMS 26.10 keeps each fault's own details on it (DashyNMS/core#7);
            // a group shows every fault's. Only a legacy alert needs the log.
            var own = item.Group.Faults
                .Select(f => AlertFaultDetails.Current(f, conditionFields))
                .OfType<AlertDetail>()
                .ToList();

            AlertDetail detail;
            if (own.Count > 0)
            {
                detail = new AlertDetail(
                    own.SelectMany(d => d.Faults).ToList(),
                    Array.Empty<AlertFault>(),
                    Array.Empty<AlertFault>(),
                    own[0].RecordedAt,
                    own[0].RuleConditionKnown);
            }
            else
            {
                var entry = await _client.Logs
                    .GetLatestForAlertAsync(item.Model, cancellationToken: cancellationToken)
                    .ConfigureAwait(true);
                detail = AlertFaultParser.Parse(entry, conditionFields);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            item.SetDetail(detail);
        }
        catch (OperationCanceledException)
        {
            // The user selected a different alert; nothing to report.
        }
        catch (LibreNmsApiException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not load faults for alert {AlertId}", item.Id);
                item.SetDetailFailed(ex.ToUserMessage());
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not load faults for alert {AlertId}", item.Id);
                item.SetDetailFailed(ex.Message);
            }
        }
    }

    // --------------------------------------------------------------- commands

    private Task AcknowledgeSelectedAsync()
    {
        var note = string.IsNullOrWhiteSpace(AcknowledgeNote) ? "Acknowledged from DashyNMS" : AcknowledgeNote.Trim();
        return RunBulkAsync(
            "Acknowledge failed",
            item => Actions.AcknowledgeGroupAsync(item.Key, note, untilClear: true),
            AlertChangeKind.Acknowledged,
            onAllSucceeded: () => AcknowledgeNote = string.Empty);
    }

    /// <summary>Acknowledges one fault of an expanded group - sent only when LibreNMS will touch that fault alone (DashyNMS/core#6).</summary>
    public AsyncRelayCommand AcknowledgeFaultCommand => _acknowledgeFaultCommand ??= new AsyncRelayCommand(
        p => ActOnFaultAsync(p, acknowledge: true),
        p => p is AlertFaultRowViewModel { IsAcknowledged: false } && _isConnected && !_isBulkUpdating);

    private AsyncRelayCommand? _acknowledgeFaultCommand;

    /// <summary>Returns one acknowledged fault of an expanded group to active, on the same terms.</summary>
    public AsyncRelayCommand UnacknowledgeFaultCommand => _unacknowledgeFaultCommand ??= new AsyncRelayCommand(
        p => ActOnFaultAsync(p, acknowledge: false),
        p => p is AlertFaultRowViewModel { IsAcknowledged: true } && _isConnected && !_isBulkUpdating);

    private AsyncRelayCommand? _unacknowledgeFaultCommand;

    private async Task ActOnFaultAsync(object? parameter, bool acknowledge)
    {
        if (parameter is not AlertFaultRowViewModel row || !_session.IsConnected)
        {
            return;
        }

        HideActionToast();
        var item = RowFor(row.Identity);
        if (item is not null)
        {
            item.IsUpdating = true;
        }

        var none = Array.Empty<(AlertItemViewModel, AlertActionResult)>();
        try
        {
            var result = acknowledge
                ? await Actions.AcknowledgeFaultAsync(row.Fault, string.IsNullOrWhiteSpace(AcknowledgeNote) ? "Acknowledged from DashyNMS" : AcknowledgeNote.Trim()).ConfigureAwait(true)
                : await Actions.UnacknowledgeFaultAsync(row.Fault, "Unacknowledged from DashyNMS").ConfigureAwait(true);
            RecordSelfActions(result);
            if (item is not null)
            {
                ApplyAccepted(new[] { (item, result) });
            }

            if (result.RefusedScope is { } scope)
            {
                // LibreNMS would act on more than this fault, or that can't be ruled out: nothing was sent.
                ShowActionToast($"{scope.Explanation} Use {(acknowledge ? "Acknowledge" : "Return to active")} for the whole group.", isError: true, none);
                return;
            }

            var undo = acknowledge && result.CanUndo && item is not null ? new[] { (item, result) } : none;
            ShowActionToast($"{result.Summary} · {row.DisplayName}", isError: !result.Succeeded, undo);
            StatusMessage = result.Summary + ".";
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not change fault {Fault}", row.Identity);
            ShowActionToast($"{(acknowledge ? "Acknowledge failed" : "Could not unacknowledge")}: {ex.ToUserMessage()}", isError: true, none);
        }
        finally
        {
            if (item is not null)
            {
                item.IsUpdating = false;
            }

            RequestRefresh();
        }
    }

    private Task UnacknowledgeSelectedAsync()
        => RunBulkAsync(
            "Could not unacknowledge",
            item => Actions.UnacknowledgeGroupAsync(item.Key, "Unacknowledged from DashyNMS"),
            AlertChangeKind.Unacknowledged);

    /// <summary>
    /// Applies <paramref name="action"/> to every selected row concurrently.
    /// One failing does not stop the others; failures are reported together
    /// once everything has finished.
    /// </summary>
    private async Task RunBulkAsync(
        string failureTitle,
        Func<AlertItemViewModel, Task<AlertActionResult>> action,
        AlertChangeKind kind,
        Action? onAllSucceeded = null)
    {
        if (!_session.IsConnected || SelectedAlerts.Count == 0)
        {
            return;
        }

        // Snapshot: RequestRefresh() at the end can reshuffle the live
        // collection, and the grid selection itself may change underneath us.
        var items = SelectedAlerts.ToList();

        if (items.Count > Confirmations.BulkThreshold && !_settings.Current.SuppressBulkAlertActionConfirmation)
        {
            var (title, message, confirmLabel) = BulkConfirmText(kind, items.Count);
            var (confirmed, dontAskAgain) = _windows.ConfirmWithOptOut(title, message, confirmLabel);

            if (dontAskAgain)
            {
                _settings.Current.SuppressBulkAlertActionConfirmation = true;
                _settings.Save();
            }

            if (!confirmed)
            {
                return;
            }
        }

        await RunAlertActionAsync(items, failureTitle, action, kind, onAllSucceeded).ConfigureAwait(true);
    }

    /// <summary>
    /// Runs <paramref name="action"/> on <paramref name="items"/> together: the
    /// button says what's happening and the rows dim while it runs, then a
    /// toast says what LibreNMS actually did (DashyNMS/core#6) - with Undo for
    /// what an acknowledgement verifiably changed.
    /// </summary>
    private async Task RunAlertActionAsync(
        IReadOnlyList<AlertItemViewModel> items,
        string failureTitle,
        Func<AlertItemViewModel, Task<AlertActionResult>> action,
        AlertChangeKind kind,
        Action? onAllSucceeded = null)
    {
        HideActionToast();
        _bulkKind = kind;
        OnPropertyChanged(nameof(AcknowledgeButtonLabel));
        OnPropertyChanged(nameof(UnacknowledgeButtonLabel));

        // On LibreNMS 26.10 one alert or device can be off limits while the rest
        // aren't (DashyNMS/core#9): skip those, rather than the whole action.
        var refused = items.Where(i => _client.Permissions.IsAcknowledgeRefused(i.Identity)).ToList();
        var allowed = items.Except(refused).ToList();

        _isBulkUpdating = true;
        foreach (var item in allowed)
        {
            item.IsUpdating = true;
        }

        OnPropertyChanged(nameof(CanAcknowledge));
        OnPropertyChanged(nameof(CanUnacknowledge));
        RaiseCommandStates();

        var results = new List<(AlertItemViewModel Item, AlertActionResult Result)>();
        var failures = new List<(AlertItemViewModel Item, string Message)>();

        await Task.WhenAll(allowed.Select(async item =>
        {
            try
            {
                var result = await action(item).ConfigureAwait(true);
                RecordSelfActions(result);
                lock (results)
                {
                    results.Add((item, result));
                    if (!result.Succeeded)
                    {
                        failures.Add((item, result.Summary));
                    }
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Alert action failed for {Group}", item.Key);
                lock (results)
                {
                    failures.Add((item, ex.ToUserMessage()));
                }
            }
        })).ConfigureAwait(true);

        ApplyAccepted(results);
        foreach (var item in allowed)
        {
            item.IsUpdating = false;
        }

        _isBulkUpdating = false;
        _bulkKind = null;
        OnPropertyChanged(nameof(AcknowledgeButtonLabel));
        OnPropertyChanged(nameof(UnacknowledgeButtonLabel));
        RaiseSelectionActionsChanged();

        var verb = kind == AlertChangeKind.Acknowledged ? "Acknowledged" : "Returned to active";
        var undo = kind == AlertChangeKind.Acknowledged
            ? results.Where(r => r.Result.CanUndo).ToList()
            : new List<(AlertItemViewModel Item, AlertActionResult Result)>();
        var faultsChanged = results.Sum(r => r.Result.Changed.Count);
        _logger.LogInformation("{Verb}: {Groups} group(s), {Faults} fault(s) changed, {Failed} failed, {Refused} not allowed", verb, results.Count, faultsChanged, failures.Count, refused.Count);

        if (refused.Count > 0)
        {
            var reason = ApiPermissions.Describe(ApiPermission.AcknowledgeAlerts);
            StatusMessage = $"{refused.Count} of {items.Count} not allowed for this account.";
            ShowActionToast(
                refused.Count == items.Count ? reason : $"{verb} {items.Count - refused.Count - failures.Count} of {items.Count}. {refused.Count} not allowed: {reason}",
                isError: true,
                undo);
        }
        else if (failures.Count == 0)
        {
            var text = items.Count == 1
                ? (items[0].IsGroup ? $"{results[0].Result.Summary} · {Describe(items)}" : $"{verb} {Describe(items)}")
                : faultsChanged > items.Count ? $"{verb} {items.Count} alerts ({faultsChanged} faults)" : $"{verb} {items.Count} alerts";
            StatusMessage = text + ".";
            ShowActionToast(text, isError: false, undo);
            onAllSucceeded?.Invoke();
        }
        else if (failures.Count == items.Count)
        {
            StatusMessage = "Last action failed.";
            ShowActionToast($"{failureTitle}: {failures[0].Message}", isError: true, undo);
        }
        else
        {
            StatusMessage = $"{verb} {items.Count - failures.Count} of {items.Count} alerts; {failures.Count} failed.";
            ShowActionToast(
                $"{verb} {items.Count - failures.Count} of {items.Count}. {failures[0].Item.DeviceName} · {failures[0].Item.RuleName}: {failures[0].Message}",
                isError: true,
                undo);
        }

        RequestRefresh();
    }
    /// <summary>Confirmation dialog text for a bulk action above <see cref="Confirmations.BulkThreshold"/>, phrased per action rather than sharing one generic verb.</summary>
    private static (string Title, string Message, string ConfirmLabel) BulkConfirmText(AlertChangeKind kind, int count) => kind switch
    {
        AlertChangeKind.Acknowledged => ("Acknowledge alerts", $"Acknowledge all {count} selected alerts?", "Acknowledge"),
        AlertChangeKind.Unacknowledged => ("Return alerts to active", $"Return all {count} selected alerts to active?", "Return to active"),
        _ => ("Confirm", $"Apply this to all {count} selected alerts?", "Apply"),
    };

    private void OpenSelectedDevice()
    {
        if (SelectedAlert is { } alert)
        {
            _windows.ShowDeviceDetail(alert.DeviceId);
        }
    }

    /// <summary>
    /// Opens the rule's procedure/runbook URL (issue #141). The URL is
    /// whatever someone typed into the rule on the server, so it's treated as
    /// untrusted: only http/https ever reaches the shell - a file:, UNC or
    /// other-scheme "procedure" is ignored rather than launched.
    /// </summary>
    private void OpenProcedure(object? parameter)
    {
        var alert = parameter as AlertItemViewModel ?? SelectedAlert;

        if (alert?.ProcedureUrl is { } raw
            && Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
        {
            _windows.OpenUrl(url);
        }
        else if (alert?.HasProcedure == true)
        {
            _windows.ShowInformation(
                "Can't open procedure",
                $"This rule's procedure isn't a web link, so it won't be opened:\n\n{alert.ProcedureUrl}");
        }
    }

    /// <summary>
    /// Clicking Maps itself opens the Default map from Settings - Network,
    /// Geographical, or a specific custom map ("custom:{id}"). Anything
    /// unrecognised, including a custom map that's since been deleted,
    /// falls back to Network.
    /// </summary>
    private void SelectDefaultMap()
    {
        var setting = _settings.Current.DefaultMap;

        if (setting.StartsWith(AppSettings.DefaultMapCustomPrefix, StringComparison.Ordinal)
            && _customMaps.Maps.Any(m => m.Id == setting[AppSettings.DefaultMapCustomPrefix.Length..]))
        {
            SelectedTab = MainTab.MapsCustom;
            _customMaps.OpenMap(setting[AppSettings.DefaultMapCustomPrefix.Length..]);
            return;
        }

        SelectedTab = setting switch
        {
            AppSettings.DefaultMapGeographical => MainTab.MapsGeographical,
            AppSettings.DefaultMapDependencies when DependencyMap is not null => MainTab.MapsDependencies,
            _ => MainTab.MapsNetwork,
        };
    }

    private void RefreshCurrentTab()
    {
        switch (SelectedTab)
        {
            case MainTab.Devices:
                if (_deviceList.RefreshCommand.CanExecute(null))
                {
                    _deviceList.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Health:
                if (_health.RefreshCommand.CanExecute(null))
                {
                    _health.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Alerts:
                RequestRefresh();
                break;

            case MainTab.Dashboard:
                if (_dashboard.RefreshCommand.CanExecute(null))
                {
                    _dashboard.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Groups:
                if (_groups.RefreshCommand.CanExecute(null))
                {
                    _groups.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Locations:
                if (_locations.RefreshCommand.CanExecute(null))
                {
                    _locations.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Ports:
                if (Ports?.RefreshCommand.CanExecute(null) == true)
                {
                    Ports.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.PortGroups:
                if (PortGroups?.RefreshCommand.CanExecute(null) == true)
                {
                    PortGroups.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs:
                if (Routing?.For(SelectedTab) is { } routing && routing.RefreshCommand.CanExecute(null))
                {
                    routing.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Wireless:
                if (Wireless?.RefreshCommand.CanExecute(null) == true)
                {
                    Wireless.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Backups:
                if (Backups?.RefreshCommand.CanExecute(null) == true)
                {
                    Backups.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Dependencies:
                if (Dependencies?.RefreshCommand.CanExecute(null) == true)
                {
                    Dependencies.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Vulnerabilities:
                if (Vulnerabilities?.RefreshCommand.CanExecute(null) == true)
                {
                    Vulnerabilities.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.ServerPollerStatus:
                if (PollerStatus?.RefreshCommand.CanExecute(null) == true)
                {
                    PollerStatus.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.ServerPollerPerformance:
                if (PollerPerformance?.RefreshCommand.CanExecute(null) == true)
                {
                    PollerPerformance.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Neighbours:
                if (_neighbours.RefreshCommand.CanExecute(null))
                {
                    _neighbours.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Rules:
                if (_rulesTab.RefreshCommand.CanExecute(null))
                {
                    _rulesTab.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.Templates:
                if (_templates.RefreshCommand.CanExecute(null))
                {
                    _templates.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.MapsNetwork:
                if (_networkMap.RefreshCommand.CanExecute(null))
                {
                    _networkMap.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.MapsGeographical:
                if (_geoMap.RefreshCommand.CanExecute(null))
                {
                    _geoMap.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.MapsDependencies:
                if (DependencyMap?.RefreshCommand.CanExecute(null) == true)
                {
                    DependencyMap.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.MapsCustom:
                _ = _customMaps.RefreshAsync();
                break;

            case MainTab.LogsGraylog:
            case MainTab.LogsEvents:
            case MainTab.LogsAlerts:
                if (_logs.RefreshCommand.CanExecute(null))
                {
                    _logs.RefreshCommand.Execute(null);
                }

                break;

            case MainTab.NetworkSearch:
                NetworkSearch?.Refresh();
                break;

            default:
                break;
        }
    }

    private void ClearCurrentTabFilters()
    {
        switch (SelectedTab)
        {
            case MainTab.Devices:
                _deviceList.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Health:
                _health.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Alerts:
                ClearFilters();
                break;

            case MainTab.Groups:
                _groups.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Locations:
                _locations.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Ports:
                Ports?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.PortGroups:
                PortGroups?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.RoutingBgp or MainTab.RoutingOspf or MainTab.RoutingVrfs:
                Routing?.For(SelectedTab)?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Wireless:
                Wireless?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Backups:
                Backups?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Dependencies:
                Dependencies?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Vulnerabilities:
                Vulnerabilities?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.ServerPollerPerformance:
                PollerPerformance?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Neighbours:
                _neighbours.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Rules:
                _rulesTab.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Templates:
                _templates.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.MapsNetwork:
                _networkMap.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.MapsDependencies:
                DependencyMap?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.MapsGeographical:
                _geoMap.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.LogsGraylog:
            case MainTab.LogsEvents:
            case MainTab.LogsAlerts:
                _logs.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.NetworkSearch:
                NetworkSearch?.ClearFiltersCommand.Execute(null);
                break;

            case MainTab.Help:
                Help?.ClearSearchCommand.Execute(null);
                break;

            case MainTab.Dashboard:
            default:
                break;
        }
    }

    private void ClearFilters()
    {
        _suppressFilterPersistence = true;

        ShowCritical = true;
        ShowWarning = true;
        ShowUnknownSeverity = true;
        ShowAcknowledged = true;
        SearchText = string.Empty;
        FilterRule = null;
        SetDeviceFilter(null, null);
        GroupFilter.SetAllChecked(true, notify: false);

        _suppressFilterPersistence = false;
        OnFilterChanged();
    }

    private static readonly string[] AlertCsvHeaders = { "Severity", "Device", "Alert", "State", "Age", "Note" };

    private string BuildAlertsCsv() => CsvWriter.ToCsv(
        AlertCsvHeaders,
        AlertsView.Cast<AlertItemViewModel>().Select(a => (IReadOnlyList<string>)new[]
        {
            a.SeverityText, a.DeviceName, a.RuleName, a.StateText, a.AgeText, a.Note ?? string.Empty,
        }));

    private void CopyAlertsCsv()
    {
        UiPlatform.Clipboard.SetText(BuildAlertsCsv());
    }

    private void ExportAlertsCsv()
    {
        var dialogPath = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(Filter: "CSV files (*.csv)|*.csv", FileName: $"alerts-{DateTime.Now:yyyy-MM-dd-HHmmss}.csv"));

        if (dialogPath is not null)
        {
            File.WriteAllText(dialogPath, BuildAlertsCsv());
        }
    }

    /// <summary>
    /// Shift-click on a severity badge: show only that severity, hiding the
    /// other. Leaves <see cref="ShowUnknownSeverity"/> alone - it has no
    /// badge of its own and stays permanently on.
    /// </summary>
    public void IsolateSeverity(AlertSeverity severity)
    {
        _showCritical = severity == AlertSeverity.Critical;
        _showWarning = severity == AlertSeverity.Warning;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnFilterChanged();
    }

    private void OpenSettings() => OpenSettingsAt(null);

    /// <summary>Settings, opened on <paramref name="section"/> (or where it was) - and everything that needs refreshing once it closes.</summary>
    public void OpenSettingsAt(SettingsSection? section)
    {
        if (!_windows.ShowSettingsDialog(section))
        {
            return;
        }

        RefreshAfterSettingsChange();
    }

    /// <summary>Refreshes display choices after Settings saves, including Apply.</summary>
    public void RefreshAfterSettingsChange()
    {
        // The device name style may have changed, and the device list is what
        // backs it, so pull both through before refreshing.
        _devices.Invalidate();
        ReapplyDisplayContext();
        ReloadDetail(force: true);
        RequestRefresh();
    }

    /// <summary>Running on the demo's example network (see DemoMode) - the title bar says so.</summary>
    public bool IsDemo => _demo.IsActive && !_demo.IsRenderingScreenshots;

    private void SignOut()
    {
        if (_demo.IsActive)
        {
            if (_windows.Confirm(
                    "Leave the demo",
                    "DashyNMS restarts, ready for you to sign in to your own LibreNMS. Nothing from the demo is kept.",
                    "Leave the demo"))
            {
                SignedOut?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        // In plain words what goes (#231) - signing out is a fresh start.
        if (!_windows.Confirm(
                "Sign out",
                "Signing out removes everything DashyNMS has saved on this computer: your sign-in, settings, dashboards, maps, and Graylog and Unimus connections. " + Confirmations.CannotBeUndone
                + Environment.NewLine + Environment.NewLine
                + "DashyNMS then restarts, ready for you to sign in again.",
                "Sign out",
                destructive: true))
        {
            return;
        }

        _session.SignOut(forgetToken: true);

        // Nothing from the server may stay browsable (#231): the app starts
        // again from scratch, straight to sign-in - every tab, cache, monitor
        // and Device Details window goes with the old process.
        SignedOut?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised once the session and stored token are gone - the app restarts to the sign-in window (#231).</summary>
    public event EventHandler? SignedOut;

    // ---------------------------------------------------------------- helpers

    private bool FilterAlert(object item)
    {
        if (item is not AlertItemViewModel alert)
        {
            return false;
        }

        if (_lingering.Contains(alert))
        {
            return true;
        }

        var severityAllowed = alert.Severity switch
        {
            AlertSeverity.Critical => ShowCritical,
            AlertSeverity.Warning => ShowWarning,
            // Ok and Unknown severities have no chip of their own - both are
            // rare enough that they always show, gated only by this one
            // hidden flag (which is always true) rather than a dedicated one each.
            _ => ShowUnknownSeverity,
        };

        if (!severityAllowed)
        {
            return false;
        }

        var stateAllowed = alert.State switch
        {
            AlertState.Acknowledged => ShowAcknowledged,
            // Recovered alerts are never shown in the quick filter; Active has
            // no chip of its own since it is always the baseline.
            AlertState.Recovered => false,
            _ => true,
        };

        if (!stateAllowed)
        {
            return false;
        }

        if (_filterRule is not null && alert.RuleId != _filterRule.Id)
        {
            return false;
        }

        if (_filterDeviceId is { } deviceId && alert.DeviceId != deviceId)
        {
            return false;
        }

        if (!GroupFilter.AllowsAny(GroupsOrNone(alert.DeviceId)))
        {
            return false;
        }

        var term = SearchText;
        return string.IsNullOrWhiteSpace(term) || alert.Matches(term.Trim());
    }

    private void OnFilterChanged()
    {
        // The person's own doing, so nothing is animated and nothing is held back.
        AlertMotion.Interrupt();
        RuleGroupMotion.Interrupt();
        _lingering.Clear();
        AlertsView.Refresh();

        // Prune selections that are no longer visible after a filter or search
        // change so bulk Acknowledge can never silently act on hidden alerts (#671).
        if (_selectedAlerts.Count > 0)
        {
            var visible = new HashSet<AlertItemViewModel>(AlertsView.Cast<AlertItemViewModel>());
            var removed = _selectedAlerts.RemoveAll(a => !visible.Contains(a));
            if (removed > 0)
            {
                foreach (var alert in Alerts)
                {
                    if (!visible.Contains(alert) && alert.IsSelected)
                    {
                        alert.IsSelected = false;
                    }
                }

                if (_selectedAlert is not null && !visible.Contains(_selectedAlert))
                {
                    SelectedAlert = _selectedAlerts.FirstOrDefault();
                }

                RaiseSelectionChanged();
                SelectionSyncRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        RebuildRuleGroups();
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(StatusBarSummaryText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsGroupFilterActive));
        OnPropertyChanged(nameof(ActiveGroupFilterCount));
        OnPropertyChanged(nameof(AlertFiltersButtonName));
        OnPropertyChanged(nameof(SelectAllState));
        ToggleSelectAllVisibleCommand.RaiseCanExecuteChanged();
        LoadState.UpdateVisibleCount(VisibleCount);

        if (!_suppressFilterPersistence)
        {
            SaveFilterToSettings();
        }
    }

    private void LoadFilterFromSettings()
    {
        var filter = _settings.Current.Filter;

        _suppressFilterPersistence = true;

        _showCritical = filter.ShowCritical;
        _showWarning = filter.ShowWarning;
        _showUnknownSeverity = filter.ShowUnknownSeverity;
        _showAcknowledged = filter.ShowAcknowledged;
        _searchText = filter.SearchText ?? string.Empty;

        _suppressFilterPersistence = false;
    }

    private void SaveFilterToSettings()
    {
        var filter = _settings.Current.Filter;

        filter.ShowCritical = ShowCritical;
        filter.ShowWarning = ShowWarning;
        filter.ShowUnknownSeverity = ShowUnknownSeverity;
        filter.ShowAcknowledged = ShowAcknowledged;
        filter.SearchText = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText;

        _settings.Save();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
        => _dispatcher.InvokeAsync(UpdateConnectionState);

    private void UpdateConnectionState()
    {
        IsConnected = _session.IsConnected;

        if (!IsConnected)
        {
            _screenLoad.Complete(MetricOutcome.Cancelled);
            _dashboard.OnHidden();
            _health.OnHidden();
            StatusMessage = "Not connected.";
        }
    }

    private void RefreshAges()
    {
        foreach (var alert in Alerts)
        {
            alert.RefreshAge();
        }
    }

    private void RaiseAlertBadgeChanged()
    {
        OnPropertyChanged(nameof(AlertBadgeCount));
        OnPropertyChanged(nameof(AlertBadgeIsCritical));
        OnPropertyChanged(nameof(AlertBadgeText));
        OnPropertyChanged(nameof(ShowAlertBadge));
        OnPropertyChanged(nameof(AlertBadgeToolTip));
        OnPropertyChanged(nameof(AlertsNavAccessibleName));
    }

    private void RaiseCountsChanged()
    {
        RaiseAlertBadgeChanged();
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(AcknowledgedCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(AlertsSummaryText));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(StatusBarSummaryText));
        OnPropertyChanged(nameof(SelectAllState));
        ToggleSelectAllVisibleCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        AcknowledgeCommand.RaiseCanExecuteChanged();
        UnacknowledgeCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
        ToggleSelectAllVisibleCommand.RaiseCanExecuteChanged();
        AcknowledgeFaultCommand.RaiseCanExecuteChanged();
        UnacknowledgeFaultCommand.RaiseCanExecuteChanged();
        OpenDeviceCommand.RaiseCanExecuteChanged();
        OpenProcedureCommand.RaiseCanExecuteChanged();
        FilterBySelectedRuleCommand.RaiseCanExecuteChanged();
        FilterBySelectedDeviceCommand.RaiseCanExecuteChanged();
        SignOutCommand.RaiseCanExecuteChanged();
        foreach (var group in AlertRuleGroups)
        {
            group.RefreshState();
        }
    }

    public void Dispose()
    {
        _screenLoad.Complete(MetricOutcome.Cancelled);
        _ageTimer.Stop();
        _lingerTimer?.Stop();
        _refreshCountdown.Dispose();
        _monitor.Polled -= OnPolled;
        _monitor.PollStarted -= OnPollStarted;
        _session.StateChanged -= OnSessionStateChanged;
        _client.Failover.Changed -= OnFailoverChanged;
        _updates.ReadyUpdateChanged -= OnReadyUpdateChanged;
        _graylog.ConfigurationChanged -= OnGraylogConfigurationChanged;
        _settings.Changed -= OnBadgeSettingChanged;
        _groupMembership.Changed -= OnGroupMembershipChanged;
        GroupFilter.PropertyChanged -= OnGroupFilterPropertyChanged;
        _dashboard.PropertyChanged -= OnChildStatusPropertyChanged;
        _deviceList.PropertyChanged -= OnChildStatusPropertyChanged;
        _health.PropertyChanged -= OnChildStatusPropertyChanged;
        _networkMap.PropertyChanged -= OnChildStatusPropertyChanged;
        if (PollerStatus is not null)
        {
            PollerStatus.PropertyChanged -= OnChildStatusPropertyChanged;
            PollerStatus.ShowOverdueRequested -= OnShowOverdueRequested;
        }

        if (PollerPerformance is not null)
        {
            PollerPerformance.PropertyChanged -= OnChildStatusPropertyChanged;
        }

        if (Ports is not null)
        {
            Ports.PropertyChanged -= OnChildStatusPropertyChanged;
        }

        if (PortGroups is not null)
        {
            PortGroups.PropertyChanged -= OnChildStatusPropertyChanged;
        }

        if (Wireless is not null)
        {
            Wireless.PropertyChanged -= OnChildStatusPropertyChanged;
        }

        if (Routing is not null)
        {
            Routing.Bgp.PropertyChanged -= OnChildStatusPropertyChanged;
            Routing.Ospf.PropertyChanged -= OnChildStatusPropertyChanged;
            Routing.Vrfs.PropertyChanged -= OnChildStatusPropertyChanged;
            Routing.Presence.Changed -= OnRoutingPresenceChanged;
        }

        if (Backups is not null)
        {
            Backups.PropertyChanged -= OnChildStatusPropertyChanged;
        }

        if (_backupSource is not null)
        {
            _backupSource.ConfigurationChanged -= OnBackupSourceChanged;
        }

        if (Dependencies is not null)
        {
            Dependencies.PropertyChanged -= OnChildStatusPropertyChanged;
            Dependencies.ShowOnMapRequested -= OnShowOnDependencyMapRequested;
        }

        if (DependencyMap is not null)
        {
            DependencyMap.PropertyChanged -= OnChildStatusPropertyChanged;
            DependencyMap.ManageRequested -= OnManageDependenciesRequested;
        }

        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = null;
    }
}
