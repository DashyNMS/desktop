using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Device Details -> Vulnerabilities section (#748). Shares the same opt-in
/// <see cref="IAdvisoryService"/> snapshot as the fleet view and surfaces
/// per-device firmware assessment status, findings, uncertainty, stale data,
/// source links, and safe CSV export.
/// </summary>
public sealed class DeviceVulnerabilitiesViewModel : ObservableObject, IDisposable
{
    private static readonly string[] CsvHeaders =
    {
        "Device",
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

    private readonly int _deviceId;
    private readonly Func<Device?> _getDevice;
    private readonly IAdvisoryService _advisories;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly IUiDispatcher _dispatcher;

    private VulnerabilityFindingItemViewModel? _selectedFinding;
    private DeviceAdvisoryResult? _result;
    private bool _wasDeclined;
    private string? _pendingCveSelection;
    private bool _disposed;

    public DeviceVulnerabilitiesViewModel(
        int deviceId,
        Func<Device?> getDevice,
        IAdvisoryService advisories,
        ISettingsStore settings,
        IWindowService windows)
    {
        _deviceId = deviceId;
        _getDevice = getDevice;
        _advisories = advisories;
        _settings = settings;
        _windows = windows;
        _dispatcher = UiThread.Dispatcher;

        Findings = new BatchObservableCollection<VulnerabilityFindingItemViewModel>();

        EnableCommand = new AsyncRelayCommand(EnableAsync, () => !_advisories.IsRefreshing);
        DeclineCommand = new RelayCommand(() => WasDeclined = true);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => IsEnabled && !IsRefreshing);
        DisableCommand = new RelayCommand(Disable, () => IsEnabled);
        OpenSourceLinkCommand = new RelayCommand(OpenSourceLink);

        CsvExport = new CsvExport(
            () => $"{DeviceName}-vulnerabilities",
            CsvHeaders,
            () => Findings.Select(f => CsvExport.Row(
                f.DeviceName,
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
        Rebuild();
    }

    public BatchObservableCollection<VulnerabilityFindingItemViewModel> Findings { get; }

    public CsvExport CsvExport { get; }

    public AsyncRelayCommand EnableCommand { get; }

    public RelayCommand DeclineCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand DisableCommand { get; }

    public RelayCommand OpenSourceLinkCommand { get; }

    public string ConsentDisclosureText => AdvisoryRefreshService.ConsentDisclosure;

    public string PublicIpDisclosureText => AdvisoryPresentation.PublicIpDisclosure;

    public string ScopeDisclosureText => AdvisoryPresentation.ScopeDisclosure;

    public string NvdNoticeText => AdvisoryRefreshService.NvdNotice;

    public string KevNoticeText => AdvisoryRefreshService.KevNotice;

    public string KevDisclaimerText => AdvisoryPresentation.KevDisclaimer;

    public bool IsEnabled => _advisories.IsEnabled;

    public bool IsRefreshing => _advisories.IsRefreshing;

    public string? ProgressText => _advisories.ProgressText;

    public string? ErrorMessage => _advisories.ErrorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool WasDeclined
    {
        get => _wasDeclined;
        private set => SetProperty(ref _wasDeclined, value);
    }

    public bool ShowConsentCard => !IsEnabled;

    public bool ShowEnabledContent => IsEnabled;

    public string DeviceName
    {
        get
        {
            var device = _getDevice();
            return _settings.Current.DeviceNameStyle.Resolve(device, device?.Hostname) ?? $"Device {_deviceId}";
        }
    }

    public string InstalledFirmware
    {
        get
        {
            var version = _getDevice()?.Version?.Trim();
            return string.IsNullOrWhiteSpace(version) ? "Not reported" : version;
        }
    }

    public string OsDisplay => AdvisoryPresentation.FormatOs(_getDevice()?.Os);

    public string Manufacturer => AdvisoryPresentation.ResolveManufacturer(_getDevice());

    public string HardwareDisplay
    {
        get
        {
            var hw = _getDevice()?.Hardware?.Trim();
            return string.IsNullOrWhiteSpace(hw) ? "Not reported" : hw;
        }
    }

    public DeviceAdvisoryStatus Status => _result?.Status ?? DeviceAdvisoryStatus.DataUnavailable;

    public bool IsStale => _result is { SourceRetrievedAt: not null, IsCurrent: false };

    public string StatusLabel => _result is { } res
        ? AdvisoryPresentation.StatusLabel(res.Status, res.IsCurrent)
        : IsRefreshing ? "Checking…" : "Data unavailable";

    public string LastUpdatedText => AdvisoryPresentation.FormatTimestamp(_result?.SourceRetrievedAt);

    public string LastUpdatedTooltip => AdvisoryPresentation.FormatExactTimestamp(_result?.SourceRetrievedAt);

    public int PotentialMatchCount => Findings.Count(f => !f.IsUncertain);

    public int UncertainCount => Findings.Count(f => f.IsUncertain);

    public int KevCount => Findings.Count(f => f.IsKev);

    public bool HasFindings => Findings.Count > 0;

    public bool ShowBadge => IsEnabled && PotentialMatchCount > 0;

    public bool ShowNoFindingsState => IsEnabled && !HasFindings;

    public string EmptyStateTitle => Status switch
    {
        DeviceAdvisoryStatus.NoKnownMatches => "No known CVE matches",
        DeviceAdvisoryStatus.UnsupportedProduct => "Product family not yet supported",
        DeviceAdvisoryStatus.MissingVersion => "Firmware version not reported",
        DeviceAdvisoryStatus.Unresolved => "Could not resolve firmware mapping",
        DeviceAdvisoryStatus.DataUnavailable => IsRefreshing ? "Checking NVD and CISA KEV…" : "Advisory data unavailable",
        _ => "No findings",
    };

    public string EmptyStateDescription => Status switch
    {
        DeviceAdvisoryStatus.NoKnownMatches =>
            $"No known NVD advisories matched {OsDisplay} {InstalledFirmware} as of {LastUpdatedText}.",
        DeviceAdvisoryStatus.UnsupportedProduct =>
            $"{OsDisplay} ({Manufacturer}) is not in the currently verified NVD firmware mapping table.",
        DeviceAdvisoryStatus.MissingVersion =>
            "LibreNMS did not report a firmware version for this device, so CVE matching cannot run.",
        DeviceAdvisoryStatus.Unresolved =>
            "The device's OS, hardware, or version string could not be mapped unambiguously to an NVD CPE entry.",
        DeviceAdvisoryStatus.DataUnavailable =>
            IsRefreshing
                ? "Fetching advisory data for this device's firmware."
                : "NVD advisory data has not been retrieved yet or the last refresh did not complete. Use Refresh to retry.",
        _ => string.Empty,
    };

    /// <summary>Why this result can be incomplete or wrong, which matters as much when nothing matched (#823).</summary>
    public IReadOnlyList<VulnerabilityCaveatItem> Caveats { get; private set; } = [];

    public bool HasCaveats => Caveats.Count > 0;

    public bool HasSelection => SelectedFinding is not null;

    private bool _suppressSelectionClear;

    public VulnerabilityFindingItemViewModel? SelectedFinding
    {
        get => _selectedFinding;
        set
        {
            if (SetProperty(ref _selectedFinding, value))
            {
                if (!_suppressSelectionClear)
                {
                    _pendingCveSelection = null;
                }

                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public void SelectCve(string? cveId)
    {
        _pendingCveSelection = cveId;
        if (!string.IsNullOrWhiteSpace(cveId))
        {
            var match = Findings.FirstOrDefault(f => string.Equals(f.CveId, cveId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                SelectedFinding = match;
                _pendingCveSelection = null;
            }
        }
    }

    public void RefreshDeviceContext() => Rebuild();

    private async Task EnableAsync()
    {
        WasDeclined = false;
        await _advisories.EnableAsync().ConfigureAwait(true);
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

    private void OnAdvisoriesChanged(object? sender, EventArgs e)
    {
        if (_dispatcher.CheckAccess())
        {
            Rebuild();
        }
        else
        {
            _dispatcher.Post(Rebuild);
        }
    }

    private void Rebuild()
    {
        if (_disposed)
        {
            return;
        }

        _result = _advisories.GetDeviceResult(_deviceId);
        Caveats = VulnerabilityCaveatItem.From(_result?.Caveats ?? []);
        var device = _getDevice();
        var previousCve = _pendingCveSelection ?? SelectedFinding?.CveId;

        var items = new List<VulnerabilityFindingItemViewModel>();
        if (_result is { } res && !res.Advisories.IsDefaultOrEmpty)
        {
            var name = DeviceName;
            var ip = device?.Ip ?? string.Empty;
            var mfg = Manufacturer;
            var osRaw = device?.Os?.Trim() ?? string.Empty;
            var osDisplay = OsDisplay;
            var hw = HardwareDisplay;
            var fw = InstalledFirmware;
            var loc = string.IsNullOrWhiteSpace(device?.Location) ? "No location" : device!.Location!.Trim();

            foreach (var advisory in res.Advisories)
            {
                items.Add(new VulnerabilityFindingItemViewModel(
                    _deviceId,
                    name,
                    ip,
                    mfg,
                    osRaw,
                    osDisplay,
                    hw,
                    fw,
                    loc,
                    res,
                    advisory));
            }
        }

        items.Sort((a, b) =>
        {
            var kev = b.IsKev.CompareTo(a.IsKev);
            if (kev != 0) return kev;
            var sev = ((int)b.Severity).CompareTo((int)a.Severity);
            if (sev != 0) return sev;
            var score = (b.CvssScore ?? -1).CompareTo(a.CvssScore ?? -1);
            if (score != 0) return score;
            return StringComparer.Ordinal.Compare(a.CveId, b.CveId);
        });

        Findings.ReplaceAll(items);

        _suppressSelectionClear = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(previousCve))
            {
                var match = Findings.FirstOrDefault(f => string.Equals(f.CveId, previousCve, StringComparison.OrdinalIgnoreCase));
                SelectedFinding = match ?? Findings.FirstOrDefault();
                if (match is not null)
                {
                    _pendingCveSelection = null;
                }
            }
            else
            {
                SelectedFinding = Findings.FirstOrDefault();
            }
        }
        finally
        {
            _suppressSelectionClear = false;
        }

        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowConsentCard));
        OnPropertyChanged(nameof(ShowEnabledContent));
        OnPropertyChanged(nameof(DeviceName));
        OnPropertyChanged(nameof(InstalledFirmware));
        OnPropertyChanged(nameof(OsDisplay));
        OnPropertyChanged(nameof(Manufacturer));
        OnPropertyChanged(nameof(HardwareDisplay));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(Caveats));
        OnPropertyChanged(nameof(HasCaveats));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(LastUpdatedTooltip));
        OnPropertyChanged(nameof(PotentialMatchCount));
        OnPropertyChanged(nameof(UncertainCount));
        OnPropertyChanged(nameof(KevCount));
        OnPropertyChanged(nameof(HasFindings));
        OnPropertyChanged(nameof(ShowBadge));
        OnPropertyChanged(nameof(ShowNoFindingsState));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateDescription));
        EnableCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
        DisableCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.Changed -= OnAdvisoriesChanged;
    }
}
