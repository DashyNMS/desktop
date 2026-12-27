using System.Collections.ObjectModel;
using System.Collections.Specialized;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Device Details' Sensors table (#688): names that never repeat for one kind
/// of measurement, statuses that never call a reading missing, and the chips,
/// search and Group by over them.
/// </summary>
public sealed class DeviceSensorListTests
{
    private readonly ObservableCollection<SensorItemViewModel> _sensors = new();
    private readonly Settings _settings = new();

    // --------------------------------------------------------------- names

    [Fact]
    public void Repeated_names_gain_the_LibreNMS_index()
    {
        Add(1, "Fan", "fanspeed", 3000, index: "1.1");
        Add(2, "Fan", "fanspeed", 3100, index: "1.2");
        Add(3, "Inlet", "temperature", 24, index: "7");

        var list = List();

        Assert.Equal(["Fan · 1.1", "Fan · 1.2", "Inlet"], NamesById(list));
    }

    [Fact]
    public void An_index_that_repeats_or_is_missing_falls_back_to_the_OID_then_the_sensor_ID()
    {
        Add(1, "Fan", "fanspeed", 3000, index: "1", oid: ".1.3.6.1.4.1.99999.1");
        Add(2, "fan", "fanspeed", 3100, index: "1", oid: ".1.3.6.1.4.1.99999.2");
        Add(3, "PSU", "power", 90);
        Add(4, "PSU", "power", 91, index: "2");

        var list = List();

        Assert.Equal(["Fan · .1.3.6.1.4.1.99999.1", "fan · .1.3.6.1.4.1.99999.2", "PSU · ID 3", "PSU · ID 4"], NamesById(list));
    }

