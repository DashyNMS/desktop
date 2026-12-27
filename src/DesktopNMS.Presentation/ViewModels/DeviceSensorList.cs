using System.Collections.ObjectModel;
using System.Globalization;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>How Device Details' Sensors table groups its rows (#688).</summary>
public enum SensorGroupingMode
{
    /// <summary>One list, whatever needs attention first.</summary>
    None,

    /// <summary>By what is measured: Temperature, State, Fan speed.</summary>
    Measurement,

    /// <summary>By the part of the device the sensor is on: Slot 10, PSU 1.</summary>
    Component,
}

/// <summary>A choice in the Sensors table's Group by.</summary>
public sealed record SensorGroupingOption(SensorGroupingMode Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A group's heading in the Sensors table. The object stays the same from one
/// poll to the next and only its summary changes, so a reading that turns
/// Critical updates the heading without the table regrouping around it.
/// </summary>
public sealed class DeviceSensorGroup(string name) : ObservableObject
{
    private string _summaryText = string.Empty;

    public string Name { get; } = name;

    /// <summary>The group's place among the groups, for the table's own sorting to keep.</summary>
    public int Order { get; internal set; }

    /// <summary>"4 sensors · worst: Critical", counted from the rows showing.</summary>
    public string SummaryText
    {
        get => _summaryText;
        private set
        {
            if (SetProperty(ref _summaryText, value))
            {
                OnPropertyChanged(nameof(ToggleAccessibleName));
            }
        }
    }

    /// <summary>The fold button is only an arrow, so a screen reader needs to hear which group it folds.</summary>
    public string ToggleAccessibleName => $"Show or hide {Name}, {SummaryText}";

    internal void Summarise(IReadOnlyCollection<SensorItemViewModel> rows)
    {
        var worst = rows.MinBy(r => r.Status)!;
        SummaryText = $"{rows.Count} {(rows.Count == 1 ? "sensor" : "sensors")} · worst: {worst.SeverityText}";
    }

    public override string ToString() => $"{Name} · {SummaryText}";
}

/// <summary>One status chip above the Sensors table: how many sensors have the status, and whether only those show.</summary>
public sealed class SensorStatusFilter(SensorStatus status, string label, string toolTip) : ObservableObject
{
    private int _count;
    private bool _isActive;

    public SensorStatus Status { get; } = status;

    public string Label { get; } = label;

    public string ToolTip { get; } = toolTip;

    public int Count
    {
        get => _count;
        internal set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
                OnPropertyChanged(nameof(IsOffered));
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        internal set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(IsOffered));
            }
        }
    }

    /// <summary>Few devices have a state LibreNMS can't name, so that chip waits until one does.</summary>
    public bool IsOffered => Status != SensorStatus.UnknownState || Count > 0 || IsActive;

    public string AccessibleName => $"{Label}, {Count} {(Count == 1 ? "sensor" : "sensors")}";
}

/// <summary>
/// The table in Device Details' Sensors section (#688): which sensors show,
/// in what order and groups, and what each is called. Kept apart from
/// <see cref="DeviceDetailViewModel"/>, which owns the sensors themselves and
/// calls <see cref="Refresh"/> after each poll.
/// </summary>
public sealed class DeviceSensorList : ObservableObject
{
    /// <summary>"Fiber Link 3/2" before "Fiber Link 3/10".</summary>
    private static readonly StringComparer NaturalOrder =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly ObservableCollection<SensorItemViewModel> _sensors;
    private readonly ISettingsStore _settings;
    private readonly HashSet<SensorStatus> _activeStatuses = new();
    private readonly Dictionary<string, DeviceSensorGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private string _searchText = string.Empty;

    public DeviceSensorList(ObservableCollection<SensorItemViewModel> sensors, ISettingsStore settings)
    {
        _sensors = sensors;
        _settings = settings;
        Grouping = Enum.TryParse<SensorGroupingMode>(settings.Current.SensorGroupBy, ignoreCase: true, out var saved) && Enum.IsDefined(saved)
            ? saved
            : SensorGroupingMode.None;
        ShowAllStatusesCommand = new RelayCommand(ShowAllStatuses);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        Refresh();
    }

    /// <summary>The sensors showing, in the table's own order.</summary>
    public BatchObservableCollection<SensorItemViewModel> Rows { get; } = new();

