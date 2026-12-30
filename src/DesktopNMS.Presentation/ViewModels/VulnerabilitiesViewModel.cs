using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Optional initial filter passed when navigating to Devices -> Vulnerabilities
/// from a Dashboard widget (#751) or coverage link (#782).
/// </summary>
public sealed record VulnerabilityNavigationFilter(
    string? Severity = null,
    bool KevOnly = false,
    bool UncertainOnly = false,
    bool OpenUnsupportedBreakdown = false,
    string? SearchText = null,
    IReadOnlyCollection<int>? DeviceIds = null);

/// <summary>
/// One unsupported LibreNMS OS / device type row in the Vulnerabilities
/// coverage breakdown popover and empty state (#782).
/// </summary>
public sealed record UnsupportedDeviceTypeItem(
    string OsKey,
    string DisplayName,
    int DeviceCount,
    IReadOnlyList<int> DeviceIds)
{
    public bool HasDistinctOsKey =>
        !string.IsNullOrWhiteSpace(OsKey) &&
        !string.Equals(OsKey, DisplayName, StringComparison.OrdinalIgnoreCase);

    public string Label => HasDistinctOsKey ? $"{DisplayName} ({OsKey})" : DisplayName;

    public string DisplayWithCount => $"{Label} · {DeviceCount}";

    /// <summary>Whether there's an operating system to look up in the definitions; a device can report none.</summary>
    public bool CanBrowseDefinitions => !string.IsNullOrWhiteSpace(OsKey);

    public string BrowseDefinitionsName => $"See what the vulnerability definitions cover for {Label}";

    public string AccessibleName =>
        $"{Label}, {DeviceCount} {(DeviceCount == 1 ? "device" : "devices")}. Inspect devices";
}

/// <summary>
/// Draft-backed filter popover for Manufacturer, OS, and Location on the
/// Vulnerabilities tab, mirroring <see cref="DeviceFilterPopoverViewModel"/>.
/// </summary>
public sealed class VulnerabilityFilterPopoverViewModel : ObservableObject
{
    private readonly FilterFacet _manufacturerFacet;
    private readonly FilterFacet _osFacet;
    private readonly FilterFacet _locationFacet;
    private readonly Action _onApplied;
    private int _selectedTabIndex;
    private bool _isOpen;

    public VulnerabilityFilterPopoverViewModel(
        FilterFacet manufacturerFacet,
        FilterFacet osFacet,
        FilterFacet locationFacet,
        Action onApplied)
    {
        _manufacturerFacet = manufacturerFacet;
        _osFacet = osFacet;
        _locationFacet = locationFacet;
        _onApplied = onApplied;

        Manufacturer = new DeviceFilterFacetDraft("Manufacturer", OnDraftChanged);
        Os = new DeviceFilterFacetDraft("OS", OnDraftChanged);
        Location = new DeviceFilterFacetDraft("Location", OnDraftChanged);

        ApplyCommand = new RelayCommand(Apply);
        ResetCommand = new RelayCommand(ResetAll, () => TotalSelectedCount > 0 || HasLiveFilter);
        CancelCommand = new RelayCommand(Cancel);
    }

    public DeviceFilterFacetDraft Manufacturer { get; }

    public DeviceFilterFacetDraft Os { get; }

