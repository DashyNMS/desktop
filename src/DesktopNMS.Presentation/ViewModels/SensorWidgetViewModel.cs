using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The "Sensors" dashboard widget: shows whichever sensors have been added to
/// it specifically (see <see cref="AddSensorCommand"/>/<see cref="RemoveSensorCommand"/>).
/// Each Sensors widget owns its own set - two widgets can show entirely
/// different sensors. <see cref="ApplyFleet"/> is called by the owning
/// <see cref="DashboardViewModel"/> after each fetch with every sensor across
/// the fleet, from which this widget picks out just its own members and the
/// candidates offered by its "Add sensor" picker.
/// A Spotlight (#762) adds every reading of one class - or of all supported
/// classes - on the devices it covers, as the fleet changes, alongside any
/// added by hand; the class is saved with the widget.
/// </summary>
public sealed class SensorWidgetViewModel : DashboardWidgetViewModel
{
    /// <summary>The most readings a Spotlight adds, so a large group can't flood the widget.</summary>
    public const int MaxFollowed = 100;

    private const string ClassKey = "sensorClass";

    private readonly Dictionary<int, SensorItemViewModel> _index = new();
    private readonly RelayCommand _openDeviceCommand;

    private HashSet<int> _ownedSensorIds;
    private IReadOnlyList<Sensor> _fleet = Array.Empty<Sensor>();
    private Func<int, string> _deviceNameFor = _ => string.Empty;
    private LibreNmsConnection? _connection;
    private AppSettings? _settings;
    private bool _isPickerOpen;
    private string _pickerSearchText = string.Empty;
    private string _sensorClass;
    private Core.Spotlights.SpotlightScope? _followScope;
    private int _followVersion;

