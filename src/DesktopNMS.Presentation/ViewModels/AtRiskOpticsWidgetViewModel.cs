using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The "At-risk optics" dashboard widget (#755): the fleet's optical power
/// readings closest to trouble - critical, then warning, then least margin
/// to a limit - from the sensor poll the Dashboard already makes (see
/// <see cref="OpticalFleet"/>), so it adds no requests. Readings with no
/// value are counted, not listed. After a failed refresh the last readings
/// stay with when they were taken; an account that can't read sensors is
/// told so rather than shown a healthy-looking empty list. A Spotlight
/// keeps it to the devices it covers.
/// </summary>
public sealed class AtRiskOpticsWidgetViewModel : DashboardWidgetViewModel
{
    /// <summary>The widget's <see cref="DashboardWidget.WidgetType"/>.</summary>
    public const string Kind = "AtRiskOptics";

    /// <summary>How many healthy readings closest to a limit follow the at-risk ones, so the list is never just "all clear".</summary>
    private const int NearestHealthy = 5;

    private readonly Action<int, int?> _openTransceiver;
    private SensorPollResult? _poll;
    private AppSettings _settings = new();
    private Func<int, string> _deviceNameFor = id => $"device {id}";
    private OpticalFleetSummary _summary = OpticalFleetSummary.None;
    private bool _hasLoaded;
    private bool _scopeUnknown;
    private int _version;
    private bool _hasCounted;

    /// <param name="openTransceiver">Opens a device on its Transceivers section, with the module at that ENTITY-MIB index picked when known.</param>
    public AtRiskOpticsWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, Action<int, int?> openTransceiver, WidgetSpotlightServices? spotlight = null)
        : base(layout, model)
    {
        _openTransceiver = openTransceiver;
        Readings = new BatchObservableCollection<AtRiskOpticItemViewModel>();
        OpenCommand = new RelayCommand(parameter =>
        {
            if (parameter is AtRiskOpticItemViewModel item)
            {
                _openTransceiver(item.DeviceId, item.EntityPhysicalIndex);
            }
        });
        EnableSpotlight(model, spotlight, () =>
        {
            _hasCounted = false;
            _ = ApplyAsync();
        });
    }

    public BatchObservableCollection<AtRiskOpticItemViewModel> Readings { get; }

    public RelayCommand OpenCommand { get; }

    public bool HasReadings => Readings.Count > 0;

    /// <summary>Only before the first poll - later ones update in place.</summary>
    public bool ShowLoading => !_hasLoaded;

    /// <summary>No optical readings in scope at all - not readings that only lack values, which the summary counts.</summary>
    public bool ShowEmptyMessage => _hasLoaded && !HasOptics && !_summary.IsPermissionDenied && !_summary.IsStale && !_scopeUnknown;

    /// <summary>Any optical reading in scope, with a value or not.</summary>
    public bool HasOptics => _summary.Readings.Count > 0;

    /// <summary>Every reading in scope lacks a value, so nothing can be listed.</summary>
    public bool ShowNoValues => _hasLoaded && HasOptics && !HasReadings;

    public int CriticalCount => _summary.Critical;

    public int WarningCount => _summary.Warning;

    public bool HasCritical => CriticalCount > 0;

    public bool HasWarning => WarningCount > 0;

    /// <summary>"655 readings on 153 devices · 75 with no data".</summary>
    public string SummaryText
    {
        get
        {
            var total = _summary.Readings.Count;
            var text = $"{Plural(total, "reading", "readings")} on {Plural(_summary.Devices, "device", "devices")}";
            return _summary.NoData > 0 ? $"{text} · {_summary.NoData.ToString(CultureInfo.CurrentCulture)} with no data" : text;
        }
    }

    /// <summary>"All optics are within their limits" when nothing is critical or warning.</summary>
    public bool IsAllClear => _hasLoaded && HasReadings && CriticalCount == 0 && WarningCount == 0 && !_scopeUnknown;

    /// <summary>Why the list is old or missing: a failed refresh, or an account that can't read sensors.</summary>
    public string? NoticeText => _summary.IsPermissionDenied
        ? "This account can't read sensors, so optical readings can't be shown."
        : _summary.IsStale
            ? "Couldn't refresh. Showing readings from " + (_summary.ObservedAt is { } at ? at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) : "the last refresh") + "."
            : null;

    public bool HasNotice => NoticeText is not null;

    /// <summary>Signed out or connected elsewhere: nothing from the last session stays on screen.</summary>
    public void Reset()
    {
        _version++;
        _poll = null;
        _summary = OpticalFleetSummary.None;
        AnimatesValues = _hasCounted = false;
        _hasLoaded = false;
        _scopeUnknown = false;
        Readings.Clear();
        RaiseStateChanged();
    }

    /// <summary>
    /// The Dashboard's sensor poll, successful or not. A failed one carries
    /// the readings from before it (<see cref="SensorMonitor"/> keeps them),
    /// which the summary marks stale.
    /// </summary>
    public void ApplyPoll(SensorPollResult poll, AppSettings settings, Func<int, string> deviceNameFor)
    {
        _poll = poll;
        _settings = settings;
        _deviceNameFor = deviceNameFor;
        _ = ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        if (_poll is not { } poll)
        {
            return;
        }

        var version = ++_version;
        var scope = Spotlight is { } spotlight ? await spotlight.TryResolveAsync().ConfigureAwait(true) : Core.Spotlights.SpotlightScope.WholeNetwork;

        // A newer poll or Spotlight wins.
        if (version != _version)
        {
            return;
        }

        _scopeUnknown = scope is null;
        if (scope is null)
        {
            _hasLoaded = true;
            RaiseStateChanged();
            return;
        }

        var scoped = new SensorPollResult
        {
            Succeeded = poll.Succeeded,
            Sensors = poll.Sensors.Where(s => scope.Includes(s.DeviceId)).ToList(),
            CompletedAt = poll.CompletedAt,
            ObservedAt = poll.ObservedAt ?? poll.CompletedAt,
            IsPermissionDenied = poll.IsPermissionDenied,
        };
        _summary = OpticalFleet.Summarise(scoped, _settings);
        AnimatesValues = _hasCounted;
        _hasCounted = true;

        var atRisk = _summary.Readings.Where(r => r.Severity is AlertSeverity.Critical or AlertSeverity.Warning).ToList();
        var nearest = _summary.Readings.Where(r => r.Severity == AlertSeverity.Ok).Take(NearestHealthy);
        var rows = atRisk.Concat(nearest).Select(r => new AtRiskOpticItemViewModel(r, _deviceNameFor(r.Sensor.DeviceId))).ToList();

        using (Readings.BeginBatch())
        {
            Readings.Clear();
            foreach (var row in rows)
            {
                Readings.Add(row);
            }
        }

        _hasLoaded = true;
        RaiseStateChanged();
    }

    private static string Plural(int n, string one, string many) => n.ToString(CultureInfo.CurrentCulture) + " " + (n == 1 ? one : many);

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(HasReadings));
        OnPropertyChanged(nameof(HasOptics));
        OnPropertyChanged(nameof(ShowNoValues));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(HasCritical));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(IsAllClear));
        OnPropertyChanged(nameof(NoticeText));
        OnPropertyChanged(nameof(HasNotice));
    }
}

