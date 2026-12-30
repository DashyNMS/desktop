using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>The five selectable views of the configurable Vulnerabilities dashboard widget (#751).</summary>
public enum VulnerabilityWidgetViewMode
{
    SeverityTotals,
    CriticalCves,
    NewlyDetected,
    AffectedDevices,
    FirmwareCoverage,
}

/// <summary>One CVE row in the Critical CVEs or Newly detected widget views (#751).</summary>
public sealed record VulnerabilityWidgetCveItem(
    string CveId,
    AdvisorySeverityLevel Severity,
    double? CvssScore,
    bool IsKev,
    int AffectedDeviceCount,
    DateTimeOffset? FirstDetectedAt,
    string SecondaryText)
{
    public string DeviceCountText =>
        AffectedDeviceCount == 1 ? "1 device" : $"{AffectedDeviceCount.ToString(CultureInfo.CurrentCulture)} devices";

    public string CvssText =>
        CvssScore is { } score ? $"CVSS {score.ToString("0.0", CultureInfo.InvariantCulture)}" : "Unscored";

    public string AccessibleName =>
        $"{CveId}, {Severity}, {DeviceCountText}{(IsKev ? ", CISA KEV" : string.Empty)}. Open filtered vulnerabilities";
}

/// <summary>One device row in the Affected devices widget view (#751).</summary>
public sealed record VulnerabilityWidgetDeviceItem(
    int DeviceId,
    string DeviceName,
    string FirmwareText,
    AdvisorySeverityLevel HighestSeverity,
    bool HasKev,
    int CveCount)
{
    public string CveCountText =>
        CveCount == 1 ? "1 CVE" : $"{CveCount.ToString(CultureInfo.CurrentCulture)} CVEs";

    public string AccessibleName =>
        $"{DeviceName}, {CveCountText}, highest severity {HighestSeverity}. Open device vulnerabilities";
}

/// <summary>
/// Single configurable Dashboard widget serving all five vulnerability and firmware
/// coverage views (#751) from the shared <see cref="IAdvisoryService.Snapshot"/>
/// without triggering extra NVD or KEV scans per widget.
/// </summary>
public sealed class VulnerabilitiesWidgetViewModel : DashboardWidgetViewModel, IDisposable
{
    public const string Kind = "Vulnerabilities";
    public const string ViewModeExtraKey = "vulnerabilityView";
    private const int MaxRows = 6;

    private readonly IDashboardLayoutService _layout;
    private readonly IAdvisoryService _advisories;
    private readonly IDeviceCache _deviceCache;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly IUiDispatcher _dispatcher;
    private readonly bool _preview;

    private VulnerabilityWidgetViewMode _viewMode;
    private IReadOnlyList<Device> _allDevices = Array.Empty<Device>();
    private IReadOnlyList<int>? _spotlightDeviceIds;
    private bool _scopeUnknown;
    private int _version;

    /// <summary>There were scoped devices to count last time, so the next counts are a change and not a first load.</summary>
    private bool _hasCounted;
    private bool _disposed;

    // Reconciled metrics for the current Spotlight scope
    private bool _isEnabled;
    private bool _isStale;
    private bool _hasPartialCoverage;
    private bool _isDataUnavailable;
    private int _criticalCveCount;
    private int _highCveCount;
    private int _mediumCveCount;
    private int _lowCveCount;
    private int _kevCveCount;
    private int _totalCveCount;
    private int _affectedDeviceCount;
    private int _assessedDeviceCount;
    private int _totalScopedDeviceCount;
    private int _unsupportedDeviceCount;
    private int _missingVersionDeviceCount;
    private int _uncertainDeviceCount;

    public VulnerabilitiesWidgetViewModel(
        IDashboardLayoutService layout,
        DashboardWidget model,
        IAdvisoryService advisories,
        IDeviceCache deviceCache,
        ISettingsStore settings,
        IWindowService windows,
        WidgetSpotlightServices? spotlight = null,
        bool preview = false)
        : base(layout, model)
    {
        _layout = layout;
        _advisories = advisories;
        _deviceCache = deviceCache;
        _settings = settings;
        _windows = windows;
        _dispatcher = UiThread.Dispatcher;
        _preview = preview;
        _viewMode = ReadViewMode(model);

        CriticalCves = new BatchObservableCollection<VulnerabilityWidgetCveItem>();
        NewlyDetected = new BatchObservableCollection<VulnerabilityWidgetCveItem>();
        AffectedDevices = new BatchObservableCollection<VulnerabilityWidgetDeviceItem>();

        SelectModeCommand = new RelayCommand(parameter =>
        {
            if (TryParseViewMode(parameter, out var mode))
            {
                ViewMode = mode;
            }
        });
        OpenVulnerabilitiesCommand = new RelayCommand(() =>
            _windows.ShowVulnerabilities(_spotlightDeviceIds is { } ids ? new VulnerabilityNavigationFilter(DeviceIds: ids) : null));
        OpenSeverityCommand = new RelayCommand(parameter =>
        {
            var severity = parameter as string;
            _windows.ShowVulnerabilities(new VulnerabilityNavigationFilter(Severity: severity, DeviceIds: _spotlightDeviceIds));
        });
        OpenKevCommand = new RelayCommand(() =>
            _windows.ShowVulnerabilities(new VulnerabilityNavigationFilter(KevOnly: true, DeviceIds: _spotlightDeviceIds)));
        OpenCveCommand = new RelayCommand(parameter =>
        {
            if (parameter is VulnerabilityWidgetCveItem item)
            {
                _windows.ShowVulnerabilities(new VulnerabilityNavigationFilter(SearchText: item.CveId, DeviceIds: _spotlightDeviceIds));
            }
        });
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is VulnerabilityWidgetDeviceItem item)
            {
                _windows.ShowDeviceVulnerabilities(item.DeviceId);
            }
        });
        OpenCoverageBreakdownCommand = new RelayCommand(() =>
            _windows.ShowVulnerabilities(new VulnerabilityNavigationFilter(OpenUnsupportedBreakdown: true, DeviceIds: _spotlightDeviceIds)));
        OpenUncertainCommand = new RelayCommand(() =>
            _windows.ShowVulnerabilities(new VulnerabilityNavigationFilter(UncertainOnly: true, DeviceIds: _spotlightDeviceIds)));

        EnableSpotlight(model, spotlight, () =>
        {
            _hasCounted = false;
            _ = ApplyAsync();
        });

        _advisories.Changed += OnAdvisoriesChanged;
        _settings.Changed += OnSettingsChanged;
        _ = ApplyAsync();
    }

    public BatchObservableCollection<VulnerabilityWidgetCveItem> CriticalCves { get; }

    public BatchObservableCollection<VulnerabilityWidgetCveItem> NewlyDetected { get; }

    public BatchObservableCollection<VulnerabilityWidgetDeviceItem> AffectedDevices { get; }

    public RelayCommand SelectModeCommand { get; }

    public RelayCommand OpenVulnerabilitiesCommand { get; }

    public RelayCommand OpenSeverityCommand { get; }

    public RelayCommand OpenKevCommand { get; }

    public RelayCommand OpenCveCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenCoverageBreakdownCommand { get; }

    public RelayCommand OpenUncertainCommand { get; }

    public VulnerabilityWidgetViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (SetProperty(ref _viewMode, value))
            {
                PersistViewMode(value);
                RaiseModeProperties();
            }
        }
    }

    public bool IsSeverityTotalsMode => _viewMode == VulnerabilityWidgetViewMode.SeverityTotals;

    public bool IsCriticalCvesMode => _viewMode == VulnerabilityWidgetViewMode.CriticalCves;

    public bool IsNewlyDetectedMode => _viewMode == VulnerabilityWidgetViewMode.NewlyDetected;

    public bool IsAffectedDevicesMode => _viewMode == VulnerabilityWidgetViewMode.AffectedDevices;

    public bool IsFirmwareCoverageMode => _viewMode == VulnerabilityWidgetViewMode.FirmwareCoverage;

    public string ModeSubtitle => _viewMode switch
    {
        VulnerabilityWidgetViewMode.SeverityTotals => "Severity totals",
        VulnerabilityWidgetViewMode.CriticalCves => "Critical CVEs",
        VulnerabilityWidgetViewMode.NewlyDetected => "Newly detected (first seen)",
        VulnerabilityWidgetViewMode.AffectedDevices => "Affected devices",
        VulnerabilityWidgetViewMode.FirmwareCoverage => "Firmware coverage",
        _ => "Severity totals",
    };

    public bool ShowDisabledState => !_isEnabled && !_scopeUnknown;

    public bool ShowUnavailableState => _isEnabled && _isDataUnavailable && !_scopeUnknown;

    public bool ShowContent => _isEnabled && !_isDataUnavailable && !_scopeUnknown;

    public bool ShowSeverityTotalsContent => ShowContent && IsSeverityTotalsMode;

    public bool ShowCriticalCvesContent => ShowContent && IsCriticalCvesMode && CriticalCves.Count > 0;

    public bool ShowCriticalCvesEmpty => ShowContent && IsCriticalCvesMode && CriticalCves.Count == 0;

    public bool ShowNewlyDetectedContent => ShowContent && IsNewlyDetectedMode && NewlyDetected.Count > 0;

    public bool ShowNewlyDetectedEmpty => ShowContent && IsNewlyDetectedMode && NewlyDetected.Count == 0;

    public bool ShowAffectedDevicesContent => ShowContent && IsAffectedDevicesMode && AffectedDevices.Count > 0;

    public bool ShowAffectedDevicesEmpty => ShowContent && IsAffectedDevicesMode && AffectedDevices.Count == 0;

    public bool ShowFirmwareCoverageContent => ShowContent && IsFirmwareCoverageMode;

    public int CriticalCveCount => _criticalCveCount;

    public int HighCveCount => _highCveCount;

    public int MediumCveCount => _mediumCveCount;

    public int LowCveCount => _lowCveCount;

    public int KevCveCount => _kevCveCount;

    public bool HasKevCves => _kevCveCount > 0;

    public int TotalCveCount => _totalCveCount;

    public int AffectedDeviceCount => _affectedDeviceCount;

    public int AssessedDeviceCount => _assessedDeviceCount;

    public int TotalScopedDeviceCount => _totalScopedDeviceCount;

    public int UnsupportedDeviceCount => _unsupportedDeviceCount;

    public int MissingVersionDeviceCount => _missingVersionDeviceCount;

    public int UncertainDeviceCount => _uncertainDeviceCount;

    public double AssessedFraction => _totalScopedDeviceCount > 0 ? (double)_assessedDeviceCount / _totalScopedDeviceCount : 0;

    public double UnresolvedFraction => _totalScopedDeviceCount > 0 ? (double)_missingVersionDeviceCount / _totalScopedDeviceCount : 0;

    public double UnsupportedFraction => _totalScopedDeviceCount > 0 ? (double)_unsupportedDeviceCount / _totalScopedDeviceCount : 0;

    public string CoverageSummaryText
    {
        get
        {
            if (_totalScopedDeviceCount == 0)
            {
                return "No devices in scope";
            }

            var pct = (int)Math.Round(AssessedFraction * 100.0);
            return $"{_assessedDeviceCount} / {_totalScopedDeviceCount} devices assessed ({pct}%)";
        }
    }

    public string AssessedDevicesText => PluralDevices(_assessedDeviceCount);

    public string UnsupportedDevicesText => PluralDevices(_unsupportedDeviceCount);

    public string MissingVersionDevicesText => PluralDevices(_missingVersionDeviceCount);

    public string UncertainDevicesText => PluralDevices(_uncertainDeviceCount);

    public string SeverityTotalsSummaryText =>
        $"{PluralCves(_totalCveCount)} across {PluralDevices(_affectedDeviceCount)}";

    public string KevBadgeText =>
        _kevCveCount == 1 ? "1 KEV CVE" : $"{_kevCveCount.ToString(CultureInfo.CurrentCulture)} KEV CVEs";

    public string? NoticeText => _scopeUnknown
        ? "Couldn't check this Spotlight right now."
        : _isStale
            ? "Showing stale cached advisory data."
            : _hasPartialCoverage
                ? "Partial firmware coverage in scope."
                : null;

    public bool HasNotice => NoticeText is not null;

    /// <summary>Updates device metadata from the Dashboard's existing device poll without starting any extra scan.</summary>
    public void ApplyDevices(IReadOnlyList<Device> devices)
    {
        _allDevices = devices ?? Array.Empty<Device>();
        _ = ApplyAsync();
    }

    /// <summary>Re-evaluates Spotlight membership against the shared advisory snapshot without starting any extra scan.</summary>
    public void Reload() => _ = ApplyAsync();

    /// <summary>Called on sign-out or connection switch so previous session results never linger.</summary>
    public void Reset()
    {
        _version++;
        _allDevices = Array.Empty<Device>();
        _spotlightDeviceIds = null;
        _scopeUnknown = false;
        ClearComputed();
        RaiseAllChanged();
    }

    /// <summary>Reads the persisted view mode from <see cref="DashboardWidget.Extra"/>.</summary>
    public static VulnerabilityWidgetViewMode ReadViewMode(DashboardWidget widget)
    {
        if (widget.Extra?.TryGetValue(ViewModeExtraKey, out var element) == true &&
            element.ValueKind == JsonValueKind.String &&
            TryParseViewMode(element.GetString(), out var mode))
        {
            return mode;
        }

        return VulnerabilityWidgetViewMode.SeverityTotals;
    }

    /// <summary>Writes the view mode into <see cref="DashboardWidget.Extra"/>.</summary>
    public static void WriteViewMode(DashboardWidget widget, VulnerabilityWidgetViewMode mode)
    {
        widget.Extra ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        widget.Extra[ViewModeExtraKey] = JsonSerializer.SerializeToElement(mode.ToString());
    }

    public static bool TryParseViewMode(object? value, out VulnerabilityWidgetViewMode mode)
    {
        if (value is VulnerabilityWidgetViewMode parsed && Enum.IsDefined(parsed))
        {
            mode = parsed;
            return true;
        }

        if (value is string text && !string.IsNullOrWhiteSpace(text))
        {
            var compact = text.Trim().Replace(" ", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace("_", string.Empty, StringComparison.Ordinal);
            if (Enum.TryParse(compact, ignoreCase: true, out mode) && Enum.IsDefined(mode))
            {
                return true;
            }
        }

        mode = VulnerabilityWidgetViewMode.SeverityTotals;
        return false;
    }

    private void PersistViewMode(VulnerabilityWidgetViewMode mode)
    {
        if (_preview)
        {
            return;
        }

        var snapshot = _layout.Snapshot();
        var model = snapshot.FirstOrDefault(w => w.Id == Id);
        if (model is null)
        {
            return;
        }

        WriteViewMode(model, mode);
        _layout.Restore(snapshot);
    }

    private void OnAdvisoriesChanged(object? sender, EventArgs e) =>
        RunOnUi(() => _ = ApplyAsync());

    private void OnSettingsChanged(object? sender, AppSettings settings) =>
        RunOnUi(() => _ = ApplyAsync());

    private async Task ApplyAsync()
    {
        if (_disposed)
        {
            return;
        }

        var version = ++_version;
        var scope = Spotlight is { } spotlight
            ? await spotlight.TryResolveAsync().ConfigureAwait(true)
            : Core.Spotlights.SpotlightScope.WholeNetwork;
        if (_disposed || version != _version)
        {
            return;
        }

        if (scope is null)
        {
            _scopeUnknown = true;
            _spotlightDeviceIds = null;
            ClearComputed();
            RaiseAllChanged();
            return;
        }

        _scopeUnknown = false;
        var snapshot = _advisories.Snapshot;
        _isEnabled = snapshot.Enabled;
        var isRestricted = !scope.IsWholeNetwork;
        if (!_isEnabled)
        {
            _spotlightDeviceIds = null;
            ClearComputed();
            RaiseAllChanged();
            return;
        }

        var scopedResults = snapshot.Devices
            .Where(r => scope.Includes(r.DeviceId))
            .ToList();
        _spotlightDeviceIds = isRestricted ? scopedResults.Select(r => r.DeviceId).Distinct().ToArray() : null;

        _totalScopedDeviceCount = scopedResults.Count;
        _unsupportedDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.UnsupportedProduct);
        _missingVersionDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.MissingVersion);
        _uncertainDeviceCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.Unresolved);
        var unavailableCount = scopedResults.Count(r => r.Status == DeviceAdvisoryStatus.DataUnavailable);
        _assessedDeviceCount = scopedResults.Count(r =>
            r.Status is DeviceAdvisoryStatus.PotentialMatches or DeviceAdvisoryStatus.NoKnownMatches or DeviceAdvisoryStatus.Unresolved);

        _isDataUnavailable = _totalScopedDeviceCount > 0 && _assessedDeviceCount == 0 && unavailableCount > 0;
        _isStale = scopedResults.Any(d => d.SourceRetrievedAt is not null && !d.IsCurrent)
            || (snapshot.KevRetrievedAt is not null && !snapshot.IsKevCurrent);
        _hasPartialCoverage = _unsupportedDeviceCount > 0 || _missingVersionDeviceCount > 0 || _uncertainDeviceCount > 0 || unavailableCount > 0;

        var deviceLookup = _allDevices.ToDictionary(d => d.DeviceId);
        var nameStyle = _settings.Current.DeviceNameStyle;

        // Distinct CVEs across scoped devices, keeping highest severity / CVSS / KEV / earliest-or-latest detection.
        var cveBuckets = new Dictionary<string, CveAccumulator>(StringComparer.OrdinalIgnoreCase);
        var affectedDeviceRows = new List<VulnerabilityWidgetDeviceItem>();

        foreach (var deviceResult in scopedResults)
        {
            if (deviceResult.Advisories.IsDefaultOrEmpty)
            {
                continue;
            }

            var device = deviceLookup.GetValueOrDefault(deviceResult.DeviceId) ?? _deviceCache.Get(deviceResult.DeviceId);
            var deviceName = nameStyle.Resolve(device, device?.Hostname) ?? $"Device {deviceResult.DeviceId}";
            var firmware = string.IsNullOrWhiteSpace(device?.Version) ? "Unknown firmware" : device!.Version!.Trim();

            var highestSeverity = AdvisorySeverityLevel.Unknown;
            var deviceHasKev = false;
            var deviceCves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var advisory in deviceResult.Advisories)
            {
                var sev = AdvisoryPresentation.ResolveSeverity(advisory.Scores);
                if (sev.Level > highestSeverity)
                {
                    highestSeverity = sev.Level;
                }

                if (advisory.Kev is not null)
                {
                    deviceHasKev = true;
                }

                deviceCves.Add(advisory.CveId);

                if (!cveBuckets.TryGetValue(advisory.CveId, out var acc))
                {
                    acc = new CveAccumulator(advisory.CveId);
                    cveBuckets[advisory.CveId] = acc;
                }

                acc.DeviceIds.Add(deviceResult.DeviceId);
                if (sev.Level > acc.Severity)
                {
                    acc.Severity = sev.Level;
                }

                if (sev.BaseScore is { } score && (acc.CvssScore is null || score > acc.CvssScore))
                {
                    acc.CvssScore = score;
                }

                if (advisory.Kev is not null)
                {
                    acc.IsKev = true;
                }

                var detectedAt = _advisories.GetFirstDetectedAt(deviceResult.DeviceId, advisory.CveId)
                    ?? deviceResult.SourceRetrievedAt
                    ?? snapshot.LastSuccess;
                if (detectedAt is { } dt && (acc.LatestFirstDetectedAt is null || dt > acc.LatestFirstDetectedAt))
                {
                    acc.LatestFirstDetectedAt = dt;
                }
            }

            if (deviceCves.Count > 0)
            {
                affectedDeviceRows.Add(new VulnerabilityWidgetDeviceItem(
                    deviceResult.DeviceId,
                    deviceName,
                    firmware,
                    highestSeverity,
                    deviceHasKev,
                    deviceCves.Count));
            }
        }

        _criticalCveCount = cveBuckets.Values.Count(c => c.Severity == AdvisorySeverityLevel.Critical);
        _highCveCount = cveBuckets.Values.Count(c => c.Severity == AdvisorySeverityLevel.High);
        _mediumCveCount = cveBuckets.Values.Count(c => c.Severity == AdvisorySeverityLevel.Medium);
        _lowCveCount = cveBuckets.Values.Count(c => c.Severity == AdvisorySeverityLevel.Low);
        _kevCveCount = cveBuckets.Values.Count(c => c.IsKev);
        _totalCveCount = cveBuckets.Count;
        _affectedDeviceCount = affectedDeviceRows.Count;

        var criticalList = cveBuckets.Values
            .Where(c => c.Severity == AdvisorySeverityLevel.Critical)
            .OrderByDescending(c => c.IsKev)
            .ThenByDescending(c => c.CvssScore ?? -1)
            .ThenByDescending(c => c.DeviceIds.Count)
            .ThenBy(c => c.CveId, StringComparer.Ordinal)
            .Take(MaxRows)
            .Select(c => new VulnerabilityWidgetCveItem(
                c.CveId,
                c.Severity,
                c.CvssScore,
                c.IsKev,
                c.DeviceIds.Count,
                c.LatestFirstDetectedAt,
                c.CvssScore is { } score ? $"CVSS {score.ToString("0.0", CultureInfo.InvariantCulture)}" : "Critical"))
            .ToList();

        var newlyDetectedList = cveBuckets.Values
            .OrderByDescending(c => c.LatestFirstDetectedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(c => c.IsKev)
            .ThenByDescending(c => (int)c.Severity)
            .ThenBy(c => c.CveId, StringComparer.Ordinal)
            .Take(MaxRows)
            .Select(c => new VulnerabilityWidgetCveItem(
                c.CveId,
                c.Severity,
                c.CvssScore,
                c.IsKev,
                c.DeviceIds.Count,
                c.LatestFirstDetectedAt,
                FormatFirstDetected(c.LatestFirstDetectedAt)))
            .ToList();

        var affectedList = affectedDeviceRows
            .OrderByDescending(d => d.HasKev)
            .ThenByDescending(d => (int)d.HighestSeverity)
            .ThenByDescending(d => d.CveCount)
            .ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxRows)
            .ToList();

        CriticalCves.ReplaceAll(criticalList);
        NewlyDetected.ReplaceAll(newlyDetectedList);
        AffectedDevices.ReplaceAll(affectedList);

        AnimatesValues = _hasCounted;
        _hasCounted = _totalScopedDeviceCount > 0 && !_isDataUnavailable;
        RaiseAllChanged();
    }

    private void ClearComputed()
    {
        AnimatesValues = _hasCounted = false;
        _isStale = false;
        _hasPartialCoverage = false;
        _isDataUnavailable = false;
        _criticalCveCount = 0;
        _highCveCount = 0;
        _mediumCveCount = 0;
        _lowCveCount = 0;
        _kevCveCount = 0;
        _totalCveCount = 0;
        _affectedDeviceCount = 0;
        _assessedDeviceCount = 0;
        _totalScopedDeviceCount = 0;
        _unsupportedDeviceCount = 0;
        _missingVersionDeviceCount = 0;
        _uncertainDeviceCount = 0;
        CriticalCves.Clear();
        NewlyDetected.Clear();
        AffectedDevices.Clear();
    }

    private void RaiseModeProperties()
    {
        OnPropertyChanged(nameof(IsSeverityTotalsMode));
        OnPropertyChanged(nameof(IsCriticalCvesMode));
        OnPropertyChanged(nameof(IsNewlyDetectedMode));
        OnPropertyChanged(nameof(IsAffectedDevicesMode));
        OnPropertyChanged(nameof(IsFirmwareCoverageMode));
        OnPropertyChanged(nameof(ModeSubtitle));
        OnPropertyChanged(nameof(ShowSeverityTotalsContent));
        OnPropertyChanged(nameof(ShowCriticalCvesContent));
        OnPropertyChanged(nameof(ShowCriticalCvesEmpty));
        OnPropertyChanged(nameof(ShowNewlyDetectedContent));
        OnPropertyChanged(nameof(ShowNewlyDetectedEmpty));
        OnPropertyChanged(nameof(ShowAffectedDevicesContent));
        OnPropertyChanged(nameof(ShowAffectedDevicesEmpty));
        OnPropertyChanged(nameof(ShowFirmwareCoverageContent));
    }

    private void RaiseAllChanged()
    {
        RaiseModeProperties();
        OnPropertyChanged(nameof(ShowDisabledState));
        OnPropertyChanged(nameof(ShowUnavailableState));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(CriticalCveCount));
        OnPropertyChanged(nameof(HighCveCount));
        OnPropertyChanged(nameof(MediumCveCount));
        OnPropertyChanged(nameof(LowCveCount));
        OnPropertyChanged(nameof(KevCveCount));
        OnPropertyChanged(nameof(HasKevCves));
        OnPropertyChanged(nameof(TotalCveCount));
        OnPropertyChanged(nameof(AffectedDeviceCount));
        OnPropertyChanged(nameof(AssessedDeviceCount));
        OnPropertyChanged(nameof(TotalScopedDeviceCount));
        OnPropertyChanged(nameof(UnsupportedDeviceCount));
        OnPropertyChanged(nameof(MissingVersionDeviceCount));
        OnPropertyChanged(nameof(UncertainDeviceCount));
        OnPropertyChanged(nameof(AssessedFraction));
        OnPropertyChanged(nameof(UnresolvedFraction));
        OnPropertyChanged(nameof(UnsupportedFraction));
        OnPropertyChanged(nameof(CoverageSummaryText));
        OnPropertyChanged(nameof(AssessedDevicesText));
        OnPropertyChanged(nameof(UnsupportedDevicesText));
        OnPropertyChanged(nameof(MissingVersionDevicesText));
        OnPropertyChanged(nameof(UncertainDevicesText));
        OnPropertyChanged(nameof(SeverityTotalsSummaryText));
        OnPropertyChanged(nameof(KevBadgeText));
        OnPropertyChanged(nameof(NoticeText));
        OnPropertyChanged(nameof(HasNotice));
    }

    private static string FormatFirstDetected(DateTimeOffset? firstDetectedAt)
    {
        if (firstDetectedAt is not { } at)
        {
            return "First detected recently";
        }

        var age = DateTimeOffset.UtcNow - at;
        if (age < TimeSpan.FromMinutes(1))
        {
            return "Detected just now";
        }

        if (age < TimeSpan.FromHours(1))
        {
            return $"Detected {(int)age.TotalMinutes}m ago";
        }

        if (age < TimeSpan.FromDays(1))
        {
            return $"Detected {(int)age.TotalHours}h ago";
        }

        if (age < TimeSpan.FromDays(7))
        {
            var days = (int)age.TotalDays;
            return days == 1 ? "Detected 1d ago" : $"Detected {days}d ago";
        }

        return $"Detected {at.ToLocalTime():yyyy-MM-dd}";
    }

    private static string PluralDevices(int count) =>
        count == 1 ? "1 device" : $"{count.ToString(CultureInfo.CurrentCulture)} devices";

    private static string PluralCves(int count) =>
        count == 1 ? "1 CVE" : $"{count.ToString(CultureInfo.CurrentCulture)} CVEs";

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.Changed -= OnAdvisoriesChanged;
        _settings.Changed -= OnSettingsChanged;
    }

    private sealed class CveAccumulator(string cveId)
    {
        public string CveId { get; } = cveId;
        public HashSet<int> DeviceIds { get; } = new();
        public AdvisorySeverityLevel Severity { get; set; }
        public double? CvssScore { get; set; }
        public bool IsKev { get; set; }
        public DateTimeOffset? LatestFirstDetectedAt { get; set; }
    }
}
