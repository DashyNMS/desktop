using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>
/// A rule's condition as a sentence for the Rules tab (#682): "Device is
/// down", "Port usage ≥ 80%", rather than the SQL LibreNMS's own list shows.
/// The list is read at a glance, so it names what's tested in words; the SQL
/// is still a click away (View query) and is what the editor works in, where
/// LibreNMS's field names are the shared vocabulary.
/// </summary>
/// <remarks>
/// Only the Rules tab's row text depends on it, so it lives with the view
/// models rather than in Core. Fields it doesn't know are humanised from
/// their column name, so a rule is never left without a summary.
/// </remarks>
public static class RuleConditionSummary
{
    /// <summary>Yes/no macros, worded as the state they test for.</summary>
    private static readonly IReadOnlyDictionary<string, string> Macros = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["macros.device"] = "Device is polled",
        ["macros.device_up"] = "Device is up",
        ["macros.device_down"] = "Device is down",
        ["macros.port"] = "Port is polled",
        ["macros.port_up"] = "Port is up",
        ["macros.port_down"] = "Port is down",
        ["macros.port_now_down"] = "Port has just gone down",
        ["macros.port_has_xdp_neighbours"] = "Port has CDP or LLDP neighbours",
        ["macros.port_has_xdp_neighbours_device"] = "Port's neighbour is a known device",
        ["macros.sensor"] = "Sensor alerts are on",
        ["macros.sensor_over_limit"] = "Sensor is over its limit",
        ["macros.sensor_port_link"] = "Sensor's port is up",
        ["macros.service"] = "Service is polled",
        ["macros.component"] = "Component is polled",
        ["macros.component_normal"] = "Component is normal",
        ["macros.component_warning"] = "Component is in warning",
        ["macros.component_critical"] = "Component is critical",
        ["macros.state_sensor_ok"] = "State sensor is OK",
        ["macros.state_sensor_warning"] = "State sensor is in warning",
        ["macros.state_sensor_critical"] = "State sensor is critical",
        ["macros.state_sensor_unknown"] = "State sensor is unknown",
        ["macros.device_component_down_cisco"] = "Cisco component is down",
        ["macros.device_component_down_junos"] = "Junos component is down",
        ["macros.pdu_over_amperage_apc"] = "APC PDU is over its amperage",
        ["macros.bill_quota_over_quota"] = "Bill is over its quota",
        ["macros.bill_cdr_over_quota"] = "Bill is over its CDR",
    };

    /// <summary>Common columns, named as LibreNMS's web pages name them.</summary>
    private static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["macros.device_cpu_avg_perc"] = "Average CPU",
        ["macros.packet_loss_5m"] = "Packet loss (5 min)",
        ["macros.packet_loss_15m"] = "Packet loss (15 min)",
        ["macros.ping_loss_variance_perc"] = "Ping loss variance",
        ["macros.ping_rtt_variance_perc"] = "Ping time variance",
        ["macros.port_usage_perc"] = "Port usage",
        ["macros.port_in_usage_perc"] = "Port in usage",
        ["macros.port_out_usage_perc"] = "Port out usage",
        ["macros.port_in_error_perc"] = "Port in errors",
        ["macros.port_out_error_perc"] = "Port out errors",
        ["devices.hostname"] = "Hostname",
        ["devices.sysName"] = "System name",
        ["devices.display"] = "Display name",
        ["devices.os"] = "OS",
        ["devices.hardware"] = "Hardware",
        ["devices.type"] = "Device type",
        ["devices.status"] = "Device status",
        ["devices.uptime"] = "Uptime",
        ["devices.disabled"] = "Device disabled",
        ["devices.ignore"] = "Device ignored",
        ["devices.status_reason"] = "Down reason",
        ["ports.ifName"] = "Port name",
        ["ports.ifAlias"] = "Port description",
        ["ports.ifDescr"] = "Port interface",
        ["ports.ifType"] = "Port type",
        ["ports.ifSpeed"] = "Port speed",
        ["ports.ifOperStatus"] = "Port status",
        ["ports.ifAdminStatus"] = "Port admin status",
        ["ports.ifInErrors_rate"] = "Port in-errors rate",
        ["ports.ifOutErrors_rate"] = "Port out-errors rate",
        ["ports.ifInOctets_rate"] = "Port in rate",
        ["ports.ifOutOctets_rate"] = "Port out rate",
        ["sensors.sensor_class"] = "Sensor type",
        ["sensors.sensor_descr"] = "Sensor description",
        ["sensors.sensor_current"] = "Sensor value",
        ["sensors.sensor_limit"] = "Sensor high limit",
        ["sensors.sensor_limit_warn"] = "Sensor high warning",
        ["sensors.sensor_limit_low"] = "Sensor low limit",
        ["sensors.sensor_limit_low_warn"] = "Sensor low warning",
        ["sensors.sensor_alert"] = "Sensor alerts",
        ["wireless_sensors.sensor_current"] = "Wireless sensor value",
        ["wireless_sensors.sensor_class"] = "Wireless sensor type",
        ["storage.storage_perc"] = "Storage used",
        ["storage.storage_descr"] = "Storage description",
        ["mempools.mempool_perc"] = "Memory used",
        ["processors.processor_usage"] = "CPU usage",
        ["bgpPeers.bgpPeerState"] = "BGP peer state",
        ["bgpPeers.bgpPeerAdminStatus"] = "BGP peer admin status",
        ["bgpPeers.bgpPeerRemoteAs"] = "BGP peer AS",
        ["services.service_status"] = "Service status",
        ["services.service_type"] = "Service type",
        ["applications.app_state"] = "Application state",
    };

    private static readonly IReadOnlyDictionary<string, string> Symbols = new Dictionary<string, string>
    {
        ["equal"] = "=",
        ["not_equal"] = "≠",
        ["less"] = "<",
        ["less_or_equal"] = "≤",
        ["greater"] = ">",
        ["greater_or_equal"] = "≥",
    };

    /// <summary>The summary for <paramref name="rule"/>: its custom SQL, else its builder tree, else what LibreNMS stored.</summary>
    public static string Describe(AlertRule rule)
    {
        string text;
        if (rule.Extra?.OverrideQuery == true && !string.IsNullOrWhiteSpace(rule.Query))
        {
            text = "Custom SQL query";
        }
        else if (Parse(rule.Builder) is { } root)
        {
            text = Describe(root);
        }
        else
        {
            text = string.IsNullOrWhiteSpace(rule.Rule) ? "No conditions" : rule.Rule.Trim();
        }

        // extra.invert: the rule fires when its conditions don't match.
        return rule.Extra?.Invert == true ? $"Not: {LowerFirst(text)}" : text;
    }

    /// <summary>A group joined in words ("and" / "or"), nested groups in brackets, or one condition.</summary>
    public static string Describe(AlertConditionNode node) => node.IsGroup ? DescribeGroup(node, nested: false) : DescribeLeaf(node);

    private static AlertConditionNode? Parse(string? builderJson)
    {
        if (string.IsNullOrWhiteSpace(builderJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AlertConditionNode>(builderJson) is { IsGroup: true } node ? node : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string DescribeGroup(AlertConditionNode group, bool nested)
    {
        var parts = group.Rules!
            .Where(child => !child.IsGroup || child.Rules!.Count > 0)
            .Select(child => child.IsGroup ? DescribeGroup(child, nested: true) : DescribeLeaf(child))
            .ToList();

        if (parts.Count == 0)
        {
            return "No conditions";
        }

        // One sentence: only its very first letter stays capitalised, even inside brackets.
        var joiner = string.Equals(group.Condition, "OR", StringComparison.OrdinalIgnoreCase) ? " or " : " and ";
        var text = string.Join(joiner, parts.Select(LowerFirst));
        text = nested && parts.Count > 1 ? $"({text})" : text;
        return nested ? text : UpperFirst(text);
    }

    private static string DescribeLeaf(AlertConditionNode leaf)
    {
        var field = leaf.Field ?? leaf.Id ?? string.Empty;
        var op = leaf.Operator ?? "equal";
        var values = leaf.ValueList;

        // A yes/no macro reads as the state itself; "= 0" negates it.
        if (Macros.TryGetValue(field, out var state) && op is "equal" or "not_equal" && values.Count == 1)
        {
            var isTrue = values[0] is "1" or "true";
            return isTrue == (op == "equal") ? state : $"Not: {LowerFirst(state)}";
        }

        var name = FieldName(field);
        var unit = IsPercent(field) ? "%" : string.Empty;
        string Value(int index) => index < values.Count ? FormatValue(values[index], unit) : "?";

        return op switch
        {
            "between" => $"{name} between {Value(0)} and {Value(1)}",
            "not_between" => $"{name} not between {Value(0)} and {Value(1)}",
            "begins_with" => $"{name} starts with {Value(0)}",
            "not_begins_with" => $"{name} doesn't start with {Value(0)}",
            "contains" => $"{name} contains {Value(0)}",
            "not_contains" => $"{name} doesn't contain {Value(0)}",
            "ends_with" => $"{name} ends with {Value(0)}",
            "not_ends_with" => $"{name} doesn't end with {Value(0)}",
            "is_empty" => $"{name} is empty",
            "is_not_empty" => $"{name} isn't empty",
            "is_null" => $"{name} isn't set",
            "is_not_null" => $"{name} is set",
            "regex" => $"{name} matches {Value(0)}",
            "not_regex" => $"{name} doesn't match {Value(0)}",
            "in" => $"{name} is one of {string.Join(", ", values.Select(v => FormatValue(v, unit)))}",
            "not_in" => $"{name} is none of {string.Join(", ", values.Select(v => FormatValue(v, unit)))}",
            _ => $"{name} {Symbols.GetValueOrDefault(op, op.Replace('_', ' '))} {Value(0)}",
        };
    }

    /// <summary>Numbers bare, a backticked field reference by its name, any other text quoted.</summary>
    private static string FormatValue(string value, string unit)
    {
        if (value.Length > 1 && value.StartsWith('`') && value.EndsWith('`'))
        {
            return LowerFirst(FieldName(value.Trim('`')));
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? value + unit
            : $"“{value}”";
    }

    private static bool IsPercent(string field) =>
        field.EndsWith("_perc", StringComparison.OrdinalIgnoreCase) || field.EndsWith("_usage", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A known field's name, else its column in words, led by its table's
    /// thing ("access_points.radioutil" → "Access point radioutil") unless
    /// the column already starts with it ("sensors.sensor_current").
    /// </summary>
    internal static string FieldName(string field)
    {
        if (Fields.TryGetValue(field, out var known))
        {
            return known;
        }

        var dot = field.IndexOf('.');
        var table = dot < 0 ? string.Empty : field[..dot];
        var column = dot < 0 ? field : field[(dot + 1)..];

        var words = Words(column);
        var thing = Words(Singular(table));
        if (table.Length > 0 && table != "macros" && table != "devices"
            && !words.Take(thing.Count).SequenceEqual(thing, StringComparer.OrdinalIgnoreCase))
        {
            words.InsertRange(0, thing);
        }

        var text = string.Join(' ', words).ToLowerInvariant();
        return text.Length == 0 ? field : char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string Singular(string table) => table.EndsWith('s') ? table[..^1] : table;

    /// <summary>Splits snake_case and camelCase into words.</summary>
    private static List<string> Words(string identifier)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < identifier.Length; i++)
        {
            var c = identifier[i];
            if (c is '_' or '-' or ' ')
            {
                Flush();
                continue;
            }

            if (char.IsUpper(c) && current.Length > 0 && char.IsLower(identifier[i - 1]))
            {
                Flush();
            }

            current.Append(c);
        }

        Flush();
        return words;

        void Flush()
        {
            if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }
    }

    /// <summary>Capitalises the first letter, past any opening bracket.</summary>
    private static string UpperFirst(string text)
    {
        var i = text.TakeWhile(c => c == '(').Count();
        return i < text.Length ? text[..i] + char.ToUpperInvariant(text[i]) + text[(i + 1)..] : text;
    }

    private static string LowerFirst(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
}