/// <summary>One reading on the At-risk optics widget.</summary>
public sealed class AtRiskOpticItemViewModel
{
    public AtRiskOpticItemViewModel(OpticalReading reading, string deviceName)
    {
        Reading = reading;
        DeviceName = deviceName;
    }

    public OpticalReading Reading { get; }

    public int DeviceId => Reading.Sensor.DeviceId;

    /// <summary>The module to pick on the device's Transceivers section; null for a reading LibreNMS didn't file under one.</summary>
    public int? EntityPhysicalIndex => Reading.Sensor.IsTransceiverReading ? Reading.Sensor.EntityPhysicalIndex : null;

    public string DeviceName { get; }

    public string Description => string.IsNullOrWhiteSpace(Reading.Sensor.Description) ? "Optical power" : Reading.Sensor.Description.Trim();

    public AlertSeverity Severity => Reading.Severity;

    /// <summary>Signed, as LibreNMS reports it: "-11.4 dBm".</summary>
    public string ValueText => Reading.Sensor.Current is { } value ? value.ToString("0.0#", CultureInfo.CurrentCulture) + " dBm" : "–";

    /// <summary>"2.2 dB to limit", "0.7 dB past limit".</summary>
    public string MarginText => Reading.Headroom switch
    {
        null => string.Empty,
        >= 0 and var h => h.ToString("0.0", CultureInfo.CurrentCulture) + " dB to limit",
        var h => (-h.Value).ToString("0.0", CultureInfo.CurrentCulture) + " dB past limit",
    };

    /// <summary>Which limits the margin is measured against - LibreNMS's own for the sensor, or only the app's thresholds.</summary>
    public string MarginTooltip => Reading.UsesSensorLimits
        ? "Measured against the sensor's own limits in LibreNMS"
        : "This sensor has no limits of its own, so it's measured against your thresholds in Settings";

    public string AccessibleName => $"{DeviceName}, {Description}: {ValueText}, {Severity.ToDisplayString()}"
        + (MarginText.Length > 0 ? ", " + MarginText : string.Empty)
        + (Reading.UsesSensorLimits ? string.Empty : ", judged by app thresholds");
}