    public DeviceFilterFacetDraft Location { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand ResetCommand { get; }

    public RelayCommand CancelCommand { get; }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                OpenFromLive();
            }
        }
    }

    public int TotalSelectedCount => Manufacturer.SelectedCount + Os.SelectedCount + Location.SelectedCount;

    private bool HasLiveFilter =>
        _manufacturerFacet.HasActiveFilter || _osFacet.HasActiveFilter || _locationFacet.HasActiveFilter;

    public void OpenFromLive()
    {
        Manufacturer.LoadFrom(_manufacturerFacet);
        Os.LoadFrom(_osFacet);
        Location.LoadFrom(_locationFacet);
        OnDraftChanged();
    }

    public void Apply()
    {
        Manufacturer.CommitTo(_manufacturerFacet);
        Os.CommitTo(_osFacet);
        Location.CommitTo(_locationFacet);
        IsOpen = false;
        _onApplied();
    }

    public void ResetAll()
    {
        Manufacturer.ClearSelection();
        Os.ClearSelection();
        Location.ClearSelection();
        Apply();
    }

    public void Cancel()
    {
        IsOpen = false;
    }

    private void OnDraftChanged()
    {
        OnPropertyChanged(nameof(TotalSelectedCount));
        ResetCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>
/// Fleet-wide Vulnerabilities tab (<c>Devices -> Vulnerabilities</c>, #748).
/// Uses Core's local <see cref="AdvisorySnapshot"/> results with opt-in consent,
/// live reconciliation of totals against filtered rows, detail inspection,
/// device navigation, and safe CSV export.
/// </summary>
public sealed class VulnerabilitiesViewModel : ObservableObject, IDisposable
{
    private static readonly string[] CsvHeaders =
    {
        "Device",
        "IP",
        "Location",
        "Manufacturer",
        "OS",
        "Hardware",
        "Installed Firmware",
        "CVE ID",
        "Severity",
        "CVSS",
        "KEV",
        "Applicability",
        "Applicable Range",
        "Published",
        "Data Status",
        "Summary",
        "Source Link",
    };

    private readonly IAdvisoryService _advisories;
    private readonly DeviceMonitor _deviceMonitor;
    private readonly IDeviceCache _deviceCache;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly IUiDispatcher _dispatcher;

    private readonly List<Device> _allDevices = new();
    private readonly List<VulnerabilityFindingItemViewModel> _allFindings = new();
    private string? _lastScopeKey;

    private VulnerabilityFindingItemViewModel? _selectedFinding;
    private string _searchText = string.Empty;
    private bool _showCritical = true;
    private bool _showHigh = true;
    private bool _showMedium = true;
    private bool _showLow = true;
    private bool _uncertainOnly;
    private bool _kevOnly;
    private bool _wasDeclined;
    private bool _isDisposed;

    // Reconciled KPI backing fields
    private int _visibleFindingCount;
    private int _affectedDeviceCount;
    private int _distinctCveCount;
    private int _kevFindingCount;
    private int _kevDistinctCveCount;
    private int _assessedDeviceCount;
    private int _totalScopedDeviceCount;
    private int _unsupportedDeviceCount;
    private int _missingVersionDeviceCount;
    private int _unavailableDeviceCount;
    private int _noKnownMatchesDeviceCount;
    private int _uncertainDeviceCount;
    private IReadOnlyList<int> _missingVersionDeviceIds = Array.Empty<int>();
    private IReadOnlyList<int> _uncertainDeviceIds = Array.Empty<int>();
    private HashSet<int>? _scopedDeviceIds;
    private bool _isUnsupportedBreakdownRequested;

    // Severity chip counts (within Manufacturer/OS/Location/Search scope)
    private int _criticalCount;
    private int _highCount;
    private int _mediumCount;
    private int _lowCount;
    private int _uncertainCount;
    private int _totalSeverityScopeCount;

    public VulnerabilitiesViewModel(
        IAdvisoryService advisories,
        DeviceMonitor deviceMonitor,
        IDeviceCache deviceCache,
        ISettingsStore settings,
        IWindowService windows)
    {
        _advisories = advisories;
        _deviceMonitor = deviceMonitor;
        _deviceCache = deviceCache;
        _settings = settings;
        _windows = windows;
        _dispatcher = UiThread.Dispatcher;

        Findings = new BatchObservableCollection<VulnerabilityFindingItemViewModel>();
        FindingsView = new FilteredView(Findings);
        FindingsView.Filter = FilterFinding;
        FindingsView.Sort = FilteredView.ThenBy(
            FilteredView.By<VulnerabilityFindingItemViewModel, bool>(f => f.IsKev, descending: true),
            FilteredView.ThenBy(
                FilteredView.By<VulnerabilityFindingItemViewModel, int>(f => (int)f.Severity, descending: true),
                FilteredView.ThenBy(
                    FilteredView.By<VulnerabilityFindingItemViewModel, double>(f => f.CvssScore ?? -1, descending: true),
                    FilteredView.By<VulnerabilityFindingItemViewModel, string>(f => f.CveId, comparer: StringComparer.Ordinal))));

        ManufacturerFilter = new FilterFacet(OnFilterChanged);
        OsFilter = new FilterFacet(OnFilterChanged);
        LocationFilter = new FilterFacet(OnFilterChanged);
        FilterPopover = new VulnerabilityFilterPopoverViewModel(ManufacturerFilter, OsFilter, LocationFilter, OnFilterChanged);

        ManufacturerFilter.PropertyChanged += OnFacetPropertyChanged;
        OsFilter.PropertyChanged += OnFacetPropertyChanged;
        LocationFilter.PropertyChanged += OnFacetPropertyChanged;

        EnableCommand = new AsyncRelayCommand(EnableAsync, () => !_advisories.IsRefreshing);
        DeclineCommand = new RelayCommand(Decline);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => IsEnabled && !IsRefreshing);
        DisableCommand = new RelayCommand(Disable, () => IsEnabled);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        SelectAllSeveritiesCommand = new RelayCommand(SelectAllSeverities);
        OpenSelectedDeviceCommand = new RelayCommand(OpenSelectedDevice, () => SelectedFinding is not null);
        OpenSourceLinkCommand = new RelayCommand(OpenSourceLink);
        UnsupportedDeviceTypes = new ObservableCollection<UnsupportedDeviceTypeItem>();
        InspectUnsupportedTypeCommand = new RelayCommand(InspectUnsupportedType);
        BrowseDefinitionsForTypeCommand = new RelayCommand(parameter =>
        {
            if (parameter is UnsupportedDeviceTypeItem { CanBrowseDefinitions: true } item)
            {
                _windows.ShowVulnerabilityDefinitions(item.OsKey);
            }
        });
        InspectMissingVersionDevicesCommand = new RelayCommand(InspectMissingVersionDevices, () => _missingVersionDeviceIds.Count > 0);
        InspectUncertainDevicesCommand = new RelayCommand(InspectUncertainDevices, () => _uncertainDeviceIds.Count > 0);
        OpenVulnerabilityDefinitionsSettingsCommand = new RelayCommand(OpenVulnerabilityDefinitionsSettings);

        CsvExport = new CsvExport(
            "vulnerabilities",
            CsvHeaders,
            () => FindingsView.OfItems<VulnerabilityFindingItemViewModel>().Select(f => CsvExport.Row(
                f.DeviceName,
                f.DeviceIp,
                f.Location,
                f.Manufacturer,
                f.OsDisplay,
                f.Hardware,
                f.InstalledFirmware,
                f.CveId,
                f.SeverityLabel,
                f.CvssDisplay,
                f.IsKev ? $"Yes ({f.KevDateAdded:yyyy-MM-dd})" : "No",
                f.ApplicabilityLabel,
                f.ApplicableRange,
                f.PublishedDisplay,
                f.DataFreshnessLabel,
                f.Summary,
                f.PrimarySourceLink?.Url ?? string.Empty)));

        _advisories.Changed += OnAdvisoriesChanged;
        _deviceMonitor.Polled += OnDevicesPolled;
        _settings.Changed += OnSettingsChanged;

        RebuildFromSnapshot();
    }

    public BatchObservableCollection<VulnerabilityFindingItemViewModel> Findings { get; }

    public FilteredView FindingsView { get; }

    public FilterFacet ManufacturerFilter { get; }

    public FilterFacet OsFilter { get; }

    public FilterFacet LocationFilter { get; }

    public VulnerabilityFilterPopoverViewModel FilterPopover { get; }

    public CsvExport CsvExport { get; }

    public AsyncRelayCommand EnableCommand { get; }

    public RelayCommand DeclineCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand DisableCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand SelectAllSeveritiesCommand { get; }

    public RelayCommand OpenSelectedDeviceCommand { get; }

    public RelayCommand OpenSourceLinkCommand { get; }

    public ObservableCollection<UnsupportedDeviceTypeItem> UnsupportedDeviceTypes { get; }

    public RelayCommand InspectUnsupportedTypeCommand { get; }

    public RelayCommand InspectMissingVersionDevicesCommand { get; }

    public RelayCommand InspectUncertainDevicesCommand { get; }

    public RelayCommand OpenVulnerabilityDefinitionsSettingsCommand { get; }

    /// <summary>An unsupported operating system's link to the definitions viewer (#823).</summary>
    public RelayCommand BrowseDefinitionsForTypeCommand { get; }

    /// <summary>Raised when a navigation action asks the view to open the Unsupported breakdown flyout (#751, #782).</summary>
    public event EventHandler? UnsupportedBreakdownRequested;

    public bool HasUnsupportedDeviceTypes => UnsupportedDeviceTypes.Count > 0;

    public bool HasMissingVersionDevices => _missingVersionDeviceCount > 0;

    public bool HasUncertainDevices => _uncertainDeviceCount > 0;

    public bool HasCoverageGapsSection => HasMissingVersionDevices || HasUncertainDevices;

    public bool HasAnyCoverageGaps => HasUnsupportedDeviceTypes || HasMissingVersionDevices || HasUncertainDevices;

    public string UnsupportedTypesHeading => $"UNSUPPORTED OS / DEVICE TYPES ({_unsupportedDeviceCount})";

    public bool IsUnsupportedBreakdownRequested
    {
        get => _isUnsupportedBreakdownRequested;
        set => SetProperty(ref _isUnsupportedBreakdownRequested, value);
    }

    public string ConsentDisclosureText => AdvisoryRefreshService.ConsentDisclosure;

    public string PublicIpDisclosureText => AdvisoryPresentation.PublicIpDisclosure;

    public string ScopeDisclosureText => AdvisoryPresentation.ScopeDisclosure;

    public string NvdNoticeText => AdvisoryRefreshService.NvdNotice;

    public string KevNoticeText => AdvisoryRefreshService.KevNotice;

    public string KevDisclaimerText => AdvisoryPresentation.KevDisclaimer;

    public bool IsEnabled => _advisories.IsEnabled;

    public bool IsRefreshing => _advisories.IsRefreshing;

    public string? ProgressText => _advisories.ProgressText;

    public bool HasProgressText => !string.IsNullOrWhiteSpace(ProgressText);

    public string? ErrorMessage => _advisories.ErrorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsDemoMode => _advisories.IsDemoMode;

    public bool WasDeclined
    {
        get => _wasDeclined;
        private set => SetProperty(ref _wasDeclined, value);
    }

    public bool ShowConsentCard => !IsEnabled;

    public bool ShowEnabledWorkspace => IsEnabled;

    public bool HasPartialCoverage => IsEnabled && _advisories.Snapshot.HasPartialCoverage;

    public bool IsStale => IsEnabled &&
        ((_advisories.Snapshot.Devices.Any(d => d.SourceRetrievedAt is not null && !d.IsCurrent)) ||
         (_advisories.Snapshot.KevRetrievedAt is not null && !_advisories.Snapshot.IsKevCurrent));

    public bool IsDataUnavailable => IsEnabled && !IsRefreshing &&
        _totalScopedDeviceCount > 0 &&
        _assessedDeviceCount == 0 &&
        _unavailableDeviceCount > 0;

    public bool ShowInitialProgress => IsEnabled && IsRefreshing && _allFindings.Count == 0 && _advisories.Snapshot.LastSuccess is null;

    public bool ShowFindingsTable => IsEnabled && _visibleFindingCount > 0;

    public bool ShowNoAssessedDevicesState => IsEnabled && !ShowInitialProgress && !IsDataUnavailable &&
        _allFindings.Count == 0 && _totalScopedDeviceCount > 0 && _assessedDeviceCount == 0;

    public bool ShowNoMatchesState => IsEnabled && !ShowInitialProgress && !IsDataUnavailable &&
        !ShowNoAssessedDevicesState && _allFindings.Count == 0 && _visibleFindingCount == 0;

    public bool ShowFilteredEmptyState => IsEnabled && !ShowInitialProgress && !IsDataUnavailable && _allFindings.Count > 0 && _visibleFindingCount == 0;

    public bool HasSelection => SelectedFinding is not null;

    public VulnerabilityFindingItemViewModel? SelectedFinding
    {
        get => _selectedFinding;
        set
        {
            if (SetProperty(ref _selectedFinding, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OpenSelectedDeviceCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFiltersAndReconcile();
            }
        }
    }

    public bool IsAllSeveritiesSelected => _showCritical && _showHigh && _showMedium && _showLow;

    public bool IsCriticalFilterActive => !IsAllSeveritiesSelected && _showCritical;

    public bool IsHighFilterActive => !IsAllSeveritiesSelected && _showHigh;

    public bool IsMediumFilterActive => !IsAllSeveritiesSelected && _showMedium;

    public bool IsLowFilterActive => !IsAllSeveritiesSelected && _showLow;

    public bool UncertainOnly
    {
        get => _uncertainOnly;
        set
        {
            if (SetProperty(ref _uncertainOnly, value))
            {
                ApplyFiltersAndReconcile();
            }
        }
    }

    public bool KevOnly
    {
        get => _kevOnly;
        set
        {
            if (SetProperty(ref _kevOnly, value))
            {
                ApplyFiltersAndReconcile();
            }
        }
    }

    public int VisibleFindingCount => _visibleFindingCount;

    public int AffectedDeviceCount => _affectedDeviceCount;

    public int DistinctCveCount => _distinctCveCount;

    public int KevFindingCount => _kevFindingCount;

    public int KevDistinctCveCount => _kevDistinctCveCount;

    public int AssessedDeviceCount => _assessedDeviceCount;

    public int TotalScopedDeviceCount => _totalScopedDeviceCount;

    public int UnsupportedDeviceCount => _unsupportedDeviceCount;

    public int MissingVersionDeviceCount => _missingVersionDeviceCount;

    public int UnavailableDeviceCount => _unavailableDeviceCount;

    public int NoKnownMatchesDeviceCount => _noKnownMatchesDeviceCount;

    public int UncertainDeviceCount => _uncertainDeviceCount;

    public int CriticalCount => _criticalCount;

    public int HighCount => _highCount;

    public int MediumCount => _mediumCount;

    public int LowCount => _lowCount;

    public int UncertainCount => _uncertainCount;

    public int TotalSeverityScopeCount => _totalSeverityScopeCount;

    public string AssessedCoverageText => _totalScopedDeviceCount == 0
        ? "0 / 0"
        : $"{_assessedDeviceCount} / {_totalScopedDeviceCount}";

    public string UnsupportedCountDisplay => (_unsupportedDeviceCount + _missingVersionDeviceCount).ToString();

    public string UnsupportedTooltip => _missingVersionDeviceCount > 0
        ? $"{_unsupportedDeviceCount} unsupported product families and {_missingVersionDeviceCount} devices missing a reported firmware version."
        : $"{_unsupportedDeviceCount} devices in OS/product families not yet in the verified NVD mapping table.";

    public string PartialCoverageTooltip =>
        "Some devices in scope have unsupported firmware families, missing version strings, unresolved evidence, or incomplete lookups.";

    public string LastSuccessfulUpdateText =>
        AdvisoryPresentation.FormatTimestamp(_advisories.Snapshot.LastSuccess);

    public string LastSuccessfulUpdateTooltip =>
        AdvisoryPresentation.FormatExactTimestamp(_advisories.Snapshot.LastSuccess);

    public string SummaryText
    {
        get
        {
            if (!IsEnabled)
            {
                return "Opt-in firmware CVE matching against NIST NVD and CISA KEV.";
            }

            if (IsRefreshing)
            {
                return ProgressText ?? "Refreshing advisory data…";
            }

            if (IsDataUnavailable)
            {
                return "Advisory data is currently unavailable. Refresh when connectivity returns.";
            }

            var findingsWord = _visibleFindingCount == 1 ? "finding" : "findings";
            var devicesWord = _affectedDeviceCount == 1 ? "device" : "devices";
            var cvesWord = _distinctCveCount == 1 ? "CVE" : "CVEs";
            var suffix = IsStale ? " · Stale cached data" : HasPartialCoverage ? " · Partial coverage" : string.Empty;
            return $"{_visibleFindingCount} {findingsWord} across {_affectedDeviceCount} {devicesWord} ({_distinctCveCount} distinct {cvesWord}){suffix}";
        }
    }

    public bool IsFiltersActive =>
        ManufacturerFilter.HasActiveFilter || OsFilter.HasActiveFilter || LocationFilter.HasActiveFilter;

    public int ActiveFilterCount =>
        CountActiveFacetSelections(ManufacturerFilter) +
        CountActiveFacetSelections(OsFilter) +
        CountActiveFacetSelections(LocationFilter);

    public bool HasAnyFilter =>
        !IsAllSeveritiesSelected || _kevOnly || _uncertainOnly || IsFiltersActive || !string.IsNullOrWhiteSpace(_searchText) || _scopedDeviceIds is not null;

    public void EnsureLoaded()
    {
        _deviceMonitor.Start();
    }

    public void ToggleSeverityFilter(string bucket, bool additive)
    {
        if (!additive)
        {
            var alreadyIsolated = bucket switch
            {
                "Critical" => _showCritical && !_showHigh && !_showMedium && !_showLow,
                "High" => !_showCritical && _showHigh && !_showMedium && !_showLow,
                "Medium" => !_showCritical && !_showHigh && _showMedium && !_showLow,
                "Low" => !_showCritical && !_showHigh && !_showMedium && _showLow,
                _ => false,
            };

            if (alreadyIsolated)
            {
                SelectAllSeverities();
                return;
            }

            _showCritical = bucket == "Critical";
            _showHigh = bucket == "High";
            _showMedium = bucket == "Medium";
            _showLow = bucket == "Low";
        }
        else
        {
            if (IsAllSeveritiesSelected)
            {
                _showCritical = bucket == "Critical";
                _showHigh = bucket == "High";
                _showMedium = bucket == "Medium";
                _showLow = bucket == "Low";
            }
            else
            {
                switch (bucket)
                {
                    case "Critical": _showCritical = !_showCritical; break;
                    case "High": _showHigh = !_showHigh; break;
                    case "Medium": _showMedium = !_showMedium; break;
                    case "Low": _showLow = !_showLow; break;
                }

                if (!_showCritical && !_showHigh && !_showMedium && !_showLow)
                {
                    _showCritical = _showHigh = _showMedium = _showLow = true;
                }
            }
        }

        RaiseSeverityProperties();
        ApplyFiltersAndReconcile();
    }

    public void SelectAllSeverities()
    {
        _showCritical = _showHigh = _showMedium = _showLow = true;
        RaiseSeverityProperties();
        ApplyFiltersAndReconcile();
    }

    public void ClearFilters()
    {
        _scopedDeviceIds = null;
        _searchText = string.Empty;
        _kevOnly = false;
        _uncertainOnly = false;
        _showCritical = _showHigh = _showMedium = _showLow = true;
        ManufacturerFilter.SetAllChecked(true, notify: false);
        OsFilter.SetAllChecked(true, notify: false);
        LocationFilter.SetAllChecked(true, notify: false);

        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(KevOnly));
        OnPropertyChanged(nameof(UncertainOnly));
        RaiseSeverityProperties();
        ApplyFiltersAndReconcile();
    }

    public void OpenDeviceForFinding(VulnerabilityFindingItemViewModel? finding)
    {
        var target = finding ?? SelectedFinding;
        if (target is null)
        {
            return;
        }

        _windows.ShowDeviceVulnerabilities(target.DeviceId, target.CveId);
    }

    /// <summary>
    /// Verifies that an advisory notification click still belongs to the active
    /// account and server connection so switching accounts cannot open another
    /// account's device (#750).
    /// </summary>
    public bool CanOpenNotification(string? scopeKey) =>
        _advisories.IsEnabled
        && AdvisoryNotificationPayload.MatchesScope(scopeKey, _advisories.ActiveScopeKey);

    /// <summary>
    /// Selects the finding referenced by a clicked advisory notification, clearing
    /// any active filters if the finding is currently hidden (#750).
    /// </summary>
    public bool OpenFromNotification(string? scopeKey, int? deviceId, string? cveId)
    {
        if (!CanOpenNotification(scopeKey))
        {
            return false;
        }

        EnsureLoaded();
        RebuildFromSnapshot();

        if (deviceId is not { } targetDeviceId || string.IsNullOrWhiteSpace(cveId))
        {
            return true;
        }

        var match = FindingsView.OfItems<VulnerabilityFindingItemViewModel>()
            .FirstOrDefault(f => f.DeviceId == targetDeviceId && string.Equals(f.CveId, cveId, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var unfiltered = _allFindings.FirstOrDefault(f =>
                f.DeviceId == targetDeviceId && string.Equals(f.CveId, cveId, StringComparison.OrdinalIgnoreCase));
            if (unfiltered is not null)
            {
                ClearFilters();
                match = FindingsView.OfItems<VulnerabilityFindingItemViewModel>()
                    .FirstOrDefault(f => f.DeviceId == targetDeviceId && string.Equals(f.CveId, cveId, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (match is not null)
        {
            SelectedFinding = match;
        }

        return true;
    }

    /// <summary>
    /// Applies a navigation filter from a Dashboard vulnerability widget (#751)
    /// or coverage shortcut (#782) without resetting unrelated state unexpectedly.
    /// </summary>
    public void ApplyNavigationFilter(VulnerabilityNavigationFilter? filter)
    {
        ClearFilters();
        if (filter is null)
        {
            return;
        }

        if (filter.DeviceIds is { } scopedIds)
        {
            _scopedDeviceIds = new HashSet<int>(scopedIds);
            ApplyFiltersAndReconcile();
        }

        if (!string.IsNullOrWhiteSpace(filter.Severity))
        {
            ToggleSeverityFilter(filter.Severity, additive: false);
        }

        if (filter.KevOnly)
        {
            KevOnly = true;
        }

        if (filter.UncertainOnly)
        {
            UncertainOnly = true;
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            SearchText = filter.SearchText;
        }

        if (filter.OpenUnsupportedBreakdown)
        {
            IsUnsupportedBreakdownRequested = true;
            UnsupportedBreakdownRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void InspectUnsupportedType(object? parameter)
    {
        if (parameter is not UnsupportedDeviceTypeItem item || item.DeviceIds.Count == 0)
        {
            return;
        }

        OpenDeviceBucket(item.DeviceIds);
    }

    private void InspectMissingVersionDevices()
    {
        if (_missingVersionDeviceIds.Count == 0)
        {
            return;
        }

        OpenDeviceBucket(_missingVersionDeviceIds);
    }

    private void InspectUncertainDevices()
    {
        if (_uncertainDeviceIds.Count == 0)
        {
            return;
        }

        if (_uncertainCount > 0)
        {
            _showCritical = _showHigh = _showMedium = _showLow = true;
            _kevOnly = false;
            _uncertainOnly = true;
            OnPropertyChanged(nameof(KevOnly));
            OnPropertyChanged(nameof(UncertainOnly));
            RaiseSeverityProperties();
            ApplyFiltersAndReconcile();
            return;
        }

        OpenDeviceBucket(_uncertainDeviceIds);
    }

    private void OpenDeviceBucket(IReadOnlyList<int> deviceIds)
    {
        if (deviceIds.Count == 1)
        {
            _windows.ShowDeviceVulnerabilities(deviceIds[0]);
        }
        else
        {
            _windows.ShowDevicesByIds(deviceIds);
        }
    }

    private void OpenVulnerabilityDefinitionsSettings()
    {
        _windows.ShowSettingsSection(SettingsSection.VulnerabilityDefinitions);
    }

    private async Task EnableAsync()
    {
        WasDeclined = false;
        _deviceMonitor.Start();
        await _advisories.EnableAsync().ConfigureAwait(true);
    }

    private void Decline()
    {
        WasDeclined = true;
    }

    private async Task RefreshAsync()
    {
        await _advisories.RefreshAsync(manual: true).ConfigureAwait(true);
    }

    private void Disable()
    {
        var confirmed = _windows.Confirm(
            "Disable vulnerability checks",
            "This stops firmware CVE checks and clears the cached advisory results stored for this LibreNMS connection. You can turn them back on at any time.",
            "Disable",
            destructive: true);

        if (!confirmed)
        {
            return;
        }

        _advisories.Disable();
    }

    private void OpenSelectedDevice() => OpenDeviceForFinding(SelectedFinding);

    private void OpenSourceLink(object? parameter)
    {
        var uri = parameter switch
        {
            AdvisorySourceLink link => link.Uri,
            Uri u => u,
            string s => AdvisoryPresentation.TryParseWebUri(s),
            _ => SelectedFinding?.PrimarySourceLink?.Uri,
        };

        if (uri is not null)
        {
            _windows.OpenUrl(uri);
        }
    }

    private void OnAdvisoriesChanged(object? sender, EventArgs e) =>
        RunOnUi(RebuildFromSnapshot);

    private void OnDevicesPolled(object? sender, DevicePollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        RunOnUi(() =>
        {
            _allDevices.Clear();
            _allDevices.AddRange(result.Devices);
            RebuildFromSnapshot();
        });
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) =>
        RunOnUi(RebuildFromSnapshot);

    private void RunOnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.Post(action);
        }
    }

    private void OnFacetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterFacet.HasActiveFilter))
        {
            OnPropertyChanged(nameof(IsFiltersActive));
            OnPropertyChanged(nameof(ActiveFilterCount));
            OnPropertyChanged(nameof(HasAnyFilter));
        }
    }

    private void OnFilterChanged() => ApplyFiltersAndReconcile();

    private void RebuildFromSnapshot()
    {
        if (_isDisposed)
        {
            return;
        }

        var currentScope = _advisories.ActiveScopeKey;
        if (!_advisories.HasConnection || !string.Equals(_lastScopeKey, currentScope, StringComparison.Ordinal))
        {
            _allDevices.Clear();
            _lastScopeKey = currentScope;
        }

        var snapshot = _advisories.Snapshot;
        var deviceLookup = _allDevices.ToDictionary(d => d.DeviceId);
        var nameStyle = _settings.Current.DeviceNameStyle;

        var previousKey = SelectedFinding is { } sel ? (sel.DeviceId, sel.CveId) : ((int, string)?)null;

        _allFindings.Clear();
        if (snapshot.Enabled)
        {
            foreach (var deviceResult in snapshot.Devices)
            {
                deviceLookup.TryGetValue(deviceResult.DeviceId, out var device);
                device ??= _deviceCache.Get(deviceResult.DeviceId);

                var deviceName = nameStyle.Resolve(device, device?.Hostname) ?? $"Device {deviceResult.DeviceId}";
                var deviceIp = device?.Ip ?? string.Empty;
                var manufacturer = AdvisoryPresentation.ResolveManufacturer(device);
                var osRaw = device?.Os?.Trim() ?? string.Empty;
                var osDisplay = AdvisoryPresentation.FormatOs(osRaw);
                var hardware = string.IsNullOrWhiteSpace(device?.Hardware) ? "—" : device!.Hardware!.Trim();
                var firmware = device?.Version?.Trim() ?? string.Empty;
                var location = string.IsNullOrWhiteSpace(device?.Location) ? "No location" : device!.Location!.Trim();

                foreach (var advisory in deviceResult.Advisories)
                {
                    _allFindings.Add(new VulnerabilityFindingItemViewModel(
                        deviceResult.DeviceId,
                        deviceName,
                        deviceIp,
                        manufacturer,
                        osRaw,
                        osDisplay,
                        hardware,
                        firmware,
                        location,
                        deviceResult,
                        advisory));
                }
            }
        }

        Findings.ReplaceAll(_allFindings);
        RebuildFacetOptions(snapshot, deviceLookup);
        ApplyFiltersAndReconcile();

        if (previousKey is { } key)
        {
            SelectedFinding = FindingsView.OfItems<VulnerabilityFindingItemViewModel>()
                .FirstOrDefault(f => f.DeviceId == key.Item1 && string.Equals(f.CveId, key.Item2, StringComparison.Ordinal));
        }
        else if (SelectedFinding is null)
        {
            SelectedFinding = FindingsView.OfItems<VulnerabilityFindingItemViewModel>().FirstOrDefault();
        }

        RaiseStateProperties();
    }

    private void RebuildFacetOptions(AdvisorySnapshot snapshot, Dictionary<int, Device> deviceLookup)
    {
        var scopedDevices = snapshot.Enabled && snapshot.Devices.Length > 0
            ? snapshot.Devices.Select(r => deviceLookup.GetValueOrDefault(r.DeviceId) ?? _deviceCache.Get(r.DeviceId)).OfType<Device>().ToList()
            : _allDevices;

        ManufacturerFilter.Apply(CountValues(scopedDevices.Select(AdvisoryPresentation.ResolveManufacturer)));
        OsFilter.Apply(CountValues(scopedDevices.Select(d => AdvisoryPresentation.FormatOs(d.Os))));
        LocationFilter.Apply(CountValues(scopedDevices.Select(d => string.IsNullOrWhiteSpace(d.Location) ? "No location" : d.Location!.Trim())));
    }

    private static IEnumerable<(string Key, string DisplayText, int Count)> CountValues(IEnumerable<string> values) =>
        values.GroupBy(v => v.ToLowerInvariant(), StringComparer.Ordinal)
              .Select(g => (g.Key, g.First(), g.Count()));

    private bool FilterFinding(object item)
    {
        if (item is not VulnerabilityFindingItemViewModel finding)
        {
            return false;
        }

        if (!MatchesScopeFilters(finding))
        {
            return false;
        }

        if (_kevOnly && !finding.IsKev)
        {
            return false;
        }

        if (_uncertainOnly && !finding.IsUncertain)
        {
            return false;
        }

        if (!IsAllSeveritiesSelected)
        {
            var matchesSeverity = finding.Severity switch
            {
                AdvisorySeverityLevel.Critical => _showCritical,
                AdvisorySeverityLevel.High => _showHigh,
                AdvisorySeverityLevel.Medium => _showMedium,
                AdvisorySeverityLevel.Low => _showLow,
                _ => false,
            };

            if (!matchesSeverity)
            {
                return false;
            }
        }

        return true;
    }

    private bool MatchesScopeFilters(VulnerabilityFindingItemViewModel finding)
    {
        if (_scopedDeviceIds is not null && !_scopedDeviceIds.Contains(finding.DeviceId))
        {
            return false;
        }

        if (!ManufacturerFilter.Allows(finding.Manufacturer.ToLowerInvariant()))
        {
            return false;
        }

        if (!OsFilter.Allows(finding.OsDisplay.ToLowerInvariant()))
        {
            return false;
        }

        if (!LocationFilter.Allows(finding.Location.ToLowerInvariant()))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            var term = _searchText.Trim();
            if (!finding.CveId.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.DeviceName.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.InstalledFirmware.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.Manufacturer.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.OsDisplay.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.Location.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !finding.Summary.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyFiltersAndReconcile()
    {
        FindingsView.Refresh();

        // Severity chip counts reflect current Manufacturer / OS / Location / Search / KEV / Uncertain scope
        // so chip counts always reconcile 1:1 with the Severity badges shown in the table.
        var scopeFindings = _allFindings
            .Where(f => MatchesScopeFilters(f) && (!_kevOnly || f.IsKev) && (!_uncertainOnly || f.IsUncertain))
            .ToList();

        _totalSeverityScopeCount = scopeFindings.Count;
        _uncertainCount = _allFindings.Count(f => MatchesScopeFilters(f) && (!_kevOnly || f.IsKev) && f.IsUncertain);
        _criticalCount = scopeFindings.Count(f => f.Severity == AdvisorySeverityLevel.Critical);
        _highCount = scopeFindings.Count(f => f.Severity == AdvisorySeverityLevel.High);
        _mediumCount = scopeFindings.Count(f => f.Severity == AdvisorySeverityLevel.Medium);
        _lowCount = scopeFindings.Count(f => f.Severity == AdvisorySeverityLevel.Low);

        // Totals strictly reconciled with the currently visible filtered rows.
        var visible = FindingsView.OfItems<VulnerabilityFindingItemViewModel>().ToList();
        _visibleFindingCount = visible.Count;
        _affectedDeviceCount = visible.Select(f => f.DeviceId).Distinct().Count();
        _distinctCveCount = visible.Select(f => f.CveId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _kevFindingCount = visible.Count(f => f.IsKev);
        _kevDistinctCveCount = visible.Where(f => f.IsKev).Select(f => f.CveId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        // Device coverage reconciled with the Manufacturer / OS / Location scope.
        var snapshot = _advisories.Snapshot;
        var deviceLookup = _allDevices.ToDictionary(d => d.DeviceId);
        var scopedResults = snapshot.Enabled
            ? snapshot.Devices.Where(r =>
            {
                if (_scopedDeviceIds is not null && !_scopedDeviceIds.Contains(r.DeviceId))
                {
                    return false;
                }

                var d = deviceLookup.GetValueOrDefault(r.DeviceId) ?? _deviceCache.Get(r.DeviceId);
                var mfg = AdvisoryPresentation.ResolveManufacturer(d);
                var os = AdvisoryPresentation.FormatOs(d?.Os);
                var loc = string.IsNullOrWhiteSpace(d?.Location) ? "No location" : d!.Location!.Trim();
                return ManufacturerFilter.Allows(mfg.ToLowerInvariant()) &&
                       OsFilter.Allows(os.ToLowerInvariant()) &&
                       LocationFilter.Allows(loc.ToLowerInvariant());
            }).ToList()
            : new List<DeviceAdvisoryResult>();

        _totalScopedDeviceCount = scopedResults.Count;
        _unsupportedDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.UnsupportedProduct);
        _missingVersionDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.MissingVersion);
        _unavailableDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.DataUnavailable);
        _noKnownMatchesDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.NoKnownMatches);
        _uncertainDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.Unresolved);
        _assessedDeviceCount = scopedResults.Count(r =>
            r.Status is DeviceAdvisoryStatus.PotentialMatches or DeviceAdvisoryStatus.NoKnownMatches or DeviceAdvisoryStatus.Unresolved);

        _missingVersionDeviceIds = scopedResults
            .Where(r => r.Status == DeviceAdvisoryStatus.MissingVersion)
            .Select(r => r.DeviceId)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        _uncertainDeviceIds = scopedResults
            .Where(r => r.Status == DeviceAdvisoryStatus.Unresolved)
            .Select(r => r.DeviceId)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        var unsupportedGroups = scopedResults
            .Where(r => r.Status == DeviceAdvisoryStatus.UnsupportedProduct)
            .Select(r =>
            {
                var d = deviceLookup.GetValueOrDefault(r.DeviceId) ?? _deviceCache.Get(r.DeviceId);
                var rawOs = (r.OperatingSystem ?? d?.Os ?? string.Empty).Trim();
                var key = rawOs.ToLowerInvariant();
                var display = AdvisoryPresentation.FormatOs(rawOs);
                return (r.DeviceId, OsKey: key, DisplayName: display);
            })
            .GroupBy(x => x.OsKey, StringComparer.Ordinal)
            .Select(g =>
            {
                var ids = g.Select(x => x.DeviceId).Distinct().OrderBy(id => id).ToArray();
                var first = g.First();
                return new UnsupportedDeviceTypeItem(first.OsKey, first.DisplayName, ids.Length, ids);
            })
            .OrderByDescending(item => item.DeviceCount)
            .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        UnsupportedDeviceTypes.Clear();
        foreach (var group in unsupportedGroups)
        {
            UnsupportedDeviceTypes.Add(group);
        }

        InspectMissingVersionDevicesCommand.RaiseCanExecuteChanged();
        InspectUncertainDevicesCommand.RaiseCanExecuteChanged();

        if (SelectedFinding is not null && !visible.Contains(SelectedFinding))
        {
            SelectedFinding = visible.FirstOrDefault();
        }

        RaiseReconciledProperties();
    }

    private void RaiseStateProperties()
    {
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgressText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowConsentCard));
        OnPropertyChanged(nameof(ShowEnabledWorkspace));
        OnPropertyChanged(nameof(HasPartialCoverage));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(LastSuccessfulUpdateText));
        OnPropertyChanged(nameof(LastSuccessfulUpdateTooltip));
        EnableCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
        DisableCommand.RaiseCanExecuteChanged();
        RaiseReconciledProperties();
    }

    private void RaiseReconciledProperties()
    {
        OnPropertyChanged(nameof(VisibleFindingCount));
        OnPropertyChanged(nameof(AffectedDeviceCount));
        OnPropertyChanged(nameof(DistinctCveCount));
        OnPropertyChanged(nameof(KevFindingCount));
        OnPropertyChanged(nameof(KevDistinctCveCount));
        OnPropertyChanged(nameof(AssessedDeviceCount));
        OnPropertyChanged(nameof(TotalScopedDeviceCount));
        OnPropertyChanged(nameof(UnsupportedDeviceCount));
        OnPropertyChanged(nameof(MissingVersionDeviceCount));
        OnPropertyChanged(nameof(UnavailableDeviceCount));
        OnPropertyChanged(nameof(NoKnownMatchesDeviceCount));
        OnPropertyChanged(nameof(UncertainDeviceCount));
        OnPropertyChanged(nameof(AssessedCoverageText));
        OnPropertyChanged(nameof(UnsupportedCountDisplay));
        OnPropertyChanged(nameof(UnsupportedTooltip));
        OnPropertyChanged(nameof(HasUnsupportedDeviceTypes));
        OnPropertyChanged(nameof(HasMissingVersionDevices));
        OnPropertyChanged(nameof(HasUncertainDevices));
        OnPropertyChanged(nameof(HasCoverageGapsSection));
        OnPropertyChanged(nameof(HasAnyCoverageGaps));
        OnPropertyChanged(nameof(UnsupportedTypesHeading));
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(HighCount));
        OnPropertyChanged(nameof(MediumCount));
        OnPropertyChanged(nameof(LowCount));
        OnPropertyChanged(nameof(UncertainCount));
        OnPropertyChanged(nameof(TotalSeverityScopeCount));
        OnPropertyChanged(nameof(IsDataUnavailable));
        OnPropertyChanged(nameof(ShowInitialProgress));
        OnPropertyChanged(nameof(ShowFindingsTable));
        OnPropertyChanged(nameof(ShowNoAssessedDevicesState));
        OnPropertyChanged(nameof(ShowNoMatchesState));
        OnPropertyChanged(nameof(ShowFilteredEmptyState));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(IsFiltersActive));
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(HasAnyFilter));
    }

    private void RaiseSeverityProperties()
    {
        OnPropertyChanged(nameof(IsAllSeveritiesSelected));
        OnPropertyChanged(nameof(IsCriticalFilterActive));
        OnPropertyChanged(nameof(IsHighFilterActive));
        OnPropertyChanged(nameof(IsMediumFilterActive));
        OnPropertyChanged(nameof(IsLowFilterActive));
        OnPropertyChanged(nameof(HasAnyFilter));
    }

    private static int CountActiveFacetSelections(FilterFacet facet) =>
        facet.HasActiveFilter ? facet.Options.Count(o => o.IsChecked) : 0;

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _advisories.Changed -= OnAdvisoriesChanged;
        _deviceMonitor.Polled -= OnDevicesPolled;
        _settings.Changed -= OnSettingsChanged;
        ManufacturerFilter.PropertyChanged -= OnFacetPropertyChanged;
        OsFilter.PropertyChanged -= OnFacetPropertyChanged;
        LocationFilter.PropertyChanged -= OnFacetPropertyChanged;
    }
}
