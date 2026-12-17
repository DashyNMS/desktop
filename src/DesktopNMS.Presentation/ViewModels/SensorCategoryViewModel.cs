using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One category's worth of sensor readings on the Health tab (dBm, signal,
/// temperature, fan speed, ...): its own list, filters, counts and selection.
/// The parent <see cref="HealthViewModel"/> owns the single shared fetch and
/// hands each category its slice of the results, so adding a category never
/// costs another API call.
/// </summary>
public sealed class SensorCategoryViewModel : ObservableObject
{
    private readonly IWindowService _windows;
    private readonly Func<AppSettings, Sensor, IThresholdEvaluator> _thresholdsSelector;
    private readonly string _unitSuffix;
    private readonly Dictionary<int, SensorItemViewModel> _index = new();

    private SensorItemViewModel? _selectedSensor;
    private string _searchText = string.Empty;

    // Alerting-first default (#672): open on critical and warning sensors so
    // faults are immediately visible above the fold; All is one click away.
    private bool _showCritical = true;
    private bool _showWarning = true;
    private bool _showOk;
    private bool _showUnknown;
    private bool _isSwitching;
    private int _appThresholdsOnly;

    /// <param name="showsHeadroom">Optical power: rank by margin to a limit and say how many readings only the app's thresholds judge (#755).</param>
    public SensorCategoryViewModel(
        IWindowService windows,
        Func<AppSettings, Sensor, IThresholdEvaluator> thresholdsSelector,
        string unitSuffix,
        string noneFoundMessage,
        bool showsHeadroom = false)
    {
        ShowsHeadroom = showsHeadroom;
        _windows = windows;
        _thresholdsSelector = thresholdsSelector;
        _unitSuffix = unitSuffix;
        NoneFoundMessage = noneFoundMessage;

        Sensors = new BatchObservableCollection<SensorItemViewModel>();
        SensorsView = new FilteredView(Sensors);
        SensorsView.Filter = FilterSensor;

        OpenDeviceCommand = new RelayCommand(OpenSelectedDevice, () => SelectedSensor?.DeviceUrl is not null);
        OpenTransceiverCommand = new RelayCommand(OpenSelectedTransceiver, () => SelectedSensor?.Model.IsTransceiverReading == true);
        ClearFiltersCommand = new RelayCommand(ClearFilters, () => CanClearFilters);
        ShowAllCommand = new RelayCommand(ShowAll);
        ResetAndShowAllCommand = new RelayCommand(ResetAndShowAll);

        LoadState.PropertyChanged += (_, _) => RaiseSurfaceVisibilityChanged();
    }

    /// <summary>The category shows each reading's margin to its nearest limit - optical power only.</summary>
    public bool ShowsHeadroom { get; }

    /// <summary>
    /// Partial coverage, said plainly: "32 readings have no limits of their own,
    /// so the app's thresholds judge them". Empty when every reading has its own.
    /// </summary>
    public string CoverageText => !ShowsHeadroom || _appThresholdsOnly == 0 ? string.Empty
        : _appThresholdsOnly == 1 ? "1 reading has no limits of its own, so the app's thresholds judge it"
        : $"{_appThresholdsOnly} readings have no limits of their own, so the app's thresholds judge them";

    public bool HasCoverageText => CoverageText.Length > 0;

    /// <summary>Opens the reading's device on its Transceivers section, with the module picked.</summary>
    public RelayCommand OpenTransceiverCommand { get; }

    /// <summary>Shown in the status bar when this category has no sensors at all.</summary>
    public string NoneFoundMessage { get; }

    public BatchObservableCollection<SensorItemViewModel> Sensors { get; }

