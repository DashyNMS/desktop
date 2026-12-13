using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #677: Alert log key-value detail summary (excluding noisy
/// processor IDs, OIDs and indexes), full raw fields on expand, expansion state
/// retention across live auto-update ticks, raw-field search, and semantic state flags.
/// </summary>
public sealed class FleetAlertLogTests
{
    private const string ProcessorDetailJson = """
        {
          "rule": [
            {
              "processor_id": 42,
              "device_id": 1,
              "processor_oid": ".1.3.6.1.2.1.25.3.3.1.2.196608",
              "processor_index": "196608",
              "processor_descr": "Intel Xeon package 0",
              "processor_usage": 96
            }
          ]
        }
        """;

    [Fact]
    public void Detail_summary_uses_key_value_and_keeps_raw_oids_and_indexes_for_expand()
    {
        var entry = MakeAlertEntry(id: 101, ruleId: 7, stateCode: (int)AlertState.Active, detailsJson: ProcessorDetailJson);

        // Without rule condition fields, noisy IDs/OIDs/indexes must still be excluded from the summary.
        var withoutRule = new FleetAlertRow(entry, "vm-host-01.core.example.net", entry.TimeLogged, rule: null);
        Assert.True(withoutRule.HasDetail);
        Assert.Contains("processor_usage = 96", withoutRule.DetailText);
        Assert.DoesNotContain("processor_id", withoutRule.DetailText);
        Assert.DoesNotContain("processor_oid", withoutRule.DetailText);
        Assert.DoesNotContain("processor_index", withoutRule.DetailText);
        Assert.DoesNotContain(".1.3.6.1.2.1.25.3.3.1.2.196608", withoutRule.DetailText);

        // All raw fields remain available in Faults for the expanded row drawer.
        var fault = Assert.Single(withoutRule.Faults);
        Assert.Contains(fault.Fields, f => f.Name == "processor_oid" && f.Value.Contains("1.3.6.1.2.1.25.3.3.1.2.196608"));
        Assert.Contains(fault.Fields, f => f.Name == "processor_index" && f.Value == "196608");
        Assert.Contains(fault.Fields, f => f.Name == "processor_id" && f.Value == "42");

        // Searching by a raw OID or index still matches the row.
        Assert.True(withoutRule.MatchesSearch("196608"));
        Assert.True(withoutRule.MatchesSearch(".1.3.6.1.2.1.25.3.3"));

        // With rule condition fields, PrimaryFields drives the summary and marks the trigger field.
        var rule = MakeRule(id: 7, name: "Processor usage", severity: "warning");
        var withRule = new FleetAlertRow(
            entry,
            "vm-host-01.core.example.net",
            entry.TimeLogged,
            rule,
            conditionFields: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "processor_usage" });
        Assert.True(withRule.RuleConditionKnown);
        Assert.Contains("processor_usage = 96", withRule.DetailText);
        Assert.Contains(withRule.Faults[0].Fields, f => f.Name == "processor_usage" && f.IsTrigger);
        Assert.Equal("Processor usage (Warning)", withRule.RuleTooltip);
    }

    [Fact]
    public void State_tag_flags_cover_all_alert_log_states()
    {
        FleetAlertRow Row(AlertState state) => new(
            MakeAlertEntry(id: 1, ruleId: 1, stateCode: (int)state, detailsJson: null),
            "core-sw-01.example.net",
            new DateTime(2026, 11, 30, 12, 0, 0),
            rule: null);

        var alerted = Row(AlertState.Active);
        Assert.Equal("Alerted", alerted.StateText);
        Assert.True(alerted.IsAlertedState);
        Assert.False(alerted.IsRecoveredState);

        var worse = Row(AlertState.Worse);
        Assert.True(worse.IsAlertedState);

        var recovered = Row(AlertState.Recovered);
        Assert.True(recovered.IsRecoveredState);
        Assert.False(recovered.IsAlertedState);

        var acked = Row(AlertState.Acknowledged);
        Assert.True(acked.IsAcknowledgedState);

        var better = Row(AlertState.Better);
        Assert.True(better.IsRecoveredState);
    }

    [Fact]
    public void Detail_summary_handles_all_noisy_fields_multi_faults_and_token_boundaries()
    {
        // All-noisy fields with no entity title must not leak raw IDs/OIDs into the summary.
        var allNoisy = MakeAlertEntry(id: 201, ruleId: 9, stateCode: (int)AlertState.Active, detailsJson: """
            {
              "rule": [
                {
                  "processor_id": 42,
                  "processor_oid": ".1.3.6.1.2.1.25.3.3.1.2.196608",
                  "processor_index": "196608"
                }
              ]
            }
            """);
        var noisyRow = new FleetAlertRow(allNoisy, "host.example.net", allNoisy.TimeLogged, rule: null);
        Assert.True(noisyRow.HasDetail);
        Assert.Equal("Matched row", noisyRow.DetailText);
        Assert.DoesNotContain("processor_id", noisyRow.DetailText);
        Assert.DoesNotContain("processor_oid", noisyRow.DetailText);
        Assert.DoesNotContain("processor_index", noisyRow.DetailText);

        // Multi-fault entry appends (+N more) and keeps all faults for expansion.
        var multiFault = MakeAlertEntry(id: 202, ruleId: 9, stateCode: (int)AlertState.Active, detailsJson: """
            {
              "rule": [
                { "ifName": "Eth1/1", "ifOperStatus": "down", "port_id": 10 },
                { "ifName": "Eth1/2", "ifOperStatus": "down", "port_id": 11 },
                { "ifName": "Eth1/3", "ifOperStatus": "down", "port_id": 12 }
              ]
            }
            """);
        var multiRow = new FleetAlertRow(multiFault, "sw-01.example.net", multiFault.TimeLogged, rule: null);
        Assert.Contains("Eth1/1", multiRow.DetailText);
        Assert.Contains("(+2 more)", multiRow.DetailText);
        Assert.Equal(3, multiRow.Faults.Count);

        // Preferred key matching uses token boundaries so "download_window" does not outrank "cpu_load".
        var boundary = MakeAlertEntry(id: 203, ruleId: 9, stateCode: (int)AlertState.Active, detailsJson: """
            {
              "rule": [
                {
                  "download_window": "300s",
                  "operate_mode": "auto",
                  "cpu_load": "94%"
                }
              ]
            }
            """);
        var boundaryRow = new FleetAlertRow(boundary, "srv-01.example.net", boundary.TimeLogged, rule: null);
        Assert.Contains("cpu_load = 94%", boundaryRow.DetailText);
        Assert.DoesNotContain("download_window", boundaryRow.DetailText);
    }

    [Fact]
    public void Expanded_alert_row_survives_live_auto_update_refresh()
    {
        const string detailsJson = """
            {
              "rule": [
                {
                  "port_id": 12,
                  "ifName": "Eth1/12",
                  "ifInErrors_rate": 18
                }
              ]
            }
            """;
        var entries = new[]
        {
            MakeAlertEntry(id: 500, ruleId: 3, stateCode: (int)AlertState.Active, detailsJson: detailsJson),
        };

        var timer = new StubTimer();
        var logs = Proxy<ILogsApi>((method, _) => method.Name switch
        {
            nameof(ILogsApi.ListEventLogAsync) => Task.FromResult<IReadOnlyList<EventLogEntry>>(Array.Empty<EventLogEntry>()),
            nameof(ILogsApi.ListAlertLogAsync) => Task.FromResult<IReadOnlyList<AlertLogEntry>>(entries),
            _ => throw new NotSupportedException(method.Name),
        });
        var rules = Proxy<IAlertRulesApi>((_, _) => Task.FromResult<IReadOnlyList<AlertRule>>(new[]
        {
            MakeRule(id: 3, name: "Interface errors", severity: "critical"),
        }));
        var ruleCache = Proxy<IAlertRuleCache>((method, _) => method.Name switch
        {
            nameof(IAlertRuleCache.GetConditionFieldsAsync) => Task.FromResult<IReadOnlySet<string>>(
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ifInErrors_rate" }),
            _ => Task.FromResult<AlertRule?>(null),
        });
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Logs" ? logs : rules);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        var settings = Proxy<ISettingsStore>((_, _) => new AppSettings());

        var vm = new FleetLogsViewModel(client, cache, settings, null!, NullLogger.Instance, timer, ruleCache);
        vm.ShowingAlertLog = true;
        vm.Activate();

        var row = Assert.Single(vm.Alerts);
        Assert.False(row.IsExpanded);
        row.ToggleExpandedCommand.Execute(null);
        Assert.True(row.IsExpanded);

        // Live auto-update tick rebuilds rows but preserves expanded state by entry ID.
        timer.Fire();
        var refreshed = Assert.Single(vm.Alerts);
        Assert.True(refreshed.IsExpanded);
        Assert.Contains("ifInErrors_rate = 18", refreshed.DetailText);
        Assert.DoesNotContain("port_id", refreshed.DetailText);
    }

    private static AlertLogEntry MakeAlertEntry(int id, int ruleId, int stateCode, string? detailsJson)
    {
        var detailsProperty = detailsJson is null ? "null" : detailsJson;
        var json = $$"""
            {
              "id": {{id}},
              "rule_id": {{ruleId}},
              "device_id": 1,
              "state": {{stateCode}},
              "time_logged": "2026-11-30T11:23:04",
              "details": {{detailsProperty}}
            }
            """;
        return JsonSerializer.Deserialize<AlertLogEntry>(json)!;
    }

    private static AlertRule MakeRule(int id, string name, string severity)
    {
        var json = $$"""
            {
              "id": {{id}},
              "name": "{{name}}",
              "severity": "{{severity}}"
            }
            """;
        return JsonSerializer.Deserialize<AlertRule>(json)!;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    private sealed class StubTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
        public bool IsEnabled { get; private set; }
        public event EventHandler? Tick;
        public void Start() => IsEnabled = true;
        public void Stop() => IsEnabled = false;
        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }
}
