using System.Diagnostics;
using DesktopNMS.Diagnostics;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// View model behind a single device's detail window (see <see cref="Views.DeviceView"/>),
/// opened from the Devices tab instead of jumping straight to the LibreNMS
/// website. Device and sensor data both come from the already-running shared
/// <see cref="DeviceMonitor"/>/<see cref="SensorMonitor"/> - this window never
/// starts its own poll of either - and are simply filtered down to this one
/// device id. Alert history (<c>/api/v0/logs/alertlog</c>) is genuinely
/// per-device already, so it is fetched once when the window opens.
/// </summary>
public sealed class DeviceDetailViewModel : ObservableObject, IChecksFields, IDisposable
{
    private readonly ScreenLoadTiming _screenLoad;

    private readonly int _deviceId;
    private readonly DeviceMonitor _deviceMonitor;
    private readonly SensorMonitor _sensorMonitor;
    private readonly AlertMonitor _alertMonitor;
    private readonly ILibreNmsClient _client;
    private readonly IAlertRuleCache _ruleFields;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly IUnimusApi _unimus;
    private readonly IUnimusDeviceResolver _unimusResolver;
    private readonly IDeviceCache _deviceCache;
    private readonly IFleetLinks _fleetLinks;
    private readonly ILogger<DeviceDetailViewModel> _logger;
    private readonly IUiDispatcher _dispatcher;
    private readonly Dictionary<int, SensorItemViewModel> _sensorIndex = new();
    private readonly HashSet<int> _loadedEventLogIds = new();
    private int? _unimusDeviceId;

    /// <summary>
    /// Cancelled (and disposed) in <see cref="Dispose"/> - closing this
    /// device's window stops every in-flight section load (Ports/VLANs/FDB/
    /// ARP/Resources/Availability/Device groups/Event log/Alert history/
    /// Poller groups/Known OS list) instead of letting them run to
    /// completion and update a view model nothing is bound to anymore.
    /// </summary>
    private readonly CancellationTokenSource _loadCts = new();

    /// <summary>
    /// Port id -&gt; display name, populated whenever <see cref="Ports"/>
    /// loads. The FDB/ARP tabs read this directly (not a copy) at display
    /// time to show a friendly port name instead of a bare id - if either
    /// loads before Ports does (not rare in practice: Ports also fetches
    /// neighbours and IP addresses, so it is often the slower of the two),
    /// the affected rows show "Port {id}" until Ports finishes, at which
    /// point LoadPortsAsync calls RefreshPortName on each already-created
    /// row to correct it.
    /// </summary>
    private readonly Dictionary<int, string> _portNamesByPortId = new();

    private readonly PortDescriptionEdits _portEdits = new();

    /// <summary>
    /// How the FDB tab's rows read their VLAN, replaced whenever
    /// <see cref="LoadVlansAsync"/> loads. FdbItemViewModel holds this same
    /// object (not a copy), so rows built before the VLANs arrive pick the
    /// new resolver up - see LoadVlansAsync's remarks for why the VLANs are a
    /// device-filtered slice of a fleet-wide fetch rather than a per-device one.
    /// </summary>
    private readonly FdbVlanLookup _fdbVlans = new();

    private const int EventLogPageSize = 50;

    /// <summary>How far <see cref="ShowEventLogEntry"/> pages back for an entry before giving up.</summary>
    private const int MaxEventLogPagesToFind = 6;
    private const int MaxOutagesShown = 10;
    private const int AvailabilityTimelineDays = 30;

    /// <summary>Always present regardless of what (if anything) the server returns - see AddDeviceViewModel's own copy of this same idea.</summary>
    private static readonly PollerGroup DefaultPollerGroup = new() { Id = 0, GroupName = "Default (poller 0)" };

    private int _eventLogLimit = EventLogPageSize;

    private double? _availability1Day;
    private double? _availability7Day;
    private double? _availability30Day;
    private double? _availability1Year;

    private Device? _device;
    private bool _isUnderMaintenance;
    private bool _isBusy;
    private bool _isRediscovering;
    private bool _isDeleting;
    private string? _errorMessage;
    private string _editHostname = string.Empty;
    private string _editLocation = string.Empty;
    private string _editDisplayName = string.Empty;
    private string _editType = string.Empty;
    private string _editPurpose = string.Empty;
    private bool _editOverrideSysLocation;
    private string _editContact = string.Empty;
    private bool _editOverrideSysContact;
    private string _editNotes = string.Empty;
    private bool _editDisabled;
    private bool _editIgnore;
    private bool _editIgnoreStatus;
    private PollerGroup _selectedPollerGroup = DefaultPollerGroup;
    private bool _hasLoadedPollerGroupsOnce;

    // SNMP editing is opt-in (EditChangeSnmp) and never pre-filled from the
    // current device - see EditChangeSnmp's own remarks for why.
    private bool _editChangeSnmp;
    private bool _editIsPingOnly;
    private bool _editIsSnmpV2c = true;
    private bool _editIsSnmpV1;
    private bool _editIsSnmpV3;
    private string _editCommunity = string.Empty;
    private string _editAuthLevel = "authPriv";
    private string _editAuthName = string.Empty;
    private string _editAuthPass = string.Empty;
    private string _editAuthAlgo = "SHA";
    private string _editCryptoPass = string.Empty;
    private string _editCryptoAlgo = "AES";
    private string _editSnmpOs = "ping";
    private string _editSysNameOverride = string.Empty;
    private string _editHardwareOverride = string.Empty;
    private string _editPort = string.Empty;
    private string _editTransport = string.Empty;

    private bool _isSavingEdit;
    private string? _editErrorMessage;
    private string? _editSuccessMessage;
    private DeviceDetailSection _selectedSection = DeviceDetailSection.Overview;
    private string _eventLogSearchText = string.Empty;
    private string _fdbSearchText = string.Empty;
    private string _arpSearchText = string.Empty;
    private string _portSearchText = string.Empty;
    private string _vlanSearchText = string.Empty;

    // Each section here loads independently and asynchronously (see the
    // constructor's fire-and-forget Load*Async calls), so "Count == 0" alone
    // cannot tell a device that genuinely has none of something apart from
    // one whose fetch just has not landed yet. These flip once, the first
    // time that section's load actually completes (success or failure - a
    // failed fetch still means there is nothing confirmed to show), and back
    // every IsLoadingX/HasVisibleX property below.
    private bool _hasLoadedSensors;
    private bool _hasLoadedPorts;
    private bool _hasLoadedVlans;
    private bool _hasLoadedFdb;
    private bool _hasLoadedArp;
    private bool _hasLoadedResources;
    private bool _hasLoadedActiveAlerts;
    private bool _hasLoadedAlertHistory;
    private bool _hasLoadedEventLog;
    private int? _eventLogEntryToShow;
    private int? _alertLogEntryToShow;
    private (int BackupId, int? PreviousId)? _configBackupsToShow;
    private EventLogItemViewModel? _selectedEventLogEntry;
    private AlertLogItemViewModel? _selectedAlertLogEntry;

    // Starts false, not true: until the first page has actually loaded and
    // said so, there is nothing confirmed to load more of. Defaulting this to
    // true let a "load more" fired before that first page finished (e.g. a
    // ScrollChanged on the still-empty grid) race the initial load and see
    // every entry as a duplicate, which read as "pagination is broken" and
    // latched this false for good before the user ever got to scroll for real.
    private bool _hasMoreEventLog;
    private bool _isLoadingMoreEventLog;