    public FilteredView SensorsView { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>One-click action to show sensors of every status (All chip and alerting-empty CTA).</summary>
    public RelayCommand ShowAllCommand { get; }

    /// <summary>Clears any search text and shows sensors of every status (used by the no-matches recovery CTA).</summary>
    public RelayCommand ResetAndShowAllCommand { get; }

    // -------------------------------------------------------------- filtering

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

    public bool ShowOk
    {
        get => _showOk;
        set { if (SetProperty(ref _showOk, value)) OnFilterChanged(); }
    }

    /// <summary>Readings at or beyond a configured sentinel - typically an unplugged/faulty reading.</summary>
    public bool ShowUnknown
    {
        get => _showUnknown;
        set { if (SetProperty(ref _showUnknown, value)) OnFilterChanged(); }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) OnFilterChanged(); }
    }

    /// <summary>True when every severity status is included (the "All" chip).</summary>
    public bool IsAllSelected => _showCritical && _showWarning && _showOk && _showUnknown;

    /// <summary>True when showing the default alerting-only filter (Critical + Warning, no search text).</summary>
    public bool IsAlertingOnlyFilter => _showCritical && _showWarning && !_showOk && !_showUnknown && string.IsNullOrWhiteSpace(_searchText);

    /// <summary>True when search text or non-default status chips are active and can be reset to Critical + Warning.</summary>
    public bool CanClearFilters => !IsAlertingOnlyFilter;

    /// <summary>How many sensors in this category are currently hidden by the active filter.</summary>
    public int HiddenCount => Math.Max(0, TotalCount - VisibleCount);

    /// <summary>True when the default Critical + Warning filter is showing rows while healthy/no-data sensors are hidden.</summary>
    public bool ShowAlertingFilterBanner => ShowGrid && IsAlertingOnlyFilter && HiddenCount > 0;

    /// <summary>Quiet footer summary explaining the default alerting-first filter and how many sensors are hidden.</summary>
    public string AlertingFilterBannerText => HiddenCount == 1
        ? "Showing critical and warning sensors · 1 other sensor hidden"
        : $"Showing critical and warning sensors · {HiddenCount} other sensors hidden";

    /// <summary>True during a category tab switch so stale rows from the previous tab are cleared and replaced by the table skeleton (#672).</summary>
    public bool IsSwitching
    {
        get => _isSwitching;
        private set
        {
            if (SetProperty(ref _isSwitching, value))
            {
                RaiseSurfaceVisibilityChanged();
            }
        }
    }

    /// <summary>True while initial sensor data is loading or while switching category tabs.</summary>
    public bool ShowSkeleton => _isSwitching || LoadState.IsLoading;

    /// <summary>True when the sensor table itself should be rendered.</summary>
    public bool ShowGrid => !_isSwitching && LoadState.HasVisibleItems;

    /// <summary>True when the server returned no sensors in this category.</summary>
    public bool ShowEmpty => !_isSwitching && LoadState.IsEmpty;

    /// <summary>True when sensors exist, the default alerting-only filter is active, and none are critical or warning.</summary>
    public bool ShowAlertingEmpty => !_isSwitching && LoadState.IsNoMatches && IsAlertingOnlyFilter;

    /// <summary>True when a search term or custom filter hides every sensor in this category.</summary>
    public bool ShowFilterNoMatches => !_isSwitching && LoadState.IsNoMatches && !IsAlertingOnlyFilter;

    /// <summary>Explains how many non-alerting sensors exist when the default Critical + Warning filter is empty.</summary>
    public string AlertingEmptyHint => TotalCount == 1
        ? "1 sensor in this category is OK or has no data."
        : $"All {TotalCount} sensors in this category are OK or have no data.";

    /// <summary>Marks the start of a tab transition so the view clears rows and shows the skeleton immediately.</summary>
    public void BeginSwitch() => IsSwitching = true;

    /// <summary>Ends a tab transition once the new category's frame is ready to render.</summary>
    public void EndSwitch() => IsSwitching = false;

    // ------------------------------------------------------------------ state

    public SensorItemViewModel? SelectedSensor
    {
        get => _selectedSensor;
        set
        {
            if (SetProperty(ref _selectedSensor, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OpenDeviceCommand.RaiseCanExecuteChanged();
                OpenTransceiverCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelection => SelectedSensor is not null;

    public int CriticalCount => Sensors.Count(s => s.Severity == AlertSeverity.Critical);

    public int WarningCount => Sensors.Count(s => s.Severity == AlertSeverity.Warning);

    public int OkCount => Sensors.Count(s => s.Severity == AlertSeverity.Ok);

    /// <summary>Readings at or beyond a configured sentinel - "no data" rather than a real value.</summary>
    public int UnknownCount => Sensors.Count(s => s.Severity == AlertSeverity.Unknown);

    public int TotalCount => Sensors.Count;

    public int VisibleCount => SensorsView.Count;

    /// <summary>Drives the loading/empty/no-matches split on the grid (issue #16) - replaces the old TotalCount==0/HasSensorsButNoneVisible pair with the same shared shape every other rolled-out section uses, adding the loading state neither of those covered.</summary>
    public ListLoadState LoadState { get; } = new();

    // --------------------------------------------------------------- updates

    /// <summary>Replaces this category's sensor list with a fresh fetch, sorted alerting-first (Critical, Warning, OK, No data).</summary>
    public void Apply(IReadOnlyList<Sensor> sensors, Func<int, string> deviceNameFor, LibreNmsConnection? connection, AppSettings settings)
    {
        var prepared = sensors
            .Select(s =>
            {
                var deviceName = deviceNameFor(s.DeviceId);
                var thresholds = _thresholdsSelector(settings, s);
                var severity = s.StateDefinition?.Severity ?? thresholds.Evaluate(s.Current);
                return (Sensor: s, DeviceName: deviceName, Thresholds: thresholds, Rank: SeverityRankOf(severity));
            })
            .OrderBy(x => x.Rank)
            .ThenBy(x => HeadroomOf(x.Sensor, settings))
            .ThenBy(x => x.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Sensor.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var incoming = prepared.Select(x => x.Sensor.SensorId).ToHashSet();
        // Readings with no limits of their own - not ones whose limits Settings overrides.
        _appThresholdsOnly = ShowsHeadroom
            ? sensors.Count(s => s.LimitLow is null && s.LimitLowWarn is null && s.LimitHighWarn is null && s.LimitHigh is null)
            : 0;

        // A first fill (sign-in, or this list opened for the first time)
        // lands as one Reset rather than a notification per row (#70);
        // after that it's synced in place, keeping selection and scroll.
        using (Sensors.Count == 0 ? Sensors.BeginBatch() : null)
        {
            for (var i = Sensors.Count - 1; i >= 0; i--)
            {
                if (!incoming.Contains(Sensors[i].SensorId))
                {
                    _index.Remove(Sensors[i].SensorId);
                    Sensors.RemoveAt(i);
                }
            }

            for (var target = 0; target < prepared.Count; target++)
            {
                var (sensor, deviceName, thresholds, _) = prepared[target];

                if (_index.TryGetValue(sensor.SensorId, out var existing))
                {
                    existing.Update(sensor, deviceName, connection, thresholds, settings);

                    var currentIndex = Sensors.IndexOf(existing, target);
                    if (currentIndex >= 0 && currentIndex != target && target < Sensors.Count)
                    {
                        Sensors.Move(currentIndex, target);
                    }
                }
                else
                {
                    var item = new SensorItemViewModel(sensor, deviceName, connection, thresholds, _unitSuffix, settings);
                    _index[sensor.SensorId] = item;
                    Sensors.Insert(Math.Min(target, Sensors.Count), item);
                }
            }
        }

        RaiseCountsChanged();

        if (SelectedSensor is not null && !_index.ContainsKey(SelectedSensor.SensorId))
        {
            SelectedSensor = null;
        }
    }

    /// <summary>Re-evaluates every row's severity and healthy range, e.g. after the thresholds changed in Settings.</summary>
    public void ApplyThresholds(AppSettings settings)
    {
        foreach (var sensor in Sensors)
        {
            sensor.ApplyThresholds(_thresholdsSelector(settings, sensor.Model), settings);
        }

        // Re-order alerting-first if any sensor changed severity under the new thresholds.
        var desired = Sensors
            .OrderBy(s => s.SeverityRank)
            .ThenBy(s => s.HeadroomSortKey)
            .ThenBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (var target = 0; target < desired.Count; target++)
        {
            var currentIndex = Sensors.IndexOf(desired[target], target);
            if (currentIndex >= 0 && currentIndex != target && target < Sensors.Count)
            {
                Sensors.Move(currentIndex, target);
            }
        }

        RaiseCountsChanged();
    }

    // --------------------------------------------------------------- commands

    private void OpenSelectedDevice()
    {
        if (SelectedSensor?.DeviceUrl is { } url)
        {
            _windows.OpenUrl(url);
        }
    }

    private void OpenSelectedTransceiver()
    {
        if (SelectedSensor?.Model is { } sensor)
        {
            _windows.ShowDeviceTransceiver(sensor.DeviceId, sensor.EntityPhysicalIndex);
        }
    }

    private void ShowAll()
    {
        _showCritical = true;
        _showWarning = true;
        _showOk = true;
        _showUnknown = true;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        OnPropertyChanged(nameof(ShowUnknown));
        OnFilterChanged();
    }

    private void ResetAndShowAll()
    {
        _showCritical = true;
        _showWarning = true;
        _showOk = true;
        _showUnknown = true;
        _searchText = string.Empty;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(SearchText));
        OnFilterChanged();
    }

    private void ClearFilters()
    {
        _showCritical = true;
        _showWarning = true;
        _showOk = false;
        _showUnknown = false;
        _searchText = string.Empty;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(SearchText));
        OnFilterChanged();
    }

    /// <summary>Shift-click on a status badge: show only that status, hiding the rest.</summary>
    public void IsolateSeverity(AlertSeverity severity)
    {
        _showCritical = severity == AlertSeverity.Critical;
        _showWarning = severity == AlertSeverity.Warning;
        _showOk = severity == AlertSeverity.Ok;
        _showUnknown = severity == AlertSeverity.Unknown;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        OnPropertyChanged(nameof(ShowUnknown));
        OnFilterChanged();
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Within a status, optical power readings closest to a limit come first
    /// (#755); every other class has no margin, so keeps its device order.
    /// </summary>
    private static double HeadroomOf(Sensor sensor, AppSettings settings) =>
        sensor.IsDbm && sensor.StateDefinition is null ? Core.Devices.OpticalFleet.Evaluate(sensor, settings).Headroom ?? double.MaxValue : double.MaxValue;

    private static int SeverityRankOf(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => 0,
        AlertSeverity.Warning => 1,
        AlertSeverity.Ok => 2,
        _ => 3,
    };

    private bool FilterSensor(object item)
    {
        if (item is not SensorItemViewModel sensor)
        {
            return false;
        }

        var severityAllowed = sensor.Severity switch
        {
            AlertSeverity.Critical => ShowCritical,
            AlertSeverity.Warning => ShowWarning,
            AlertSeverity.Ok => ShowOk,
            _ => ShowUnknown,
        };

        if (!severityAllowed)
        {
            return false;
        }

        var term = SearchText;
        return string.IsNullOrWhiteSpace(term) || sensor.Matches(term.Trim());
    }

    private void OnFilterChanged()
    {
        SensorsView.Refresh();
        OnPropertyChanged(nameof(IsAllSelected));
        OnPropertyChanged(nameof(IsAlertingOnlyFilter));
        OnPropertyChanged(nameof(CanClearFilters));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(AlertingFilterBannerText));
        ClearFiltersCommand.RaiseCanExecuteChanged();
        LoadState.UpdateVisibleCount(VisibleCount);
        RaiseSurfaceVisibilityChanged();
    }

    private void RaiseCountsChanged()
    {
        // A threshold change can move rows in or out of the current filter
        // without the ObservableCollection itself changing; refresh before
        // publishing VisibleCount and LoadState so they never lag behind.
        SensorsView.Refresh();

        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(OkCount));
        OnPropertyChanged(nameof(UnknownCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(AlertingEmptyHint));
        OnPropertyChanged(nameof(AlertingFilterBannerText));
        OnPropertyChanged(nameof(CoverageText));
        OnPropertyChanged(nameof(HasCoverageText));
        LoadState.CompleteLoad(TotalCount, VisibleCount);
        RaiseSurfaceVisibilityChanged();
    }

    private void RaiseSurfaceVisibilityChanged()
    {
        OnPropertyChanged(nameof(ShowSkeleton));
        OnPropertyChanged(nameof(ShowGrid));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowAlertingEmpty));
        OnPropertyChanged(nameof(ShowFilterNoMatches));
        OnPropertyChanged(nameof(ShowAlertingFilterBanner));
    }
}