    [Fact]
    public void A_sensor_without_a_description_is_named_for_what_it_measures()
    {
        Add(1, "", "voltage", 12, index: "1");
        Add(2, "  ", "voltage", 5, index: "2");

        Assert.Equal(["Voltage · 1", "Voltage · 2"], NamesById(List()));
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Measurement")]
    [InlineData("Component")]
    public void No_two_rows_of_a_group_look_the_same(string groupBy)
    {
        _settings.Current.SensorGroupBy = groupBy;
        Add(1, "Slot 10 Card 10", "state", 1, index: "10");
        Add(2, "Slot 10 Card 10", "temperature", 40, index: "10");
        Add(3, "Slot 10 Card 10", "temperature", 41, index: "11");
        Add(4, "Fan", "fanspeed", 3000);
        Add(5, "Fan", "fanspeed", 3000);

        var rows = List().Rows;

        Assert.Equal(rows.Count, rows.Select(r => (r.ListGroup?.Name, r.ListName, r.ClassDisplayText)).Distinct().Count());
    }

    [Fact]
    public void Search_finds_the_name_shown()
    {
        Add(1, "Fan", "fanspeed", 3000, index: "1.1");
        Add(2, "Fan", "fanspeed", 3100, index: "1.2");
        var list = List();

        list.SearchText = "fan · 1.2";

        Assert.Equal(2, Assert.Single(list.Rows).SensorId);
    }

    // --------------------------------------------------------------- statuses

    [Fact]
    public void A_reading_without_limits_says_so_and_never_No_data()
    {
        var reading = Add(1, "Input", "voltage", 230);
        var missing = Add(2, "Output", "voltage", null);

        Assert.Equal((SensorStatus.NoLimits, "No limits", "230 V"), (reading.Status, reading.SeverityText, reading.ValueText));
        Assert.Equal((SensorStatus.NoData, "No data", "–"), (missing.Status, missing.SeverityText, missing.ValueText));
    }

    [Fact]
    public void An_old_reading_that_has_not_changed_keeps_its_status()
    {
        // LibreNMS moves a sensor's time only when its value changes, so an old one isn't a stale one.
        var sensor = Add(1, "Inlet", "temperature", 24, lastUpdate: new DateTime(2020, 1, 1));

        Assert.Equal("OK", sensor.SeverityText);
    }

    // --------------------------------------------------------------- order, chips and groups

    [Fact]
    public void The_worst_comes_first_then_names_in_number_order()
    {
        Add(1, "Link 3/10", "temperature", 24);
        Add(2, "Link 3/2", "temperature", 24);
        Add(3, "Zone", "temperature", 500);
        Add(4, "Amps", "current", 1);

        Assert.Equal([3, 2, 1, 4], Ids(List()));
    }

    [Fact]
    public void A_chip_shows_its_status_alone_adds_to_others_and_clears_on_a_second_click()
    {
        Add(1, "A", "temperature", 500);
        Add(2, "B", "temperature", 24);
        Add(3, "C", "voltage", 12);
        var list = List();
        Assert.Equal([1, 0, 1, 0, 1, 0], list.StatusFilters.Select(f => f.Count));
        Assert.True(list.IsAllStatuses);

        list.SelectStatus(SensorStatus.Critical);
        Assert.Equal([1], Ids(list));
        Assert.False(list.IsAllStatuses);

        list.SelectStatus(SensorStatus.NoLimits, additive: true);
        Assert.Equal([1, 3], Ids(list));

        list.SelectStatus(SensorStatus.Critical);
        list.SelectStatus(SensorStatus.Critical);
        Assert.True(list.IsAllStatuses);
        Assert.Equal(3, list.Rows.Count);
    }

    [Fact]
    public void The_unknown_state_chip_is_offered_only_when_a_sensor_has_one()
    {
        var chip = List().StatusFilters.Single(f => f.Status == SensorStatus.UnknownState);
        Assert.False(chip.IsOffered);

        Add(1, "Card", "state", 7);

        Assert.True(List().StatusFilters.Single(f => f.Status == SensorStatus.UnknownState).IsOffered);
    }

    [Fact]
    public void Clearing_filters_brings_everything_back()
    {
        Add(1, "A", "temperature", 24);
        var list = List();
        list.SearchText = "nothing";
        list.SelectStatus(SensorStatus.Critical);
        Assert.True(list.ShowNoMatches);

        list.ClearFiltersCommand.Execute(null);

        Assert.False(list.ShowNoMatches);
        Assert.Single(list.Rows);
        Assert.Empty(list.SearchText);
        Assert.True(list.IsAllStatuses);
    }

    [Fact]
    public void Groups_say_how_many_sensors_they_have_and_the_worst_of_them()
    {
        Add(1, "PSU 10 Fan", "fanspeed", 0);
        Add(2, "PSU 10 Output", "voltage", 12);
        Add(3, "PSU 2 Output", "voltage", 12);
        var list = List();
        Assert.Equal(SensorGroupingMode.None, list.Grouping);

        list.SelectedGrouping = list.GroupingOptions.Single(o => o.Value == SensorGroupingMode.Component);

        Assert.Equal(["PSU 2 · 1 sensor · worst: No limits", "PSU 10 · 2 sensors · worst: Critical"], Headings(list));
        Assert.Equal("Component", _settings.Current.SensorGroupBy);

        list.SelectedGrouping = list.GroupingOptions.Single(o => o.Value == SensorGroupingMode.Measurement);

        Assert.Equal(["Fan speed · 1 sensor · worst: Critical", "Voltage · 2 sensors · worst: No limits"], Headings(list));
    }

    [Fact]
    public void An_unknown_saved_grouping_means_none()
    {
        _settings.Current.SensorGroupBy = "Rack";

        Assert.Equal(SensorGroupingMode.None, List().Grouping);
    }

    [Fact]
    public void Another_window_changing_the_grouping_leaves_this_one_until_it_is_opened_again()
    {
        _settings.Current.SensorGroupBy = "Measurement";
        Add(1, "PSU 1", "voltage", 12);
        var list = List();

        var other = List();
        other.SelectedGrouping = other.GroupingOptions.Single(o => o.Value == SensorGroupingMode.None);
        list.Refresh();

        Assert.Equal(SensorGroupingMode.Measurement, list.SelectedGrouping.Value);
        Assert.False(list.ShowsMeasures);
        Assert.Equal(["Voltage · 1 sensor · worst: No limits"], Headings(list));
        Assert.Equal(SensorGroupingMode.None, List().Grouping);
    }

    [Fact]
    public void A_poll_that_moves_no_row_leaves_the_table_alone()
    {
        _settings.Current.SensorGroupBy = "Measurement";
        var sensor = Add(1, "Inlet", "temperature", 24);
        var list = List();
        var resets = 0;
        list.Rows.CollectionChanged += (_, e) => resets += e.Action == NotifyCollectionChangedAction.Reset ? 1 : 0;
        var group = sensor.ListGroup;

        sensor.Update(Model(1, "Inlet", "temperature", 500), "device", null, Thresholds("temperature"));
        list.Refresh();

        Assert.Equal(0, resets);
        Assert.Same(group, sensor.ListGroup);
        Assert.Equal("1 sensor · worst: Critical", group!.SummaryText);
    }

    private DeviceSensorList List() => new(_sensors, _settings);

    private static IEnumerable<string> NamesById(DeviceSensorList list) => list.Rows.OrderBy(r => r.SensorId).Select(r => r.ListName);

    private static IEnumerable<int> Ids(DeviceSensorList list) => list.Rows.Select(r => r.SensorId);

    private static IEnumerable<string> Headings(DeviceSensorList list) => list.Rows.Select(r => r.ListGroup!.ToString()).Distinct();

    private SensorItemViewModel Add(int id, string description, string sensorClass, double? value, string? index = null, string? oid = null, DateTime? lastUpdate = null)
    {
        var item = new SensorItemViewModel(Model(id, description, sensorClass, value, index, oid, lastUpdate), "device", null, Thresholds(sensorClass), sensorClass == "voltage" ? " V" : string.Empty);
        _sensors.Add(item);
        return item;
    }

    private static Sensor Model(int id, string description, string sensorClass, double? value, string? index = null, string? oid = null, DateTime? lastUpdate = null) => new()
    {
        SensorId = id,
        DeviceId = 7,
        Description = description,
        SensorClass = sensorClass,
        Current = value,
        Index = index,
        Oid = oid,
        LastUpdate = lastUpdate,
    };

    private static IThresholdEvaluator Thresholds(string sensorClass) => sensorClass switch
    {
        "temperature" => BandThresholdSettings.TemperatureDefaults(),
        "fanspeed" => BandThresholdSettings.FanSpeedDefaults(),
        _ => new NoThresholds(),
    };

    private sealed class NoThresholds : IThresholdEvaluator
    {
        public AlertSeverity Evaluate(double value) => AlertSeverity.Unknown;
    }

    private sealed class Settings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings)
        {
            Current = settings;
            Save();
        }
    }
}