    public DeviceDetailViewModel(
        int deviceId,
        DeviceMonitor deviceMonitor,
        SensorMonitor sensorMonitor,
        AlertMonitor alertMonitor,
        IDeviceCache deviceCache,
        ILibreNmsClient client,
        IAlertRuleCache ruleFields,
        ISessionService session,
        ISettingsStore settings,
        IWindowService windows,
        IUnimusApi unimus,
        IUnimusDeviceResolver unimusResolver,
        IGraylogApi graylog,
        IFleetLinks fleetLinks,
        ILogger<DeviceDetailViewModel> logger, IAppMetrics? metrics = null,
        DesktopNMS.Core.Services.IDeviceLogoCache? logos = null,
        IAdvisoryService? advisories = null, IDependencies? dependencies = null)
    {
        _screenLoad = new ScreenLoadTiming(metrics, MetricArea.DeviceDetails);
        _screenLoad.Begin(false);
        _deviceId = deviceId;
        _deviceMonitor = deviceMonitor;
        _sensorMonitor = sensorMonitor;
        _alertMonitor = alertMonitor;
        _client = client;
        _ruleFields = ruleFields;
        _session = session;
        _settings = settings;
        _windows = windows;
        _unimus = unimus;
        _unimusResolver = unimusResolver;
        _deviceCache = deviceCache;
        _fleetLinks = fleetLinks;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;
        _dependencies = dependencies;
        EditParentsCommand = new RelayCommand(() => _windows.ShowEditParentsDialog([_deviceId], ParentChangeKind.Set), () => CanShowDependencies);
        if (dependencies is not null)
        {
            DependencyCard = new DeviceDependenciesViewModel(deviceId, dependencies, OpenRelatedDevice);
            dependencies.Changed += OnDependenciesChanged;
            RefreshDependencies();
        }

        HeaderLogo = new DeviceLogoViewModel(logos, settings, _dispatcher);

        Sensors = new ObservableCollection<SensorItemViewModel>();
        SensorList = new DeviceSensorList(Sensors, settings);
        AlertHistory = new BatchObservableCollection<AlertLogItemViewModel>();
        AlertHistoryList = new AlertHistoryList(AlertHistory);
        ActiveAlerts = new BatchObservableCollection<ActiveAlertItemViewModel>();
        Ports = new BatchObservableCollection<PortItemViewModel>();
        Processors = new BatchObservableCollection<ProcessorItemViewModel>();
        Mempools = new BatchObservableCollection<MempoolItemViewModel>();
        Storage = new BatchObservableCollection<StorageItemViewModel>();
        Outages = new BatchObservableCollection<OutageItemViewModel>();
        AvailabilityTimeline = new BatchObservableCollection<OutageDayViewModel>();
        DeviceGroups = new BatchObservableCollection<DeviceGroupItemViewModel>();
        VlanEntries = new BatchObservableCollection<VlanItemViewModel>();
        FdbEntries = new BatchObservableCollection<FdbItemViewModel>();
        ArpEntries = new BatchObservableCollection<ArpItemViewModel>();
        EventLog = new BatchObservableCollection<EventLogItemViewModel>();
        ConfigBackups = new ObservableCollection<UnimusBackupItemViewModel>();
        PollerGroups = new ObservableCollection<PollerGroup> { DefaultPollerGroup };
        // What happened to the device, marked on its graphs (#753) - the window's own copy
        // of the device once it's loaded, for Graylog's and Unimus's matching.
        var graphEvents = new GraphEventsViewModel(() => _device ?? deviceCache.Get(deviceId) ?? new Device { DeviceId = deviceId }, client, graylog, unimus, settings, logger);
        graphEvents.OpenRequested += (_, e) => OpenGraphEvent(e);
        Graphs = new GraphsSectionViewModel(deviceId, client, settings, logger, graphEvents);
        PortGraphs = new PortGraphsPanelViewModel(client, settings, logger);
        PortGraphs.OpenRequested += (_, request) =>
        {
            // Opened from a window explored to under the table, it shows the same window (#749).
            if (PortGraphs.TimeRange.IsExplored)
            {
                Graphs.TimeRange.ShowWindow(PortGraphs.TimeRange.ToFixedRange());
            }

            ShowPortGraph(request.IfName, request.GraphType);
        };
        PortGraphs.EditDescriptionRequested += (_, portId) => EditPortDescription(portId);
        PortGraphs.AddToDashboardRequested += (_, request) => _windows.AddPortGraphToDashboard(request.DeviceId, request.IfName, request.GraphType, request.Title);
        // The cached device until this window's own copy loads, so opening
        // straight onto Graylog (from the dashboard widget, #304) can search at once.
        Graylog = GraylogMessagesViewModel.ForDevice(deviceId, () => _device ?? deviceCache.Get(deviceId), graylog, client, deviceCache, settings, windows, logger, _loadCts.Token);
        Graylog.PropertyChanged += OnGraylogPropertyChanged;
        Inventory = new InventorySectionViewModel(deviceId, client, logger, _loadCts.Token);
        Inventory.PropertyChanged += OnInventoryPropertyChanged;
        Transceivers = new TransceiversSectionViewModel(deviceId, client, logger, _loadCts.Token, ShowGraph, ShowPort,
            graphName => _listedSensorGraphs?.Contains(graphName) == true);
        Transceivers.PropertyChanged += OnInventoryPropertyChanged;
        Routing = new RoutingSectionViewModel(deviceId, client, logger, _loadCts.Token);
        Routing.PropertyChanged += OnRoutingPropertyChanged;
        Wireless = new WirelessSectionViewModel(deviceId, client, logger, _loadCts.Token, ShowGraph);
        Wireless.PropertyChanged += OnWirelessPropertyChanged;
        if (advisories is not null)
        {
            Vulnerabilities = new DeviceVulnerabilitiesViewModel(deviceId, () => _device ?? deviceCache.Get(deviceId), advisories, settings, windows);
        }

        HealthGroup = new DeviceNavGroup(DeviceNavGroup.Health, settings, () => SelectedSection is DeviceDetailSection.Sensors or DeviceDetailSection.Graphs);
        HardwareGroup = new DeviceNavGroup(DeviceNavGroup.Hardware, settings, () => SelectedSection is DeviceDetailSection.Resources or DeviceDetailSection.Inventory or DeviceDetailSection.Transceivers);
        NetworkGroup = new DeviceNavGroup(DeviceNavGroup.Network, settings, () => SelectedSection is DeviceDetailSection.Ports or DeviceDetailSection.Neighbours or DeviceDetailSection.Vlans or DeviceDetailSection.Fdb or DeviceDetailSection.Arp or DeviceDetailSection.Routing or DeviceDetailSection.Wireless);
        LogsGroup = new DeviceNavGroup(DeviceNavGroup.Logs, settings, () => SelectedSection is DeviceDetailSection.Alerts or DeviceDetailSection.Vulnerabilities or DeviceDetailSection.EventLog);
        IntegrationsGroup = new DeviceNavGroup(DeviceNavGroup.Integrations, settings, () => SelectedSection is DeviceDetailSection.Graylog or DeviceDetailSection.Config);
        LogsGroup.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShowCollapsedAlertBadge));

        // Ping response is the one graph essentially every monitored
        // device has (unlike processor/storage, which only some do), so
        // it's the natural "at a glance" default for Overview's sparkline
        // (issue #11) - a fixed last-day range, no picker. Fetched at a size
        // close to its actual display size (it now fills the Availability
        // card's row height rather than a small fixed thumbnail) so
        // LibreNMS's own legend/axis text renders at a legible size instead
        // of being scaled down into illegibility.
        OverviewGraph = new SingleGraphViewModel(deviceId, "device_icmp_perf", GraphTimeRange.LastDay, width: 420, height: 160, client, logger);

        PortStates = new PortStateFilter(OnPortFilterChanged);
        PortsView = new FilteredView(Ports);
        PortsView.Filter = FilterPortEntry;
        PortSelection = new KeptSelection<PortItemViewModel>(PortsView, p => p.Model.PortId, OnSelectedPortChanged);

        // Cards follow the same filtered view as the table (#569), so search,
        // a reload and Group by all reach them; rebuilt only while shown.
        PortCards = new PortCardList(settings, () => PortsView.OfItems<PortItemViewModel>(), () => CurrentPortGrouping, port => SelectedPort = port, _dispatcher);
        PortCards.PropertyChanged += OnPortCardsChanged;
        PortsView.CollectionChanged += (_, _) => PortCards.Rebuild();

        VlansView = new FilteredView(VlanEntries);
        VlansView.Filter = FilterVlanEntry;

        FdbView = new FilteredView(FdbEntries);
        FdbView.Filter = FilterFdbEntry;

        ArpView = new FilteredView(ArpEntries);
        ArpView.Filter = FilterArpEntry;

        // Filter only - no grouping, so this does not run into the DataGrid
        // grouping/full-width fight the Sensors tab did.
        EventLogView = new FilteredView(EventLog);
        EventLogView.Filter = FilterEventLogEntry;

        ShowAlertsCommand = new RelayCommand(() => _windows.ShowAlertsForDevice(_deviceId, Name));
        ShowDevicesForLocationCommand = new RelayCommand(ShowDevicesForLocation, () => HasLocation);

        OpenWebHttpCommand = new RelayCommand(() => OpenExternal("http"), () => CanOpenExternally);
        OpenWebHttpsCommand = new RelayCommand(() => OpenExternal("https"), () => CanOpenExternally);
        OpenTelnetCommand = new RelayCommand(() => OpenExternal("telnet"), () => CanOpenExternally);
        OpenSshCommand = new RelayCommand(() => OpenExternal("ssh"), () => CanOpenExternally);

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _session.IsConnected && !IsBusy);
        Rediscovery = new DeviceRediscoveryViewModel(deviceId, client, RefreshCommand, () => _device?.Disabled == true, logger);
        RediscoverCommand = new AsyncRelayCommand(RediscoverAsync, () => _session.IsConnected && !IsRediscovering && !Rediscovery.IsWaiting);
        Rediscovery.PropertyChanged += OnRediscoveryChanged;
        ScheduleMaintenanceCommand = new RelayCommand(ScheduleMaintenance, () => _session.IsConnected);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _session.IsConnected && !IsDeleting);

        SelectOverviewCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Overview);
        SelectSensorsCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Sensors);
        SelectPortsCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Ports);
        SelectResourcesCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Resources);
        SelectVlansCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Vlans);
        SelectNeighboursCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Neighbours);
        SelectFdbCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Fdb);
        SelectArpCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Arp);
        SelectGraphsCommand = new RelayCommand(() =>
        {
            SelectedSection = DeviceDetailSection.Graphs;
            Graphs.EnsureLoaded();
        });
        ShowProcessorGraphCommand = new RelayCommand(() => ShowGraph("device_processor"));
        ShowMempoolGraphCommand = new RelayCommand(() => ShowGraph("device_mempool"));
        ShowStorageGraphCommand = new RelayCommand(() => ShowGraph("device_storage"));
        ToggleAllStorageCommand = new RelayCommand(() =>
        {
            _showAllStorage = !_showAllStorage;
            OnStorageShownChanged();
        });
        ShowPingGraphCommand = new RelayCommand(() => ShowGraph("device_icmp_perf"));
        SelectAlertsCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Alerts);
        SelectVulnerabilitiesCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Vulnerabilities, () => Vulnerabilities is not null);
        SelectEventLogCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.EventLog);
        SelectConfigCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Config);
        SelectGraylogCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Graylog);
        SelectInventoryCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Inventory);
        SelectTransceiversCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Transceivers);
        SelectRoutingCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Routing);
        SelectWirelessCommand = new RelayCommand(() => SelectedSection = DeviceDetailSection.Wireless);
        BackupNowCommand = new AsyncRelayCommand(BackupNowAsync, () => !IsBackingUpNow && HasUnimusMatch);
        RefreshConfigCommand = new AsyncRelayCommand(LoadConfigAsync, () => !IsLoadingConfig);
        NextChangeCommand = new RelayCommand(() => GoToChange(_currentChangeIndex + 1), CanGoToNextChange);
        PreviousChangeCommand = new RelayCommand(() => GoToChange(_currentChangeIndex - 1), CanGoToPreviousChange);
        ExpandHiddenLinesCommand = new RelayCommand(ExpandHiddenLines);
        CopyConfigLinesCommand = new RelayCommand(CopyConfigLines);
        ExportConfigCommand = new RelayCommand(ExportConfig);
        SelectEditCommand = new RelayCommand(SelectEdit);

        Errors = new FieldErrors(
            (nameof(EditHostname), () => IfChanged(EditHostname, _device?.Hostname, DeviceFieldRules.Hostname)),
            (nameof(EditDisplayName), () => IfChanged(EditDisplayName, _device?.DisplayTemplate, v => DeviceFieldRules.MaxLength(v, DeviceFieldRules.MaxName))),
            (nameof(EditType), () => IfChanged(EditType, _device?.Type, v => DeviceFieldRules.MaxLength(v, DeviceFieldRules.MaxType))),
            (nameof(EditLocation), () => IfChanged(EditLocation, _device?.Location, v => DeviceFieldRules.MaxLength(v, DeviceFieldRules.MaxLocation))),
            (nameof(EditCommunity), () => ChecksEditSnmp && ShowEditCommunity && string.IsNullOrWhiteSpace(EditCommunity) ? "Enter the SNMP community." : null),
            (nameof(EditAuthName), () => ChecksEditSnmp && EditIsSnmpV3 && string.IsNullOrWhiteSpace(EditAuthName) ? "Enter the SNMPv3 username." : null),
            (nameof(EditAuthPass), () => ChecksEditSnmp && EditIsSnmpV3 ? DeviceFieldRules.AuthPassword(EditAuthLevel, EditAuthPass) : null),
            (nameof(EditCryptoPass), () => ChecksEditSnmp && EditIsSnmpV3 ? DeviceFieldRules.PrivacyPassword(EditAuthLevel, EditCryptoPass) : null),
            (nameof(EditPort), () => ChecksEditSnmp ? DeviceFieldRules.Port(EditPort) : null),
            (nameof(EditSysNameOverride), () => EditChangeSnmp && EditIsPingOnly ? DeviceFieldRules.MaxLength(EditSysNameOverride, DeviceFieldRules.MaxName) : null),
            (nameof(EditSnmpOs), () => EditChangeSnmp && EditIsPingOnly ? DeviceFieldRules.MaxLength(EditSnmpOs, DeviceFieldRules.MaxOs) : null));
        SaveEditCommand = new AsyncRelayCommand(SaveEditAsync, () => !IsSavingEdit && HasUnsavedEditChanges);
        DiscardEditCommand = new RelayCommand(DiscardEdit, () => !IsSavingEdit && HasUnsavedEditChanges);

        LoadMoreEventLogCommand = new AsyncRelayCommand(LoadMoreEventLogAsync, () => HasMoreEventLog && !IsLoadingMoreEventLog);
        CopyEventLogCsvCommand = EventLogCsv.CopyCommand;
        ExportEventLogCsvCommand = EventLogCsv.SaveCommand;

        // Shows whatever is already cached instantly, rather than a blank
        // window until the next shared poll lands.
        _device = deviceCache.Get(deviceId);
        HeaderLogo.Show(_device?.Icon);

        RecordRecentlyViewed();

        _deviceMonitor.Polled += OnDevicePolled;
        _sensorMonitor.Polled += OnSensorPolled;
        _alertMonitor.Polled += OnAlertsPolled;

        // All three monitors are almost certainly already running - the
        // Devices tab that opened this window depends on DeviceMonitor, and
        // AlertMonitor starts at sign-in - but Start() is idempotent, and a
        // Sensors widget being the only prior consumer of SensorMonitor
        // should not leave this window's sensor list empty.
        _deviceMonitor.Start();
        _sensorMonitor.Start();
        _alertMonitor.Start();
        _deviceMonitor.RequestRefresh();
        _sensorMonitor.RequestRefresh();
        _alertMonitor.RequestRefresh();

        _ = LoadAlertHistoryAsync();
        _ = LoadPortsAsync();
        _ = LoadResourcesAsync();
        _ = LoadAvailabilityAsync();
        _ = LoadDeviceGroupsAsync();
        _ = LoadVlansAsync();
        _ = LoadFdbAsync();
        _ = LoadArpAsync();
        _ = LoadEventLogAsync();
        _ = Inventory.LoadAsync();
        _ = Transceivers.LoadAsync();
        _ = Routing.LoadAsync();
        _ = Wireless.LoadAsync();

        // Eager, unlike everything else being conditional on Unimus being
        // configured at all - deliberately so, even though it costs one
        // extra call to Unimus per window open when it is: the Unimus nav
        // item/section only show once a match is actually confirmed (see
        // ShowUnimusSection), so whether there is anything to show has to be
        // known up front rather than waiting for a click on a tab nobody
        // can see yet.
        if (_unimus.IsConfigured)
        {
            _ = LoadConfigAsync();
        }
        _ = OverviewGraph.LoadAsync(_loadCts.Token);
        if (HasLoaded) _screenLoad.Complete(MetricOutcome.Cached);
    }

    /// <summary>
    /// Bumps this device to the top of Settings > RecentlyViewedDevices,
    /// trimming to <see cref="AppSettings.RecentlyViewedDeviceCount"/>. Only
    /// runs when a new Device View is actually constructed - reactivating an
    /// already-open one (see WindowService.ShowDeviceDetail) does not bump
    /// it again, a minor gap not worth a new dependency to close.
    /// </summary>
    private void RecordRecentlyViewed()
    {
        var recent = _settings.Current.RecentlyViewedDevices;

        recent.RemoveAll(d => d.DeviceId == _deviceId);
        recent.Insert(0, new RecentlyViewedDevice
        {
            DeviceId = _deviceId,
            DisplayName = _device?.BestName,
            ViewedAt = DateTimeOffset.Now,
        });

        while (recent.Count > _settings.Current.RecentlyViewedDeviceCount)
        {
            recent.RemoveAt(recent.Count - 1);
        }

        _settings.Save();
    }

    /// <summary>
    /// Strips this device out of Settings > RecentlyViewedDevices and
    /// PinnedDevices after it has been deleted from LibreNMS - both are
    /// stored by device id, so a deleted device would otherwise keep
    /// appearing on the Devices tab and dashboard widgets that read them
    /// until the id happened to get reused for something else.
    /// </summary>
    private void ForgetPinnedAndRecentlyViewed()
    {
        var current = _settings.Current;
        var removedRecent = current.RecentlyViewedDevices.RemoveAll(d => d.DeviceId == _deviceId) > 0;
        var removedPinned = current.PinnedDevices.RemoveAll(p => p.DeviceId == _deviceId) > 0;

        if (removedRecent || removedPinned)
        {
            _settings.Save();
        }
    }

    public ObservableCollection<SensorItemViewModel> Sensors { get; }

    /// <summary>The Sensors section's table: <see cref="Sensors"/> as searched, filtered, grouped and named (#688).</summary>
    public DeviceSensorList SensorList { get; }

    /// <summary>One entry in the Sensors section's Graphs menu per distinct sensor class this device reports (issue #9) - see <see cref="RebuildSensorGraphLinks"/>.</summary>
    public ObservableCollection<SensorGraphLinkViewModel> SensorGraphLinks { get; } = new();

    public bool HasSensorGraphLinks => SensorGraphLinks.Count > 0;

    public BatchObservableCollection<AlertLogItemViewModel> AlertHistory { get; }

    /// <summary>The history as the Alerts section shows it, under its state chips.</summary>
    public AlertHistoryList AlertHistoryList { get; }

    public BatchObservableCollection<ActiveAlertItemViewModel> ActiveAlerts { get; }

    public BatchObservableCollection<PortItemViewModel> Ports { get; }

    /// <summary>Ports, filtered by <see cref="PortSearchText"/>. What the Ports tab actually binds to.</summary>
    public FilteredView PortsView { get; }

    public BatchObservableCollection<VlanItemViewModel> VlanEntries { get; }

    /// <summary>The VLANs, filtered by <see cref="VlanSearchText"/>. What the VLANs tab actually binds to.</summary>
    public FilteredView VlansView { get; }

    public BatchObservableCollection<ProcessorItemViewModel> Processors { get; }

    public BatchObservableCollection<MempoolItemViewModel> Mempools { get; }

    public BatchObservableCollection<StorageItemViewModel> Storage { get; }

    /// <summary>
    /// The device's recorded downtime incidents, newest first, capped to
    /// <see cref="MaxOutagesShown"/> - a long-lived device can accumulate a
    /// lot of these, and only the recent ones are actually useful at a glance.
    /// </summary>
    public BatchObservableCollection<OutageItemViewModel> Outages { get; }

    /// <summary>
    /// One entry per of the last <see cref="AvailabilityTimelineDays"/> days,
    /// oldest first - a compact status-page-style history bar, built from the
    /// same outage data as <see cref="Outages"/> rather than a second fetch.
    /// </summary>
    public BatchObservableCollection<OutageDayViewModel> AvailabilityTimeline { get; }

    /// <summary>Every LibreNMS device group this device belongs to - most devices are in none.</summary>
    public BatchObservableCollection<DeviceGroupItemViewModel> DeviceGroups { get; }

    /// <summary>Whether the Overview's Device Groups card has anything to show at all - it should not appear for a device in no groups.</summary>
    public bool HasDeviceGroups => DeviceGroups.Count > 0;

    public BatchObservableCollection<FdbItemViewModel> FdbEntries { get; }

    /// <summary>The FDB, filtered by <see cref="FdbSearchText"/>. What the FDB tab actually binds to.</summary>
    public FilteredView FdbView { get; }

    public BatchObservableCollection<ArpItemViewModel> ArpEntries { get; }

    /// <summary>The ARP table, filtered by <see cref="ArpSearchText"/>. What the ARP tab actually binds to.</summary>
    public FilteredView ArpView { get; }

    public BatchObservableCollection<EventLogItemViewModel> EventLog { get; }

    /// <summary>The event log, filtered by <see cref="EventLogSearchText"/>. What the Event log tab actually binds to.</summary>
    public FilteredView EventLogView { get; }

    public RelayCommand ShowAlertsCommand { get; }

    /// <summary>Closes this window and shows the Devices tab isolated down to this device's own location - see <see cref="IWindowService.ShowDevicesFilteredByLocation"/>.</summary>
    public RelayCommand ShowDevicesForLocationCommand { get; }

    /// <summary>"Open in" header buttons - see <see cref="OpenExternal"/> for how the target address is picked.</summary>
    public RelayCommand OpenWebHttpCommand { get; }

    public RelayCommand OpenWebHttpsCommand { get; }

    public RelayCommand OpenTelnetCommand { get; }

    public RelayCommand OpenSshCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Queues an on-demand LibreNMS rediscovery of this device - see <see cref="RediscoverAsync"/>.</summary>
    public AsyncRelayCommand RediscoverCommand { get; }

    /// <summary>What LibreNMS has said about the rediscovery asked for here, for the banner over every section (#356).</summary>
    public DeviceRediscoveryViewModel Rediscovery { get; }

    /// <summary>Opens the "Schedule maintenance" dialog for this device - see <see cref="ScheduleMaintenance"/>.</summary>
    public RelayCommand ScheduleMaintenanceCommand { get; }

    /// <summary>Permanently removes this device from LibreNMS, after confirmation - see <see cref="DeleteAsync"/>.</summary>
    public AsyncRelayCommand DeleteCommand { get; }

    public RelayCommand SelectOverviewCommand { get; }

    public RelayCommand SelectSensorsCommand { get; }

    public RelayCommand SelectPortsCommand { get; }

    public RelayCommand SelectResourcesCommand { get; }

    public RelayCommand SelectVlansCommand { get; }

    public RelayCommand SelectNeighboursCommand { get; }

    public RelayCommand SelectFdbCommand { get; }

    public RelayCommand SelectArpCommand { get; }

    /// <summary>Navigates to the Graphs section, loading its available graph types on first visit only - see <see cref="GraphsSectionViewModel.EnsureLoaded"/>.</summary>
    public RelayCommand SelectGraphsCommand { get; }

    /// <summary>Device-wide graphs (issues #14/#13/#17/#20) - see <see cref="GraphsSectionViewModel"/>.</summary>
    public GraphsSectionViewModel Graphs { get; }

    /// <summary>The Integrations, Graylog tab (issue #114) - see <see cref="GraylogMessagesViewModel"/>.</summary>
    public GraylogMessagesViewModel Graylog { get; }

    /// <summary>The Inventory section (#164) - see <see cref="InventorySectionViewModel"/>.</summary>
    public InventorySectionViewModel Inventory { get; }

    /// <summary>The Transceivers section (#754) - see <see cref="TransceiversSectionViewModel"/>.</summary>
    public TransceiversSectionViewModel Transceivers { get; }

    /// <summary>The Routing section (#53) - see <see cref="RoutingSectionViewModel"/>.</summary>
    public RoutingSectionViewModel Routing { get; }

    /// <summary>The Wireless section (#55) - see <see cref="WirelessSectionViewModel"/>.</summary>
    public WirelessSectionViewModel Wireless { get; }

    /// <summary>Overview's "at a glance" ping-response graph (issue #11) - see <see cref="SingleGraphViewModel"/>.</summary>
    public SingleGraphViewModel OverviewGraph { get; }

    /// <summary>"View graph" quick link on the Resources tab's Processor card - see <see cref="ShowGraph"/>.</summary>
    public RelayCommand ShowProcessorGraphCommand { get; }

    /// <summary>"View graph" quick link on the Resources tab's Memory card - see <see cref="ShowGraph"/>.</summary>
    public RelayCommand ShowMempoolGraphCommand { get; }

    /// <summary>"View graph" quick link on the Resources tab's Storage card - see <see cref="ShowGraph"/>.</summary>
    public RelayCommand ShowStorageGraphCommand { get; }

    /// <summary>Clicking Overview's ping-response thumbnail jumps to the same graph on the Graphs tab - see <see cref="ShowGraph"/>.</summary>
    public RelayCommand ShowPingGraphCommand { get; }

    public RelayCommand SelectAlertsCommand { get; }

    public RelayCommand SelectVulnerabilitiesCommand { get; }

    public DeviceVulnerabilitiesViewModel? Vulnerabilities { get; }

    public bool ShowVulnerabilitiesNav => Vulnerabilities is not null;

    public RelayCommand SelectEventLogCommand { get; }

    public RelayCommand SelectConfigCommand { get; }

    public RelayCommand SelectGraylogCommand { get; }

    public RelayCommand SelectInventoryCommand { get; }

    public RelayCommand SelectTransceiversCommand { get; }

    public RelayCommand SelectRoutingCommand { get; }

    public RelayCommand SelectWirelessCommand { get; }

    /// <summary>Navigates to the Edit section and refreshes its draft fields from the current device - see <see cref="SelectEdit"/>.</summary>
    public RelayCommand SelectEditCommand { get; }

    public AsyncRelayCommand LoadMoreEventLogCommand { get; }

    /// <summary>Copies the currently-loaded/visible event log rows to the clipboard as CSV (issue #27).</summary>
    public RelayCommand CopyEventLogCsvCommand { get; }

    /// <summary>Saves the currently-loaded/visible event log rows as a CSV file (issue #27).</summary>
    public RelayCommand ExportEventLogCsvCommand { get; }

    /// <summary>Saves whichever Edit fields actually changed - see <see cref="SaveEditAsync"/>.</summary>
    public AsyncRelayCommand SaveEditCommand { get; }

    /// <summary>Resets every Edit field back to the device's current values (#668).</summary>
    public RelayCommand DiscardEditCommand { get; }

    public IReadOnlyList<PortGroupingOption> PortGroupingOptions { get; } = new[]
    {
        new PortGroupingOption(PortGrouping.None, "None"),
        new PortGroupingOption(PortGrouping.Status, "Status"),
        new PortGroupingOption(PortGrouping.Vlan, "VLAN"),
        new PortGroupingOption(PortGrouping.Type, "Type"),
        new PortGroupingOption(PortGrouping.Speed, "Speed"),
    };

    private PortGrouping CurrentPortGrouping =>
        Enum.TryParse<PortGrouping>(_settings.Current.PortGroupBy, ignoreCase: true, out var grouping) && Enum.IsDefined(grouping)
            ? grouping
            : PortGrouping.None;

    /// <summary>The Ports table's Group by (#272) - remembered, the same for every device.</summary>
    public PortGroupingOption SelectedPortGrouping
    {
        get => PortGroupingOptions.First(o => o.Value == CurrentPortGrouping);
        set
        {
            if (value is null || value.Value == CurrentPortGrouping)
            {
                return;
            }

            _settings.Current.PortGroupBy = value.Value.ToString();
            _settings.SaveQuietly();
            OnPropertyChanged();
            OnPropertyChanged(nameof(PortGroupProperty));
            PortCards.Rebuild();
        }
    }

    // ------------------------------------------------------------------ port cards (#569)

    /// <summary>The Ports tab's cards: the layout setting, followed live, and the cards in their groups - see <see cref="PortCardList"/>.</summary>
    public PortCardList PortCards { get; }

    /// <summary>The Ports tab shows cards rather than the table. Set by the page's Cards/Table switch (#695), whose buttons write false as the other is picked.</summary>
    public bool IsPortCardLayout
    {
        get => PortCards.IsCardLayout;
        set
        {
            if (value)
            {
                PortCards.Layout.Choose(cards: true);
            }
        }
    }

    public bool IsPortTableLayout
    {
        get => PortCards.IsTableLayout;
        set
        {
            if (value)
            {
                PortCards.Layout.Choose(cards: false);
            }
        }
    }

    /// <summary>All, Up, Down, Errors and Other, with their counts (#695).</summary>
    public PortStateFilter PortStates { get; }

    /// <summary>Why the list is empty although the device has ports.</summary>
    public string PortsNoMatchesHint => PortStates.Selected == PortStateChoice.All ? "Clear the search to see them all."
        : string.IsNullOrWhiteSpace(PortSearchText) ? "Choose All to see every port."
        : "Clear the search or choose All to see every port.";

    private void OnPortFilterChanged()
    {
        PortSelection.Keep(PortsView.Refresh, Ports);
        OnPropertyChanged(nameof(HasVisiblePorts));
        OnPropertyChanged(nameof(ShowPortsNoMatchesMessage));
        OnPropertyChanged(nameof(PortsNoMatchesHint));
        OnPropertyChanged(nameof(PortsExportHint));
    }

    /// <summary>The showing ports as cards in the table's groups; empty while the table is showing.</summary>
    public IReadOnlyList<PortCardGroup> PortCardGroups => PortCards.Groups;

    /// <summary>The same cards as headings and rows, for the view's virtualising list (#572).</summary>
    public IReadOnlyList<PortCardRow> PortCardRows => PortCards.Rows;

    private void OnPortCardsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PortCardList.IsCardLayout):
                OnPropertyChanged(nameof(IsPortCardLayout));
                break;
            case nameof(PortCardList.IsTableLayout):
                OnPropertyChanged(nameof(IsPortTableLayout));
                break;
            case nameof(PortCardList.Groups):
                OnPropertyChanged(nameof(PortCardGroups));
                break;
            case nameof(PortCardList.Rows):
                OnPropertyChanged(nameof(PortCardRows));
                break;
        }
    }

    /// <summary>
    /// The <see cref="PortItemViewModel"/> property the Ports table groups by,
    /// or null for no grouping. The view applies it to its grid, with groups
    /// ordered by <see cref="PortItemViewModel.GroupSortKey"/> (#249) - search
    /// and column sorting still work inside each group.
    /// </summary>
    public string? PortGroupProperty => CurrentPortGrouping switch
    {
        PortGrouping.None => null,
        PortGrouping.Status => nameof(PortItemViewModel.StatusGroup),
        PortGrouping.Vlan => nameof(PortItemViewModel.VlanGroup),
        PortGrouping.Type => nameof(PortItemViewModel.TypeGroup),
        _ => nameof(PortItemViewModel.SpeedGroup),
    };

    /// <summary>The grouping in force, for ordering the groups (see <see cref="PortItemViewModel.GroupSortKey"/>).</summary>
    public PortGrouping PortGroupingValue => CurrentPortGrouping;

    /// <summary>Free-text filter over a port's name, description and alias.</summary>
    public string PortSearchText
    {
        get => _portSearchText;
        set
        {
            if (SetProperty(ref _portSearchText, value))
            {
                OnPortFilterChanged();
            }
        }
    }

    /// <summary>Free-text filter over a VLAN's number and name.</summary>
    public string VlanSearchText
    {
        get => _vlanSearchText;
        set
        {
            if (SetProperty(ref _vlanSearchText, value))
            {
                VlansView.Refresh();
                OnPropertyChanged(nameof(HasVisibleVlans));
                OnPropertyChanged(nameof(VlansCountText));
                OnPropertyChanged(nameof(VlansExportHint));
                OnPropertyChanged(nameof(ShowVlansNoMatchesMessage));
            }
        }
    }

    /// <summary>Free-text filter over the FDB's MAC address, port and VLAN.</summary>
    public string FdbSearchText
    {
        get => _fdbSearchText;
        set
        {
            if (SetProperty(ref _fdbSearchText, value))
            {
                FdbView.Refresh();
                OnPropertyChanged(nameof(HasVisibleFdbEntries));
                OnPropertyChanged(nameof(FdbCountText));
                OnPropertyChanged(nameof(FdbExportHint));
                OnPropertyChanged(nameof(ShowFdbNoMatchesMessage));
            }
        }
    }

    /// <summary>Free-text filter over the ARP table's IP, MAC address and port.</summary>
    public string ArpSearchText
    {
        get => _arpSearchText;
        set
        {
            if (SetProperty(ref _arpSearchText, value))
            {
                ArpView.Refresh();
                OnPropertyChanged(nameof(HasVisibleArpEntries));
                OnPropertyChanged(nameof(ArpCountText));
                OnPropertyChanged(nameof(ArpExportHint));
                OnPropertyChanged(nameof(ShowArpNoMatchesMessage));
            }
        }
    }

    /// <summary>The event log row shown selected - set by <see cref="ShowEventLogEntry"/>, or by clicking.</summary>
    public EventLogItemViewModel? SelectedEventLogEntry
    {
        get => _selectedEventLogEntry;
        set => SetProperty(ref _selectedEventLogEntry, value);
    }

    /// <summary>The alert history row shown selected - set by <see cref="ShowAlertLogEntry"/>, or by clicking.</summary>
    public AlertLogItemViewModel? SelectedAlertLogEntry
    {
        get => _selectedAlertLogEntry;
        set => SetProperty(ref _selectedAlertLogEntry, value);
    }

    /// <summary>
    /// Selects one event log entry - one clicked on the dashboard's Event log
    /// widget or the Logs tab (#304) - once the event log has loaded, loading
    /// a few more pages to find an older one.
    /// </summary>
    public void ShowEventLogEntry(int eventId)
    {
        _eventLogEntryToShow = eventId;
        EventLogSearchText = string.Empty;
        SelectPendingEventLogEntry();
    }

    /// <summary>
    /// Shows a graph's event where it came from (#753): its row in the event
    /// log or alert history, the Graylog tab, or the two Unimus backups
    /// compared. Outages have no place of their own beyond Overview's timeline.
    /// </summary>
    private void OpenGraphEvent(DesktopNMS.Core.Graphs.GraphEvent e)
    {
        Graphs.IsFullScreen = false;
        var id = int.TryParse(e.Id[(e.Id.LastIndexOf(':') + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : (int?)null;
        switch (e.Source)
        {
            case DesktopNMS.Core.Graphs.GraphEventSource.EventLog:
                SelectedSection = DeviceDetailSection.EventLog;
                if (id is { } eventId)
                {
                    ShowEventLogEntry(eventId);
                }

                break;
            case DesktopNMS.Core.Graphs.GraphEventSource.AlertLog:
                SelectedSection = DeviceDetailSection.Alerts;
                if (id is { } alertLogId)
                {
                    ShowAlertLogEntry(alertLogId);
                }

                break;
            case DesktopNMS.Core.Graphs.GraphEventSource.Graylog when ShowGraylogSection:
                SelectedSection = DeviceDetailSection.Graylog;
                break;
            case DesktopNMS.Core.Graphs.GraphEventSource.Unimus when e.UnimusBackupId is { } backupId:
                SelectedSection = DeviceDetailSection.Config;
                ShowConfigBackups(backupId, e.PreviousUnimusBackupId);
                break;
        }
    }

    /// <summary>Opens the Config tab, reading its backups first if this window opened before Unimus was set up.</summary>
    public void ShowConfigHistory()
    {
        SelectedSection = DeviceDetailSection.Config;
        if (_unimus.IsConfigured && !HasCheckedUnimusMatch && !IsLoadingConfig)
        {
            _ = LoadConfigAsync();
        }
    }

    /// <summary>Asks the Config tab's grid to select these backups - one to view it, two to compare them - as if clicked.</summary>
    public event Action<IReadOnlyList<UnimusBackupItemViewModel>>? SelectConfigBackupsRequested;

    /// <summary>Selects a backup, and the one before it when there is one, in the Config tab - once its list has them.</summary>
    private void ShowConfigBackups(int backupId, int? previousId)
    {
        _configBackupsToShow = (backupId, previousId);
        SelectPendingConfigBackups();
    }

    private void SelectPendingConfigBackups()
    {
        if (_configBackupsToShow is not { } pending || IsLoadingConfig || !HasCheckedUnimusMatch)
        {
            return;
        }

        var wanted = ConfigBackups.Where(b => b.Id == pending.BackupId || b.Id == pending.PreviousId).ToList();
        _configBackupsToShow = null;
        if (wanted.Count > 0)
        {
            SelectConfigBackupsRequested?.Invoke(wanted);
        }
    }

    /// <summary>Selects one alert history entry - one clicked on the Logs tab's alert log (#304) - once the history has loaded.</summary>
    public void ShowAlertLogEntry(int alertLogId)
    {
        _alertLogEntryToShow = alertLogId;
        SelectPendingAlertLogEntry();
    }

    private void SelectPendingEventLogEntry()
    {
        if (_eventLogEntryToShow is not { } id || !_hasLoadedEventLog || IsLoadingMoreEventLog)
        {
            return;
        }

        if (EventLog.FirstOrDefault(e => e.Id == id) is { } found)
        {
            SelectedEventLogEntry = found;
            _eventLogEntryToShow = null;
        }
        else if (HasMoreEventLog && _eventLogLimit < EventLogPageSize * MaxEventLogPagesToFind)
        {
            // LoadMoreEventLogAsync calls back here once it has the next page.
            _ = LoadMoreEventLogAsync();
        }
        else
        {
            _eventLogEntryToShow = null;
        }
    }

    private void SelectPendingAlertLogEntry()
    {
        if (_alertLogEntryToShow is not { } id || !_hasLoadedAlertHistory)
        {
            return;
        }

        if (AlertHistory.FirstOrDefault(a => a.Id == id) is { } entry)
        {
            AlertHistoryList.Reveal(entry);
            SelectedAlertLogEntry = entry;
        }

        _alertLogEntryToShow = null;
    }

    /// <summary>Free-text filter over the event log's message, type and username - applied client-side over whatever pages have been loaded so far.</summary>
    public string EventLogSearchText
    {
        get => _eventLogSearchText;
        set
        {
            if (SetProperty(ref _eventLogSearchText, value))
            {
                EventLogView.Refresh();
                OnPropertyChanged(nameof(HasVisibleEventLog));
                OnPropertyChanged(nameof(ShowEventLogNoMatchesMessage));
            }
        }
    }

    /// <summary>
    /// True while the last full page fetched actually contained new entries -
    /// once a page comes back empty, or entirely duplicates what is already
    /// loaded (a sign paging is not advancing - see <see cref="ILogsApi.ListEventLogAsync"/>),
    /// this goes false and "load more" stops firing.
    /// </summary>
    public bool HasMoreEventLog
    {
        get => _hasMoreEventLog;
        private set
        {
            if (SetProperty(ref _hasMoreEventLog, value))
            {
                LoadMoreEventLogCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsLoadingMoreEventLog
    {
        get => _isLoadingMoreEventLog;
        private set
        {
            if (SetProperty(ref _isLoadingMoreEventLog, value))
            {
                LoadMoreEventLogCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public DeviceDetailSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (SetProperty(ref _selectedSection, value))
            {
                OnPropertyChanged(nameof(IsOverviewSelected));
                OnPropertyChanged(nameof(IsSensorsSelected));
                OnPropertyChanged(nameof(IsPortsSelected));
                OnPropertyChanged(nameof(IsResourcesSelected));
                OnPropertyChanged(nameof(IsVlansSelected));
                OnPropertyChanged(nameof(IsNeighboursSelected));
                OnPropertyChanged(nameof(IsFdbSelected));
                OnPropertyChanged(nameof(IsArpSelected));
                OnPropertyChanged(nameof(IsGraphsSelected));
                OnPropertyChanged(nameof(IsAlertsSelected));
                OnPropertyChanged(nameof(IsVulnerabilitiesSelected));
                OnPropertyChanged(nameof(IsEventLogSelected));
                OnPropertyChanged(nameof(IsEditSelected));
                OnPropertyChanged(nameof(IsConfigSelected));
                OnPropertyChanged(nameof(IsGraylogSelected));
                OnPropertyChanged(nameof(IsInventorySelected));
                OnPropertyChanged(nameof(IsTransceiversSelected));
                OnPropertyChanged(nameof(IsRoutingSelected));
                OnPropertyChanged(nameof(IsWirelessSelected));
                RefreshNavGroups();

                if (value == DeviceDetailSection.Graylog)
                {
                    Graylog.EnsureLoaded();
                }
            }
        }
    }

    public bool IsOverviewSelected => SelectedSection == DeviceDetailSection.Overview;

    public bool IsSensorsSelected => SelectedSection == DeviceDetailSection.Sensors;

    public bool IsPortsSelected => SelectedSection == DeviceDetailSection.Ports;

    public bool IsResourcesSelected => SelectedSection == DeviceDetailSection.Resources;

    public bool IsVlansSelected => SelectedSection == DeviceDetailSection.Vlans;

    public bool IsNeighboursSelected => SelectedSection == DeviceDetailSection.Neighbours;

    public bool IsFdbSelected => SelectedSection == DeviceDetailSection.Fdb;

    public bool IsArpSelected => SelectedSection == DeviceDetailSection.Arp;

    public bool IsGraphsSelected => SelectedSection == DeviceDetailSection.Graphs;

    public bool IsAlertsSelected => SelectedSection == DeviceDetailSection.Alerts;

    public bool IsVulnerabilitiesSelected => SelectedSection == DeviceDetailSection.Vulnerabilities;

    public bool IsEventLogSelected => SelectedSection == DeviceDetailSection.EventLog;

    public bool IsEditSelected => SelectedSection == DeviceDetailSection.Edit;

    public bool IsConfigSelected => SelectedSection == DeviceDetailSection.Config;

    public bool IsGraylogSelected => SelectedSection == DeviceDetailSection.Graylog;

    public bool IsInventorySelected => SelectedSection == DeviceDetailSection.Inventory;

    public bool IsTransceiversSelected => SelectedSection == DeviceDetailSection.Transceivers;

    public bool IsRoutingSelected => SelectedSection == DeviceDetailSection.Routing;

    public bool IsWirelessSelected => SelectedSection == DeviceDetailSection.Wireless;

    /// <summary>
    /// The Graylog nav item - whenever Graylog is set up, unlike Unimus's
    /// match-first gating (see <see cref="ShowUnimusSection"/>): finding
    /// out whether Graylog has anything for this device means searching it,
    /// and nothing is searched until the tab is opened.
    /// </summary>
    public bool ShowGraylogSection => Graylog.IsConfigured;

    /// <summary>The INTEGRATIONS nav header - shown when any integration's tab is.</summary>
    public bool ShowIntegrationsGroup => ShowUnimusSection || ShowGraylogSection;

    /// <summary>Graylog switched on or off in Settings while this window is open - show or hide its tab, leaving it first if it's showing.</summary>
    private void OnGraylogPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GraylogMessagesViewModel.IsConfigured))
        {
            return;
        }

        if (!Graylog.IsConfigured && SelectedSection == DeviceDetailSection.Graylog)
        {
            SelectedSection = DeviceDetailSection.Overview;
        }

        OnPropertyChanged(nameof(ShowGraylogSection));
        OnPropertyChanged(nameof(ShowIntegrationsGroup));
    }

    /// <summary>
    /// Config loads lazily on first visit, unlike every other section (which
    /// load eagerly at window open, see the constructor and RefreshAsync) -
    /// Unimus is an optional third-party integration most windows won't have
    /// configured, and an extra network round-trip to it on every Device
    /// Detail open would slow things down for no benefit to that majority.
    /// </summary>

    // ------------------------------------------------------------------ config (Unimus, issue #115)

    public ObservableCollection<UnimusBackupItemViewModel> ConfigBackups { get; }

    /// <summary>
    /// A live passthrough of <see cref="IUnimusApi.IsConfigured"/> - correct
    /// whenever this window is opened, it just won't update itself live if
    /// Unimus is set up or torn down in Settings while this specific window
    /// happens to already be open, a low-value edge case not worth a
    /// settings-changed subscription for.
    /// </summary>
    public bool IsUnimusConfigured => _unimus.IsConfigured;

    /// <summary>
    /// Whether the Unimus nav item/section show at all. Deliberately more
    /// than just <see cref="IsUnimusConfigured"/>: a device with no match in
    /// Unimus (checked and confirmed absent) gets no tab at all rather than
    /// a tab that only ever says "nothing here" - but a device that couldn't
    /// be checked (Unimus unreachable, bad token) still gets the tab, since
    /// hiding a real error would be worse than showing an empty one.
    /// </summary>
    public bool ShowUnimusSection => IsUnimusConfigured && (HasUnimusMatch || HasConfigError);

    private bool _isLoadingConfig;

    public bool IsLoadingConfig
    {
        get => _isLoadingConfig;
        private set
        {
            if (SetProperty(ref _isLoadingConfig, value))
            {
                RefreshConfigCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string? _configErrorMessage;

    public string? ConfigErrorMessage
    {
        get => _configErrorMessage;
        private set
        {
            if (SetProperty(ref _configErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasConfigError));
                OnPropertyChanged(nameof(ShowUnimusSection));
                OnPropertyChanged(nameof(ShowIntegrationsGroup));
            }
        }
    }

    public bool HasConfigError => !string.IsNullOrEmpty(_configErrorMessage);

    private bool _hasUnimusMatch;

    /// <summary>True once this device has been successfully matched to a Unimus entry - see <see cref="UnimusAddressCandidates"/>.</summary>
    public bool HasUnimusMatch
    {
        get => _hasUnimusMatch;
        private set
        {
            if (SetProperty(ref _hasUnimusMatch, value))
            {
                BackupNowCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(ShowUnimusSection));
                OnPropertyChanged(nameof(ShowIntegrationsGroup));
            }
        }
    }

    /// <summary>True once loading has finished one way or another - lets the view tell "still loading" apart from "loaded, no match found".</summary>
    private bool _hasCheckedUnimusMatch;

    public bool HasCheckedUnimusMatch
    {
        get => _hasCheckedUnimusMatch;
        private set => SetProperty(ref _hasCheckedUnimusMatch, value);
    }

    private UnimusBackupItemViewModel? _selectedBackup;

    /// <summary>The backup currently shown in the content viewer below the list - set by a row's own View action.</summary>
    public UnimusBackupItemViewModel? SelectedBackup
    {
        get => _selectedBackup;
        private set
        {
            if (SetProperty(ref _selectedBackup, value))
            {
                OnPropertyChanged(nameof(HasSelectedBackup));
                OnPropertyChanged(nameof(ConfigSubject));
            }
        }
    }

    public bool HasSelectedBackup => _selectedBackup is not null;

    /// <summary>The backup or comparison on show, for asking Intelligence about it (#331).</summary>
    public IntelligenceSubject? ConfigSubject => HasDiff && _diffOriginal is { } original && _diffRevised is { } revised
        ? IntelligenceObjectTargets.Comparison(original, revised)
        : IntelligenceObjectTargets.Subject(_selectedBackup);

    private IReadOnlyList<UnimusDiffLineViewModel>? _configLines;

    /// <summary>
    /// What the line viewer shows - a single backup's numbered lines, or the
    /// rendered diff between two. One list for both so the view has a single
    /// virtualized, line-numbered viewer rather than two differently-behaved ones.
    /// </summary>
    public IReadOnlyList<UnimusDiffLineViewModel>? ConfigLines
    {
        get => _configLines;
        private set
        {
            if (SetProperty(ref _configLines, value))
            {
                OnPropertyChanged(nameof(HasConfigLines));
            }
        }
    }

    public bool HasConfigLines => _configLines is { Count: > 0 };

    /// <summary>The raw diff currently shown, kept so toggling a display option re-renders it without another API call.</summary>
    private UnimusBackupDiff? _currentDiff;

    private UnimusDiffResult? _currentDiffResult;

    /// <summary>The two backups behind the current diff, oldest first - for the exported file's header and name.</summary>
    private UnimusBackupItemViewModel? _diffOriginal;

    private UnimusBackupItemViewModel? _diffRevised;

    private readonly HashSet<int> _expandedHiddenStarts = new();

    public bool HasDiff => _currentDiff is not null;

    private string? _diffHeaderText;

    /// <summary>"05 Aug 2026 18:01 → 18 Aug 2026 18:01" - which two backups are being compared, oldest first.</summary>
    public string? DiffHeaderText
    {
        get => _diffHeaderText;
        private set => SetProperty(ref _diffHeaderText, value);
    }

    public string DiffSummaryText => _currentDiffResult switch
    {
        null => string.Empty,
        { HasDifferences: false } => "No differences",
        var r => $"{r.ChangeStarts.Count} {(r.ChangeStarts.Count == 1 ? "change" : "changes")} · +{r.AddedCount} −{r.RemovedCount}",
    };

    public bool HasDiffDifferences => _currentDiffResult is { HasDifferences: true };

    private int _currentChangeIndex = -1;

    public string ChangePositionText => _currentDiffResult is { ChangeStarts.Count: > 0 } r && _currentChangeIndex >= 0
        ? $"{_currentChangeIndex + 1} of {r.ChangeStarts.Count}"
        : string.Empty;

    private bool _diffOnlyChanged = true;

    /// <summary>Collapse unchanged stretches away from any change - on by default, as Unimus's own diff view does.</summary>
    public bool DiffOnlyChanged
    {
        get => _diffOnlyChanged;
        set
        {
            if (SetProperty(ref _diffOnlyChanged, value))
            {
                RenderDiff();
            }
        }
    }

    private bool _diffIgnoreEmptyLines;

    public bool DiffIgnoreEmptyLines
    {
        get => _diffIgnoreEmptyLines;
        set
        {
            if (SetProperty(ref _diffIgnoreEmptyLines, value))
            {
                // Hidden-run positions are indexes into the filtered line
                // list, which this changes - old expansions would point at
                // the wrong stretches.
                _expandedHiddenStarts.Clear();
                RenderDiff();
            }
        }
    }

    public RelayCommand NextChangeCommand { get; }

    public RelayCommand PreviousChangeCommand { get; }

    public RelayCommand ExpandHiddenLinesCommand { get; }

    public RelayCommand CopyConfigLinesCommand { get; }

    /// <summary>Saves the shown backup (as-is) or comparison (as a .diff) to a file.</summary>
    public RelayCommand ExportConfigCommand { get; }

    /// <summary>
    /// Asks the view to scroll the line viewer so this row index is in view,
    /// or (null) to stay exactly where it is across a re-render - the view
    /// model has no handle on the ScrollViewer itself.
    /// </summary>
    public event Action<int?>? ScrollToConfigLineRequested;

    private bool _isDiffing;

    public bool IsDiffing
    {
        get => _isDiffing;
        private set => SetProperty(ref _isDiffing, value);
    }

    private bool _hasTooManySelected;

    /// <summary>True when more than two rows are selected - diffing needs exactly two, and this app doesn't guess which two you meant.</summary>
    public bool HasTooManySelected
    {
        get => _hasTooManySelected;
        private set => SetProperty(ref _hasTooManySelected, value);
    }

    /// <summary>
    /// Drives the whole view/diff area from the grid's own row selection
    /// (see DeviceView.xaml.cs's SelectionChanged handler) - one row selected
    /// views it, two diffs them, anything else clears back to the
    /// placeholder. No separate checkbox column or "Diff selected" button:
    /// selecting the rows is the action.
    /// </summary>
    public void OnConfigSelectionChanged(IReadOnlyList<UnimusBackupItemViewModel> selected)
    {
        HasTooManySelected = selected.Count > 2;

        switch (selected.Count)
        {
            case 1:
                ViewBackup(selected[0]);
                break;
            case 2:
                _ = DiffAsync(selected[0], selected[1]);
                break;
            default:
                SelectedBackup = null;
                ClearDiff();
                ConfigLines = null;
                break;
        }
    }

    private bool _isBackingUpNow;

    public bool IsBackingUpNow
    {
        get => _isBackingUpNow;
        private set
        {
            if (SetProperty(ref _isBackingUpNow, value))
            {
                BackupNowCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand BackupNowCommand { get; }

    public AsyncRelayCommand RefreshConfigCommand { get; }

    /// <summary>
    /// Matches this device against Unimus (cached - see
    /// <see cref="IUnimusDeviceResolver"/>) and, on a match, loads its
    /// backup list. Safe to call again (the Refresh button on this tab) -
    /// re-resolves rather than trusting a previous match forever, in case
    /// the device was re-added to Unimus under a different address since.
    /// </summary>
    private async Task LoadConfigAsync()
    {
        OnPropertyChanged(nameof(IsUnimusConfigured));

        if (!_unimus.IsConfigured || _device is null)
        {
            return;
        }

        IsLoadingConfig = true;
        ConfigErrorMessage = null;
        HasCheckedUnimusMatch = false;
        ConfigBackups.Clear();
        SelectedBackup = null;
        ClearDiff();
        ConfigLines = null;

        try
        {
            _unimusDeviceId = await _unimusResolver.ResolveAsync(_device, _loadCts.Token).ConfigureAwait(true);
            HasUnimusMatch = _unimusDeviceId is not null;

            if (_unimusDeviceId is { } unimusId)
            {
                var page = await _unimus.GetBackupsAsync(unimusId, cancellationToken: _loadCts.Token).ConfigureAwait(true);
                var ordered = page.Backups.OrderByDescending(b => b.ValidSince).ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    // The newest ValidSince, not a null ValidUntil, is what
                    // actually marks the current backup - see
                    // UnimusBackupItemViewModel's constructor remarks.
                    ConfigBackups.Add(new UnimusBackupItemViewModel(ordered[i], isCurrent: i == 0));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (UnimusApiException ex)
        {
            _logger.LogWarning(ex, "Could not load Unimus config backups for device {DeviceId}", _deviceId);
            ConfigErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsLoadingConfig = false;
            HasCheckedUnimusMatch = true;
            SelectPendingConfigBackups();
        }
    }

    private void ViewBackup(UnimusBackupItemViewModel item)
    {
        ClearDiff();
        SelectedBackup = item;
        ConfigLines = UnimusDiffLineViewModel.FromContent(item.IsText
            ? item.Backup.Content ?? "(no content)"
            : "This backup is stored as binary - Unimus itself is the only place that can show it.");
    }

    private void ClearDiff()
    {
        _currentDiff = null;
        _currentDiffResult = null;
        _diffOriginal = null;
        _diffRevised = null;
        _currentChangeIndex = -1;
        _expandedHiddenStarts.Clear();
        DiffHeaderText = null;
        OnDiffStateChanged();
    }

    /// <summary>
    /// Re-renders <see cref="_currentDiff"/> with the current display options
    /// - called on first load and whenever an option or an expanded hidden
    /// run changes, never re-fetching from Unimus.
    /// </summary>
    private void RenderDiff(bool keepScrollPosition = false)
    {
        if (_currentDiff is null)
        {
            return;
        }

        _currentDiffResult = UnimusDiffBuilder.Build(_currentDiff, new UnimusDiffOptions
        {
            OnlyChanged = DiffOnlyChanged,
            IgnoreEmptyLines = DiffIgnoreEmptyLines,
            ExpandedHiddenStarts = _expandedHiddenStarts,
        });
        ConfigLines = _currentDiffResult.Rows.Select(r => new UnimusDiffLineViewModel(r)).ToList();

        if (keepScrollPosition)
        {
            // Expanding a hidden run - every row above it is unchanged, so
            // keeping the same offset leaves the view exactly where the user
            // clicked rather than jumping back to a change.
            ScrollToConfigLineRequested?.Invoke(null);
        }
        else
        {
            _currentChangeIndex = -1;
            if (_currentDiffResult.ChangeStarts.Count > 0)
            {
                GoToChange(0);
            }
        }

        OnDiffStateChanged();
    }

    private void OnDiffStateChanged()
    {
        OnPropertyChanged(nameof(HasDiff));
        OnPropertyChanged(nameof(ConfigSubject));
        OnPropertyChanged(nameof(DiffSummaryText));
        OnPropertyChanged(nameof(HasDiffDifferences));
        OnPropertyChanged(nameof(ChangePositionText));
        NextChangeCommand.RaiseCanExecuteChanged();
        PreviousChangeCommand.RaiseCanExecuteChanged();
    }

    private bool CanGoToNextChange() =>
        _currentDiffResult is { } r && _currentChangeIndex < r.ChangeStarts.Count - 1;

    private bool CanGoToPreviousChange() =>
        _currentDiffResult is { ChangeStarts.Count: > 0 } && _currentChangeIndex > 0;

    private void GoToChange(int index)
    {
        if (_currentDiffResult is not { } r || index < 0 || index >= r.ChangeStarts.Count)
        {
            return;
        }

        _currentChangeIndex = index;
        ScrollToConfigLineRequested?.Invoke(r.ChangeStarts[index]);
        OnDiffStateChanged();
    }

    private void ExpandHiddenLines(object? parameter)
    {
        if (parameter is UnimusDiffLineViewModel { IsHidden: true } line)
        {
            _expandedHiddenStarts.Add(line.Row.HiddenStart);
            RenderDiff(keepScrollPosition: true);
        }
    }

    /// <summary>
    /// Copies whatever the viewer is showing - the plain config for a single
    /// backup, or a unified diff ("+"/"-" prefixed, hidden runs noted) for a
    /// comparison - so it can be pasted into a ticket or change record.
    /// </summary>
    private void CopyConfigLines()
    {
        if (ConfigLines is not { Count: > 0 } lines)
        {
            return;
        }

        var text = HasDiff
            ? UnimusExport.ToDiffText(lines.Select(l => l.Row))
            : SelectedBackup?.Backup.Content ?? string.Join(Environment.NewLine, lines.Select(l => l.Text));

        UiPlatform.Clipboard.SetText(text);
    }

    /// <summary>
    /// Saves what the viewer is showing to a file: a single backup exactly
    /// as Unimus stored it (byte for byte, so binary backups - which can't be
    /// shown here - export too), or a comparison as a .diff with a header
    /// naming both backups. The diff follows the current display options
    /// (only-changed, ignore-empty), same as Copy - what you see is what's saved.
    /// </summary>
    private void ExportConfig()
    {
        if (HasDiff)
        {
            ExportDiff();
        }
        else if (SelectedBackup is { } backup)
        {
            ExportBackup(backup);
        }
    }

    private void ExportBackup(UnimusBackupItemViewModel item)
    {
        if (item.Backup.RawBytes is not { } bytes)
        {
            _windows.ShowInformation("Nothing to export", "Unimus didn't return any content for this backup.");
            return;
        }

        var dialogPath = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(
            Title: "Export configuration",
            Filter: item.IsText
                ? "Config files (*.cfg)|*.cfg|Text files (*.txt)|*.txt|All files (*.*)|*.*"
                : "Binary files (*.bin)|*.bin|All files (*.*)|*.*",
            FileName: UnimusExport.FileNameFor(Name, item.Backup.ValidSinceUtc?.ToLocalTime(), item.IsText ? ".cfg" : ".bin")));

        if (dialogPath is not null)
        {
            WriteExport(dialogPath, () => File.WriteAllBytes(dialogPath, bytes));
        }
    }

    /// <summary>
    /// A standard unified diff of the whole comparison (see
    /// <see cref="UnimusExport.ToUnifiedDiff"/>) - deliberately not the
    /// viewer's collapsed/filtered display, so the file describes the real
    /// change and git, patch and diff viewers all read it.
    /// </summary>
    private void ExportDiff()
    {
        if (_currentDiff is not { } diff || _diffOriginal is not { } original || _diffRevised is not { } revised)
        {
            return;
        }

        var text = UnimusExport.ToUnifiedDiff(
            diff,
            UnimusExport.FileHeader(Name, original.Backup.ValidSinceUtc),
            UnimusExport.FileHeader(Name, revised.Backup.ValidSinceUtc));

        if (text.Length == 0)
        {
            _windows.ShowInformation("Nothing to export", "These two backups are identical, so there's no difference to save.");
            return;
        }

        var dialogPath = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(Title: "Export comparison", Filter: "Diff files (*.diff)|*.diff|Patch files (*.patch)|*.patch|All files (*.*)|*.*", FileName: UnimusExport.FileNameFor(Name, revised.Backup.ValidSinceUtc?.ToLocalTime(), ".diff")));

        if (dialogPath is not null)
        {
            // UTF-8 without a BOM - a BOM ahead of "---" can stop patch tools
            // recognising the header.
            WriteExport(dialogPath, () => File.WriteAllText(dialogPath, text, new System.Text.UTF8Encoding(false)));
        }
    }

    private void WriteExport(string path, Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not export Unimus config to {Path}", path);
            _windows.ShowError("Export failed", ex.Message);
        }
    }

    private async Task DiffAsync(UnimusBackupItemViewModel a, UnimusBackupItemViewModel b)
    {
        // Always original-then-revised by date, regardless of the order the
        // two rows were clicked in.
        var (orig, rev) = a.Backup.ValidSince <= b.Backup.ValidSince ? (a, b) : (b, a);

        IsDiffing = true;
        ConfigErrorMessage = null;
        SelectedBackup = null;
        ClearDiff();
        ConfigLines = null;

        try
        {
            var diff = await _unimus.GetDiffAsync(orig.Id, rev.Id, _loadCts.Token).ConfigureAwait(true);
            _currentDiff = diff ?? new UnimusBackupDiff();
            _diffOriginal = orig;
            _diffRevised = rev;
            DiffHeaderText = $"{orig.DateText}  →  {rev.DateText}";
            RenderDiff();
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (UnimusApiException ex)
        {
            _logger.LogWarning(ex, "Could not diff Unimus backups {Orig}/{Rev} for device {DeviceId}", orig.Id, rev.Id, _deviceId);
            ConfigErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsDiffing = false;
        }
    }

    private async Task BackupNowAsync()
    {
        if (_unimusDeviceId is not { } unimusId)
        {
            return;
        }

        IsBackingUpNow = true;

        try
        {
            var result = await _unimus.TriggerBackupAsync(unimusId, _loadCts.Token).ConfigureAwait(true);
            _windows.ShowInformation(
                "Backup requested",
                result.WasAccepted
                    ? "Unimus has queued a backup for this device. Refresh this tab in a moment to see it once it completes."
                    : "Unimus did not accept the backup request - the device may be unmanaged there.");
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (UnimusApiException ex)
        {
            _logger.LogWarning(ex, "Could not trigger a Unimus backup for device {DeviceId}", _deviceId);
            _windows.ShowError("Backup failed", ex.ToUserMessage());
        }
        finally
        {
            IsBackingUpNow = false;
        }
    }

    // -------------------------------------------------------------------- edit

    /// <summary>What's wrong in the Edit form (#43).</summary>
    public FieldErrors Errors { get; }

    /// <summary>Raised when Save found something to correct, for the Edit form to move to it.</summary>
    public event EventHandler? EditNeedsCorrection;

    bool INotifyDataErrorInfo.HasErrors => Errors.Any;

    IEnumerable INotifyDataErrorInfo.GetErrors(string? propertyName) => Errors.Get(propertyName);

    event EventHandler<DataErrorsChangedEventArgs>? INotifyDataErrorInfo.ErrorsChanged
    {
        add => Errors.Changed += value;
        remove => Errors.Changed -= value;
    }

    /// <summary>LibreNMS doesn't say what it has, so changed credentials have to be complete.</summary>
    private bool ChecksEditSnmp => EditChangeSnmp && EditIsSnmpEnabled;

    /// <summary>A value LibreNMS already has isn't sent, so it never stops the rest being saved.</summary>
    private static string? IfChanged(string value, string? saved, Func<string, string?> check)
        => value.Trim() == (saved ?? string.Empty) ? null : check(value);

    private void SetSnmpField(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
    {
        if (SetProperty(ref field, value, propertyName))
        {
            Errors.Edited(propertyName);
        }
    }

    public IReadOnlyList<string> AuthAlgorithms => DeviceFieldRules.AuthAlgorithms;

    public IReadOnlyList<string> PrivacyAlgorithms => DeviceFieldRules.PrivacyAlgorithms;

    /// <summary>
    /// A draft copy of the fields LibreNMS lets you change via update_device_field
    /// (plus a rename, a distinct operation - see <see cref="SaveEditAsync"/>),
    /// separate from the live <see cref="Location"/>/etc. so switching to the
    /// Edit section always starts from the current values (see
    /// <see cref="SelectEdit"/>) without the raw device text properties
    /// elsewhere in this view model needing to become editable themselves.
    /// </summary>
    public string EditHostname
    {
        get => _editHostname;
        set
        {
            if (SetProperty(ref _editHostname, value))
            {
                Errors.Edited(nameof(EditHostname));
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>
    /// Changing this away from the device's current Location automatically
    /// ticks <see cref="EditOverrideSysLocation"/> - editing the field is a
    /// clear signal you want it to actually take effect, and forgetting to
    /// also tick the override otherwise means the typed value is silently
    /// ignored in favour of the device's own reported sysLocation. Never
    /// auto-unticks: once on, staying on is the safer default.
    /// </summary>
    public string EditLocation
    {
        get => _editLocation;
        set
        {
            if (SetProperty(ref _editLocation, value))
            {
                if (value.Trim() != (_device?.Location ?? string.Empty))
                {
                    EditOverrideSysLocation = true;
                }

                Errors.Edited(nameof(EditLocation));
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>
    /// Saved as <c>display_template</c>, not <c>display</c> - see
    /// <see cref="Device.DisplayTemplate"/>'s remarks. Overrides the display
    /// name shown throughout the app - see <see cref="DeviceNameStyle"/>,
    /// which already prefers <see cref="Device.Display"/> over sysName/hostname
    /// once set.
    /// </summary>
    public string EditDisplayName
    {
        get => _editDisplayName;
        set
        {
            if (SetProperty(ref _editDisplayName, value))
            {
                Errors.Edited(nameof(EditDisplayName));
                OnEditFieldChanged();
            }
        }
    }

    public string EditType
    {
        get => _editType;
        set
        {
            if (SetProperty(ref _editType, value))
            {
                Errors.Edited(nameof(EditType));
                OnEditFieldChanged();
            }
        }
    }

    public string EditPurpose
    {
        get => _editPurpose;
        set
        {
            if (SetProperty(ref _editPurpose, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Forces <see cref="EditLocation"/> to win over the device's own reported sysLocation.</summary>
    public bool EditOverrideSysLocation
    {
        get => _editOverrideSysLocation;
        set
        {
            if (SetProperty(ref _editOverrideSysLocation, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Same auto-tick behaviour as <see cref="EditLocation"/>/<see cref="EditOverrideSysLocation"/>, for the sysContact equivalent.</summary>
    public string EditContact
    {
        get => _editContact;
        set
        {
            if (SetProperty(ref _editContact, value))
            {
                if (value.Trim() != (_device?.Contact ?? string.Empty))
                {
                    EditOverrideSysContact = true;
                }

                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Forces <see cref="EditContact"/> to win over the device's own reported sysContact, mirroring <see cref="EditOverrideSysLocation"/>.</summary>
    public bool EditOverrideSysContact
    {
        get => _editOverrideSysContact;
        set
        {
            if (SetProperty(ref _editOverrideSysContact, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>
    /// False on LibreNMS 26.10, whose device resource leaves the sysContact
    /// override out (DashyNMS/core#8): it's shown as unknown, can't be
    /// changed here, and is never written back from a default.
    /// </summary>
    public bool IsSysContactOverrideKnown => _device?.IsSysContactOverrideKnown ?? true;

    public string EditNotes
    {
        get => _editNotes;
        set
        {
            if (SetProperty(ref _editNotes, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Stops polling (and therefore alerting) for this device entirely.</summary>
    public bool EditDisabled
    {
        get => _editDisabled;
        set
        {
            if (SetProperty(ref _editDisabled, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Keeps polling, but suppresses alerts for this device.</summary>
    public bool EditIgnore
    {
        get => _editIgnore;
        set
        {
            if (SetProperty(ref _editIgnore, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Excludes this device from fleet-wide up/down availability figures without affecting polling or alerting.</summary>
    public bool EditIgnoreStatus
    {
        get => _editIgnoreStatus;
        set
        {
            if (SetProperty(ref _editIgnoreStatus, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>
    /// Always has at least <see cref="DefaultPollerGroup"/>; whatever else
    /// LibreNMS reports gets appended the first time the Edit section is
    /// opened (see <see cref="SelectEdit"/>) - loaded lazily rather than for
    /// every Device Details window, since most opens never visit Edit.
    /// </summary>
    public ObservableCollection<PollerGroup> PollerGroups { get; }

    public PollerGroup SelectedPollerGroup
    {
        get => _selectedPollerGroup;
        set
        {
            if (SetProperty(ref _selectedPollerGroup, value))
            {
                OnEditFieldChanged();
            }
        }
    }

    /// <summary>Suggestions for <see cref="EditSnmpOs"/> - see AddDeviceViewModel.KnownOperatingSystems for the same idea/reasoning.</summary>
    public ObservableCollection<string> KnownOperatingSystems { get; } = new() { "ping" };

    // ---------------------------------------------------------- SNMP editing

    /// <summary>
    /// Gates the whole SNMP sub-form: unchecked (the default every time Edit
    /// opens), none of the SNMP fields below are sent on Save regardless of
    /// their values. LibreNMS's read API does not return stored SNMP
    /// credentials (nor should a UI echo secrets back), so this form can only
    /// ever set new values, never show current ones - without this gate,
    /// saving the Edit form for an unrelated reason (e.g. just Location)
    /// could silently blank out or reset a device's working SNMP config.
    /// </summary>
    public bool EditChangeSnmp
    {
        get => _editChangeSnmp;
        set
        {
            if (SetProperty(ref _editChangeSnmp, value))
            {
                OnPropertyChanged(nameof(ShowSnmpEditFields));
                Errors.Edited(nameof(EditChangeSnmp));
                OnEditFieldChanged();
            }
        }
    }

    public bool ShowSnmpEditFields => EditChangeSnmp;

    public bool EditIsSnmpEnabled
    {
        get => !_editIsPingOnly;
        set { if (value) SetEditPingOnly(false); }
    }

    public bool EditIsPingOnly
    {
        get => _editIsPingOnly;
        set { if (value) SetEditPingOnly(true); }
    }

    public bool ShowEditSnmpFields => EditIsSnmpEnabled;

    public bool ShowEditPingOnlyFields => EditIsPingOnly;

    private void SetEditPingOnly(bool pingOnly)
    {
        if (_editIsPingOnly == pingOnly)
        {
            return;
        }

        _editIsPingOnly = pingOnly;
        OnPropertyChanged(nameof(EditIsSnmpEnabled));
        OnPropertyChanged(nameof(EditIsPingOnly));
        OnPropertyChanged(nameof(ShowEditSnmpFields));
        OnPropertyChanged(nameof(ShowEditPingOnlyFields));
        Errors.Edited(nameof(EditIsPingOnly));
    }

    public bool EditIsSnmpV2c
    {
        get => _editIsSnmpV2c;
        set { if (value) SetEditSnmpVersion(v2c: true); }
    }

    public bool EditIsSnmpV1
    {
        get => _editIsSnmpV1;
        set { if (value) SetEditSnmpVersion(v1: true); }
    }

    public bool EditIsSnmpV3
    {
        get => _editIsSnmpV3;
        set { if (value) SetEditSnmpVersion(v3: true); }
    }

    public bool ShowEditCommunity => EditIsSnmpV1 || EditIsSnmpV2c;

    public bool ShowEditV3Fields => EditIsSnmpV3;

    private void SetEditSnmpVersion(bool v2c = false, bool v1 = false, bool v3 = false)
    {
        _editIsSnmpV2c = v2c;
        _editIsSnmpV1 = v1;
        _editIsSnmpV3 = v3;

        OnPropertyChanged(nameof(EditIsSnmpV2c));
        OnPropertyChanged(nameof(EditIsSnmpV1));
        OnPropertyChanged(nameof(EditIsSnmpV3));
        OnPropertyChanged(nameof(ShowEditCommunity));
        OnPropertyChanged(nameof(ShowEditV3Fields));
        Errors.Edited(nameof(EditIsSnmpV3));
    }

    public string EditCommunity
    {
        get => _editCommunity;
        set => SetSnmpField(ref _editCommunity, value);
    }

    public string EditAuthLevel
    {
        get => _editAuthLevel;
        set => SetSnmpField(ref _editAuthLevel, value);
    }

    public string EditAuthName
    {
        get => _editAuthName;
        set => SetSnmpField(ref _editAuthName, value);
    }

    public string EditAuthPass
    {
        get => _editAuthPass;
        set => SetSnmpField(ref _editAuthPass, value);
    }

    public string EditAuthAlgo
    {
        get => _editAuthAlgo;
        set => SetProperty(ref _editAuthAlgo, value);
    }

    public string EditCryptoPass
    {
        get => _editCryptoPass;
        set => SetSnmpField(ref _editCryptoPass, value);
    }

    public string EditCryptoAlgo
    {
        get => _editCryptoAlgo;
        set => SetProperty(ref _editCryptoAlgo, value);
    }

    /// <summary>Ping-only OS short name - see AddDeviceViewModel.Os for the same idea at add time.</summary>
    public string EditSnmpOs
    {
        get => _editSnmpOs;
        set => SetSnmpField(ref _editSnmpOs, value);
    }

    public string EditSysNameOverride
    {
        get => _editSysNameOverride;
        set => SetSnmpField(ref _editSysNameOverride, value);
    }

    public string EditHardwareOverride
    {
        get => _editHardwareOverride;
        set => SetProperty(ref _editHardwareOverride, value);
    }

    public string EditPort
    {
        get => _editPort;
        set => SetSnmpField(ref _editPort, value);
    }

    public string EditTransport
    {
        get => _editTransport;
        set => SetProperty(ref _editTransport, value);
    }

    public bool IsSavingEdit
    {
        get => _isSavingEdit;
        private set
        {
            if (SetProperty(ref _isSavingEdit, value))
            {
                SaveEditCommand.RaiseCanExecuteChanged();
                DiscardEditCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(ShowEditCleanState));
            }
        }
    }

    /// <summary>True when at least one Edit field differs from the device's saved state (#668).</summary>
    public bool HasUnsavedEditChanges => GetChangedEditFieldNames().Count > 0;

    /// <summary>Short summary of which Edit fields changed, shown beside the sticky footer's badge (#668).</summary>
    public string EditChangesSummary
    {
        get
        {
            var changed = GetChangedEditFieldNames();
            return changed.Count switch
            {
                0 => string.Empty,
                1 => $"{changed[0]} changed",
                _ => $"{changed[0]} and {changed.Count - 1} more changed",
            };
        }
    }

    /// <summary>Full newline-separated list of changed fields for the sticky footer's summary tooltip (#668).</summary>
    public string? EditChangesTooltip
    {
        get
        {
            var changed = GetChangedEditFieldNames();
            return changed.Count > 1 ? string.Join(Environment.NewLine, changed) : null;
        }
    }

    /// <summary>True when no changes, save-in-progress or success pill is occupying the sticky footer's left status area.</summary>
    public bool ShowEditCleanState => !HasUnsavedEditChanges && !IsSavingEdit && !HasEditSuccess;

    public string? EditErrorMessage
    {
        get => _editErrorMessage;
        private set
        {
            if (SetProperty(ref _editErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasEditError));
            }
        }
    }

    public bool HasEditError => !string.IsNullOrEmpty(_editErrorMessage);

    public string? EditSuccessMessage
    {
        get => _editSuccessMessage;
        private set
        {
            if (SetProperty(ref _editSuccessMessage, value))
            {
                OnPropertyChanged(nameof(HasEditSuccess));
                OnPropertyChanged(nameof(ShowEditCleanState));
            }
        }
    }

    public bool HasEditSuccess => !string.IsNullOrEmpty(_editSuccessMessage);

    // ------------------------------------------------------------------ port graphs (#8)

    /// <summary>The picked port's graphs - traffic, packets and errors - under the Ports table.</summary>
    public PortGraphsPanelViewModel PortGraphs { get; }

    /// <summary>The port picked in the Ports table - its graphs show underneath. A search that hides its row leaves them up until another is picked.</summary>
    public PortItemViewModel? SelectedPort
    {
        get => PortSelection.Chosen;
        set => PortSelection.Chosen = value;
    }

    /// <summary>What the Ports table's selection binds to.</summary>
    public KeptSelection<PortItemViewModel> PortSelection { get; }

    private void OnSelectedPortChanged()
    {
        OnPropertyChanged(nameof(SelectedPort));
        PortCards.MarkSelected(SelectedPort);

        if (SelectedPort is not { } port)
        {
            PortGraphs.Clear();
            return;
        }

        PortGraphs.Show(_deviceId, port.Model.IfName, port.DisplayName, PortSubtitle(port), portId: port.Model.PortId);
    }

    private static string PortSubtitle(PortItemViewModel port) => port.SecondaryName is { } alias ? " - " + alias : string.Empty;

    /// <summary>Changes the picked port's description, then shows it without reading every port again (#839).</summary>
    private void EditPortDescription(int portId)
    {
        if (Ports.FirstOrDefault(p => p.Model.PortId == portId) is not { } port
            || _windows.ShowEditPortDescriptionDialog(portId, port.DisplayName, Name) is not { } edit)
        {
            return;
        }

        _portEdits.Add(portId, edit);

        // The ports may have been loaded again while the dialog was open.
        if (Ports.FirstOrDefault(p => p.Model.PortId == portId) is { } current)
        {
            current.SetDescription(edit.Text);
            if (ReferenceEquals(current, SelectedPort))
            {
                PortGraphs.Subtitle = PortSubtitle(current);
            }

            // The search looks at descriptions.
            if (!string.IsNullOrWhiteSpace(PortSearchText))
            {
                OnPortFilterChanged();
            }
        }
    }

    /// <summary>A port asked for (from a Top widget) before the ports had loaded - picked once they do.</summary>
    private int? _portToSelect;

    /// <summary>Shows the Ports section with <paramref name="portId"/> picked, and its graphs underneath - now if the ports have loaded, otherwise as soon as they do.</summary>
    public void ShowPort(int portId)
    {
        SelectedSection = DeviceDetailSection.Ports;
        if (Ports.FirstOrDefault(p => p.Model.PortId == portId) is { } loaded)
        {
            if (!PortStates.Matches(loaded))
            {
                PortStates.ShowAll();
            }

            SelectedPort = loaded;
            return;
        }

        _portToSelect = portId;
    }

    /// <summary>Shows the Transceivers section with the module at <paramref name="entityPhysicalIndex"/> picked, once it has loaded (#755).</summary>
    public void ShowTransceiver(int? entityPhysicalIndex)
    {
        SelectedSection = DeviceDetailSection.Transceivers;
        if (entityPhysicalIndex is { } index)
        {
            Transceivers.Select(index);
        }
    }

    // ------------------------------------------------------------------ navigation (#58)

    /// <summary>The window's back/forward history - shared by every device the window shows, set by the window's host.</summary>
    public DeviceBrowseHistory? History
    {
        get => _history;
        set => SetProperty(ref _history, value);
    }

    private DeviceBrowseHistory? _history;

    /// <summary>A link here asked to open another device in this same window - the host does it (see <see cref="Services.WindowService"/>).</summary>
    public event EventHandler<int>? OpenDeviceRequested;

    /// <summary>
    /// Follows a link to another device (a neighbour on the Ports tab): in
    /// this window, with the way back, as a browser would - or, Ctrl held,
    /// in a window of its own.
    /// </summary>
    public void OpenRelatedDevice(int deviceId)
    {
        if (OpenDeviceRequested is null || UiPlatform.Keyboard.IsControlDown)
        {
            _windows.ShowDeviceDetail(deviceId);
            return;
        }

        OpenDeviceRequested.Invoke(this, deviceId);
    }

    // ------------------------------------------------------------------ device

    public int DeviceId => _deviceId;

    public SpotlightOption? IntelligenceLocation => _device?.LocationId is int id && id > 0
        ? IntelligenceObjectTargets.Create(new("location", id), Location) : null;

    public string Name => _device is null
        ? $"Device {_deviceId}"
        : _settings.Current.DeviceNameStyle.Resolve(_device, _device.Hostname);

    public string? AlternateName => _device is null
        ? null
        : _settings.Current.DeviceNameStyle.ResolveSecondary(_device, _device.Hostname, Name);

    public bool HasAlternateName => AlternateName is not null;

    /// <summary>
    /// The Overview's "Also known as" line (#219): the device's other names,
    /// only those that differ from <see cref="Name"/> by more than case or a
    /// domain suffix, without saying which field each came from. Null when
    /// there's nothing to add.
    /// </summary>
    public string? AlsoKnownAs
    {
        get
        {
            var names = DeviceNameStyleExtensions.AlsoKnownAs(_device, Name);
            return names.Count == 0 ? null : string.Join(", ", names);
        }
    }

    public bool HasAlsoKnownAs => AlsoKnownAs is not null;

    /// <summary>Which name is which, for anyone who needs it: "Hostname: …", "sysName: …", "Display name: …", one per line.</summary>
    public string? AlsoKnownAsToolTip => _device is null
        ? null
        : string.Join(Environment.NewLine, new (string Label, string? Value)[]
            {
                ("Hostname", _device.Hostname),
                ("sysName", _device.SysName),
                ("Display name", _device.Display),
            }
            .Where(n => !string.IsNullOrWhiteSpace(n.Value))
            .Select(n => $"{n.Label}: {n.Value!.Trim()}"));

    /// <summary>The raw SNMP system description, e.g. "Onyx,SN2010M,SWv3.10.4408" - shown under the device name, matching where LibreNMS's own device page puts it.</summary>
    public string? SysDescr => string.IsNullOrWhiteSpace(_device?.SysDescr) ? null : _device.SysDescr;

    public bool HasSysDescr => SysDescr is not null;

    public DeviceState State => _isUnderMaintenance ? DeviceState.Maintenance : _device?.State ?? DeviceState.Down;

    public string StateText => State.ToDisplayString();

    private DeviceStateChange? _stateChange;
    private bool _hasPolledState;

    /// <summary>The last change of status while the window has been open, for the header to show happening (#834).</summary>
    public DeviceStateChange? StateChange
    {
        get => _stateChange;
        private set => SetProperty(ref _stateChange, value);
    }

    /// <summary>The state as a colour - the Neighbours graph's centre node.</summary>
    public AlertSeverity StateSeverity => State switch
    {
        DeviceState.Up => AlertSeverity.Ok,
        DeviceState.Down => AlertSeverity.Critical,
        DeviceState.Maintenance => AlertSeverity.Warning,
        _ => AlertSeverity.Unknown,
    };

    public string Ip => Blank(_device?.Ip);

    /// <summary>
    /// What "Open in" (<see cref="OpenExternal"/>) targets: the device's own
    /// IP if LibreNMS has one, falling back to its hostname - never the
    /// display <see cref="Name"/>, which can be a sysName or custom display
    /// string that would not resolve as a network address at all.
    /// </summary>
    private string? OpenTarget => !string.IsNullOrWhiteSpace(_device?.Ip)
        ? _device!.Ip
        : (!string.IsNullOrWhiteSpace(_device?.Hostname) ? _device!.Hostname : null);

    /// <summary>Gates the three "Open in" commands - nothing to open in without a real address.</summary>
    public bool CanOpenExternally => OpenTarget is not null;

    public string Os => Blank(_device?.Os);

    public string Hardware => Blank(_device?.Hardware);

    public string Location => Blank(_device?.Location);

    /// <summary>Whether Location is a real value rather than the "-" placeholder - gates <see cref="ShowDevicesForLocationCommand"/>, since there is nothing useful to filter the Devices tab down to otherwise.</summary>
    public bool HasLocation => !string.IsNullOrWhiteSpace(_device?.Location);

    /// <summary>LibreNMS's own type values are lowercase ("network", "wireless", ...) - capitalised here to match how the Devices tab's type filter already displays them.</summary>
    public string Type => TitleCase(_device?.Type);

    /// <summary>The device's own logo for the header, standing in for the type symbol once it's loaded (#555).</summary>
    public DeviceLogoViewModel HeaderLogo { get; }

    public string UptimeText => _device is { State: DeviceState.Up } d ? FormatUptime(d.Uptime) : "-";

    // ------------------------------------------------------- down time (#687)

    /// <summary>When the outage still open began, from LibreNMS's outage log; null if up or not known.</summary>
    private DateTime? _downSince;

    /// <summary>Down, and not just in maintenance: the second tile then says for how long.</summary>
    public bool IsDown => State == DeviceState.Down;

    /// <summary>
    /// The second tile's figure: the uptime, or for a down device how long
    /// it has been down - "Down 13h 4m" - since that's the headline (#687).
    /// </summary>
    public string UptimeTileValue => !IsDown
        ? UptimeText
        : _downSince is { } since
            ? $"Down {DurationFormat.Format(DateTime.Now - ToLocal(since))}"
            : "Down";

    /// <summary>The second tile's label: "Uptime", or "Since 29 Nov 12:03 · last uptime 41d 2h".</summary>
    public string UptimeTileLabel
    {
        get
        {
            if (!IsDown)
            {
                return "Uptime";
            }

            var parts = new List<string>
            {
                _downSince is { } since
                    ? $"Since {ToLocal(since).ToString("d MMM HH:mm", CultureInfo.CurrentCulture)}"
                    : "Start not known yet",
            };
            if (_device?.Uptime is > 0 and var uptime)
            {
                parts.Add($"last uptime {FormatUptime(uptime)}");
            }

            return string.Join(" · ", parts);
        }
    }

    public AlertSeverity UptimeTileSeverity => IsDown ? AlertSeverity.Critical : AlertSeverity.Ok;

    /// <summary>The tile's spoken name: "Down 13h 4m, since 29 Nov 12:03, open the graphs".</summary>
    public string UptimeTileName => $"{UptimeTileValue}, {UptimeTileLabel}, open the graphs";

    /// <summary>"Active alert" for one, "Active alerts" otherwise - the fourth tile's label.</summary>
    public string ActiveAlertsTileWord => ActiveAlerts.Count == 1 ? "Active alert" : "Active alerts";

    public string ActiveAlertsTileLabel => $"{ActiveAlerts.Count} {ActiveAlertsTileWord.ToLowerInvariant()}";

    /// <summary>A critical alert is open: the alerts card takes the critical edge.</summary>
    public bool HasActiveCritical => ActiveCriticalCount > 0;

    /// <summary>LibreNMS's outage times are UTC unless stated; shown in local time.</summary>
    private static DateTime ToLocal(DateTime time) => time.Kind == DateTimeKind.Local ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc).ToLocalTime();

    private void RaiseUptimeTile()
    {
        OnPropertyChanged(nameof(IsDown));
        OnPropertyChanged(nameof(UptimeTileValue));
        OnPropertyChanged(nameof(UptimeTileLabel));
        OnPropertyChanged(nameof(UptimeTileSeverity));
        OnPropertyChanged(nameof(UptimeTileName));
    }

    // ------------------------------------------------------- overview cards

    /// <summary>The header tile's icon, by device type (Segoe Fluent glyph).</summary>
    public string TypeGlyph => (_device?.Type ?? string.Empty).ToLowerInvariant() switch
    {
        "server" => "",
        "wireless" => "",
        "firewall" => "",
        "power" => "",
        "storage" => "",
        "printer" => "",
        "appliance" or "workstation" => "",
        _ => "",
    };

    /// <summary>Under the device's name: "C9300-48P · iosxe · 192.0.2.10", leaving out whatever isn't known.</summary>
    public string HeroSubtitle => string.Join(" · ", new[] { _device?.Hardware, _device?.Os, _device?.Ip }
        .Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>The Ports up tile: "46 / 52".</summary>
    public string PortsUpText => $"{PortsUpCount} / {Ports.Count}";

    /// <summary>The Availability donut's filled share, 0-1.</summary>
    public double Availability30DayFraction => Math.Clamp((_availability30Day ?? 0) / 100.0, 0, 1);

    /// <summary>The availability tile and donut's colour: green from 99.9%, amber from 99%, red below.</summary>
    public AlertSeverity AvailabilityTileSeverity => _availability30Day switch
    {
        null => AlertSeverity.Unknown,
        >= 99.9 => AlertSeverity.Ok,
        >= 99 => AlertSeverity.Warning,
        _ => AlertSeverity.Critical,
    };

    /// <summary>The Ports up tile: green with every port up, amber with any down.</summary>
    public AlertSeverity PortsTileSeverity => PortsDownCount > 0 ? AlertSeverity.Warning : AlertSeverity.Ok;

    /// <summary>The Active alerts tile: red with any critical, amber with warnings, green with none.</summary>
    public AlertSeverity AlertsTileSeverity => ActiveCriticalCount > 0
        ? AlertSeverity.Critical
        : ActiveAlerts.Count > 0 ? AlertSeverity.Warning : AlertSeverity.Ok;

    public bool HasOverviewResources => OverviewResources.Count > 0;

    public bool HasOverviewPorts => Ports.Any(p => p.TotalRate > 0);

    /// <summary>The Sensors card's note: "14 · 1 warning".</summary>
    public string SensorsCardNote => string.IsNullOrWhiteSpace(SensorAlertSummaryText)
        ? Sensors.Count.ToString(CultureInfo.CurrentCulture)
        : $"{Sensors.Count} · {SensorAlertSummaryText}";

    /// <summary>The five ports moving the most traffic, in and out together.</summary>
    public IReadOnlyList<PortItemViewModel> OverviewPorts => Ports
        .Where(p => p.TotalRate > 0)
        .OrderByDescending(p => p.TotalRate)
        .Take(5)
        .ToList();

    /// <summary>The device's sensors worth a look first: the worst state, then the order they're listed in.</summary>
    public IReadOnlyList<SensorItemViewModel> OverviewSensors => Sensors
        .Select((sensor, index) => (sensor, index))
        .OrderByDescending(x => x.sensor.Severity)
        .ThenBy(x => x.index)
        .Select(x => x.sensor)
        .Take(4)
        .ToList();

    /// <summary>CPU, memory, the fullest disk and the PoE budget, as bars, in the colours the Resources page gives them (#696).</summary>
    public IReadOnlyList<OverviewResourceRow> OverviewResources
    {
        get
        {
            var rows = new List<OverviewResourceRow>();
            if (CpuUsagePercent is { } cpu)
            {
                // An average of several processors is judged by the strictest limit any of them has.
                rows.Add(OverviewResourceRow.Percent("CPU", cpu, ResourceSeverity.Evaluate(cpu, Processors.Min(p => p.WarningPercent), warnWhenUnset: false)));
            }

            if (OverviewMempool is { } memory)
            {
                rows.Add(OverviewResourceRow.Percent("Memory", memory.UsagePercent, memory.Severity));
            }

            if (Storage.MaxBy(s => s.UsagePercent) is { } disk)
            {
                rows.Add(OverviewResourceRow.Percent("Storage", disk.UsagePercent, disk.Severity));
            }

            foreach (var poe in PoeBudgets.Take(2))
            {
                rows.Add(new OverviewResourceRow(PoeBudgets.Count > 1 ? $"PoE · {poe.Label}" : "PoE budget", poe.UsageText, poe.UsagePercent / 100.0, poe.Severity));
            }

            return rows;
        }
    }

    // ------------------------------------------------------- additional details

    /// <summary>
    /// Inventory/identity fields LibreNMS's own device page shows but this
    /// app did not yet - each conditionally shown (see the matching HasX
    /// property below) rather than falling back to "-" like Ip/Os/Hardware
    /// above, since most devices leave several of these unset and a card
    /// full of dashes would be pure noise.
    /// </summary>
    public string? Serial => string.IsNullOrWhiteSpace(_device?.Serial) ? null : _device.Serial;

    public bool HasSerial => Serial is not null;

    public string? Contact => string.IsNullOrWhiteSpace(_device?.Contact) ? null : _device.Contact;

    public bool HasContact => Contact is not null;

    public string? SysObjectId => string.IsNullOrWhiteSpace(_device?.SysObjectId) ? null : _device.SysObjectId;

    public bool HasSysObjectId => SysObjectId is not null;

    private readonly IDependencies? _dependencies;

    /// <summary>The Overview's piece of the Dependencies map (#306, #308); null when nothing supplies dependencies.</summary>
    public DeviceDependenciesViewModel? DependencyCard { get; }

    /// <summary>What it depends on, for the Edit form to name (#306).</summary>
    public string DependencyParentsText { get; private set; } = string.Empty;

    /// <summary>Its parents save on their own, from the same dialog as the Dependencies page.</summary>
    public RelayCommand EditParentsCommand { get; }

    /// <summary>Whether the Edit form can say what it depends on: not until the device list is here, nor when LibreNMS doesn't report it.</summary>
    public bool CanShowDependencies => _dependencies is { HasLoaded: true, IsReported: true };

    private void OnDependenciesChanged(object? sender, EventArgs e) => RefreshDependencies();

    private void RefreshDependencies()
    {
        if (_dependencies is { } dependencies)
        {
            var parents = DependencyItemViewModel.Links(dependencies, dependencies.Tree.ParentsOf(_deviceId));
            DependencyParentsText = parents.Count == 0 ? "None" : string.Join(", ", parents.Select(p => p.Name));
        }

        OnPropertyChanged(nameof(DependencyParentsText));
        OnPropertyChanged(nameof(CanShowDependencies));
        EditParentsCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Elapsed time since LibreNMS added this device, e.g. "36d 4h ago" -
    /// same compact style as <see cref="UptimeText"/>/alert ages elsewhere in
    /// this app, not LibreNMS's own spelled-out "1 month ago" wording.
    /// Converted from server time per Settings' "server stores timestamps in
    /// UTC" (<see cref="ServerTime"/>, #150), like every other LibreNMS
    /// datetime shown in this window.
    /// </summary>
    public string? InsertedText => _device?.Inserted is { } t ? DurationFormat.Format(ServerTime.Age(t, _settings.Current.ServerTimestampsAreUtc)) + " ago" : null;

    public bool HasInserted => InsertedText is not null;

    /// <summary>When LibreNMS last ran full discovery (not just a poll) against this device - see <see cref="InsertedText"/>'s remarks on formatting and timezone.</summary>
    public string? LastDiscoveredText => _device?.LastDiscovered is { } t ? DurationFormat.Format(ServerTime.Age(t, _settings.Current.ServerTimestampsAreUtc)) + " ago" : null;

    public bool HasLastDiscovered => LastDiscoveredText is not null;

    /// <summary>"2 min ago · took 1.7 s" - when LibreNMS last polled this device and how long it took (#190).</summary>
    public string? LastPolledText => _device?.LastPolled is { } t
        ? DurationFormat.Format(ServerTime.Age(t, _settings.Current.ServerTimestampsAreUtc)) + " ago"
            + (_device.LastPolledTimeTaken is { } taken ? " · took " + taken.ToString("0.0", CultureInfo.CurrentCulture) + " s" : string.Empty)
        : null;

    public bool HasLastPolled => LastPolledText is not null;

    /// <summary>Whether the Overview's "Technical" card has anything to show at all - it should not appear as an empty card for a device with none of Object ID/Serial. Location/Contact and Uptime/Device-added/Last-discovered have their own cards, but never hide entirely, since Location and Uptime always show something (even just "-").</summary>
    public bool HasTechnicalDetails => HasSysObjectId || HasSerial;

    /// <summary>
    /// Closes this window and jumps to the Devices tab isolated down to this
    /// device's own location, discarding whatever filters were already set
    /// there - a location is a physical grouping devices actually share, so
    /// "show me the rest of what's here" is the useful action, not "add this
    /// to whatever I already had selected".
    /// </summary>
    private void ShowDevicesForLocation()
    {
        if (string.IsNullOrWhiteSpace(_device?.Location))
        {
            return;
        }

        _windows.ShowDevicesFilteredByLocation(_device.Location);
        _windows.CloseDeviceDetail(_deviceId);
    }

    /// <summary>
    /// Builds a "{scheme}://{OpenTarget}" URI and hands it to whatever the OS
    /// has registered for that scheme (see <see cref="IWindowService.OpenExternalTool"/>)
    /// - DashyNMS does not bundle a web/telnet/ssh client of its own.
    /// </summary>
    private void OpenExternal(string scheme)
    {
        if (OpenTarget is not { } target || !Uri.TryCreate($"{scheme}://{target}", UriKind.Absolute, out var uri))
        {
            return;
        }

        _windows.OpenExternalTool(uri);
    }

    /// <summary>True once the shared device monitor has actually reported on this device at least once.</summary>
    public bool HasLoaded => _device is not null;

    /// <summary>True until the first device poll lands, so the header can say so instead of showing blank fields.</summary>
    public bool IsLoadingDevice => !HasLoaded;

    public bool HasSensors => Sensors.Count > 0;

    /// <summary>True until the shared sensor monitor has reported on this device at least once - distinguishes "still loading" from "confirmed no sensors" below.</summary>
    public bool IsLoadingSensors => !_hasLoadedSensors;

    /// <summary>Shown once loading has finished and the device genuinely has no sensors - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowSensorsEmptyMessage => !IsLoadingSensors && !HasSensors;

    public int SensorWarningCount => Sensors.Count(s => s.Severity == AlertSeverity.Warning);

    public int SensorCriticalCount => Sensors.Count(s => s.Severity == AlertSeverity.Critical);

    /// <summary>"2 critical, 1 warning", or empty when nothing is out of range - a quick-glance summary for the Overview card.</summary>
    public string SensorAlertSummaryText
    {
        get
        {
            var parts = new List<string>();
            if (SensorCriticalCount > 0) parts.Add($"{SensorCriticalCount} critical");
            if (SensorWarningCount > 0) parts.Add($"{SensorWarningCount} warning");
            return string.Join(", ", parts);
        }
    }

    public bool HasAlertHistory => AlertHistory.Count > 0;

    /// <summary>True until alert history has actually been fetched at least once - distinguishes "still loading" from "confirmed no history" below.</summary>
    public bool IsLoadingAlertHistory => !_hasLoadedAlertHistory;

    /// <summary>Shown once loading has finished and the device genuinely has no alert history.</summary>
    public bool ShowNoAlertHistoryMessage => !IsLoadingAlertHistory && !HasAlertHistory;

    public bool HasEventLog => EventLog.Count > 0;

    /// <summary>True until the event log has actually been fetched at least once - distinguishes "still loading" from "confirmed no entries" below.</summary>
    public bool IsLoadingEventLog => !_hasLoadedEventLog;

    /// <summary>True once <see cref="EventLogView"/> has something to show - false either for a device with no event log at all, or one where <see cref="EventLogSearchText"/> currently matches none.</summary>
    public bool HasVisibleEventLog => EventLogView.Cast<object>().Any();

    /// <summary>Shown once loading has finished and the device genuinely has no event log entries - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowEventLogEmptyMessage => !IsLoadingEventLog && !HasEventLog;

    /// <summary>Shown once loaded, when the device has event log entries but the current search matched none of them.</summary>
    public bool ShowEventLogNoMatchesMessage => !IsLoadingEventLog && HasEventLog && !HasVisibleEventLog;

    /// <summary>
    /// True once ports have actually been fetched and the device reports at
    /// least one - many devices (UPS units, cameras, appliances) have no SNMP
    /// interfaces at all, so the Ports tab only shows up for devices that have them.
    /// </summary>
    public bool HasPorts => Ports.Count > 0;

    /// <summary>True until Ports has actually been fetched at least once - distinguishes "still loading" from "confirmed no ports" below.</summary>
    public bool IsLoadingPorts => !_hasLoadedPorts;

    /// <summary>
    /// Whether the sidebar's Ports item (and Overview's Ports card) should
    /// show: visible while still loading, so it does not pop into existence
    /// after the fact and shift everything below it, and once actually
    /// confirmed to have ports - hidden only once loading has finished and
    /// the device genuinely has none.
    /// </summary>
    public bool ShowPortsNav => IsLoadingPorts || HasPorts;

    /// <summary>True once <see cref="PortsView"/> has something to show - false either for a device with no ports at all, or one where <see cref="PortSearchText"/> currently matches none.</summary>
    public bool HasVisiblePorts => PortsView.Cast<object>().Any();

    /// <summary>Shown once loading has finished and the device genuinely has no ports - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowPortsEmptyMessage => !IsLoadingPorts && !HasPorts;

    /// <summary>Shown once loaded, when the device has ports but the current search matched none of them.</summary>
    public bool ShowPortsNoMatchesMessage => !IsLoadingPorts && HasPorts && !HasVisiblePorts;

    public bool HasVlans => VlanEntries.Count > 0;

    /// <summary>True until VLANs has actually been fetched at least once - distinguishes "still loading" from "confirmed no VLANs" below.</summary>
    public bool IsLoadingVlans => !_hasLoadedVlans;

    /// <summary>Whether the sidebar's VLANs item should show - see <see cref="ShowPortsNav"/>'s remarks, which apply equally here.</summary>
    public bool ShowVlansNav => IsLoadingVlans || HasVlans;

    /// <summary>True once <see cref="VlansView"/> has something to show - false either for a device with no VLANs at all, or one where <see cref="VlanSearchText"/> currently matches none.</summary>
    public bool HasVisibleVlans => VlansView.Cast<object>().Any();

    /// <summary>Shown once loading has finished and the device genuinely has no VLANs - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowVlansEmptyMessage => !IsLoadingVlans && !HasVlans;

    /// <summary>Shown once loaded, when the device has VLANs but the current search matched none of them.</summary>
    public bool ShowVlansNoMatchesMessage => !IsLoadingVlans && HasVlans && !HasVisibleVlans;

    /// <summary>Whether the sidebar's "Network" group has anything to show at all - it should not appear as an empty header for a device with none of these, but also should not disappear and reappear as each loads independently.</summary>
    public bool HasNetworkSection => ShowPortsNav || ShowNeighboursNav || ShowVlansNav || ShowFdbNav || ShowArpNav || Routing.ShowNav || Wireless.ShowNav;

    public int PortsUpCount => Ports.Count(p => p.IsUp);

    public int PortsDownCount => Ports.Count(p => !p.IsUp);

    /// <summary>
    /// True once CPU/memory/disk have actually been fetched and the device
    /// reports at least one of them - like <see cref="HasPorts"/>, plenty of
    /// devices (switches, PDUs, sensors-only appliances) expose none of these.
    /// </summary>
    public bool HasResources => Processors.Count > 0 || Mempools.Count > 0 || Storage.Count > 0 || HasPoe;

    /// <summary>True until CPU/memory/disk have actually been fetched at least once - distinguishes "still loading" from "confirmed none of these" below.</summary>
    public bool IsLoadingResources => !_hasLoadedResources;

    /// <summary>Whether the sidebar's Resources item (and Overview's Resources card) should show - see <see cref="ShowPortsNav"/>'s remarks, which apply equally here.</summary>
    public bool ShowResourcesNav => IsLoadingResources || HasResources;

    /// <summary>The HARDWARE nav heading - shown while either of its items (Resources, Inventory) is.</summary>
    public bool ShowHardwareGroup => ShowResourcesNav || Inventory.ShowNav || Transceivers.ShowNav;

    // The sidebar's foldable groups - see DeviceNavGroup.
    public DeviceNavGroup HealthGroup { get; }

    public DeviceNavGroup HardwareGroup { get; }

    public DeviceNavGroup NetworkGroup { get; }

    public DeviceNavGroup LogsGroup { get; }

    public DeviceNavGroup IntegrationsGroup { get; }

    /// <summary>
    /// The sidebar shows labels and section headings; off, it's icons only,
    /// with a line between groups. Remembered, shared by every device window.
    /// </summary>
    public bool IsDeviceNavExpanded
    {
        get => _settings.Current.DeviceNavExpanded;
        set
        {
            if (_settings.Current.DeviceNavExpanded == value)
            {
                return;
            }

            _settings.Current.DeviceNavExpanded = value;
            _settings.SaveQuietly();
            OnPropertyChanged();
            RefreshNavGroups();
            OnPropertyChanged(nameof(ShowCollapsedAlertBadge));
            OnPropertyChanged(nameof(ShowRailAlertBadge));
        }
    }

    public RelayCommand ToggleDeviceNavCommand => _toggleDeviceNavCommand ??= new RelayCommand(() => IsDeviceNavExpanded = !IsDeviceNavExpanded);

    private RelayCommand? _toggleDeviceNavCommand;

    /// <summary>With Alerts &amp; logs folded away, its heading carries the active-alert badge instead, so alerts are never hidden.</summary>
    public bool ShowCollapsedAlertBadge => !LogsGroup.IsExpanded && HasActiveAlerts;

    /// <summary>Icons only, the Alerts icon carries the count.</summary>
    public bool ShowRailAlertBadge => !IsDeviceNavExpanded && HasActiveAlerts;

    private void RefreshNavGroups()
    {
        HealthGroup.Refresh();
        HardwareGroup.Refresh();
        NetworkGroup.Refresh();
        LogsGroup.Refresh();
        IntegrationsGroup.Refresh();
    }

    private void OnRoutingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RoutingSectionViewModel.ShowNav))
        {
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    private void OnWirelessPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WirelessSectionViewModel.ShowNav))
        {
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    private void OnInventoryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Inventory and Transceivers share the HARDWARE heading.
        if (e.PropertyName is nameof(InventorySectionViewModel.ShowNav) or nameof(TransceiversSectionViewModel.ShowNav))
        {
            OnPropertyChanged(nameof(ShowHardwareGroup));
        }
    }

    /// <summary>Shown once loading has finished and the device genuinely reports none of CPU/memory/disk.</summary>
    public bool ShowResourcesEmptyMessage => !IsLoadingResources && !HasResources;

    public bool HasProcessors => Processors.Count > 0;

    public bool HasMempools => Mempools.Count > 0;

    public bool HasStorage => Storage.Count > 0;

    /// <summary>How many file systems the Storage card lists before "Show all" (#696).</summary>
    private const int StorageShownAtFirst = 3;

    private bool _showAllStorage;

    /// <summary>The fullest few of <see cref="Storage"/>, or all of it once asked for: most of a device's file systems are near-empty and say nothing.</summary>
    public IReadOnlyList<StorageItemViewModel> VisibleStorage =>
        _showAllStorage ? Storage.ToList() : Storage.Take(StorageShownAtFirst).ToList();

    public bool CanShowAllStorage => Storage.Count > StorageShownAtFirst;

    /// <summary>What the list leaves out, beside <see cref="ShowAllStorageText"/>.</summary>
    public string StorageShownText => _showAllStorage ? $"Showing all {Storage.Count}, fullest first" : $"Showing the {StorageShownAtFirst} fullest of {Storage.Count}";

    public string ShowAllStorageText => _showAllStorage ? "Show fewer" : $"Show all {Storage.Count}";

    public RelayCommand ToggleAllStorageCommand { get; }

    /// <summary>"14 · 1 over its limit": the ones over count even while they're not among those showing.</summary>
    public string StorageCountText => Storage.Count(IsOverLimit) switch
    {
        0 => Storage.Count.ToString(CultureInfo.CurrentCulture),
        1 => $"{Storage.Count} · 1 over its limit",
        var over => $"{Storage.Count} · {over} over their limits",
    };

    /// <summary>The Storage card's border: the worst file system's colour.</summary>
    public bool IsStorageWarning => !IsStorageCritical && Storage.Any(IsOverLimit);

    public bool IsStorageCritical => Storage.Any(s => s.Severity == AlertSeverity.Critical);

    private static bool IsOverLimit(StorageItemViewModel volume) => volume.Severity is AlertSeverity.Warning or AlertSeverity.Critical;

    private void OnStorageShownChanged()
    {
        OnPropertyChanged(nameof(VisibleStorage));
        OnPropertyChanged(nameof(CanShowAllStorage));
        OnPropertyChanged(nameof(StorageShownText));
        OnPropertyChanged(nameof(ShowAllStorageText));
        OnPropertyChanged(nameof(StorageCountText));
        OnPropertyChanged(nameof(IsStorageWarning));
        OnPropertyChanged(nameof(IsStorageCritical));
    }

    /// <summary>Lists the file systems fullest first (#696); one without a reading goes last.</summary>
    internal void ShowStorage(IEnumerable<StorageVolume> volumes)
    {
        Storage.ReplaceAll(volumes
            .OrderByDescending(s => s.UsagePercent ?? -1)
            .ThenBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
            .Select(s => new StorageItemViewModel(s)));
        OnPropertyChanged(nameof(HasStorage));
        OnStorageShownChanged();
    }

    /// <summary>Average usage across every CPU/core LibreNMS reports, or null when the device has none.</summary>
    public double? CpuUsagePercent => Processors.Count > 0 ? Processors.Average(p => p.UsagePercent) : null;

    /// <summary>
    /// The pool named "Physical memory" if there is one (the common case on
    /// Linux/UCD-SNMP hosts) - otherwise whichever pool is fullest, since an
    /// arbitrary vendor's naming cannot be relied on and the fullest pool is
    /// the one worth surfacing at a glance regardless.
    /// </summary>
    public double? MemoryUsagePercent => OverviewMempool?.UsagePercent;

    private MempoolItemViewModel? OverviewMempool =>
        Mempools.FirstOrDefault(m => m.Description.Contains("Physical", StringComparison.OrdinalIgnoreCase))
        ?? Mempools.MaxBy(m => m.UsagePercent);

    /// <summary>The fullest volume, since that is the one worth surfacing at a glance regardless of how many others are healthy.</summary>
    public double? DiskUsagePercent => Storage.Count > 0 ? Storage.Max(s => s.UsagePercent) : null;

    /// <summary>"24% CPU, 63% RAM, 92% disk" for the Overview card - only the metrics this device actually reports.</summary>
    public string ResourceSummaryText
    {
        get
        {
            var parts = new List<string>();
            if (CpuUsagePercent is { } cpu) parts.Add($"{cpu:0}% CPU");
            if (MemoryUsagePercent is { } memory) parts.Add($"{memory:0}% RAM");
            if (DiskUsagePercent is { } disk) parts.Add($"{disk:0}% disk");
            return string.Join(", ", parts);
        }
    }

    /// <summary>True once availability has actually been fetched - hides the Overview card rather than showing dashes until then.</summary>
    public bool HasAvailability => _availability1Day is not null;

    public string Availability1DayText => FormatPercent(_availability1Day);

    public string Availability7DayText => FormatPercent(_availability7Day);

    public string Availability30DayText => FormatPercent(_availability30Day);

    public string Availability1YearText => FormatPercent(_availability1Year);

    public bool HasOutages => Outages.Count > 0;

    /// <summary>True once the MAC address table has actually been fetched and the device reports at least one entry - not every device is a switch.</summary>
    public bool HasFdbEntries => FdbEntries.Count > 0;

    /// <summary>True until the FDB has actually been fetched at least once - distinguishes "still loading" from "confirmed no entries" below.</summary>
    public bool IsLoadingFdb => !_hasLoadedFdb;

    /// <summary>Whether the sidebar's FDB item should show - see <see cref="ShowPortsNav"/>'s remarks, which apply equally here.</summary>
    public bool ShowFdbNav => IsLoadingFdb || HasFdbEntries;

    /// <summary>True once <see cref="FdbView"/> has something to show - false either for a device with no FDB entries at all, or one where <see cref="FdbSearchText"/> currently matches none.</summary>
    public bool HasVisibleFdbEntries => FdbView.Cast<object>().Any();

    /// <summary>Shown once loading has finished and the device genuinely has no FDB entries - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowFdbEmptyMessage => !IsLoadingFdb && !HasFdbEntries;

    /// <summary>Shown once loaded, when the device has FDB entries but the current search matched none of them.</summary>
    public bool ShowFdbNoMatchesMessage => !IsLoadingFdb && HasFdbEntries && !HasVisibleFdbEntries;

    /// <summary>True once the ARP table has actually been fetched and the device reports at least one entry - not every device does IP routing.</summary>
    public bool HasArpEntries => ArpEntries.Count > 0;

    /// <summary>True until the ARP table has actually been fetched at least once - distinguishes "still loading" from "confirmed no entries" below.</summary>
    public bool IsLoadingArp => !_hasLoadedArp;

    /// <summary>Whether the sidebar's ARP item should show - see <see cref="ShowPortsNav"/>'s remarks, which apply equally here.</summary>
    public bool ShowArpNav => IsLoadingArp || HasArpEntries;

    /// <summary>True once <see cref="ArpView"/> has something to show - false either for a device with no ARP entries at all, or one where <see cref="ArpSearchText"/> currently matches none.</summary>
    public bool HasVisibleArpEntries => ArpView.Cast<object>().Any();

    /// <summary>Shown once loading has finished and the device genuinely has no ARP entries - never while still loading, and never just because the current search matched nothing.</summary>
    public bool ShowArpEmptyMessage => !IsLoadingArp && !HasArpEntries;

    /// <summary>Shown once loaded, when the device has ARP entries but the current search matched none of them.</summary>
    public bool ShowArpNoMatchesMessage => !IsLoadingArp && HasArpEntries && !HasVisibleArpEntries;

    public bool HasActiveAlerts => ActiveAlerts.Count > 0;

    /// <summary>True until the shared alert monitor has reported on this device at least once - distinguishes "still loading" from "confirmed no active alerts" below.</summary>
    public bool IsLoadingActiveAlerts => !_hasLoadedActiveAlerts;

    /// <summary>Shown once loading has finished and the device genuinely has no active alerts.</summary>
    public bool ShowNoActiveAlertsMessage => !IsLoadingActiveAlerts && !HasActiveAlerts;

    public int ActiveCriticalCount => ActiveAlerts.Count(a => a.Severity == AlertSeverity.Critical);

    public int ActiveWarningCount => ActiveAlerts.Count(a => a.Severity == AlertSeverity.Warning);

    /// <summary>"2 critical, 1 warning", or empty - a quick-glance summary next to the Overview's Active alerts header.</summary>
    public string ActiveAlertSummaryText
    {
        get
        {
            var parts = new List<string>();
            if (ActiveCriticalCount > 0) parts.Add($"{ActiveCriticalCount} critical");
            if (ActiveWarningCount > 0) parts.Add($"{ActiveWarningCount} warning");
            return string.Join(", ", parts);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// True while a rediscover request is in flight - separate from
    /// <see cref="IsBusy"/>, which tracks the section-load spinners, since
    /// rediscovering does not touch any of that data itself (LibreNMS applies
    /// the result on its own schedule, not synchronously in the response).
    /// </summary>
    public bool IsRediscovering
    {
        get => _isRediscovering;
        private set
        {
            if (SetProperty(ref _isRediscovering, value))
            {
                RediscoverCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True while a delete request is in flight - see <see cref="DeleteAsync"/>.</summary>
    public bool IsDeleting
    {
        get => _isDeleting;
        private set
        {
            if (SetProperty(ref _isDeleting, value))
            {
                DeleteCommand.RaiseCanExecuteChanged();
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

    // --------------------------------------------------------------- handlers

    private void OnDevicePolled(object? sender, DevicePollResult result) => _dispatcher.InvokeAsync(() =>
    {
        if (!result.Succeeded)
        {
            _screenLoad.Complete(MetricOutcome.Failed);
            return;
        }

        var device = result.Devices.FirstOrDefault(d => d.DeviceId == _deviceId);
        if (device is null)
        {
            _screenLoad.Complete(MetricOutcome.Failed);
            // Removed from LibreNMS since the window opened - leave the last
            // known detail showing rather than blanking the window out.
            return;
        }

        // The first answer isn't a change of status: the window opens on a remembered device, which says nothing of maintenance.
        var from = State;
        var isNews = _hasPolledState;
        _hasPolledState = true;
        _device = device;
        _isUnderMaintenance = result.DeviceIdsUnderMaintenance.Contains(_deviceId);
        RaiseDeviceChanged();
        StateChange = DeviceStateChange.Between(from, State, isNews, StateChange);
        Vulnerabilities?.RefreshDeviceContext();
        NotifyEditChangesStateChanged();
        _screenLoad.Complete(MetricOutcome.Success);
    });

    private void OnSensorPolled(object? sender, SensorPollResult result) => _dispatcher.InvokeAsync(() =>
    {
        // Flips once, on the very first poll to come back - success or not -
        // regardless of whether it actually carried anything for this
        // device, so IsLoadingSensors stops being true even if this device
        // turns out to report none at all.
        if (!_hasLoadedSensors)
        {
            _hasLoadedSensors = true;
            OnPropertyChanged(nameof(IsLoadingSensors));
            OnPropertyChanged(nameof(ShowSensorsEmptyMessage));
        }

        if (result.Succeeded)
        {
            ApplySensors(result.Sensors);
        }
    });

    /// <summary>
    /// AlertMonitor polls the whole fleet, same as everywhere else in the app
    /// that needs alerts - there is no per-device filter on the server side -
    /// so this just picks out the rows for this one device from what it
    /// already fetched, at no extra API cost.
    /// </summary>
    private void OnAlertsPolled(object? sender, AlertPollResult result) => _dispatcher.InvokeAsync(() =>
    {
        // See OnSensorPolled's remarks - flips once regardless of outcome.
        if (!_hasLoadedActiveAlerts)
        {
            _hasLoadedActiveAlerts = true;
            OnPropertyChanged(nameof(IsLoadingActiveAlerts));
            OnPropertyChanged(nameof(ShowNoActiveAlertsMessage));
        }

        if (result.Succeeded)
        {
            ApplyActiveAlerts(result.Alerts);
        }
    });

    private AlertActions? _alertActions;

    private AlertActions Actions => _alertActions ??= new AlertActions(_client.Alerts, _client.Rules);

    /// <summary>
    /// The Overview's inline Acknowledge (#687): the whole device/rule group,
    /// until it clears, as the Alerts tab's Acknowledge does - then a fresh
    /// poll, so the card and tile catch up.
    /// </summary>
    private void AcknowledgeAlert(ActiveAlertItemViewModel item) => _ = AcknowledgeAlertAsync(item);

    private async Task AcknowledgeAlertAsync(ActiveAlertItemViewModel item)
    {
        item.IsUpdating = true;
        try
        {
            var result = await Actions.AcknowledgeGroupAsync(item.GroupKey, "Acknowledged from DashyNMS", untilClear: true).ConfigureAwait(true);
            if (result.Succeeded)
            {
                // Hidden now; the next poll replaces the row with its acknowledged state.
                item.MarkAcknowledged();
            }
            else
            {
                _windows.ShowError("Acknowledge failed", result.Summary);
                item.IsUpdating = false;
            }
        }
        catch (LibreNmsApiException ex)
        {
            _windows.ShowError("Acknowledge failed", ex.ToUserMessage());
            item.IsUpdating = false;
        }
        finally
        {
            _alertMonitor.RequestRefresh();
        }
    }

    private void ApplyActiveAlerts(IReadOnlyList<Alert> fleet)
    {
        var serverTimestampsAreUtc = _settings.Current.ServerTimestampsAreUtc;

        // One row per rule firing on this device (#353), worst first - Core's own order.
        var mine = AlertGrouping.ByDeviceAndRule(fleet.Where(a => a.DeviceId == _deviceId && a.State is AlertState.Active or AlertState.Acknowledged))
            .Select(g => new ActiveAlertItemViewModel(g, serverTimestampsAreUtc, AcknowledgeAlert))
            .ToList();

        using (ActiveAlerts.BeginBatch())
        {
            ActiveAlerts.Clear();
            foreach (var alert in mine)
            {
                ActiveAlerts.Add(alert);
            }
        }

        OnPropertyChanged(nameof(HasActiveAlerts));
        OnPropertyChanged(nameof(ShowCollapsedAlertBadge));
        OnPropertyChanged(nameof(ShowRailAlertBadge));
        OnPropertyChanged(nameof(ShowNoActiveAlertsMessage));
        OnPropertyChanged(nameof(ActiveCriticalCount));
        OnPropertyChanged(nameof(ActiveWarningCount));
        OnPropertyChanged(nameof(HasActiveCritical));
        OnPropertyChanged(nameof(ActiveAlertsTileWord));
        OnPropertyChanged(nameof(ActiveAlertsTileLabel));
        OnPropertyChanged(nameof(ActiveAlertSummaryText));
        OnPropertyChanged(nameof(AlertsTileSeverity));
    }

    private void ApplySensors(IReadOnlyList<Sensor> fleet)
    {
        var settings = _settings.Current;
        var connection = _session.Connection;
        var deviceName = Name;

        var mine = fleet
            .Where(s => s.DeviceId == _deviceId)
            .OrderBy(s => s.SensorClass, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var incoming = mine.Select(s => s.SensorId).ToHashSet();

        for (var i = Sensors.Count - 1; i >= 0; i--)
        {
            if (!incoming.Contains(Sensors[i].SensorId))
            {
                _sensorIndex.Remove(Sensors[i].SensorId);
                Sensors.RemoveAt(i);
            }
        }

        for (var target = 0; target < mine.Count; target++)
        {
            var sensor = mine[target];

            // dBm/signal/temperature/fan speed have an app-configured
            // fallback (see SensorCategoryRegistry) for whichever bound the
            // sensor itself leaves unconfigured, and respect the Settings
            // toggle to always prefer that fallback; every other class has
            // only the sensor's own limits to go on.
            var entry = SensorCategoryRegistry.Resolve(sensor.SensorClass);
            var evaluator = entry?.Thresholds(settings, sensor) ?? new SensorLimitThresholdEvaluator(sensor);
            var unit = entry?.UnitSuffix ?? SensorUnitDisplay.Resolve(sensor.SensorClass);

            if (_sensorIndex.TryGetValue(sensor.SensorId, out var existing))
            {
                existing.Update(sensor, deviceName, connection, evaluator, settings);

                var currentIndex = Sensors.IndexOf(existing);
                if (currentIndex >= 0 && currentIndex != target && target < Sensors.Count)
                {
                    Sensors.Move(currentIndex, target);
                }
            }
            else
            {
                var item = new SensorItemViewModel(sensor, deviceName, connection, evaluator, unit, settings);
                _sensorIndex[sensor.SensorId] = item;
                Sensors.Insert(Math.Min(target, Sensors.Count), item);
            }
        }

        SensorList.Refresh();
        RebuildSensorGraphLinksIfChanged();

        OnPropertyChanged(nameof(HasSensors));
        OnPropertyChanged(nameof(ShowSensorsEmptyMessage));
        OnPropertyChanged(nameof(SensorWarningCount));
        OnPropertyChanged(nameof(SensorCriticalCount));
        OnPropertyChanged(nameof(SensorAlertSummaryText));
        ApplyPoe(mine);
        Transceivers.OnSensors(Sensors.ToList());
        OnPropertyChanged(nameof(OverviewSensors));
        OnPropertyChanged(nameof(SensorsCardNote));
        OnPropertyChanged(nameof(OverviewResources));
        OnPropertyChanged(nameof(HasOverviewResources));
    }

    // ------------------------------------------------------------------ PoE (#54)

    /// <summary>
    /// The device's PoE budgets - used against total power, per switch or
    /// stack unit - from its PoE power sensors (see <see cref="PoeBudget"/>).
    /// LibreNMS has no per-port PoE data for most switches, so the budget is
    /// what there is. Shown as its own card in Resources.
    /// </summary>
    public BatchObservableCollection<PoeBudgetItemViewModel> PoeBudgets { get; } = new();

    public bool HasPoe => PoeBudgets.Count > 0 || PoeDevicesConnected is not null;

    /// <summary>How many powered devices the switch reports (IOS-XE does), or null.</summary>
    public int? PoeDevicesConnected { get; private set; }

    public string? PoeDevicesConnectedText => PoeDevicesConnected is { } n
        ? (n == 1 ? "1 powered device connected" : $"{n} powered devices connected")
        : null;

    private void ApplyPoe(IReadOnlyList<Sensor> mine)
    {
        var summary = PoeBudget.FromSensors(mine);
        var hadPoe = HasPoe;

        using (PoeBudgets.BeginBatch())
        {
            PoeBudgets.Clear();
            foreach (var row in summary.Budgets)
            {
                PoeBudgets.Add(new PoeBudgetItemViewModel(row));
            }
        }

        PoeDevicesConnected = summary.DevicesConnected;
        OnPropertyChanged(nameof(PoeDevicesConnected));
        OnPropertyChanged(nameof(PoeDevicesConnectedText));
        OnPropertyChanged(nameof(HasPoe));

        if (hadPoe != HasPoe)
        {
            OnPropertyChanged(nameof(HasResources));
            OnPropertyChanged(nameof(ShowResourcesNav));
            OnPropertyChanged(nameof(ShowResourcesEmptyMessage));
            OnPropertyChanged(nameof(ShowHardwareGroup));
        }
    }

    /// <summary>Which sensor classes <see cref="SensorGraphLinks"/> was last built for.</summary>
    private string _sensorGraphClasses = string.Empty;

    /// <summary>Only when the device's sensor classes change, so a poll doesn't refill the Graphs menu while it is open - or while the list of graphs still has to be fetched, after a failure.</summary>
    private void RebuildSensorGraphLinksIfChanged()
    {
        var classes = string.Join('\n', Sensors.Select(s => s.Model.SensorClass).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase));
        if (classes != _sensorGraphClasses || _listedSensorGraphs is null)
        {
            _sensorGraphClasses = classes;
            RebuildSensorGraphLinks();
        }
    }

    /// <summary>
    /// One Graphs menu entry per distinct sensor class this device
    /// actually reports (issue #9) - e.g. Temperature, Voltage, Fan speed -
    /// jumping to that class's aggregate health graph (LibreNMS names it
    /// "device_" + the raw sensor class, confirmed live against every class
    /// tried so far). Built from the full sensor list, not whatever the
    /// search box currently filters to - which classes exist doesn't depend
    /// on a search term.
    /// </summary>
    private HashSet<string>? _listedSensorGraphs;
    private bool _loadingSensorGraphNames;

    private async Task LoadSensorGraphNamesAsync()
    {
        _loadingSensorGraphNames = true;
        try
        {
            var graphs = _client.Graphs.ListAsync(_deviceId);
            var health = _client.Graphs.ListHealthAsync(_deviceId);
            await Task.WhenAll(graphs, health).ConfigureAwait(true);
            _listedSensorGraphs = graphs.Result.Concat(health.Result).Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Transceivers.OpenGraphCommand.RaiseCanExecuteChanged();
            RebuildSensorGraphLinks();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not list sensor graphs for device {DeviceId}", _deviceId);
        }
        finally { _loadingSensorGraphNames = false; }
    }

    private void RebuildSensorGraphLinks()
    {
        SensorGraphLinks.Clear();
        if (_listedSensorGraphs is null)
        {
            if (!_loadingSensorGraphNames && Sensors.Count > 0) _ = LoadSensorGraphNamesAsync();
            return;
        }

        // Grouped by class (not Distinct()) so ClassDisplayText - a
        // per-item computed property, since SensorClassDisplay's own
        // lookup is private to SensorItemViewModel.cs - can be read off
        // one representative sensor rather than needing that lookup here.
        var classes = Sensors
            .Where(s => !string.IsNullOrWhiteSpace(s.Model.SensorClass))
            .GroupBy(s => s.Model.SensorClass!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in classes)
        {
            var graphName = "device_" + group.Key;
            if (!_listedSensorGraphs.Contains(graphName)) continue;
            SensorGraphLinks.Add(new SensorGraphLinkViewModel(group.First().ClassDisplayText, new RelayCommand(() => ShowGraph(graphName))));
        }

        OnPropertyChanged(nameof(HasSensorGraphLinks));
    }

    private async Task LoadAlertHistoryAsync()
    {
        IsBusy = true;

        try
        {
            var entries = await _client.Logs.ListAlertLogAsync(_deviceId, 30, _loadCts.Token).ConfigureAwait(true);
            var ruleIds = entries.Select(e => e.RuleId).Distinct().ToList();

            // The rule tells us its name and which columns its condition
            // actually tests; the log entry's own "details" blob has the
            // values - same lookup the main Alerts tab uses for its fault
            // view, and the same shared cache, so a rule already seen there
            // (or by another device's history) costs nothing here.
            var rulesByRule = new Dictionary<int, AlertRule?>();
            var fieldsByRule = new Dictionary<int, IReadOnlySet<string>>();
            foreach (var ruleId in ruleIds)
            {
                rulesByRule[ruleId] = await _ruleFields.GetRuleAsync(ruleId, _loadCts.Token).ConfigureAwait(true);
                fieldsByRule[ruleId] = await _ruleFields.GetConditionFieldsAsync(ruleId, _loadCts.Token).ConfigureAwait(true);
            }

            using (AlertHistory.BeginBatch())
            {
                AlertHistory.Clear();
                foreach (var entry in entries)
                {
                    rulesByRule.TryGetValue(entry.RuleId, out var rule);
                    fieldsByRule.TryGetValue(entry.RuleId, out var fields);
                    var detail = AlertFaultParser.Parse(entry, fields);
                    AlertHistory.Add(new AlertLogItemViewModel(entry, rule, detail, _settings.Current.ServerTimestampsAreUtc));
                }
            }

            OnPropertyChanged(nameof(HasAlertHistory));
            ErrorMessage = null;
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up
            // rather than log a spurious "could not load" warning.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load alert history for device {DeviceId}", _deviceId);
            ErrorMessage = ex.ToUserMessage();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load alert history for device {DeviceId}", _deviceId);
            ErrorMessage = "Could not load alert history.";
        }
        finally
        {
            IsBusy = false;
            _hasLoadedAlertHistory = true;
            OnPropertyChanged(nameof(IsLoadingAlertHistory));
            OnPropertyChanged(nameof(ShowNoAlertHistoryMessage));
            SelectPendingAlertLogEntry();
        }
    }

    /// <summary>
    /// LibreNMS has no fleet-wide ports endpoint, only per device, so unlike
    /// sensors/devices/alerts this is fetched fresh rather than filtered from
    /// a shared poller. A failure is logged and quietly leaves the list empty
    /// - many devices genuinely have no SNMP interfaces at all, and treating
    /// that the same as an error would raise a false alarm on every one of them.
    /// </summary>
    /// <summary>Most MAC lookups one Ports load will make - a big switch with many unmonitored neighbours shouldn't turn into a burst of requests.</summary>
    private const int MaxNeighbourMacLookups = 32;

    /// <summary>
    /// For each neighbour LibreNMS didn't match to a device (no
    /// remote_device_id), the monitored device it is when that can be told
    /// reliably, keyed as the links passed in: by its announced name, ignoring case
    /// and punctuation (see <see cref="NeighbourMatcher"/>), or - for one
    /// announcing its MAC as its port, as some antennas do - by that MAC's
    /// ARP entry leading to a device's IP. Only a single, unambiguous device
    /// counts. Never throws: a failed lookup just leaves that neighbour
    /// unlinked, as it was.
    /// </summary>
    private async Task<Dictionary<int, NeighbourMatch>> MatchUnlinkedNeighboursAsync(IReadOnlyDictionary<int, NetworkLink> links)
    {
        var matches = new Dictionary<int, NeighbourMatch>();
        var unlinked = links.Where(kv => kv.Value.RemoteDeviceId is not > 0).ToList();
        if (unlinked.Count == 0)
        {
            return matches;
        }

        try
        {
            await _deviceCache.EnsureCurrentAsync(new[] { _deviceId }, _loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return matches;
        }

        var devices = _deviceCache.All.Where(d => d.DeviceId != _deviceId).ToList();
        var byMac = new List<(int Key, string Mac)>();

        foreach (var (key, link) in unlinked)
        {
            if (NeighbourMatcher.MatchByName(link.RemoteHostname, devices) is { } byName)
            {
                matches[key] = new NeighbourMatch(byName, $"Matched to a monitored device by its name, \"{link.RemoteHostname}\" - LibreNMS itself didn't link it.");
            }
            else if (NeighbourMatcher.MacFromPortId(link.RemotePort) is { } mac)
            {
                byMac.Add((key, mac));
            }
        }

        using var gate = new SemaphoreSlim(4);
        var lookups = byMac.Take(MaxNeighbourMacLookups).Select(async item =>
        {
            await gate.WaitAsync(_loadCts.Token).ConfigureAwait(true);
            try
            {
                var entries = await _client.Arp.FindByMacAsync(item.Mac, _loadCts.Token).ConfigureAwait(true);
                var ids = entries
                    .Select(e => _deviceCache.FindByAddress(e.Ipv4Address))
                    .Where(d => d is not null && d.DeviceId != _deviceId)
                    .Select(d => d!.DeviceId)
                    .Distinct()
                    .ToList();

                if (ids.Count == 1)
                {
                    matches[item.Key] = new NeighbourMatch(ids[0], "Matched to a monitored device by its MAC address, through an ARP entry for its IP - LibreNMS itself didn't link it.", DesktopNMS.Core.Topology.NeighbourMatchKind.Mac);
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogDebug(ex, "ARP lookup for neighbour MAC {Mac} failed", item.Mac);
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(lookups).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Window closed - whatever matched so far is fine to drop.
        }

        return matches;
    }

    private async Task LoadPortsAsync()
    {
        try
        {
            // A ports failure leaves the list empty but still builds the
            // neighbours below - other devices' links can name this one even
            // when it has no ports of its own (#309).
            IReadOnlyList<Port> ports;
            var started = Stopwatch.GetTimestamp();
            try
            {
                ports = await _client.Ports.ListForDeviceAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);
            }
            catch (LibreNmsApiException ex)
            {
                // Warning, not Debug: a genuine fetch failure (bad request, timeout,
                // server error) should be visible in the log, not indistinguishable
                // from the ordinary case of a device that simply has no ports.
                // ServerMessage (LibreNMS's own explanation, e.g. which column name
                // it rejected) is logged explicitly since ex.Message alone is just
                // the generic "HTTP 400" wrapper - see LibreNmsApiException.
                _logger.LogWarning(ex, "Could not load ports for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
                ports = Array.Empty<Port>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not load ports for device {DeviceId}", _deviceId);
                ports = Array.Empty<Port>();
            }

            // Neighbours and IP addresses are fetched independently and each
            // tolerate their own failure - a problem with one endpoint
            // (possibly unsupported on an older LibreNMS version) should not
            // take the ports list down with it.
            var linksTask = TryLoadLinksAsync();
            var fleetLinksTask = TryLoadFleetLinksAsync();
            var addressesTask = TryLoadIpAddressesAsync();
            await Task.WhenAll(linksTask, fleetLinksTask, addressesTask).ConfigureAwait(true);

            var linksByPort = linksTask.Result
                .Where(l => l.LocalPortId > 0)
                .GroupBy(l => l.LocalPortId)
                .ToDictionary(g => g.Key, g => g.First());

            var addressesByPort = addressesTask.Result
                .GroupBy(a => a.PortId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<DeviceIpAddress>)g.ToList());

            // Matched per link, not per port: a port with two neighbours (a
            // phone and the PC behind it) has both on the Neighbours tab.
            var linksById = linksTask.Result
                .Where(l => l.Id > 0)
                .GroupBy(l => l.Id)
                .ToDictionary(g => g.Key, g => g.First());
            var linkMatches = await MatchUnlinkedNeighboursAsync(linksById).ConfigureAwait(true);
            var neighbourMatches = linksByPort
                .Where(kv => linkMatches.ContainsKey(kv.Value.Id))
                .ToDictionary(kv => kv.Key, kv => linkMatches[kv.Value.Id]);

            _portNamesByPortId.Clear();
            _portEdits.ApplyTo(ports, started);
            var portItems = PortItemViewModel.ForDevice(ports, linksByPort, addressesByPort, neighbourMatches, OpenRelatedDevice);
            foreach (var item in portItems)
            {
                _portNamesByPortId[item.Model.PortId] = item.Model.DisplayName;
            }

            if (_portToSelect is not null)
            {
                PortStates.ShowAll();
            }

            var selectedPortId = _portToSelect ?? SelectedPort?.Model.PortId;
            _portToSelect = null;
            PortStates.Count(portItems);
            PortSelection.Keep(() => Ports.ReplaceAll(portItems), Ports);

            // A refresh keeps the port that was picked, and its graphs.
            if (selectedPortId is { } keepId)
            {
                SelectedPort = Ports.FirstOrDefault(p => p.Model.PortId == keepId);
            }
            Routing.OnPortsLoaded(ports);
            Transceivers.OnPortsLoaded(ports);

            // FDB/ARP may well have already loaded (this call fetches
            // neighbours and IP addresses too, so it is not reliably the
            // fastest of the three) with rows falling back to "Port {id}" -
            // now that names are known, tell those already-created rows to
            // re-read PortText instead of leaving the fallback showing for
            // the rest of the session.
            foreach (var entry in FdbEntries)
            {
                entry.RefreshPortName();
            }

            foreach (var entry in ArpEntries)
            {
                entry.RefreshPortName();
            }

            // Same reasoning, for the VLANs tab's own per-VLAN port list -
            // it queries this same Ports collection live, but a row built
            // before this completed needs telling to re-read it.
            foreach (var vlan in VlanEntries)
            {
                vlan.RefreshPorts();
            }

            OnPropertyChanged(nameof(HasPorts));
            OnPropertyChanged(nameof(HasVisiblePorts));
            OnPropertyChanged(nameof(PortsExportHint));
            OnPropertyChanged(nameof(ShowPortsEmptyMessage));
            OnPropertyChanged(nameof(ShowPortsNoMatchesMessage));
            OnPropertyChanged(nameof(PortsUpCount));
            OnPropertyChanged(nameof(PortsUpText));
            OnPropertyChanged(nameof(OverviewPorts));
            OnPropertyChanged(nameof(HasOverviewPorts));
            OnPropertyChanged(nameof(PortsTileSeverity));
            OnPropertyChanged(nameof(PortsDownCount));

            BuildNeighbours(linksTask.Result, fleetLinksTask.Result, linkMatches);
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load ports or neighbours for device {DeviceId}", _deviceId);
        }
        finally
        {
            // Whatever failed, Neighbours never stays loading.
            if (!_hasLoadedNeighbours && !_loadCts.IsCancellationRequested)
            {
                BuildNeighbours(Array.Empty<NetworkLink>(), Array.Empty<NetworkLink>(), new Dictionary<int, NeighbourMatch>());
            }

            _hasLoadedPorts = true;
            OnPropertyChanged(nameof(IsLoadingPorts));
            OnPropertyChanged(nameof(ShowPortsNav));
            OnPropertyChanged(nameof(ShowPortsEmptyMessage));
            OnPropertyChanged(nameof(ShowPortsNoMatchesMessage));
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    private async Task<IReadOnlyList<NetworkLink>> TryLoadLinksAsync()
    {
        try
        {
            return await _client.Links.ListForDeviceAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Propagate rather than swallow-and-return-empty like the
            // catches below - the caller's own Task.WhenAll should see this
            // as cancelled, not as "this device just has no neighbours".
            throw;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load neighbours for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
            return Array.Empty<NetworkLink>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load neighbours for device {DeviceId}", _deviceId);
            return Array.Empty<NetworkLink>();
        }
    }

    /// <summary>
    /// Every device's links, for the ones naming this device as their remote -
    /// how a device with no LLDP of its own (an AP) still shows its switch.
    /// A failure just leaves those out.
    /// </summary>
    private async Task<IReadOnlyList<NetworkLink>> TryLoadFleetLinksAsync()
    {
        try
        {
            return await _fleetLinks.GetAsync(cancellationToken: _loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the fleet's neighbours for device {DeviceId}", _deviceId);
            return Array.Empty<NetworkLink>();
        }
    }

    // ------------------------------------------------------------------ CSV export (#67)

    // Each table's rows as shown - after its search - named after the device.
    private CsvExport? _portsCsv;
    private CsvExport? _vlansCsv;
    private CsvExport? _fdbCsv;
    private CsvExport? _arpCsv;
    private CsvExport? _sensorsCsv;

    private CsvExport? _eventLogCsv;
    private CsvExport? _alertHistoryCsv;

    /// <summary>The view supplies grid order; headless callers use the filtered source order.</summary>
    public Func<IEnumerable<EventLogItemViewModel>>? EventLogExportRows { get; set; }

    /// <summary>The view supplies grid order for the loaded alert history.</summary>
    public Func<IEnumerable<AlertLogItemViewModel>>? AlertHistoryExportRows { get; set; }

    public CsvExport EventLogCsv => _eventLogCsv ??= new CsvExport(
        () => $"device-{_deviceId}-eventlog",
        new[] { "Time", "Type", "User", "Message" },
        () => (EventLogExportRows?.Invoke() ?? EventLogView.Cast<EventLogItemViewModel>())
            .Select(e => CsvExport.Row(e.TimeText, e.TypeText, e.Username, e.Message)));

    public CsvExport AlertHistoryCsv => _alertHistoryCsv ??= new CsvExport(
        () => $"device-{_deviceId}-alertlog",
        new[] { "Time", "Rule", "Severity", "State", "Detail" },
        () => (AlertHistoryExportRows?.Invoke() ?? AlertHistoryList.View.Cast<AlertLogItemViewModel>())
            .Select(a => CsvExport.Row(a.TimeText, a.RuleName, a.SeverityText, a.StateText, a.DetailText)));

    // The counts beside each table's search, and on its Export button (#695).

    public string PortsExportHint => ExportHint(PortsView);

    public string VlansCountText => RowCountText(VlansView, VlanEntries.Count, "VLAN", "VLANs");

    public string VlansExportHint => ExportHint(VlansView);

    public string FdbCountText => RowCountText(FdbView, FdbEntries.Count, "FDB entry", "FDB entries");

    public string FdbExportHint => ExportHint(FdbView);

    public string ArpCountText => RowCountText(ArpView, ArpEntries.Count, "ARP entry", "ARP entries");

    public string ArpExportHint => ExportHint(ArpView);

    private static string ExportHint(FilteredView view) => ExportHint(view.Cast<object>().Count());

    internal static string ExportHint(int rows) => rows switch
    {
        0 => "No rows to export",
        1 => "Export the 1 row shown",
        _ => $"Export the {rows.ToString("N0", CultureInfo.CurrentCulture)} rows shown",
    };

    private static string RowCountText(FilteredView view, int total, string one, string many) => RowCountText(view.Cast<object>().Count(), total, one, many);

    /// <summary>"24 VLANs", or "3 of 24 VLANs" while a search hides some; nothing before there are any.</summary>
    internal static string RowCountText(int shown, int total, string one, string many)
    {
        if (total == 0)
        {
            return string.Empty;
        }

        var all = $"{total.ToString("N0", CultureInfo.CurrentCulture)} {(total == 1 ? one : many)}";
        return shown == total ? all : $"{shown.ToString("N0", CultureInfo.CurrentCulture)} of {all}";
    }

    public CsvExport PortsCsv => _portsCsv ??= new CsvExport(
        () => $"{Name}-ports",
        PortItemViewModel.CsvHeaders,
        () => PortsView.Cast<PortItemViewModel>().Select(p => p.CsvRow()));

    public CsvExport VlansCsv => _vlansCsv ??= new CsvExport(
        () => $"{Name}-vlans",
        new[] { "VLAN", "Name", "Ports" },
        () => VlansView.Cast<VlanItemViewModel>().Select(v => CsvExport.Row(v.NumberText, v.NameText, v.PortsSummaryText)));

    public CsvExport FdbCsv => _fdbCsv ??= new CsvExport(
        () => $"{Name}-fdb",
        new[] { "MAC", "Port", "VLAN", "VLAN name", "Updated" },
        () => FdbView.Cast<FdbItemViewModel>().Select(f => CsvExport.Row(f.MacAddressText, f.PortText, f.VlanText, f.VlanNameText, f.UpdatedText)));

    public CsvExport ArpCsv => _arpCsv ??= new CsvExport(
        () => $"{Name}-arp",
        new[] { "IP address", "MAC", "Port" },
        () => ArpView.Cast<ArpItemViewModel>().Select(a => CsvExport.Row(a.Ipv4AddressText, a.MacAddressText, a.PortText)));

    public CsvExport SensorsCsv => _sensorsCsv ??= new CsvExport(
        () => $"{Name}-sensors",
        new[] { "Group", "Sensor", "Measures", "Status", "Value", "Last change" },
        () => SensorList.Rows.Select(s => CsvExport.Row(
            DeviceSensorList.GroupName(s, SensorList.Grouping), s.ListName, s.ClassDisplayText, s.SeverityText, s.ValueText, s.LastUpdateText)));

    // ------------------------------------------------------------------ neighbours

    /// <summary>What this device is connected to - see <see cref="DeviceNeighbours"/>.</summary>
    public BatchObservableCollection<DeviceNeighbourItemViewModel> Neighbours { get; } = new();

    private bool _hasLoadedNeighbours;
    private string _neighbourSearchText = string.Empty;

    public bool HasNeighbours => Neighbours.Count > 0;

    public bool IsLoadingNeighbours => !_hasLoadedNeighbours;

    /// <summary>Shown while loading, so the item doesn't pop in and shift the list; hidden once there turn out to be none.</summary>
    public bool ShowNeighboursNav => IsLoadingNeighbours || HasNeighbours;

    public bool ShowNeighboursEmptyMessage => !IsLoadingNeighbours && !HasNeighbours;

    /// <summary>The Neighbours tab's search - name, description, either port, or how it matched.</summary>
    public string NeighbourSearchText
    {
        get => _neighbourSearchText;
        set
        {
            if (SetProperty(ref _neighbourSearchText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(VisibleNeighbours));
            }
        }
    }

    // A new list each time, so the graph sees a change and redraws.
    public IReadOnlyList<DeviceNeighbourItemViewModel> VisibleNeighbours => string.IsNullOrWhiteSpace(_neighbourSearchText)
        ? Neighbours.ToList()
        : Neighbours.Where(n => n.Matches(_neighbourSearchText.Trim())).ToList();

    /// <summary>"12 neighbours · 9 in LibreNMS".</summary>
    public string NeighboursSummaryText
    {
        get
        {
            var known = Neighbours.Count(n => n.IsKnownDevice);
            var total = Neighbours.Count == 1 ? "1 neighbour" : $"{Neighbours.Count} neighbours";
            return $"{total} · {known} in LibreNMS";
        }
    }

    /// <summary>The Overview's Connected to card: live, known devices first.</summary>
    public IReadOnlyList<DeviceNeighbourItemViewModel> ConnectedTo => Neighbours.Take(5).ToList();

    public bool HasMoreNeighbours => Neighbours.Count > 5;

    public string MoreNeighboursText => $"View all {Neighbours.Count}";

    private void BuildNeighbours(IReadOnlyList<NetworkLink> ownLinks, IReadOnlyList<NetworkLink> fleetLinks, IReadOnlyDictionary<int, NeighbourMatch> linkMatches)
    {
        var portNames = Ports.ToDictionary(p => p.Model.PortId, p => p.DisplayName);
        var matches = linkMatches.ToDictionary(kv => kv.Key, kv => (kv.Value.DeviceId, kv.Value.Kind));
        var built = DeviceNeighbours.Build(_deviceId, ownLinks, fleetLinks, portNames, matches);

        var portsById = Ports.ToDictionary(p => p.Model.PortId);
        var style = _settings.Current.DeviceNameStyle;
        var thisName = Name;

        var items = built
            .Select(n =>
            {
                var device = n.RemoteDeviceId is { } id ? _deviceCache.Get(id) : null;
                var name = device is null ? null : style.Resolve(device, device.Hostname);
                PortItemViewModel? localPort = n.LocalPortId is { } portId && portsById.TryGetValue(portId, out var port) ? port : null;
                return new DeviceNeighbourItemViewModel(n, device, name, localPort, thisName, OpenRelatedDevice);
            })
            .OrderBy(n => n.SortRank)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        using (Neighbours.BeginBatch())
        {
            Neighbours.Clear();
            foreach (var item in items)
            {
                Neighbours.Add(item);
            }
        }

        _hasLoadedNeighbours = true;
        OnPropertyChanged(nameof(HasNeighbours));
        OnPropertyChanged(nameof(IsLoadingNeighbours));
        OnPropertyChanged(nameof(ShowNeighboursNav));
        OnPropertyChanged(nameof(ShowNeighboursEmptyMessage));
        OnPropertyChanged(nameof(VisibleNeighbours));
        OnPropertyChanged(nameof(NeighboursSummaryText));
        OnPropertyChanged(nameof(ConnectedTo));
        OnPropertyChanged(nameof(HasMoreNeighbours));
        OnPropertyChanged(nameof(MoreNeighboursText));
        OnPropertyChanged(nameof(HasNetworkSection));

        _ = NameNeighbourPortsAsync(items);
    }

    /// <summary>Most neighbours whose port lists are fetched to name their end of a connection only they report.</summary>
    private const int MaxNeighbourPortLookups = 4;

    /// <summary>
    /// A connection only the neighbour reports names this device's port but
    /// not the neighbour's own - that comes from the neighbour's port list.
    /// Best effort: a failure leaves "Unknown port".
    /// </summary>
    private async Task NameNeighbourPortsAsync(IReadOnlyList<DeviceNeighbourItemViewModel> items)
    {
        var wanted = items
            .Where(i => i.Model.Source == NeighbourSource.Neighbour && i.Model.RemoteDeviceId is > 0 && i.Model.RemotePortId is > 0)
            .GroupBy(i => i.Model.RemoteDeviceId!.Value)
            .Take(MaxNeighbourPortLookups)
            .ToList();

        foreach (var group in wanted)
        {
            try
            {
                var ports = await _client.Ports.ListForDeviceAsync(group.Key, _loadCts.Token).ConfigureAwait(true);
                var names = ports.ToDictionary(p => p.PortId, p => p.DisplayName);
                foreach (var item in group)
                {
                    if (names.TryGetValue(item.Model.RemotePortId!.Value, out var name))
                    {
                        item.SetRemotePortName(name);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not name the ports of neighbour {DeviceId}", group.Key);
            }
        }
    }

    private async Task<IReadOnlyList<DeviceIpAddress>> TryLoadIpAddressesAsync()
    {
        try
        {
            return await _client.Ports.ListIpAddressesAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load IP addresses for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
            return Array.Empty<DeviceIpAddress>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load IP addresses for device {DeviceId}", _deviceId);
            return Array.Empty<DeviceIpAddress>();
        }
    }

    /// <summary>
    /// Every VLAN configured on this device - its own tab, and also what
    /// an older server's <see cref="FdbEntry.VlanId"/> resolves against on the
    /// FDB tab, and where VLAN names come from (see <see cref="_fdbVlans"/>).
    /// LibreNMS 26.11 sends the number itself, so its FDB rows show their
    /// VLAN even when this fails (core#86). The VLANs endpoint has no per-device filter
    /// that also returns the internal id FdbEntry.VlanId needs (see
    /// <see cref="IVlansApi"/>'s remarks), so it comes back for the whole
    /// fleet and is filtered down here - fetched independently, same as
    /// ports/resources, so a problem here cannot take another tab down with it.
    /// </summary>
    private async Task LoadVlansAsync()
    {
        try
        {
            var vlans = await _client.Vlans.ListAsync(_loadCts.Token).ConfigureAwait(true);

            var mine = vlans
                .Where(v => v.DeviceId == _deviceId)
                .OrderBy(v => v.VlanNumber)
                .ToList();

            // FdbItemViewModel rows already built hold this same lookup (see
            // LoadFdbAsync), so RefreshVlan below makes them read the new one.
            _fdbVlans.Resolver = new FdbVlanResolver(mine);

            VlanEntries.ReplaceAll(mine.Select(vlan => new VlanItemViewModel(vlan, Ports)));

            // FDB rows built before this finished resolved against whatever
            // _fdbVlans held at the time (likely nothing) - tell them to
            // re-check now that it is populated.
            foreach (var entry in FdbEntries)
            {
                entry.RefreshVlan();
            }

            OnPropertyChanged(nameof(HasVlans));
            OnPropertyChanged(nameof(HasVisibleVlans));
            OnPropertyChanged(nameof(VlansCountText));
            OnPropertyChanged(nameof(VlansExportHint));
            OnPropertyChanged(nameof(ShowVlansEmptyMessage));
            OnPropertyChanged(nameof(ShowVlansNoMatchesMessage));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load VLANs for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load VLANs for device {DeviceId}", _deviceId);
        }
        finally
        {
            _hasLoadedVlans = true;
            OnPropertyChanged(nameof(IsLoadingVlans));
            OnPropertyChanged(nameof(ShowVlansNav));
            OnPropertyChanged(nameof(ShowVlansEmptyMessage));
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    /// <summary>
    /// The MAC address table. Fetched independently, same as ports/resources,
    /// so a problem here cannot take another tab down with it - most devices
    /// (anything that is not a switch) report none of these at all, which is
    /// not an error, just an empty result.
    /// </summary>
    private async Task LoadFdbAsync()
    {
        try
        {
            var entries = await _client.Fdb.ListForDeviceAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);

            FdbEntries.ReplaceAll(entries
                .OrderBy(e => e.MacAddress, StringComparer.OrdinalIgnoreCase)
                .Select(entry => new FdbItemViewModel(entry, _portNamesByPortId, _fdbVlans, _settings.Current.ServerTimestampsAreUtc)));

            OnPropertyChanged(nameof(HasFdbEntries));
            OnPropertyChanged(nameof(HasVisibleFdbEntries));
            OnPropertyChanged(nameof(FdbCountText));
            OnPropertyChanged(nameof(FdbExportHint));
            OnPropertyChanged(nameof(ShowFdbEmptyMessage));
            OnPropertyChanged(nameof(ShowFdbNoMatchesMessage));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load the FDB for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the FDB for device {DeviceId}", _deviceId);
        }
        finally
        {
            _hasLoadedFdb = true;
            OnPropertyChanged(nameof(IsLoadingFdb));
            OnPropertyChanged(nameof(ShowFdbNav));
            OnPropertyChanged(nameof(ShowFdbEmptyMessage));
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    /// <summary>The ARP table. Fetched independently - see <see cref="LoadFdbAsync"/>'s remarks, which apply equally here.</summary>
    private async Task LoadArpAsync()
    {
        try
        {
            var entries = await _client.Arp.ListForDeviceAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);

            ArpEntries.ReplaceAll(entries
                .OrderBy(e => e.Ipv4Address, StringComparer.OrdinalIgnoreCase)
                .Select(entry => new ArpItemViewModel(entry, _portNamesByPortId)));

            OnPropertyChanged(nameof(HasArpEntries));
            OnPropertyChanged(nameof(HasVisibleArpEntries));
            OnPropertyChanged(nameof(ArpCountText));
            OnPropertyChanged(nameof(ArpExportHint));
            OnPropertyChanged(nameof(ShowArpEmptyMessage));
            OnPropertyChanged(nameof(ShowArpNoMatchesMessage));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load the ARP table for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the ARP table for device {DeviceId}", _deviceId);
        }
        finally
        {
            _hasLoadedArp = true;
            OnPropertyChanged(nameof(IsLoadingArp));
            OnPropertyChanged(nameof(ShowArpNav));
            OnPropertyChanged(nameof(ShowArpEmptyMessage));
            OnPropertyChanged(nameof(HasNetworkSection));
        }
    }

    /// <summary>
    /// CPU/memory/disk usage. Fetched independently, same as ports/neighbours,
    /// so a problem here cannot take another tab down with it - most devices
    /// (switches, PDUs, anything SNMP-only) report none of these at all, which
    /// is not an error, just an empty result.
    /// </summary>
    private async Task LoadResourcesAsync()
    {
        try
        {
            var processorsTask = _client.Health.ListProcessorsAsync(_deviceId, _loadCts.Token);
            var mempoolsTask = _client.Health.ListMempoolsAsync(_deviceId, _loadCts.Token);
            var storageTask = _client.Health.ListStorageAsync(_deviceId, _loadCts.Token);
            await Task.WhenAll(processorsTask, mempoolsTask, storageTask).ConfigureAwait(true);

            using (Processors.BeginBatch())
            {
                Processors.Clear();
                foreach (var processor in processorsTask.Result.OrderBy(p => p.Description, StringComparer.OrdinalIgnoreCase))
                {
                    Processors.Add(new ProcessorItemViewModel(processor));
                }
            }

            using (Mempools.BeginBatch())
            {
                Mempools.Clear();
                foreach (var mempool in mempoolsTask.Result.OrderBy(m => m.Description, StringComparer.OrdinalIgnoreCase))
                {
                    Mempools.Add(new MempoolItemViewModel(mempool));
                }
            }

            ShowStorage(storageTask.Result);

            OnPropertyChanged(nameof(HasResources));
            OnPropertyChanged(nameof(HasProcessors));
            OnPropertyChanged(nameof(HasMempools));
            OnPropertyChanged(nameof(CpuUsagePercent));
            OnPropertyChanged(nameof(MemoryUsagePercent));
            OnPropertyChanged(nameof(DiskUsagePercent));
            OnPropertyChanged(nameof(ResourceSummaryText));
            OnPropertyChanged(nameof(OverviewResources));
            OnPropertyChanged(nameof(HasOverviewResources));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load resources for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load resources for device {DeviceId}", _deviceId);
        }
        finally
        {
            _hasLoadedResources = true;
            OnPropertyChanged(nameof(IsLoadingResources));
            OnPropertyChanged(nameof(ShowResourcesNav));
            OnPropertyChanged(nameof(ShowHardwareGroup));
            OnPropertyChanged(nameof(ShowResourcesEmptyMessage));
        }
    }

    /// <summary>
    /// Uptime percentage (1 day/7 day/30 day/1 year) and downtime history.
    /// Fetched independently, same as ports/resources, so a problem here
    /// cannot take another tab down with it.
    /// </summary>
    private async Task LoadAvailabilityAsync()
    {
        try
        {
            var availabilityTask = _client.Devices.GetAvailabilityAsync(_deviceId, _loadCts.Token);
            var outagesTask = _client.Devices.GetOutagesAsync(_deviceId, _loadCts.Token);
            await Task.WhenAll(availabilityTask, outagesTask).ConfigureAwait(true);

            // Identified by duration rather than array position - LibreNMS's
            // own ordering is not worth trusting blindly, and this is cheap
            // either way since there are only ever four of them.
            double? PercentFor(long durationSeconds) => availabilityTask.Result
                .FirstOrDefault(w => w.DurationSeconds == durationSeconds)?.Percent;

            _availability1Day = PercentFor(86_400);
            _availability7Day = PercentFor(604_800);
            _availability30Day = PercentFor(2_592_000);
            _availability1Year = PercentFor(31_536_000);

            // The outage still open, if any: when this spell of down time began (#687).
            _downSince = outagesTask.Result
                .Where(o => o.GoingDown is not null && o.UpAgain is null)
                .Select(o => o.GoingDown)
                .Max();

            using (Outages.BeginBatch())
            {
                Outages.Clear();
                foreach (var outage in outagesTask.Result
                    .OrderByDescending(o => o.GoingDown)
                    .Take(MaxOutagesShown))
                {
                    Outages.Add(new OutageItemViewModel(outage));
                }
            }

            using (AvailabilityTimeline.BeginBatch())
            {
                AvailabilityTimeline.Clear();
                foreach (var day in BuildAvailabilityTimeline(outagesTask.Result))
                {
                    AvailabilityTimeline.Add(day);
                }
            }

            OnPropertyChanged(nameof(HasAvailability));
            OnPropertyChanged(nameof(Availability1DayText));
            OnPropertyChanged(nameof(Availability7DayText));
            OnPropertyChanged(nameof(Availability30DayText));
            OnPropertyChanged(nameof(Availability30DayFraction));
            OnPropertyChanged(nameof(AvailabilityTileSeverity));
            OnPropertyChanged(nameof(Availability1YearText));
            OnPropertyChanged(nameof(HasOutages));
            RaiseUptimeTile();
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load availability for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load availability for device {DeviceId}", _deviceId);
        }
    }

    /// <summary>
    /// Every LibreNMS device group this device belongs to. Fetched
    /// independently, same as ports/resources, so a problem here cannot take
    /// another section down with it - most devices are in no group at all,
    /// which is not an error, just an empty result.
    /// </summary>
    private async Task LoadDeviceGroupsAsync()
    {
        try
        {
            var groups = await _client.DeviceGroups.ListForDeviceAsync(_deviceId, _loadCts.Token).ConfigureAwait(true);

            using (DeviceGroups.BeginBatch())
            {
                DeviceGroups.Clear();
                foreach (var group in groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
                {
                    DeviceGroups.Add(new DeviceGroupItemViewModel(group, ShowDevicesForGroup));
                }
            }

            OnPropertyChanged(nameof(HasDeviceGroups));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load device groups for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load device groups for device {DeviceId}", _deviceId);
        }
    }

    /// <summary>
    /// Closes this window and jumps to the Devices tab isolated down to one
    /// of this device's own groups, discarding whatever filters were already
    /// set there - see <see cref="ShowDevicesForLocation"/>'s remarks, which
    /// apply equally here.
    /// </summary>
    private void ShowDevicesForGroup(string groupName)
    {
        _windows.ShowDevicesFilteredByGroup(groupName);
        _windows.CloseDeviceDetail(_deviceId);
    }

    private static string FormatPercent(double? percent) =>
        percent is { } value ? value.ToString("0.##", CultureInfo.InvariantCulture) + "%" : "-";

    /// <summary>
    /// Buckets every outage into local calendar days over the trailing
    /// <see cref="AvailabilityTimelineDays"/> window, oldest first, summing
    /// however much of each day fell inside a down period (an outage can span
    /// midnight, or several days). An outage still ongoing (<see cref="DeviceOutage.UpAgain"/>
    /// null) is treated as down through to now.
    /// </summary>
    private static List<OutageDayViewModel> BuildAvailabilityTimeline(IReadOnlyList<DeviceOutage> outages)
    {
        var today = DateTime.Today;
        var days = new List<OutageDayViewModel>(AvailabilityTimelineDays);

        for (var offset = AvailabilityTimelineDays - 1; offset >= 0; offset--)
        {
            var dayStart = today.AddDays(-offset);
            var dayEnd = dayStart.AddDays(1);
            double downSeconds = 0;

            foreach (var outage in outages)
            {
                if (outage.GoingDown is not { } start)
                {
                    continue;
                }

                var localStart = start.ToLocalTime();
                var localEnd = (outage.UpAgain ?? DateTime.UtcNow).ToLocalTime();

                var overlapStart = localStart > dayStart ? localStart : dayStart;
                var overlapEnd = localEnd < dayEnd ? localEnd : dayEnd;

                if (overlapEnd > overlapStart)
                {
                    downSeconds += (overlapEnd - overlapStart).TotalSeconds;
                }
            }

            days.Add(new OutageDayViewModel(DateOnly.FromDateTime(dayStart), downSeconds));
        }

        return days;
    }

    /// <summary>
    /// LibreNMS's general audit trail for the device (config changes, up/down
    /// transitions, polling events, ...) - distinct from the alert log, which
    /// is only what tripped an alert rule. Fetched independently, same as
    /// ports/neighbours, so a problem here cannot take another tab down with it.
    /// Always fetches from scratch at <see cref="EventLogPageSize"/> - see
    /// <see cref="LoadMoreEventLogAsync"/> for how "load more" widens that.
    /// </summary>
    private async Task LoadEventLogAsync()
    {
        _eventLogLimit = EventLogPageSize;

        try
        {
            var entries = await _client.Logs.ListEventLogAsync(_deviceId, _eventLogLimit, _loadCts.Token).ConfigureAwait(true);

            _loadedEventLogIds.Clear();
            var eventLogItems = new List<EventLogItemViewModel>();
            foreach (var entry in entries)
            {
                eventLogItems.Add(new EventLogItemViewModel(entry, _settings.Current.ServerTimestampsAreUtc));
                _loadedEventLogIds.Add(entry.Id);
            }

            EventLog.ReplaceAll(eventLogItems);

            HasMoreEventLog = entries.Count >= _eventLogLimit;

            OnPropertyChanged(nameof(HasEventLog));
            OnPropertyChanged(nameof(HasVisibleEventLog));
            OnPropertyChanged(nameof(ShowEventLogEmptyMessage));
            OnPropertyChanged(nameof(ShowEventLogNoMatchesMessage));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load event log for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load event log for device {DeviceId}", _deviceId);
        }
        finally
        {
            _hasLoadedEventLog = true;
            OnPropertyChanged(nameof(IsLoadingEventLog));
            OnPropertyChanged(nameof(ShowEventLogEmptyMessage));
            SelectPendingEventLogEntry();
        }
    }

    /// <summary>
    /// LibreNMS's eventlog endpoint has no working offset parameter - a
    /// "start" query parameter was tried and confirmed (against a real
    /// server, via logging) to have no effect, always returning the same top
    /// entries regardless. "Load more" therefore re-issues the same query
    /// with a bigger <see cref="_eventLogLimit"/> - the server always returns
    /// the newest N, so a bigger N is the existing entries plus more older
    /// ones tacked on the end - and only the new tail (by id, in case that
    /// assumption ever breaks) is appended, so the grid does not visibly
    /// rebuild from scratch.
    /// </summary>
    private async Task LoadMoreEventLogAsync()
    {
        IsLoadingMoreEventLog = true;
        var newLimit = _eventLogLimit + EventLogPageSize;

        try
        {
            var entries = await _client.Logs.ListEventLogAsync(_deviceId, newLimit, _loadCts.Token).ConfigureAwait(true);

            var added = 0;
            foreach (var entry in entries)
            {
                if (_loadedEventLogIds.Add(entry.Id))
                {
                    EventLog.Add(new EventLogItemViewModel(entry, _settings.Current.ServerTimestampsAreUtc));
                    added++;
                }
            }

            _eventLogLimit = newLimit;
            HasMoreEventLog = added > 0 && entries.Count >= newLimit;
            OnPropertyChanged(nameof(HasEventLog));
            OnPropertyChanged(nameof(HasVisibleEventLog));
            OnPropertyChanged(nameof(ShowEventLogNoMatchesMessage));
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
            // Unlike the catches below, cancellation doesn't mean "no more
            // results exist", so HasMoreEventLog is deliberately left as-is.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load more event log entries for device {DeviceId}: {ServerMessage}", _deviceId, ex.ServerMessage);
            HasMoreEventLog = false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load more event log entries for device {DeviceId}", _deviceId);
            HasMoreEventLog = false;
        }
        finally
        {
            IsLoadingMoreEventLog = false;
        }

        // Still looking for an entry ShowEventLogEntry asked for (#304)?
        if (!_loadCts.IsCancellationRequested)
        {
            SelectPendingEventLogEntry();
        }
    }

    private bool FilterEventLogEntry(object item)
    {
        if (item is not EventLogItemViewModel entry)
        {
            return false;
        }

        var term = EventLogSearchText;
        if (string.IsNullOrWhiteSpace(term))
        {
            return true;
        }

        return entry.Message.Contains(term, StringComparison.OrdinalIgnoreCase)
            || entry.TypeText.Contains(term, StringComparison.OrdinalIgnoreCase)
            || entry.Username.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private bool FilterPortEntry(object item) =>
        item is PortItemViewModel entry
        && PortStates.Matches(entry)
        && (string.IsNullOrWhiteSpace(PortSearchText) || entry.Matches(PortSearchText.Trim()));

    private bool FilterVlanEntry(object item) =>
        item is VlanItemViewModel entry
        && (string.IsNullOrWhiteSpace(VlanSearchText) || entry.Matches(VlanSearchText.Trim()));

    private bool FilterFdbEntry(object item) =>
        item is FdbItemViewModel entry
        && (string.IsNullOrWhiteSpace(FdbSearchText) || entry.Matches(FdbSearchText.Trim()));

    private bool FilterArpEntry(object item) =>
        item is ArpItemViewModel entry
        && (string.IsNullOrWhiteSpace(ArpSearchText) || entry.Matches(ArpSearchText.Trim()));

    private Task RefreshAsync()
    {
        _deviceMonitor.RequestRefresh();
        _sensorMonitor.RequestRefresh();
        _alertMonitor.RequestRefresh();

        var tasks = new List<Task>
        {
            LoadAlertHistoryAsync(), LoadPortsAsync(), LoadResourcesAsync(), LoadAvailabilityAsync(),
            LoadDeviceGroupsAsync(), LoadVlansAsync(), LoadFdbAsync(), LoadArpAsync(), LoadEventLogAsync(), Inventory.LoadAsync(), Transceivers.LoadAsync(), Routing.LoadAsync(),
            Wireless.LoadAsync(),
        };

        // Unlike every other section here, only actually calls out to
        // Unimus when it's configured at all - see the constructor's own
        // eager call for why this one is eager rather than load-on-select.
        if (_unimus.IsConfigured)
        {
            tasks.Add(LoadConfigAsync());
        }

        // Only once its tab has been opened - see GraylogMessagesViewModel.
        tasks.Add(Graylog.RefreshIfLoadedAsync());

        return Task.WhenAll(tasks);
    }

    /// <summary>
    /// Asks LibreNMS to rediscover this device now (see <see cref="IDevicesApi.DiscoverAsync"/>).
    /// LibreNMS runs it on its own schedule, so <see cref="Rediscovery"/> then
    /// watches for the result; nothing here is reloaded until the user asks.
    /// </summary>
    private async Task RediscoverAsync()
    {
        IsRediscovering = true;

        try
        {
            await Rediscovery.RequestAsync(_loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // The window closed first.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not trigger rediscovery for device {DeviceId}", _deviceId);
            _windows.ShowError("Rediscover failed", ex.ToUserMessage());
        }
        finally
        {
            IsRediscovering = false;
        }
    }

    private void OnRediscoveryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceRediscoveryViewModel.IsWaiting)) RediscoverCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Opens the "Schedule maintenance" dialog (issue #38) and, on success,
    /// requests a fresh poll so the device's state badge picks up
    /// <see cref="DeviceState.Maintenance"/> as soon as LibreNMS reports it
    /// (see <see cref="Services.DeviceMonitor"/>, which already checks
    /// <see cref="IDevicesApi.IsUnderMaintenanceAsync"/> on every poll -
    /// there was just never a way to schedule one from here before).
    /// </summary>
    private void ScheduleMaintenance()
    {
        var message = _windows.ShowScheduleMaintenanceDialog(_deviceId, Name);
        if (message is null)
        {
            return;
        }

        _windows.ShowInformation("Maintenance scheduled", message);
        _deviceMonitor.RequestRefresh();
    }

    /// <summary>
    /// Permanently removes this device from LibreNMS (LibreNMS itself does
    /// not support a "soft" delete/undelete for devices, only <see cref="Device.Ignore"/>/
    /// <see cref="Device.Disabled"/>, which are separate operations), after an
    /// explicit confirmation naming the device. On success, closes this
    /// window and refreshes the device list so the removed device disappears
    /// from it immediately rather than on the next timed poll.
    /// </summary>
    private async Task DeleteAsync()
    {
        var name = !string.IsNullOrWhiteSpace(_device?.BestName) ? _device.BestName : _editHostname;
        if (!_windows.ConfirmTyped(
                $"Delete {name}?",
                $"This permanently removes the device, its history and all graphs from LibreNMS. {Confirmations.CannotBeUndone}",
                "Delete device",
                name,
                "Type the device name to confirm"))
        {
            return;
        }

        IsDeleting = true;

        try
        {
            var message = await _client.Devices.DeleteAsync(_deviceId).ConfigureAwait(true);
            ForgetPinnedAndRecentlyViewed();
            _deviceMonitor.RequestRefresh();
            _windows.ShowInformation("Device deleted", message);
            _windows.CloseDeviceDetail(_deviceId);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not delete device {DeviceId}", _deviceId);
            _windows.ShowError("Delete failed", ex.ToUserMessage());
        }
        finally
        {
            IsDeleting = false;
        }
    }

    /// <summary>
    /// Navigates to the Edit section, resetting its draft fields from the
    /// current device every time - switching away and back discards an
    /// unsaved edit rather than leaving stale text sitting there.
    /// </summary>
    /// <summary>Jumps to the Graphs section with a specific graph pre-selected - see <see cref="GraphsSectionViewModel.SelectGraphByNameAsync"/>.</summary>
    public void ShowGraph(string graphName)
    {
        SelectedSection = DeviceDetailSection.Graphs;
        _ = Graphs.SelectGraphByNameAsync(graphName);
    }

    /// <summary>Jumps to the Graphs section with one port's graph - a click on one under the Ports table.</summary>
    public void ShowPortGraph(string ifName, string graphType)
    {
        // Asked for first, so the section's first visit loads this rather than the device's first graph.
        _ = Graphs.ShowPortGraphAsync(ifName, graphType);
        SelectedSection = DeviceDetailSection.Graphs;
    }

    private void SelectEdit()
    {
        ResetEditFields();

        if (!_hasLoadedPollerGroupsOnce)
        {
            _hasLoadedPollerGroupsOnce = true;
            _ = LoadPollerGroupsAsync();
            _ = LoadKnownOperatingSystemsAsync();
        }

        SelectedSection = DeviceDetailSection.Edit;
    }

    /// <summary>Reverts all draft Edit fields back to the device's saved values (#668).</summary>
    private void DiscardEdit() => ResetEditFields();

    private void ResetEditFields()
    {
        EditHostname = _device?.Hostname ?? string.Empty;
        EditLocation = _device?.Location ?? string.Empty;
        EditDisplayName = _device?.DisplayTemplate ?? string.Empty;
        EditType = _device?.Type ?? string.Empty;
        EditPurpose = _device?.Purpose ?? string.Empty;
        EditOverrideSysLocation = _device?.OverrideSysLocation ?? false;
        EditContact = _device?.Contact ?? string.Empty;
        EditOverrideSysContact = _device?.OverrideSysContact ?? false;
        OnPropertyChanged(nameof(IsSysContactOverrideKnown));
        EditNotes = _device?.Notes ?? string.Empty;
        EditDisabled = _device?.Disabled ?? false;
        EditIgnore = _device?.Ignore ?? false;
        EditIgnoreStatus = _device?.IgnoreStatus ?? false;
        SelectedPollerGroup = PollerGroups.FirstOrDefault(g => g.Id == _device?.PollerGroup) ?? DefaultPollerGroup;

        // Never pre-filled from the device - see EditChangeSnmp's remarks.
        EditChangeSnmp = false;
        SetEditPingOnly(false);
        SetEditSnmpVersion(v2c: true);
        EditCommunity = string.Empty;
        EditAuthLevel = "authPriv";
        EditAuthName = string.Empty;
        EditAuthPass = string.Empty;
        EditAuthAlgo = "SHA";
        EditCryptoPass = string.Empty;
        EditCryptoAlgo = "AES";
        EditSnmpOs = "ping";
        EditSysNameOverride = string.Empty;
        EditHardwareOverride = string.Empty;
        EditPort = string.Empty;
        EditTransport = string.Empty;

        Errors.Clear();
        EditErrorMessage = null;
        EditSuccessMessage = null;
        NotifyEditChangesStateChanged();
    }

    private void OnEditFieldChanged()
    {
        if (HasEditSuccess)
        {
            EditSuccessMessage = null;
        }

        NotifyEditChangesStateChanged();
    }

    private void NotifyEditChangesStateChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedEditChanges));
        OnPropertyChanged(nameof(EditChangesSummary));
        OnPropertyChanged(nameof(EditChangesTooltip));
        OnPropertyChanged(nameof(ShowEditCleanState));
        SaveEditCommand.RaiseCanExecuteChanged();
        DiscardEditCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Lists the user-facing names of Edit fields that currently differ from
    /// <see cref="_device"/> using the exact same comparison rules as
    /// <see cref="SaveEditAsync"/> so the sticky footer never disagrees with Save.
    /// </summary>
    private List<string> GetChangedEditFieldNames()
    {
        var changed = new List<string>();
        var newHostname = EditHostname.Trim();
        if (newHostname != (_device?.Hostname ?? string.Empty))
        {
            changed.Add("Hostname");
        }

        if (EditDisplayName.Trim() != (_device?.DisplayTemplate ?? string.Empty))
        {
            changed.Add("Display name");
        }

        if (EditType.Trim() != (_device?.Type ?? string.Empty))
        {
            changed.Add("Type");
        }

        if (EditPurpose.Trim() != (_device?.Purpose ?? string.Empty))
        {
            changed.Add("Description");
        }

        if (EditLocation.Trim() != (_device?.Location ?? string.Empty))
        {
            changed.Add("Location");
        }

        if (EditOverrideSysLocation != (_device?.OverrideSysLocation ?? false))
        {
            changed.Add("Location override");
        }

        if (EditContact.Trim() != (_device?.Contact ?? string.Empty))
        {
            changed.Add("Contact");
        }

        if (IsSysContactOverrideKnown && EditOverrideSysContact != (_device?.OverrideSysContact ?? false))
        {
            changed.Add("Contact override");
        }

        if (SelectedPollerGroup.Id != (_device?.PollerGroup ?? 0))
        {
            changed.Add("Poller group");
        }

        if (EditDisabled != (_device?.Disabled ?? false))
        {
            changed.Add("Disabled");
        }

        if (EditIgnore != (_device?.Ignore ?? false))
        {
            changed.Add("Ignore alerts");
        }

        if (EditIgnoreStatus != (_device?.IgnoreStatus ?? false))
        {
            changed.Add("Ignore status");
        }

        if (EditNotes.Trim() != (_device?.Notes ?? string.Empty))
        {
            changed.Add("Notes");
        }

        if (EditChangeSnmp)
        {
            changed.Add("SNMP settings");
        }

        return changed;
    }

    private async Task LoadPollerGroupsAsync()
    {
        try
        {
            var groups = await _client.PollerGroups.ListAsync(_loadCts.Token).ConfigureAwait(true);

            foreach (var group in groups)
            {
                // Skip a real id-0 row rather than showing two "poller 0"
                // entries side by side - LibreNMS itself treats 0 as the
                // implicit default regardless of whether a row exists for it.
                if (group.Id != 0)
                {
                    PollerGroups.Add(group);
                }
            }

            // The device's own poller group may only now be resolvable to a
            // real entry (rather than the synthetic default) now that the
            // full list has arrived.
            SelectedPollerGroup = PollerGroups.FirstOrDefault(g => g.Id == _device?.PollerGroup) ?? DefaultPollerGroup;
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load poller groups");
        }
    }

    private async Task LoadKnownOperatingSystemsAsync()
    {
        try
        {
            var devices = await _client.Devices.ListAsync(_loadCts.Token).ConfigureAwait(true);

            var distinctOperatingSystems = devices
                .Select(d => d.Os)
                .Where(os => !string.IsNullOrWhiteSpace(os))
                .Select(os => os!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(os => !os.Equals("ping", StringComparison.OrdinalIgnoreCase))
                .OrderBy(os => os, StringComparer.OrdinalIgnoreCase);

            foreach (var os in distinctOperatingSystems)
            {
                KnownOperatingSystems.Add(os);
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed while this was in flight - quietly give up.
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load the known OS list from the device fleet");
        }
    }

    /// <summary>
    /// Saves only the fields that actually changed from what LibreNMS
    /// already has - an unchanged field is left out of the request entirely
    /// rather than round-tripping its current value back to itself. A
    /// hostname change is a separate rename call (the polled identifier
    /// itself, not a stored column), sent first so the rest of the batch
    /// still targets the same device id regardless of the new hostname.
    /// </summary>
    private async Task SaveEditAsync()
    {
        if (!Errors.Submit())
        {
            EditNeedsCorrection?.Invoke(this, EventArgs.Empty);
            return;
        }

        var fields = new Dictionary<string, string?>();
        var newHostname = EditHostname.Trim();
        var hostnameChanged = newHostname.Length > 0 && newHostname != (_device?.Hostname ?? string.Empty);

        if (EditLocation.Trim() != (_device?.Location ?? string.Empty))
        {
            fields["location"] = string.IsNullOrWhiteSpace(EditLocation) ? null : EditLocation.Trim();
        }

        if (EditDisplayName.Trim() != (_device?.DisplayTemplate ?? string.Empty))
        {
            fields["display_template"] = string.IsNullOrWhiteSpace(EditDisplayName) ? null : EditDisplayName.Trim();
        }

        if (EditType.Trim() != (_device?.Type ?? string.Empty))
        {
            // LibreNMS's column takes a blank type but not a missing one.
            fields["type"] = EditType.Trim();
        }

        if (EditPurpose.Trim() != (_device?.Purpose ?? string.Empty))
        {
            fields["purpose"] = string.IsNullOrWhiteSpace(EditPurpose) ? null : EditPurpose.Trim();
        }

        if (EditOverrideSysLocation != (_device?.OverrideSysLocation ?? false))
        {
            fields["override_sysLocation"] = EditOverrideSysLocation ? "1" : "0";
        }

        if (EditContact.Trim() != (_device?.Contact ?? string.Empty))
        {
            fields["sysContact"] = string.IsNullOrWhiteSpace(EditContact) ? null : EditContact.Trim();
        }

        if (IsSysContactOverrideKnown && EditOverrideSysContact != (_device?.OverrideSysContact ?? false))
        {
            fields["override_sysContact"] = EditOverrideSysContact ? "1" : "0";
        }

        if (EditNotes.Trim() != (_device?.Notes ?? string.Empty))
        {
            fields["notes"] = string.IsNullOrWhiteSpace(EditNotes) ? null : EditNotes.Trim();
        }

        if (EditDisabled != (_device?.Disabled ?? false))
        {
            fields["disabled"] = EditDisabled ? "1" : "0";
        }

        if (EditIgnore != (_device?.Ignore ?? false))
        {
            fields["ignore"] = EditIgnore ? "1" : "0";
        }

        if (EditIgnoreStatus != (_device?.IgnoreStatus ?? false))
        {
            fields["ignore_status"] = EditIgnoreStatus ? "1" : "0";
        }

        if (SelectedPollerGroup.Id != (_device?.PollerGroup ?? 0))
        {
            fields["poller_group"] = SelectedPollerGroup.Id.ToString(CultureInfo.InvariantCulture);
        }

        // Only included when explicitly opted into (EditChangeSnmp) - see its
        // own remarks for why this can never be an accidental side effect of
        // saving the rest of the form.
        if (EditChangeSnmp)
        {
            if (EditIsPingOnly)
            {
                fields["snmp_disable"] = "1";
                fields["os"] = string.IsNullOrWhiteSpace(EditSnmpOs) ? "ping" : EditSnmpOs.Trim();
                fields["sysName"] = string.IsNullOrWhiteSpace(EditSysNameOverride) ? null : EditSysNameOverride.Trim();
                fields["hardware"] = string.IsNullOrWhiteSpace(EditHardwareOverride) ? null : EditHardwareOverride.Trim();
            }
            else
            {
                fields["snmp_disable"] = "0";
                fields["snmpver"] = EditIsSnmpV3 ? "v3" : EditIsSnmpV1 ? "v1" : "v2c";

                if (EditIsSnmpV3)
                {
                    fields["authlevel"] = EditAuthLevel;
                    fields["authname"] = string.IsNullOrWhiteSpace(EditAuthName) ? null : EditAuthName.Trim();
                    fields["authpass"] = string.IsNullOrWhiteSpace(EditAuthPass) ? null : EditAuthPass;
                    fields["authalgo"] = EditAuthAlgo;
                    fields["cryptopass"] = string.IsNullOrWhiteSpace(EditCryptoPass) ? null : EditCryptoPass;
                    fields["cryptoalgo"] = EditCryptoAlgo;
                }
                else
                {
                    fields["community"] = string.IsNullOrWhiteSpace(EditCommunity) ? null : EditCommunity.Trim();
                }
            }

            if (DeviceFieldRules.ParsePort(EditPort) is { } port)
            {
                fields["port"] = port.ToString(CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(EditTransport))
            {
                fields["transport"] = EditTransport.Trim();
            }
        }

        if (!hostnameChanged && fields.Count == 0)
        {
            EditSuccessMessage = "Nothing to save.";
            EditErrorMessage = null;
            return;
        }

        EditErrorMessage = null;
        EditSuccessMessage = null;
        IsSavingEdit = true;

        // Rename and the field-update batch are independent LibreNMS calls,
        // so one failing must not silently swallow the other - a rename
        // failure used to abort the whole save before the rest of the
        // batch (e.g. Display name) was even attempted, since both used to
        // share one try/catch.
        string? renameError = null;
        string? fieldsError = null;

        if (hostnameChanged)
        {
            try
            {
                await _client.Devices.RenameAsync(_deviceId, newHostname).ConfigureAwait(true);
                if (_device is not null)
                {
                    _device.Hostname = newHostname;
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not rename device {DeviceId} to {NewHostname}", _deviceId, newHostname);
                renameError = ex.ToUserMessage();
            }
        }

        if (fields.Count > 0)
        {
            try
            {
                await _client.Devices.UpdateFieldsAsync(_deviceId, fields).ConfigureAwait(true);

                // Applied locally immediately rather than waiting for the
                // next shared poll, so Overview and the header reflect the
                // edit right away instead of looking like it did nothing.
                if (_device is not null)
                {
                    if (fields.TryGetValue("location", out var location)) _device.Location = location;
                    if (fields.TryGetValue("display_template", out var displayTemplate))
                    {
                        _device.DisplayTemplate = displayTemplate;

                        // LibreNMS recomputes Display from this server-side
                        // (see Device.DisplayTemplate's remarks) rather than
                        // storing what was sent - mirror a literal value
                        // locally so the UI doesn't wait for the next poll,
                        // but leave an actual "{{ ... }}" template for the
                        // next poll to resolve rather than guessing at it.
                        if (!string.IsNullOrEmpty(displayTemplate) && !displayTemplate.Contains("{{"))
                        {
                            _device.Display = displayTemplate;
                        }
                    }
                    if (fields.TryGetValue("type", out var type)) _device.Type = type;
                    if (fields.TryGetValue("purpose", out var purpose)) _device.Purpose = purpose;
                    if (fields.ContainsKey("override_sysLocation")) _device.OverrideSysLocation = EditOverrideSysLocation;
                    if (fields.TryGetValue("sysContact", out var contact)) _device.Contact = contact;
                    if (fields.ContainsKey("override_sysContact")) _device.OverrideSysContact = EditOverrideSysContact;
                    if (fields.TryGetValue("notes", out var notes)) _device.Notes = notes;
                    if (fields.ContainsKey("disabled")) _device.Disabled = EditDisabled;
                    if (fields.ContainsKey("ignore")) _device.Ignore = EditIgnore;
                    if (fields.ContainsKey("ignore_status")) _device.IgnoreStatus = EditIgnoreStatus;
                    if (fields.ContainsKey("poller_group")) _device.PollerGroup = SelectedPollerGroup.Id;
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not update device {DeviceId}", _deviceId);
                fieldsError = ex.ToUserMessage();
            }
        }

        RaiseDeviceChanged();

        if (renameError is null && fieldsError is null)
        {
            EditChangeSnmp = false;
            EditSuccessMessage = "Saved";
        }
        else if (renameError is not null && fieldsError is not null)
        {
            EditErrorMessage = $"Rename failed: {renameError} Other fields also failed: {fieldsError}";
        }
        else if (renameError is not null)
        {
            EditErrorMessage = $"Rename failed: {renameError}";
            EditSuccessMessage = fields.Count > 0 ? "The rest of the form saved." : null;
        }
        else
        {
            EditErrorMessage = $"Save failed: {fieldsError}";
            EditSuccessMessage = hostnameChanged ? "The rename saved." : null;
        }

        IsSavingEdit = false;
        NotifyEditChangesStateChanged();
    }

    private void RaiseDeviceChanged()
    {
        HeaderLogo.Show(_device?.Icon);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(AlternateName));
        OnPropertyChanged(nameof(HasAlternateName));
        OnPropertyChanged(nameof(AlsoKnownAs));
        OnPropertyChanged(nameof(HasAlsoKnownAs));
        OnPropertyChanged(nameof(AlsoKnownAsToolTip));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateSeverity));
        OnPropertyChanged(nameof(Ip));
        OnPropertyChanged(nameof(Os));
        OnPropertyChanged(nameof(Hardware));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(TypeGlyph));
        OnPropertyChanged(nameof(HeroSubtitle));
        OnPropertyChanged(nameof(UptimeText));
        RaiseUptimeTile();
        OnPropertyChanged(nameof(HasLoaded));
        OnPropertyChanged(nameof(IsLoadingDevice));
        OnPropertyChanged(nameof(SysDescr));
        OnPropertyChanged(nameof(HasSysDescr));
        OnPropertyChanged(nameof(Serial));
        OnPropertyChanged(nameof(HasSerial));
        OnPropertyChanged(nameof(Contact));
        OnPropertyChanged(nameof(HasContact));
        OnPropertyChanged(nameof(SysObjectId));
        OnPropertyChanged(nameof(HasSysObjectId));
        OnPropertyChanged(nameof(InsertedText));
        OnPropertyChanged(nameof(HasInserted));
        OnPropertyChanged(nameof(LastDiscoveredText));
        OnPropertyChanged(nameof(HasLastDiscovered));
        OnPropertyChanged(nameof(LastPolledText));
        OnPropertyChanged(nameof(HasLastPolled));
        OnPropertyChanged(nameof(HasTechnicalDetails));
        OnPropertyChanged(nameof(HasLocation));
        ShowDevicesForLocationCommand.RaiseCanExecuteChanged();

        OnPropertyChanged(nameof(CanOpenExternally));
        OpenWebHttpCommand.RaiseCanExecuteChanged();
        OpenWebHttpsCommand.RaiseCanExecuteChanged();
        OpenTelnetCommand.RaiseCanExecuteChanged();
        OpenSshCommand.RaiseCanExecuteChanged();
    }

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value!;

    private static string TitleCase(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "-" : char.ToUpperInvariant(value[0]) + value[1..];

    private static string FormatUptime(long seconds)
    {
        if (seconds <= 0)
        {
            return "-";
        }

        var span = TimeSpan.FromSeconds(seconds);

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        return $"{Math.Max(1, (int)span.TotalMinutes)}m";
    }

    public void Dispose()
    {
        _screenLoad.Complete(MetricOutcome.Cancelled);
        Vulnerabilities?.Dispose();
        Graphs.Events?.Dispose();
        Graylog.PropertyChanged -= OnGraylogPropertyChanged;
        Inventory.PropertyChanged -= OnInventoryPropertyChanged;
        Transceivers.PropertyChanged -= OnInventoryPropertyChanged;
        Routing.PropertyChanged -= OnRoutingPropertyChanged;
        Wireless.PropertyChanged -= OnWirelessPropertyChanged;
        Graylog.Dispose();
        HeaderLogo.Dispose();
        PortCards.PropertyChanged -= OnPortCardsChanged;
        PortCards.Dispose();
        Rediscovery.PropertyChanged -= OnRediscoveryChanged;
        Rediscovery.Dispose();
        _loadCts.Cancel();
        _loadCts.Dispose();
        _deviceMonitor.Polled -= OnDevicePolled;
        _sensorMonitor.Polled -= OnSensorPolled;
        _alertMonitor.Polled -= OnAlertsPolled;
        if (_dependencies is not null)
        {
            _dependencies.Changed -= OnDependenciesChanged;
            DependencyCard?.Dispose();
        }
    }

    /// <summary>
    /// Classifies a reading purely against the limits LibreNMS itself has
    /// configured on that specific sensor (sensor_limit/_warn/_low/_low_warn) -
    /// the fallback for every sensor class outside <see cref="SensorCategoryRegistry"/>
    /// (voltage, current, power, ...), which have no app-wide setting to fall
    /// back to at all, unlike dBm/signal/temperature/fan speed (see
    /// <see cref="HybridThresholdEvaluator"/>, used for those via the registry).
    /// </summary>
    private sealed class SensorLimitThresholdEvaluator : IThresholdEvaluator
    {
        private readonly Sensor _sensor;

        public SensorLimitThresholdEvaluator(Sensor sensor) => _sensor = sensor;

        public AlertSeverity Evaluate(double value)
        {
            if (!double.IsFinite(value)) return AlertSeverity.Unknown;
            if (_sensor.LimitLow is null && _sensor.LimitLowWarn is null
                && _sensor.LimitHigh is null && _sensor.LimitHighWarn is null)
            {
                // Nothing configured on this sensor to judge it against -
                // "Unknown" reads as neutral, not as if it were fine.
                return AlertSeverity.Unknown;
            }

            if (_sensor.LimitLow is { } low && value <= low)
            {
                return AlertSeverity.Critical;
            }

            if (_sensor.LimitHigh is { } high && value >= high)
            {
                return AlertSeverity.Critical;
            }

            if (_sensor.LimitLowWarn is { } lowWarn && value <= lowWarn)
            {
                return AlertSeverity.Warning;
            }

            if (_sensor.LimitHighWarn is { } highWarn && value >= highWarn)
            {
                return AlertSeverity.Warning;
            }

            return AlertSeverity.Ok;
        }
    }
}

/// <summary>
/// Units for LibreNMS sensor classes outside <see cref="SensorCategoryRegistry"/>
/// (which already carries a unit for its four) - the API does not return a
/// unit string, so only classes worth labelling with confidence are included;
/// anything else (state, count, runtime, ...) is left bare rather than guessed.
/// </summary>
file static class SensorUnitDisplay
{
    private static readonly Dictionary<string, string> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["voltage"] = " V",
        ["current"] = " A",
        ["power"] = " W",
        ["frequency"] = " Hz",
        ["humidity"] = "%",
        ["storage"] = "%",
        ["charge"] = "%",
        ["load"] = "%",
    };

    public static string Resolve(string? sensorClass) =>
        sensorClass is not null && Units.TryGetValue(sensorClass, out var unit) ? unit : string.Empty;
}

/// <summary>Common IANAifType values translated to what LibreNMS's own UI calls them, since the raw MIB enum name is not user-friendly.</summary>
file static class IfTypeDisplay
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ethernetCsmacd"] = "Ethernet",
        ["ieee8023adLag"] = "Link aggregate",
        ["l2vlan"] = "L2 VLAN",
        ["propVirtual"] = "Virtual",
        ["softwareLoopback"] = "Loopback",
        ["tunnel"] = "Tunnel",
        ["other"] = "Other",
    };

    public static string Resolve(string? ifType) =>
        string.IsNullOrWhiteSpace(ifType) ? "-" : Names.GetValueOrDefault(ifType, ifType);
}

/// <summary>One entry in the Sensors section's Graphs menu, for one distinct sensor class the device reports - see <see cref="DeviceDetailViewModel.RebuildSensorGraphLinks"/>.</summary>
public sealed class SensorGraphLinkViewModel
{
    public SensorGraphLinkViewModel(string label, RelayCommand command)
    {
        Label = label;
        Command = command;
    }

    public string Label { get; }

    public RelayCommand Command { get; }
}

/// <summary>One row in a device's event log - a general audit entry, not necessarily tied to any alert.</summary>
public sealed class EventLogItemViewModel
{
    private readonly EventLogEntry _entry;
    private readonly bool _serverTimestampsAreUtc;

    public EventLogItemViewModel(EventLogEntry entry, bool serverTimestampsAreUtc)
    {
        _entry = entry;
        _serverTimestampsAreUtc = serverTimestampsAreUtc;
    }

    public int Id => _entry.Id;

    /// <summary>The event itself, for asking Intelligence about it.</summary>
    public EventLogEntry Entry => _entry;

    public DateTime? Local => _entry.Timestamp is { } t ? ServerTime.ToLocal(t, _serverTimestampsAreUtc) : null;

    public string Message => string.IsNullOrWhiteSpace(_entry.Message) ? "-" : _entry.Message!;

    public string TypeText => string.IsNullOrWhiteSpace(_entry.Type) ? "-" : _entry.Type!;

    public string Username => string.IsNullOrWhiteSpace(_entry.Username) ? "-" : _entry.Username!;

    public string TimeText => _entry.Timestamp is { } t
        ? ServerTime.ToLocal(t, _serverTimestampsAreUtc).ToString("dd MMM HH:mm:ss", CultureInfo.InvariantCulture)
        : "-";
}

/// <summary>One row in a device's Ports tab - one network interface.</summary>
/// <summary>How the Ports table groups its rows (#272).</summary>
public enum PortGrouping
{
    None,
    Status,
    Vlan,
    Type,
    Speed,
}

/// <summary>A choice in the Ports table's Group by.</summary>
public sealed record PortGroupingOption(PortGrouping Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class PortItemViewModel : ObservableObject
{
    private readonly Port _port;
    private readonly NetworkLink? _link;
    private readonly IReadOnlyList<DeviceIpAddress> _addresses;
    private readonly Action<int> _openDevice;

    private readonly NeighbourMatch? _match;

    private readonly bool _deviceReportsVlanMemberships;

    /// <param name="openDevice">Opens a neighbour's Device Details - in this window, with the way back (#58); see DeviceDetailViewModel.OpenRelatedDevice.</param>
    /// <param name="deviceReportsVlanMemberships">
    /// Whether any of the device's ports report VLAN memberships
    /// (<see cref="VlanMembership.HasMembershipData"/>) - a device-wide fact
    /// that decides whether this port's own ifVlan can be trusted for
    /// <see cref="VlansText"/>.
    /// </param>
    public PortItemViewModel(Port port, NetworkLink? link, IReadOnlyList<DeviceIpAddress> addresses, Action<int> openDevice, NeighbourMatch? match = null,
        bool deviceReportsVlanMemberships = false)
    {
        _port = port;
        _link = link;
        _addresses = addresses;
        _openDevice = openDevice;
        _match = match;
        _deviceReportsVlanMemberships = deviceReportsVlanMemberships;
        Status = PortStatus.Of(port);

        OpenNeighborCommand = new RelayCommand(
            () => _openDevice(NeighborDeviceId!.Value),
            () => NeighborDeviceId is > 0);
    }

    /// <summary>
    /// A device's ports as rows, in ifIndex order, each with its neighbour,
    /// addresses and app-made match. Whether the device reports VLAN
    /// memberships is worked out once for all of them, because it decides
    /// whether any one port's ifVlan can be trusted (see <see cref="VlansText"/>).
    /// </summary>
    internal static List<PortItemViewModel> ForDevice(IEnumerable<Port> ports, IReadOnlyDictionary<int, NetworkLink> links,
        IReadOnlyDictionary<int, IReadOnlyList<DeviceIpAddress>> addresses, IReadOnlyDictionary<int, NeighbourMatch> matches, Action<int> openDevice)
    {
        var all = ports.ToList();
        var reportsVlanMemberships = VlanMembership.HasMembershipData(all);
        return all
            .OrderBy(p => p.IfIndex ?? int.MaxValue)
            .Select(port => new PortItemViewModel(
                port,
                links.TryGetValue(port.PortId, out var link) ? link : null,
                addresses.TryGetValue(port.PortId, out var bound) ? bound : Array.Empty<DeviceIpAddress>(),
                openDevice,
                matches.TryGetValue(port.PortId, out var match) ? match : null,
                reportsVlanMemberships))
            .ToList();
    }

    /// <summary>The Ports CSV export's columns; see <see cref="CsvRow"/>.</summary>
    internal static readonly IReadOnlyList<string> CsvHeaders =
        new[] { "Port", "Description", "Status", "Speed", "In", "Out", "Errors", "Media", "Duplex", "MTU", "MAC", "IP addresses", "Neighbour" };

    /// <summary>This port's CSV row; its Status is the label on screen (#569), not the raw ifOperStatus.</summary>
    internal IReadOnlyList<string> CsvRow() => CsvExport.Row(
        DisplayName, SecondaryName, StatusLabel, SpeedText, InRateText, OutRateText, ErrorCount,
        MediaText, DuplexText, MtuText, MacAddressText, IpAddressesText, NeighborText);

    /// <summary>The monitored device the neighbour is - LibreNMS's own match, or failing that one this app made (see DeviceDetailViewModel.MatchUnlinkedNeighboursAsync).</summary>
    private int? NeighborDeviceId => _link?.RemoteDeviceId is > 0 ? _link.RemoteDeviceId : _match?.DeviceId;

    /// <summary>How an app-made neighbour match was made, for its tooltip - null for LibreNMS's own.</summary>
    public string NeighborToolTip => _link?.RemoteDeviceId is > 0 || _match is null
        ? "Open this device"
        : _match.How;

    public Port Model => _port;

    /// <summary>
    /// Every address bound to this interface, comma-joined - a secondary
    /// address, or an HSRP/VRRP virtual alongside the real one, means this is
    /// not always exactly one. Empty for the many ports (access switchports,
    /// an unrouted management VLAN) that carry no address at all.
    /// </summary>
    public string IpAddressesText => _addresses.Count == 0
        ? string.Empty
        : string.Join(", ", _addresses.Select(a => a.DisplayText));

    public bool HasIpAddresses => _addresses.Count > 0;

    public string DisplayName => _port.DisplayName;

    /// <summary>The operator's own description, shown as a subtitle under the port's identity when set and distinct from it.</summary>
    public string? SecondaryName => !string.IsNullOrWhiteSpace(_port.IfAlias)
        && !string.Equals(_port.IfAlias, DisplayName, StringComparison.OrdinalIgnoreCase)
        ? _port.IfAlias
        : null;

    public bool HasSecondaryName => SecondaryName is not null;

    /// <summary>Shows a description that was just changed in LibreNMS, or null for one that was cleared (#839).</summary>
    public void SetDescription(string? description)
    {
        _port.IfAlias = description;
        OnPropertyChanged(nameof(SecondaryName));
        OnPropertyChanged(nameof(HasSecondaryName));
        OnPropertyChanged(nameof(CardAutomationName));
    }

    public bool IsUp => _port.IsUp;

    public bool HasKnownStatus => !string.IsNullOrWhiteSpace(_port.IfOperStatus);

    /// <summary>Reuses the app's existing severity colours: unknown status reads as neutral, not as if it were down.</summary>
    public AlertSeverity StatusSeverity => !HasKnownStatus ? AlertSeverity.Unknown : (IsUp ? AlertSeverity.Ok : AlertSeverity.Critical);

    public string StatusText => HasKnownStatus ? Capitalise(_port.IfOperStatus!) : "Unknown";

    public string SpeedText => FormatBitsPerSecond(_port.IfSpeed);

    // ------------------------------------------------------- status and card facts (#569)

    /// <summary>The status rule the table's Status column and the port cards share - see <see cref="PortStatus"/>.</summary>
    public PortStatus Status { get; }

    /// <summary>What the Status column sorts by: errored, down, up, disabled, not monitored, unknown (<see cref="PortStatus.Rank"/>).</summary>
    public int StatusRank => Status.Rank;

    /// <summary>e.g. "Up", "Up · errors", "Disabled" - the words beside the status dot.</summary>
    public string StatusLabel => Status.Label;

    /// <summary>The colour of the table's status dot and the card's status tag.</summary>
    public AlertSeverity StatusTone => Status.Tone;

    public bool IsErrored => Status.Condition == PortCondition.Errored;

    public bool IsToneOk => StatusTone == AlertSeverity.Ok;

    public bool IsToneWarning => StatusTone == AlertSeverity.Warning;

    /// <summary>Grey: nobody can or should act on it.</summary>
    public bool IsTonePlain => StatusTone == AlertSeverity.Unknown;

    /// <summary>The card's last line, "10 Gbps · VLANs 10, 20". A port that isn't up has no speed to miss, so nothing is said of it.</summary>
    public string CardFactsText => HasCardSpeed ? $"{CardSpeedText} · {CardVlansText}" : CardVlansText;

    private bool HasCardSpeed => IsUp || _port.IfSpeed is > 0;

    private string CardVlansText => CarriedVlans().Numbers.Count switch
    {
        0 => "VLANs not reported",
        1 => "VLAN " + VlansText,
        _ => "VLANs " + VlansText,
    };

    /// <summary>
    /// The card's errors in one value: "0", or the side they are on, "4 in",
    /// a line each when both have some.
    /// Zero needs a reading on both sides.
    /// </summary>
    public string CardErrorsText => (HasErrorsIn, HasErrorsOut) switch
    {
        (true, true) => $"{ErrorsInText} in\n{ErrorsOutText} out",
        (true, false) => ErrorsInText + " in",
        (false, true) => ErrorsOutText + " out",
        _ => Status.ErrorsKnown ? "0" : "Unavailable",
    };

    public bool HasCardErrors => HasErrorsIn || HasErrorsOut;

    /// <summary>The card's speed: says so when it is missing rather than showing a dash or zero.</summary>
    public string CardSpeedText => _port.IfSpeed is > 0 ? SpeedText : "Speed unavailable";

    /// <summary>Inbound traffic on the card: a dash while the port isn't up, since it would only be stale.</summary>
    public string TrafficInText => TrafficText(_port.IfInOctetsRate);

    public string TrafficOutText => TrafficText(_port.IfOutOctetsRate);

    /// <summary>Inbound errors on the card; Unavailable, never zero, without a reading.</summary>
    public string ErrorsInText => ErrorText(_port.IfInErrorsRate, Status.ErrorsIn);

    public string ErrorsOutText => ErrorText(_port.IfOutErrorsRate, Status.ErrorsOut);

    /// <summary>A positive error reading inbound, shown in red on its own side.</summary>
    public bool HasErrorsIn => Status.ErrorsIn > 0;

    public bool HasErrorsOut => Status.ErrorsOut > 0;

    /// <summary>
    /// The VLANs this port carries, following Core's <see cref="VlanMembership"/>:
    /// its typed memberships, unique and in number order, when it has any. A
    /// device reporting no memberships at all falls back to the port's ifVlan,
    /// labelled as its access/native VLAN. On a device that does report them,
    /// a port without any says Not reported rather than its ifVlan, because
    /// switches report an ifVlan for trunks too (a trunk saying VLAN 1).
    /// </summary>
    public string VlansText
    {
        get
        {
            var (numbers, fromMemberships) = CarriedVlans();
            if (numbers.Count == 0)
            {
                return "Not reported";
            }

            var text = string.Join(", ", numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            return fromMemberships ? text : text + " (access/native VLAN)";
        }
    }

    /// <summary>
    /// The VLAN numbers <see cref="VlansText"/> shows, and whether they came
    /// from typed memberships. The one place the rule lives, so Group by VLAN
    /// (#571) can't put a port under a VLAN its card doesn't list.
    /// </summary>
    private (IReadOnlyList<int> Numbers, bool FromMemberships) CarriedVlans()
    {
        var numbers = _port.Vlans.Select(v => v.Vlan).Where(v => v > 0).Distinct().Order().ToList();
        if (numbers.Count > 0)
        {
            return (numbers, true);
        }

        return !_deviceReportsVlanMemberships && _port.IfVlan is > 0 and var vlan
            ? (new[] { vlan }, false)
            : (Array.Empty<int>(), false);
    }

    /// <summary>What a screen reader says for the card: the visible facts, in reading order.</summary>
    public string CardAutomationName
    {
        get
        {
            var parts = new List<string> { DisplayName };
            if (SecondaryName is { } description)
            {
                parts.Add(description);
            }

            parts.Add(StatusLabel);
            if (HasCardSpeed)
            {
                parts.Add(CardSpeedText);
            }

            if (IsUp)
            {
                parts.Add($"traffic in {TrafficInText}, out {TrafficOutText}");
            }

            parts.Add($"errors in {ErrorsInText}, out {ErrorsOutText}");
            parts.Add($"VLANs {VlansText}");
            return string.Join(", ", parts);
        }
    }

    private string TrafficText(double? octetsPerSecond)
    {
        if (!IsUp)
        {
            return "–";
        }

        if (octetsPerSecond is not { } rate || !double.IsFinite(rate) || rate < 0)
        {
            return "Unavailable";
        }

        // A genuinely idle link is 0 bps, not the dash FormatBitsPerSecond uses for "nothing known".
        return rate * 8 < 1 ? "0 bps" : FormatBitsPerSecond((long)Math.Min(rate * 8, long.MaxValue));
    }

    /// <summary>
    /// A rate per second when LibreNMS sent one, in "G" format so a tiny
    /// positive rate never reads as 0/s (1E-13/s, not 0/s); otherwise the count since the last
    /// poll, which is what the device's ports request actually asks for.
    /// </summary>
    private static string ErrorText(double? rate, double? reading)
    {
        if (reading is not { } value)
        {
            return "Unavailable";
        }

        return rate is { } r && double.IsFinite(r) && r >= 0
            ? r.ToString("G", CultureInfo.InvariantCulture) + "/s"
            : value.ToString("0", CultureInfo.InvariantCulture);
    }

    // Group headers for the Ports table's Group by (#272).

    /// <summary>Group by Status follows the same rule as the Status column and the cards (#569): one group per <see cref="PortCondition"/>.</summary>
    public string StatusGroup => Status.GroupName;

    /// <summary>
    /// Group by VLAN (#571) follows the VLANs the card shows: "Trunk" for a
    /// port carrying more than one, "VLAN n" for a port carrying just one, so
    /// access and single-VLAN ports sit with the others on that VLAN, and
    /// "No VLAN" when the card has none to show.
    /// </summary>
    public string VlanGroup => CarriedVlans().Numbers switch
    {
        { Count: > 1 } => "Trunk",
        [var vlan] => string.Create(CultureInfo.InvariantCulture, $"VLAN {vlan}"),
        _ => "No VLAN",
    };

    public string TypeGroup => string.IsNullOrWhiteSpace(MediaText) ? "Unknown type" : MediaText;

    public string SpeedGroup => _port.IfSpeed is > 0 ? SpeedText : "Unknown speed";

    /// <summary>
    /// Orders groups sensibly: Up before Down, speeds by number, and Trunk
    /// before the VLANs, which go by number (2, 10, 100, not as text), with
    /// No VLAN last.
    /// </summary>
    public long GroupSortKey(PortGrouping grouping) => grouping switch
    {
        PortGrouping.Status => StatusRank,
        PortGrouping.Vlan => CarriedVlans().Numbers switch
        {
            { Count: > 1 } => long.MinValue,
            [var vlan] => vlan,
            _ => long.MaxValue,
        },
        PortGrouping.Speed => _port.IfSpeed is > 0 and var speed ? -speed : long.MaxValue,
        _ => 0,
    };

    /// <summary>In and out together, in octets a second - ranks the Overview's busiest ports.</summary>
    public double TotalRate => (_port.IfInOctetsRate ?? 0) + (_port.IfOutOctetsRate ?? 0);

    public string InRateText => _port.IfInOctetsRate is { } rate ? FormatBitsPerSecond((long)(rate * 8)) : "-";

    public string OutRateText => _port.IfOutOctetsRate is { } rate ? FormatBitsPerSecond((long)(rate * 8)) : "-";

    public long ErrorCount => (_port.IfInErrorsDelta ?? 0) + (_port.IfOutErrorsDelta ?? 0);

    public bool HasErrors => ErrorCount > 0;

    /// <summary>e.g. "Ethernet", second line "fullDuplex" - matches how LibreNMS's own port page labels this.</summary>
    public string MediaText => IfTypeDisplay.Resolve(_port.IfType);

    public string? DuplexText => string.IsNullOrWhiteSpace(_port.IfDuplex) || string.Equals(_port.IfDuplex, "unknown", StringComparison.OrdinalIgnoreCase)
        ? null
        : _port.IfDuplex;

    public bool HasDuplex => DuplexText is not null;

    /// <summary>Colon-separated, since SNMP hands this back as a bare hex string.</summary>
    public string MacAddressText => MacAddressFormat.Format(_port.IfPhysAddress);

    public string MtuText => _port.IfMtu is { } mtu && mtu > 0 ? mtu.ToString(CultureInfo.InvariantCulture) : "-";

    public RelayCommand OpenNeighborCommand { get; }

    public bool HasNeighbor => _link is not null;

    /// <summary>e.g. "sw-edge-10 (Gi0/1)" - the device and port this one is physically connected to, if LibreNMS has discovered one.</summary>
    public string? NeighborText => _link is null
        ? null
        : PortLabels.FromNeighbourPort(_link.RemotePort) is { } port ? $"{_link.DisplayRemoteName} ({port})" : _link.DisplayRemoteName;

    /// <summary>True only when the neighbour is itself a device this LibreNMS instance monitors, so there is somewhere to jump to.</summary>
    public bool CanOpenNeighbor => NeighborDeviceId is > 0;

    public bool Matches(string term) =>
        DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (_port.IfName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (_port.IfAlias?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);

    private static string Capitalise(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static string FormatBitsPerSecond(long? bitsPerSecond)
    {
        if (bitsPerSecond is not { } bps || bps <= 0)
        {
            return "-";
        }

        string[] units = { "bps", "Kbps", "Mbps", "Gbps", "Tbps" };
        double value = bps;
        var unit = 0;

        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}

/// <summary>
/// The VLAN resolver a device's FDB rows share: empty until the VLAN table
/// loads, then replaced - one object, so rows built earlier see the change.
/// </summary>
public sealed class FdbVlanLookup
{
    public FdbVlanResolver Resolver { get; set; } = FdbVlanResolver.Empty;
}

/// <summary>
/// One row in a device's FDB tab - one MAC address the switch has learned.
/// An <see cref="ObservableObject"/> (not a plain class) specifically so
/// <see cref="RefreshPortName"/> can be called once port names resolve after
/// this row was already created and shown - see its remarks.
/// </summary>
public sealed class FdbItemViewModel : ObservableObject
{
    private readonly FdbEntry _entry;
    private readonly Dictionary<int, string> _portNamesByPortId;
    private readonly FdbVlanLookup _vlans;
    private readonly bool _serverTimestampsAreUtc;

    public FdbItemViewModel(FdbEntry entry, Dictionary<int, string> portNamesByPortId, FdbVlanLookup vlans, bool serverTimestampsAreUtc)
    {
        _entry = entry;
        _portNamesByPortId = portNamesByPortId;
        _vlans = vlans;
        _serverTimestampsAreUtc = serverTimestampsAreUtc;
    }

    public string MacAddressText => MacAddressFormat.Format(_entry.MacAddress);

    /// <summary>
    /// The port's display name if Ports has resolved it yet, otherwise a
    /// bare id as a fallback - see <see cref="DeviceDetailViewModel._portNamesByPortId"/>'s
    /// remarks. Unlike when this fallback was first written, Ports loading
    /// after FDB (its own neighbour/IP-address lookups make it the slower of
    /// the two more often than not) is not rare in practice, so
    /// <see cref="RefreshPortName"/> exists to correct this once that
    /// happens instead of leaving the fallback showing for good.
    /// </summary>
    public string PortText => _portNamesByPortId.TryGetValue(_entry.PortId, out var name)
        ? name
        : string.Create(CultureInfo.InvariantCulture, $"Port {_entry.PortId}");

    /// <summary>
    /// The real 802.1Q VLAN number, through Core's <see cref="FdbVlanResolver"/>:
    /// LibreNMS 26.11 sends it directly, older servers an internal row id
    /// resolved through the VLAN table (core#86). "-" when it is unknown -
    /// never the internal id, which on a real server can be 50 for VLAN 2074.
    /// </summary>
    public string VlanText => _vlans.Resolver.NumberOf(_entry) is { } number
        ? number.ToString(CultureInfo.InvariantCulture)
        : "-";

    /// <summary>The VLAN's own name, e.g. "I-MGMT-Intern" - shown as a subtitle under the number when known.</summary>
    public string? VlanNameText => _vlans.Resolver.NameOf(_entry);

    public bool HasVlanName => VlanNameText is not null;

    public string UpdatedText => _entry.UpdatedAt is { } t
        ? ServerTime.ToLocal(t, _serverTimestampsAreUtc).ToString("dd MMM HH:mm:ss", CultureInfo.InvariantCulture)
        : "-";

    public bool Matches(string term) =>
        MacAddressText.Contains(term, StringComparison.OrdinalIgnoreCase)
        || PortText.Contains(term, StringComparison.OrdinalIgnoreCase)
        || VlanText.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (VlanNameText?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Called once Ports finishes loading, in case it resolved after this row was already created - see <see cref="PortText"/>'s remarks.</summary>
    public void RefreshPortName() => OnPropertyChanged(nameof(PortText));

    /// <summary>Called once VLANs finishes loading, in case it resolved after this row was already created - see <see cref="VlanText"/>'s remarks.</summary>
    public void RefreshVlan()
    {
        OnPropertyChanged(nameof(VlanText));
        OnPropertyChanged(nameof(VlanNameText));
        OnPropertyChanged(nameof(HasVlanName));
    }
}

/// <summary>One row in a device's VLANs tab - one VLAN configured on it.</summary>
public sealed class VlanItemViewModel : ObservableObject
{
    private readonly Vlan _vlan;
    private readonly ObservableCollection<PortItemViewModel> _allPorts;

    public VlanItemViewModel(Vlan vlan, ObservableCollection<PortItemViewModel> allPorts)
    {
        _vlan = vlan;
        _allPorts = allPorts;
    }

    public string NumberText => _vlan.VlanNumber.ToString(CultureInfo.InvariantCulture);

    public string NameText => string.IsNullOrWhiteSpace(_vlan.VlanName) ? "-" : _vlan.VlanName!;

    /// <summary>
    /// This VLAN's ports, split into untagged (access/native) and tagged
    /// (trunk) - see <see cref="VlanMembership"/> for how, including the
    /// fallback to each port's own VLAN for a device that reports no
    /// memberships. Worked out live against the shared Ports collection
    /// rather than cached, so a Ports refresh is reflected without this row
    /// needing to rebuild.
    /// </summary>
    private (IReadOnlyList<PortItemViewModel> Untagged, IReadOnlyList<PortItemViewModel> Tagged) Members()
    {
        var byModel = _allPorts.ToDictionary(p => p.Model);
        var ports = VlanMembership.For(_vlan.VlanNumber, byModel.Keys.ToList());
        return (ports.Untagged.Select(p => byModel[p]).ToList(), ports.Tagged.Select(p => byModel[p]).ToList());
    }

    /// <summary>
    /// "12 ports: 1 (U), 2 (U), ..., A1, A2" or "-" - every port carrying
    /// this VLAN in port order, untagged ones marked "(U)" and tagged ones
    /// not, as LibreNMS's own VLAN page lists them. One string doing double
    /// duty as the cell (ellipsis-trimmed) and its tooltip (in full).
    /// </summary>
    public string PortsSummaryText
    {
        get
        {
            var (untagged, tagged) = Members();
            var members = untagged.Concat(tagged).ToHashSet();
            if (members.Count == 0)
            {
                return "-";
            }

            var untaggedSet = untagged.ToHashSet();
            var names = _allPorts
                .Where(members.Contains)
                .Select(p => untaggedSet.Contains(p) ? p.DisplayName + " (U)" : p.DisplayName);

            var countLabel = members.Count == 1 ? "1 port: " : $"{members.Count} ports: ";
            return countLabel + string.Join(", ", names);
        }
    }

    public bool Matches(string term)
    {
        if (NumberText.Contains(term, StringComparison.OrdinalIgnoreCase) || NameText.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var (untagged, tagged) = Members();
        return untagged.Concat(tagged).Any(p => p.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Called once Ports finishes loading (or reloads), in case it resolved after or changed since this row was already created - see <see cref="Members"/>.</summary>
    public void RefreshPorts() => OnPropertyChanged(nameof(PortsSummaryText));
}

/// <summary>
/// One row in a device's ARP tab - one IPv4-to-MAC mapping the device has
/// resolved. An <see cref="ObservableObject"/> for the same reason as
/// <see cref="FdbItemViewModel"/> - see its <see cref="FdbItemViewModel.RefreshPortName"/> remarks.
/// </summary>
public sealed class ArpItemViewModel : ObservableObject
{
    private readonly ArpEntry _entry;
    private readonly Dictionary<int, string> _portNamesByPortId;

    public ArpItemViewModel(ArpEntry entry, Dictionary<int, string> portNamesByPortId)
    {
        _entry = entry;
        _portNamesByPortId = portNamesByPortId;
    }

    public string Ipv4AddressText => string.IsNullOrWhiteSpace(_entry.Ipv4Address) ? "-" : _entry.Ipv4Address!;

    public string MacAddressText => MacAddressFormat.Format(_entry.MacAddress);

    /// <summary>See <see cref="FdbItemViewModel.PortText"/> - same lookup, same fallback, same reason it can need <see cref="RefreshPortName"/>.</summary>
    public string PortText => _portNamesByPortId.TryGetValue(_entry.PortId, out var name)
        ? name
        : string.Create(CultureInfo.InvariantCulture, $"Port {_entry.PortId}");

    public bool Matches(string term) =>
        Ipv4AddressText.Contains(term, StringComparison.OrdinalIgnoreCase)
        || MacAddressText.Contains(term, StringComparison.OrdinalIgnoreCase)
        || PortText.Contains(term, StringComparison.OrdinalIgnoreCase);

    /// <summary>Called once Ports finishes loading, in case it resolved after this row was already created - see <see cref="PortText"/>'s remarks.</summary>
    public void RefreshPortName() => OnPropertyChanged(nameof(PortText));
}

/// <summary>One row in a device's currently active alerts, shown on the Overview tab.</summary>
public sealed class ActiveAlertItemViewModel : ObservableObject
{
    private readonly AlertGroup _group;
    private readonly bool _serverTimestampsAreUtc;
    private bool _isUpdating;

    /// <summary>One rule firing on this device - every fault LibreNMS 26.10 keeps for it (#353).</summary>
    public ActiveAlertItemViewModel(AlertGroup group, bool serverTimestampsAreUtc, Action<ActiveAlertItemViewModel>? onAcknowledge = null)
    {
        _group = group;
        _serverTimestampsAreUtc = serverTimestampsAreUtc;
        AcknowledgeCommand = new RelayCommand(() => onAcknowledge?.Invoke(this), () => onAcknowledge is not null && CanAcknowledge && !_isUpdating);
    }

    public AlertGroupKey GroupKey => _group.Key;

    /// <summary>Acknowledges the rule's faults until they clear - the Overview's inline action (#687).</summary>
    public RelayCommand AcknowledgeCommand { get; }

    private bool _acknowledged;

    /// <summary>Something here is still active, so there's something to acknowledge.</summary>
    public bool CanAcknowledge => !_acknowledged && _group.Faults.Any(f => f.State == AlertState.Active);

    /// <summary>"Acknowledging…" while the request is on its way, so it can't look like nothing happened.</summary>
    public string AcknowledgeLabel => _isUpdating ? "Acknowledging…" : "Acknowledge";

    /// <summary>Acknowledged here: the button goes at once, ahead of the poll that brings the new state.</summary>
    public void MarkAcknowledged()
    {
        _acknowledged = true;
        IsUpdating = false;
        OnPropertyChanged(nameof(CanAcknowledge));
        AcknowledgeCommand.RaiseCanExecuteChanged();
    }

    public bool IsUpdating
    {
        get => _isUpdating;
        set
        {
            if (SetProperty(ref _isUpdating, value))
            {
                OnPropertyChanged(nameof(AcknowledgeLabel));
                AcknowledgeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    /// <summary>The card's second line: "Active · 12h 59m" or "Acknowledged · 3d 2h".</summary>
    public string DetailText => $"{StateText} · {AgeText}";

    public string AcknowledgeName => $"Acknowledge {RuleName}";

    /// <summary>"Processor usage · 8 faults" for a group, "Port down · Gi1/0/24" for one fault about something, else the rule.</summary>
    public string RuleName => !_group.IsSingle
        ? $"{_group.DisplayRuleName} · {_group.FaultCount} faults"
        : AlertGrouping.EntityName(_group.Primary) is { } entity ? $"{_group.DisplayRuleName} · {entity}" : _group.DisplayRuleName;

    public AlertSeverity Severity => _group.Severity;

    public string SeverityText => Severity.ToDisplayString();

    public AlertState State => _group.State;

    public string StateText => _group.IsPartlyAcknowledged ? "Partly acknowledged" : State.ToDisplayString();

    private DateTime? LocalTimestamp => (_group.LastChanged ?? _group.Primary.Timestamp) is { } t
        ? (_serverTimestampsAreUtc ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime() : t)
        : null;

    public string AgeText => LocalTimestamp is { } local
        ? FormatAge(DateTime.Now - local)
        : "-";

    private static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        if (age.TotalDays >= 1)
        {
            return $"{(int)age.TotalDays}d {age.Hours}h";
        }

        if (age.TotalHours >= 1)
        {
            return $"{(int)age.TotalHours}h {age.Minutes}m";
        }

        return $"{Math.Max(1, (int)age.TotalMinutes)}m";
    }
}

/// <summary>One bar on the Overview's Resources card.</summary>
public sealed record OverviewResourceRow(string Label, string ValueText, double Fraction, AlertSeverity Severity)
{
    /// <summary>The bar, as a percentage for PercentToStarWidth.</summary>
    public double PercentValue => Fraction * 100;

    public static OverviewResourceRow Percent(string label, double percent, AlertSeverity severity) =>
        new(label, $"{percent:0}%", Math.Clamp(percent / 100.0, 0, 1), severity);
}

/// <summary>One row in a device's Resources tab - one CPU/core.</summary>
public sealed class ProcessorItemViewModel
{
    private readonly ProcessorSensor _processor;

    public ProcessorItemViewModel(ProcessorSensor processor) => _processor = processor;

    public string Description => string.IsNullOrWhiteSpace(_processor.Description) ? "-" : _processor.Description!;

    public double UsagePercent => _processor.UsagePercent ?? 0;

    public string UsageText => _processor.UsagePercent is { } percent ? $"{percent:0.#}%" : "-";

    public double? WarningPercent => _processor.WarningPercent;

    // An unset processor limit means it was removed in LibreNMS (librenms#20768), so this CPU doesn't warn.
    public AlertSeverity Severity => ResourceSeverity.Evaluate(_processor.UsagePercent, _processor.WarningPercent, warnWhenUnset: false);

    public string LimitText => ResourceSeverity.Describe(_processor.WarningPercent, warnWhenUnset: false);

    public string AccessibleName => ResourceSeverity.AccessibleName(Description, UsageText, Severity);
}

/// <summary>One row in a device's Resources tab - one memory pool.</summary>
public sealed class MempoolItemViewModel
{
    private readonly MempoolSensor _mempool;

    public MempoolItemViewModel(MempoolSensor mempool) => _mempool = mempool;

    public string Description => string.IsNullOrWhiteSpace(_mempool.Description) ? "-" : _mempool.Description!;

    public double UsagePercent => _mempool.UsagePercent ?? 0;

    public string UsageText => _mempool.UsagePercent is { } percent ? $"{percent:0.#}%" : "-";

    public string DetailText => ResourceByteFormat.FormatUsedOfTotal(_mempool.UsedBytes, _mempool.TotalBytes);

    public AlertSeverity Severity => ResourceSeverity.Evaluate(_mempool.UsagePercent, _mempool.WarningPercent);

    public string LimitText => ResourceSeverity.Describe(_mempool.WarningPercent);

    public string AccessibleName => ResourceSeverity.AccessibleName(Description, UsageText, Severity);
}

/// <summary>One row in a device's Resources tab - one disk/filesystem.</summary>
public sealed class StorageItemViewModel
{
    private readonly StorageVolume _volume;

    public StorageItemViewModel(StorageVolume volume) => _volume = volume;

    public string Description => string.IsNullOrWhiteSpace(_volume.Description) ? "-" : _volume.Description!;

    public double UsagePercent => _volume.UsagePercent ?? 0;

    public string UsageText => _volume.UsagePercent is { } percent ? $"{percent:0.#}%" : "-";

    public string DetailText => ResourceByteFormat.FormatUsedOfTotal(_volume.UsedBytes, _volume.TotalBytes);

    public AlertSeverity Severity => ResourceSeverity.Evaluate(_volume.UsagePercent, _volume.WarningPercent);

    public string LimitText => ResourceSeverity.Describe(_volume.WarningPercent);

    public string AccessibleName => ResourceSeverity.AccessibleName(Description, UsageText, Severity);
}

/// <summary>
/// One row in the Overview's Device Groups card - one LibreNMS device group
/// this device belongs to. Owns its own command (rather than the DeviceView
/// reaching up to a shared one on DeviceDetailViewModel from inside an
/// ItemsControl's DataTemplate) - same pattern as PortItemViewModel's
/// OpenNeighborCommand.
/// </summary>
public sealed class DeviceGroupItemViewModel
{
    public DeviceGroupItemViewModel(DeviceGroup group, Action<string> onSelect)
    {
        Id = group.Id;
        Name = group.Name;
        Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description;
        ShowDevicesForGroupCommand = new RelayCommand(() => onSelect(Name));
    }

    public string Name { get; }

    /// <summary>The group's own free-text description, e.g. "Wuppertal Devices" for a group named "1044_Wuppertal" - shown as a tooltip, not every group has one.</summary>
    public string? Description { get; }

    /// <summary>Closes this window and jumps to the Devices tab isolated down to this one group - see DeviceDetailViewModel.ShowDevicesForGroup.</summary>
    public int Id { get; }
    public RelayCommand ShowDevicesForGroupCommand { get; }
}

/// <summary>One row in a device's Overview "outages" list - a period the device was recorded down.</summary>
public sealed class OutageItemViewModel
{
    private readonly DeviceOutage _outage;

    public OutageItemViewModel(DeviceOutage outage) => _outage = outage;

    public string StartedText => _outage.GoingDown is { } t
        ? t.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.InvariantCulture)
        : "-";

    public string EndedText => _outage.UpAgain is { } t
        ? t.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.InvariantCulture)
        : "ongoing";

    public string DurationText => _outage is { GoingDown: { } start, UpAgain: { } end }
        ? DurationFormat.Format(end - start)
        : "-";
}

/// <summary>
/// One day in the Overview "availability timeline" bar - a compact, at-a-glance
/// history strip (like a status page's uptime bar) rather than the individual
/// incident list <see cref="OutageItemViewModel"/> covers. Deliberately binary
/// (a day either had downtime or it did not) rather than graded by how much,
/// since LibreNMS itself does not track a meaningful "partial" threshold here -
/// the exact amount is still available in <see cref="TooltipText"/>.
/// </summary>
public sealed class OutageDayViewModel
{
    public OutageDayViewModel(DateOnly date, double downSeconds)
    {
        Date = date;
        DownSeconds = downSeconds;
    }

    public DateOnly Date { get; }

    public double DownSeconds { get; }

    public bool HadOutage => DownSeconds > 0;

    public AlertSeverity Severity => HadOutage ? AlertSeverity.Critical : AlertSeverity.Ok;

    public string TooltipText => HadOutage
        ? $"{Date:dd MMM}: down {DurationFormat.Format(TimeSpan.FromSeconds(DownSeconds))}"
        : $"{Date:dd MMM}: no downtime";
}

/// <summary>Colon-separated lowercase hex, since SNMP/LibreNMS hand this back as a bare 12-digit hex string.</summary>
file static class MacAddressFormat
{
    public static string Format(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "-";
        }

        var hex = raw.Replace(":", string.Empty).Replace("-", string.Empty).Replace(".", string.Empty);
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit))
        {
            return raw;
        }

        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))).ToLowerInvariant();
    }
}

file static class DurationFormat
{
    public static string Format(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        return $"{Math.Max(1, (int)span.TotalMinutes)}m";
    }
}

/// <summary>
/// Shared severity rule for CPU/memory/disk rows. Unlike <see cref="Sensor"/>,
/// LibreNMS only tracks one boundary for these (a single "warning" percent,
/// no separate critical) - so a configured boundary reads as Warning, and a
/// device left unconfigured warns from 80% (#696). From 90% a reading is
/// Critical, unless LibreNMS was told to allow more than that, and at or past
/// 95% it always is: however it is configured, that is no longer a warning.
/// </summary>
file static class ResourceSeverity
{
    private const double AlwaysCriticalAt = 95;
    private const double CriticalAt = 90;
    private const double DefaultWarningAt = 80;

    public static AlertSeverity Evaluate(double? usagePercent, double? warningPercent, bool warnWhenUnset = true)
    {
        if (usagePercent is not { } percent)
        {
            return AlertSeverity.Unknown;
        }

        if (percent >= CriticalFrom(warningPercent))
        {
            return AlertSeverity.Critical;
        }

        if (warningPercent is null && !warnWhenUnset)
        {
            return AlertSeverity.Ok;
        }

        var warning = warningPercent ?? DefaultWarningAt;
        return percent >= warning ? AlertSeverity.Warning : AlertSeverity.Ok;
    }

    private static double CriticalFrom(double? warningPercent) => warningPercent > CriticalAt ? AlwaysCriticalAt : CriticalAt;

    /// <summary>When a bar changes colour, and whose limit it is, for its tooltip.</summary>
    public static string Describe(double? warningPercent, bool warnWhenUnset = true)
    {
        var critical = CriticalFrom(warningPercent);
        return warningPercent switch
        {
            null when !warnWhenUnset => $"Red from {critical:0.#}%. LibreNMS has no warning limit for this.",
            null => $"Amber from {DefaultWarningAt:0.#}%, red from {critical:0.#}%.",
            { } limit when limit >= critical => $"Red from {critical:0.#}%.",
            { } limit => $"Amber from {limit:0.#}%, the limit set in LibreNMS, and red from {critical:0.#}%.",
        };
    }

    /// <summary>A bar for a screen reader, which can't see its colour: "/var, 86%, warning".</summary>
    public static string AccessibleName(string description, string usage, AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => $"{description}, {usage}, critical",
        AlertSeverity.Warning => $"{description}, {usage}, warning",
        AlertSeverity.Unknown => $"{description}, no reading",
        _ => $"{description}, {usage}",
    };
}

/// <summary>Human-readable "12.3 GB / 64 GB" for a memory pool or disk volume.</summary>
file static class ResourceByteFormat
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string FormatUsedOfTotal(long? usedBytes, long? totalBytes)
    {
        if (usedBytes is not { } used || totalBytes is not { } total || total <= 0)
        {
            return "-";
        }

        return $"{Format(used)} / {Format(total)}";
    }

    private static string Format(long bytes)
    {
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + Units[unit];
    }
}


/// <summary>A neighbour LibreNMS didn't link, matched to a monitored device by this app - which device, and how (for the tooltip).</summary>
public sealed record NeighbourMatch(int DeviceId, string How, DesktopNMS.Core.Topology.NeighbourMatchKind Kind = DesktopNMS.Core.Topology.NeighbourMatchKind.Name);

/// <summary>One PoE budget row in the Resources section's PoE card (#54).</summary>
public sealed class PoeBudgetItemViewModel
{
    private readonly PoeBudgetRow _row;

    public PoeBudgetItemViewModel(PoeBudgetRow row) => _row = row;

    /// <summary>The stack unit or power supply, or "Budget" for a switch with just one.</summary>
    public string Label => _row.Label ?? "Budget";

    public double UsagePercent => _row.Percent ?? 0;

    /// <summary>Used against a known total; null when the switch reports only one of the two (#756).</summary>
    public double? Percent => _row.Percent;

    /// <summary>A bar only where there's a total to fill: an unknown one isn't drawn as empty.</summary>
    public bool HasPercent => _row.Percent is not null;

    /// <summary>In place of the bar: which of the two figures the switch doesn't report.</summary>
    public string MissingText => _row.TotalWatts is null ? "Total not reported" : "Use not reported";

    public string PercentText => _row.Percent is { } p ? p.ToString("0", CultureInfo.CurrentCulture) + "%" : "-";

    /// <summary>"17 W of 1,440 W" - or whichever of the two is known.</summary>
    public string UsageText => (_row.UsedWatts, _row.TotalWatts) switch
    {
        ({ } used, { } total) => $"{Watts(used)} of {Watts(total)}",
        ({ } used, null) => $"{Watts(used)} used",
        (null, { } total) => $"{Watts(total)} available",
        _ => "-",
    };

    public string? RemainingText => _row.RemainingWatts is { } remaining ? $"{Watts(remaining)} spare" : null;

    public AlertSeverity Severity => ResourceSeverity.Evaluate(_row.Percent, null);

    public string AccessibleName => ResourceSeverity.AccessibleName(Label, PercentText, Severity);

    private static string Watts(double watts) => watts.ToString(watts >= 100 ? "N0" : "0.#", CultureInfo.CurrentCulture) + " W";
}