    public SensorWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, RelayCommand openDeviceCommand,
        WidgetSpotlightServices? spotlight = null)
        : base(layout, model)
    {
        _openDeviceCommand = openDeviceCommand;
        _ownedSensorIds = model.Sensors.Select(s => s.SensorId).ToHashSet();
        _sensorClass = ReadClass(model);
        EnableSpotlight(model, spotlight, () => _ = FollowAsync());

        Sensors = new ObservableCollection<SensorItemViewModel>();
        PickerResults = new ObservableCollection<SensorPickerItem>();

        RemoveSensorCommand = new RelayCommand(parameter =>
        {
            if (parameter is SensorItemViewModel sensor)
            {
                Layout.RemoveSensor(Id, sensor.SensorId);
            }
        });

        TogglePickerCommand = new RelayCommand(() =>
        {
            IsPickerOpen = !IsPickerOpen;
            if (IsPickerOpen)
            {
                RefreshPicker();
            }
        });

        AddSensorCommand = new RelayCommand(parameter =>
        {
            if (parameter is SensorPickerItem item)
            {
                Layout.AddSensor(Id, item.Sensor, item.DeviceName);
            }
        });
    }

    public ObservableCollection<SensorItemViewModel> Sensors { get; }

    /// <summary>The readings added by hand - what set-up lists with Remove. Those a Spotlight follows come and go with it.</summary>
    public IReadOnlyList<SensorItemViewModel> AddedSensors => Sensors.Where(sensor => _ownedSensorIds.Contains(sensor.SensorId)).ToList();

    public bool HasAddedSensors => Sensors.Any(sensor => _ownedSensorIds.Contains(sensor.SensorId));

    /// <summary>
    /// Drives the loading/empty/no-matches split on this widget (issue #16).
    /// "Total" is how many sensors this widget has been configured with
    /// (<see cref="_ownedSensorIds"/>, known immediately - not itself a
    /// fetch result), "visible" is how many were actually found in the most
    /// recent fleet fetch. So IsEmpty means "nothing added to this widget
    /// yet" (a permanent, user-chosen state), and IsNoMatches means sensors
    /// are configured but none resolved in the fleet (e.g. a since-deleted
    /// device) - not the widget's own separate "Add sensor" picker, which
    /// has its own search box tracked by <see cref="HasPickerResults"/>.
    /// </summary>
    public ListLoadState LoadState { get; } = new();

    /// <summary>End the first-load state on failure while preserving all readings already shown.</summary>
    public void CompleteFailedRefresh() => LoadState.CompleteLoad(_ownedSensorIds.Count, Sensors.Count);

    public RelayCommand OpenDeviceCommand => _openDeviceCommand;

    public RelayCommand RemoveSensorCommand { get; }

    public RelayCommand TogglePickerCommand { get; }

    public RelayCommand AddSensorCommand { get; }

    /// <summary>True while the "Add sensor" picker is showing in place of the sensor list.</summary>
    public bool IsPickerOpen
    {
        get => _isPickerOpen;
        set => SetProperty(ref _isPickerOpen, value);
    }

    public string PickerSearchText
    {
        get => _pickerSearchText;
        set
        {
            if (SetProperty(ref _pickerSearchText, value))
            {
                RefreshPicker();
            }
        }
    }

    public ObservableCollection<SensorPickerItem> PickerResults { get; }

    /// <summary>The classes a Spotlight can follow: every supported class, then each on its own.</summary>
    public IReadOnlyList<SensorClassChoice> SensorClassChoices { get; } = SensorCategoryRegistry.KnownClasses.Prepend(string.Empty)
        .Select(key => new SensorClassChoice(key, CustomWidgetDefinition.Label(key))).ToList();

    /// <summary>Which readings the Spotlight adds; saved with the widget. Blank is every supported class.</summary>
    public SensorClassChoice SelectedSensorClass
    {
        get => SensorClassChoices.FirstOrDefault(choice => choice.Key == _sensorClass) ?? SensorClassChoices[0];
        set
        {
            if (value is null || value.Key == _sensorClass)
            {
                return;
            }

            _sensorClass = value.Key;
            OnPropertyChanged();
            var widgets = Layout.Snapshot();
            if (widgets.FirstOrDefault(widget => widget.Id == Id) is { } saved)
            {
                WriteClass(saved, _sensorClass);
                Layout.Restore(widgets);
            }

            Render();
        }
    }

    /// <summary>The saved class a Spotlight follows - "" for every supported class.</summary>
    internal static string ReadClass(DashboardWidget widget)
        => widget.Extra?.TryGetValue(ClassKey, out var value) == true && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    internal static void WriteClass(DashboardWidget widget, string sensorClass)
    {
        if (string.IsNullOrEmpty(sensorClass))
        {
            widget.Extra?.Remove(ClassKey);
            return;
        }

        widget.Extra ??= new();
        widget.Extra[ClassKey] = JsonSerializer.SerializeToElement(sensorClass);
    }

    public bool HasPickerResults => PickerResults.Count > 0;

    public override void SyncFrom(DashboardWidget model)
    {
        base.SyncFrom(model);
        _ownedSensorIds = model.Sensors.Select(s => s.SensorId).ToHashSet();
        if (ReadClass(model) is var sensorClass && sensorClass != _sensorClass)
        {
            _sensorClass = sensorClass;
            OnPropertyChanged(nameof(SelectedSensorClass));
        }

        ApplyFleet(_fleet, _deviceNameFor, _connection, _settings);

        if (IsPickerOpen)
        {
            RefreshPicker();
        }
    }

    /// <summary>Closing the widget's edit mode always returns to the plain sensor list next time.</summary>
    protected override void OnEditingClosed()
    {
        base.OnEditingClosed();
        IsPickerOpen = false;
    }

    /// <summary>
    /// Called by <see cref="DashboardViewModel"/> after each fetch with every
    /// supported-class sensor across the fleet. Filters down to this widget's
    /// own members for display, and keeps the raw list around for the picker.
    /// </summary>
    public void ApplyFleet(IReadOnlyList<Sensor> fleet, Func<int, string> deviceNameFor, LibreNmsConnection? connection, AppSettings? settings)
    {
        _fleet = fleet;
        _deviceNameFor = deviceNameFor;
        _connection = connection;
        _settings = settings;
        Render();
        if (HasSpotlight)
        {
            _ = FollowAsync();
        }
    }

    /// <summary>Works the Spotlight out again, then shows what it covers. One that can't be worked out keeps the readings already shown.</summary>
    private async Task FollowAsync()
    {
        var version = ++_followVersion;
        var scope = Spotlight is { } spotlight ? await spotlight.TryResolveAsync().ConfigureAwait(true) : null;
        if (version != _followVersion || (scope is null && Spotlight?.HasFailure == true))
        {
            return;
        }

        _followScope = scope is { IsWholeNetwork: false } ? scope : null;
        Render();
    }

    /// <summary>The readings added by hand, then those the Spotlight follows.</summary>
    private HashSet<int> Shown(IReadOnlyList<Sensor> fleet)
    {
        var shown = new HashSet<int>(_ownedSensorIds);
        if (_followScope is { } scope && HasSpotlight)
        {
            shown.UnionWith(fleet
                .Where(s => scope.Includes(s.DeviceId)
                    && SensorCategoryRegistry.Resolve(s.SensorClass) is not null
                    && (_sensorClass.Length == 0 || string.Equals(s.SensorClass, _sensorClass, StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.SensorId)
                .Take(MaxFollowed));
        }

        return shown;
    }

    private void Render()
    {
        var fleet = _fleet;
        var deviceNameFor = _deviceNameFor;
        var connection = _connection;
        var settings = _settings;
        if (settings is null)
        {
            LoadState.CompleteLoad(_ownedSensorIds.Count, Sensors.Count);
            return;
        }

        var shownIds = Shown(fleet);
        var owned = fleet
            .Where(s => shownIds.Contains(s.SensorId))
            .OrderBy(s => deviceNameFor(s.DeviceId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var incoming = owned.Select(s => s.SensorId).ToHashSet();

        for (var i = Sensors.Count - 1; i >= 0; i--)
        {
            if (!incoming.Contains(Sensors[i].SensorId))
            {
                _index.Remove(Sensors[i].SensorId);
                Sensors.RemoveAt(i);
            }
        }

        for (var target = 0; target < owned.Count; target++)
        {
            var sensor = owned[target];
            var entry = SensorCategoryRegistry.Resolve(sensor.SensorClass);
            if (entry is null)
            {
                continue;
            }

            var deviceName = deviceNameFor(sensor.DeviceId);
            var thresholds = entry.Thresholds(settings, sensor);

            if (_index.TryGetValue(sensor.SensorId, out var existing))
            {
                existing.Update(sensor, deviceName, connection, thresholds);

                var currentIndex = Sensors.IndexOf(existing);
                if (currentIndex >= 0 && currentIndex != target && target < Sensors.Count)
                {
                    Sensors.Move(currentIndex, target);
                }
            }
            else
            {
                var item = new SensorItemViewModel(sensor, deviceName, connection, thresholds, entry.UnitSuffix);
                _index[sensor.SensorId] = item;
                Sensors.Insert(Math.Min(target, Sensors.Count), item);
            }
        }

        LoadState.CompleteLoad(shownIds.Count, Sensors.Count);
        OnPropertyChanged(nameof(AddedSensors));
        OnPropertyChanged(nameof(HasAddedSensors));
    }

    /// <summary>Re-evaluates every row's severity, e.g. after the thresholds changed in Settings.</summary>
    public void ApplyThresholds(AppSettings settings)
    {
        foreach (var sensor in Sensors)
        {
            var entry = SensorCategoryRegistry.Resolve(sensor.Model.SensorClass);
            if (entry is not null)
            {
                sensor.ApplyThresholds(entry.Thresholds(settings, sensor.Model));
            }
        }
    }

    private void RefreshPicker()
    {
        PickerResults.Clear();

        var term = PickerSearchText?.Trim();

        var candidates = _fleet
            .Where(s => !_ownedSensorIds.Contains(s.SensorId) && SensorCategoryRegistry.Resolve(s.SensorClass) is not null)
            .Select(s => new SensorPickerItem(s, _deviceNameFor(s.DeviceId)))
            .Where(p => string.IsNullOrEmpty(term) || p.Matches(term))
            .OrderBy(p => p.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Description, StringComparer.OrdinalIgnoreCase)
            .Take(50);

        foreach (var candidate in candidates)
        {
            PickerResults.Add(candidate);
        }

        OnPropertyChanged(nameof(HasPickerResults));
    }
}

/// <summary>One row in a Sensors widget's "Add sensor" picker.</summary>
public sealed class SensorPickerItem
{
    public SensorPickerItem(Sensor sensor, string deviceName)
    {
        Sensor = sensor;
        DeviceName = deviceName;
    }

    public Sensor Sensor { get; }

    public int SensorId => Sensor.SensorId;

    public string DeviceName { get; }

    public string Description => string.IsNullOrWhiteSpace(Sensor.Description) ? "-" : Sensor.Description!;

    public bool Matches(string term) =>
        DeviceName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(term, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A sensor class a Sensors widget's Spotlight can follow, with its readable name.</summary>
public sealed record SensorClassChoice(string Key, string Label);