    /// <summary>After each <see cref="Refresh"/>, moved rows or not: a reading that changed may no longer be where the clicked column puts it.</summary>
    public event EventHandler? Refreshed;

    public bool HasRows => Rows.Count > 0;

    /// <summary>The device has sensors, but the search or a status chip hides them all.</summary>
    public bool ShowNoMatches => _sensors.Count > 0 && Rows.Count == 0;

    public int TotalCount => _sensors.Count;

    public string AllAccessibleName => $"All, {TotalCount} {(TotalCount == 1 ? "sensor" : "sensors")}";

    // --------------------------------------------------------------- search and status chips

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                Refresh();
            }
        }
    }

    public IReadOnlyList<SensorStatusFilter> StatusFilters { get; } =
    [
        new(SensorStatus.Critical, "Critical", "Past a critical limit, or in a critical state"),
        new(SensorStatus.Warning, "Warning", "Past a warning limit, or in a warning state"),
        new(SensorStatus.Ok, "OK", "Within its limits, or in a normal state"),
        new(SensorStatus.UnknownState, "Unknown state", "Reporting a state DashyNMS can't judge"),
        new(SensorStatus.NoLimits, "No limits", "Has a reading, but no limits to judge it against"),
        new(SensorStatus.NoData, "No data", "No usable reading"),
    ];

    public bool IsAllStatuses => _activeStatuses.Count == 0;

    public RelayCommand ShowAllStatusesCommand { get; }

    /// <summary>Clears the search and the chips together, so the way out of "No sensors match" is one click.</summary>
    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>
    /// Works as the Devices list's chips do: a click shows only that status and
    /// a second click shows all again; <paramref name="additive"/> adds it to,
    /// or takes it from, the ones already picked.
    /// </summary>
    public void SelectStatus(SensorStatus status, bool additive = false)
    {
        if (additive)
        {
            if (!_activeStatuses.Remove(status))
            {
                _activeStatuses.Add(status);
            }

            // Every chip picked is the same as none, and "All" is the plainer way to show it.
            if (StatusFilters.Where(f => f.IsOffered).All(f => _activeStatuses.Contains(f.Status)))
            {
                _activeStatuses.Clear();
            }
        }
        else
        {
            var wasOnly = _activeStatuses.Count == 1 && _activeStatuses.Contains(status);
            _activeStatuses.Clear();
            if (!wasOnly)
            {
                _activeStatuses.Add(status);
            }
        }

        OnStatusesChanged();
    }

    private void ShowAllStatuses()
    {
        _activeStatuses.Clear();
        OnStatusesChanged();
    }

    private void ClearFilters()
    {
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        ShowAllStatuses();
    }

    private void OnStatusesChanged()
    {
        foreach (var filter in StatusFilters)
        {
            filter.IsActive = _activeStatuses.Contains(filter.Status);
        }

        OnPropertyChanged(nameof(IsAllStatuses));
        Refresh();
    }

    // --------------------------------------------------------------- grouping

    public IReadOnlyList<SensorGroupingOption> GroupingOptions { get; } =
    [
        new(SensorGroupingMode.None, "None"),
        new(SensorGroupingMode.Measurement, "Measurement"),
        new(SensorGroupingMode.Component, "Component"),
    ];

    /// <summary>
    /// Read from the settings once, as the window opens: another device's
    /// window changing the setting must not regroup these rows on the next poll
    /// while this window's table and picker still show the old choice.
    /// </summary>
    public SensorGroupingMode Grouping { get; private set; }

    /// <summary>Whether to show what each sensor measures: not under headings that already say it.</summary>
    public bool ShowsMeasures => Grouping != SensorGroupingMode.Measurement;

    /// <summary>The table's Group by - remembered for every device opened after, as the Ports table's is.</summary>
    public SensorGroupingOption SelectedGrouping
    {
        get => GroupingOptions.First(o => o.Value == Grouping);
        set
        {
            if (value is null || value.Value == Grouping)
            {
                return;
            }

            Grouping = value.Value;
            _settings.Current.SensorGroupBy = Grouping.ToString();
            _settings.SaveQuietly();
            _groups.Clear();
            Refresh();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowsMeasures));
            OnPropertyChanged(nameof(Grouping));
        }
    }

    // --------------------------------------------------------------- rows

    /// <summary>
    /// Works out the names, counts and rows again. The table is only told when
    /// a row comes, goes or moves: most polls change readings alone, and those
    /// update in place without losing the scroll position or folded groups.
    /// </summary>
    public void Refresh()
    {
        NameSensors();

        foreach (var filter in StatusFilters)
        {
            filter.Count = _sensors.Count(s => s.Status == filter.Status);
        }

        var term = SearchText.Trim();
        var grouping = Grouping;
        var visible = _sensors
            .Where(s => (_activeStatuses.Count == 0 || _activeStatuses.Contains(s.Status)) && (term.Length == 0 || s.Matches(term)))
            .OrderBy(s => s.Status)
            .ThenBy(s => s.NameOrder)
            .ToList();

        var regrouped = false;
        if (grouping == SensorGroupingMode.None)
        {
            visible.ForEach(s => s.ListGroup = null);
        }
        else
        {
            var groups = visible.GroupBy(s => GroupName(s, grouping), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, NaturalOrder)
                .ToList();
            visible = new List<SensorItemViewModel>(visible.Count);
            for (var i = 0; i < groups.Count; i++)
            {
                if (!_groups.TryGetValue(groups[i].Key, out var group))
                {
                    _groups[groups[i].Key] = group = new DeviceSensorGroup(groups[i].Key);
                }

                group.Order = i;
                var rows = groups[i].ToList();
                group.Summarise(rows);
                foreach (var row in rows)
                {
                    regrouped |= !ReferenceEquals(row.ListGroup, group);
                    row.ListGroup = group;
                }

                visible.AddRange(rows);
            }
        }

        if (regrouped || !visible.SequenceEqual(Rows))
        {
            Rows.ReplaceAll(visible);
        }

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(AllAccessibleName));
        Refreshed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The heading a sensor comes under, for the table and the CSV. Empty when nothing is grouped.</summary>
    public static string GroupName(SensorItemViewModel sensor, SensorGroupingMode grouping) => grouping switch
    {
        SensorGroupingMode.Measurement => sensor.ClassDisplayText,
        SensorGroupingMode.Component => sensor.GroupKey,
        _ => string.Empty,
    };

    /// <summary>
    /// Gives each sensor its name for the table. LibreNMS lets several sensors
    /// that measure the same thing share a description, "Fan" four times over,
    /// so those gain their index; where that is missing or repeats too, their
    /// OID, and failing that their LibreNMS sensor ID, which never repeats.
    /// Sensors with the same description that measure different things are told
    /// apart by the Measures column or their group.
    /// </summary>
    private void NameSensors()
    {
        foreach (var group in _sensors.GroupBy(
            s => (Name: BaseName(s).ToUpperInvariant(), Class: s.ClassDisplayText.ToUpperInvariant())))
        {
            var sensors = group.ToList();
            Func<SensorItemViewModel, string?>? suffix = sensors.Count == 1 ? null
                : TellsApart(sensors, s => s.Model.Index) ? s => s.Model.Index
                : TellsApart(sensors, s => s.Model.Oid) ? s => s.Model.Oid
                : s => "ID " + s.SensorId.ToString(CultureInfo.InvariantCulture);

            foreach (var sensor in sensors)
            {
                sensor.ListName = suffix is null ? BaseName(sensor) : $"{BaseName(sensor)} · {suffix(sensor)!.Trim()}";
            }
        }

        var order = 0;
        foreach (var sensor in _sensors
            .OrderBy(s => s.ListName, NaturalOrder)
            .ThenBy(s => s.ClassDisplayText, NaturalOrder)
            .ThenBy(s => s.SensorId))
        {
            sensor.NameOrder = order++;
        }
    }

    private static string BaseName(SensorItemViewModel sensor) =>
        string.IsNullOrWhiteSpace(sensor.Model.Description) ? sensor.ClassDisplayText : sensor.Model.Description.Trim();

    private static bool TellsApart(IReadOnlyCollection<SensorItemViewModel> sensors, Func<SensorItemViewModel, string?> value)
    {
        var values = sensors.Select(s => value(s)?.Trim()).ToList();
        return values.TrueForAll(v => !string.IsNullOrEmpty(v))
            && values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == values.Count;
    }
}
