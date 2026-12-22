using System.Globalization;
using System.Text.Json;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>#690: a device's alert history in words, its state chips, and the raw values behind Details.</summary>
public sealed class DeviceAlertHistoryTests
{
    [Theory]
    [InlineData("""{"hostname":"sw-14.example.net","status":0,"status_reason":"icmp","snmpEngineID":"80 00 4F 4D"}""", "status", "Not responding to ICMP")]
    [InlineData("""{"hostname":"sw-14.example.net","uptime":240}""", "uptime", "Up for 4m")]
    [InlineData("""{"ifName":"Eth1/7","ifAlias":"uplink to core","ifInErrors_rate":18,"ifOutErrors_rate":0}""", "ifInErrors_rate,ifOutErrors_rate", "Eth1/7 (uplink to core): 18 inbound errors/s, 0 outbound errors/s")]
    [InlineData("""{"ifName":"Eth1/1","ifOperStatus":"down"},{"ifName":"Eth1/2","ifOperStatus":"down"}""", "ifOperStatus", "Eth1/1: link down, and 1 more")]
    [InlineData("""{"sensor_descr":"Card 10","sensor_class":"temperature","sensor_current":62,"sensor_oid":".1.3.6.1.4.1"}""", "sensor_current", "Card 10: 62 °C")]
    [InlineData("""{"sensor_descr":"Card 10","sensor_class":"temperature","sensor_current":"62.5"}""", "sensor_current", "Card 10: 62.5 °C")]
    [InlineData("""{"hostname":"sw-14.example.net","uptime":9223372036854775807}""", "uptime", null)]
    [InlineData("""{"mempool_descr":"Main memory","mempool_perc":91}""", "mempool_perc", "Main memory: 91% memory used")]
    [InlineData("""{"ifName":"Eth1/7","dot3StatsLateCollisions_rate":3}""", "dot3StatsLateCollisions_rate", "Eth1/7: dot3stats late collisions rate 3")]
    public void An_entry_reads_as_a_sentence(string rows, string condition, string? expected)
    {
        var sentence = Entry(1, AlertState.Active, rows, condition).Sentence;

        Assert.Equal(expected ?? "Up for " + long.MaxValue.ToString("N0"), sentence);
    }

    [Fact]
    public void A_reading_sent_as_text_keeps_its_decimal_point_in_any_language()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            const string Row = """{"sensor_descr":"Card 10","sensor_class":"temperature","sensor_current":"12.5"}""";
            Assert.Equal("Card 10: 12.5 °C", Entry(1, AlertState.Active, Row, "sensor_current").Sentence);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_raw_dump_stays_behind_details()
    {
        var entry = Entry(1, AlertState.Active, """{"hostname":"sw-14.example.net","snmpEngineID":"80 00 4F 4D 80 00 4F 4D 80 00 4F 4D 80 00 4F 4D 80","processor_id":4}""");

        Assert.Equal("The device matched the rule", entry.Sentence);
        Assert.True(entry.HasDetail);
        Assert.True(entry.ShowUnknownConditionNote);
        Assert.Contains(entry.Faults[0].Fields, f => f.Name == "snmpEngineID");

        entry.ToggleExpandedCommand.Execute(null);

        Assert.True(entry.IsExpanded);
        Assert.StartsWith("Hide raw detail for Rule under test", entry.ExpandAccessibleName);
    }

    [Fact]
    public void An_entry_without_detail_has_nothing_to_open()
    {
        var entry = Entry(1, AlertState.Recovered, rows: null);

        Assert.Empty(entry.Sentence);
        Assert.False(entry.HasDetail);
        entry.IsExpanded = true;
        Assert.False(entry.IsExpanded);
    }

    [Fact]
    public void State_chips_count_and_narrow_the_history()
    {
        var entries = new BatchObservableCollection<AlertLogItemViewModel>();
        var list = new AlertHistoryList(entries);
        using (entries.BeginBatch())
        {
            entries.Add(Entry(1, AlertState.Active));
            entries.Add(Entry(2, AlertState.Better));
            entries.Add(Entry(3, AlertState.Recovered));
        }

        Assert.Equal("3 alerts", list.CountText);
        Assert.Equal([3, 2, 0, 1], list.Filters.Select(f => f.Count));
        Assert.Equal(["All", "Alerted", "Recovered"], list.Filters.Where(f => f.IsOffered).Select(f => f.Label));

        list.State = AlertHistoryState.Alerted;
        Assert.Equal([1, 2], Shown(list));

        // One opened from elsewhere shows even if the chip would have hidden it.
        list.Reveal(entries[2]);
        Assert.Equal(AlertHistoryState.All, list.State);
        Assert.Equal([1, 2, 3], Shown(list));

        // A refresh can empty the chosen state: the chip stays, with a way back.
        list.State = AlertHistoryState.Recovered;
        entries.RemoveAt(2);
        Assert.True(list.ShowNoMatches);
        Assert.True(list.Filters.Single(f => f.State == AlertHistoryState.Recovered).IsOffered);
        list.ClearFilterCommand.Execute(null);
        Assert.Equal([1, 2], Shown(list));
    }

    private static IEnumerable<int> Shown(AlertHistoryList list) => list.View.Cast<AlertLogItemViewModel>().Select(e => e.Id);

    private static AlertLogItemViewModel Entry(int id, AlertState state, string? rows = """{"ifName":"Eth1/7"}""", string condition = "")
    {
        var details = rows is null ? "null" : $$"""{"rule":[{{rows}}]}""";
        var entry = JsonSerializer.Deserialize<AlertLogEntry>(
            $$"""{"id":{{id}},"rule_id":7,"device_id":1,"state":{{(int)state}},"time_logged":"2026-12-19T12:03:41","details":{{details}} }""")!;
        var rule = JsonSerializer.Deserialize<AlertRule>("""{"id":7,"name":"Rule under test","severity":"critical"}""")!;
        var fields = condition.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new AlertLogItemViewModel(entry, rule, AlertFaultParser.Parse(entry, fields), serverTimestampsAreUtc: false);
    }
}
