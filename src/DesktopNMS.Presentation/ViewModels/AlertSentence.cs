using System.Globalization;
using System.Text;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Graphs;

namespace DesktopNMS.ViewModels;

/// <summary>
/// What an alert log entry says happened, as one line someone can read:
/// "Eth1/7 (uplink to core): 18 inbound errors/s" (#690). LibreNMS records the
/// matched database row, whose column names and indexes belong behind Details.
/// </summary>
public static class AlertSentence
{
    /// <summary>A value longer than this is a dump (an engine ID, a description), not a reading.</summary>
    private const int MaxValueLength = 40;

    private const int MaxSubjectLength = 80;

    /// <summary>The columns the common rules test, in words. The rest have their column name tidied up.</summary>
    private static readonly Dictionary<string, Func<string, string>> Phrases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ifOperStatus"] = v => $"link {v}",
        ["ifAdminStatus"] = v => $"set {v} by an administrator",
        ["ifInErrors_rate"] = v => $"{v} inbound errors/s",
        ["ifOutErrors_rate"] = v => $"{v} outbound errors/s",
        ["ifInErrors_delta"] = v => $"{v} new inbound errors",
        ["ifOutErrors_delta"] = v => $"{v} new outbound errors",
        ["processor_usage"] = v => $"{v}% processor usage",
        ["mempool_perc"] = v => $"{v}% memory used",
        ["storage_perc"] = v => $"{v}% storage used",
        ["bgpPeerState"] = v => $"BGP session {v}",
        ["bgpPeerAdminStatus"] = v => $"BGP peer set to {v}",
        ["last_polled"] = v => $"last polled {v}",
        ["last_ping"] = v => $"last ping {v}",
        ["status"] = v => v switch { "0" => "not responding", "1" => "responding", _ => $"status {v}" },
        ["service_status"] = v => v switch { "0" => "service OK", "1" => "service warning", "2" => "service critical", _ => $"service status {v}" },
        ["uptime"] = v => $"up for {Duration(v)}",
        ["device_uptime"] = v => $"up for {Duration(v)}",
        ["agent_uptime"] = v => $"agent up for {Duration(v)}",
    };

    /// <summary>Column prefixes that only name the table, which the subject already shows.</summary>
    private static readonly string[] TablePrefixes = ["sensor_", "processor_", "mempool_", "storage_", "service_", "bgpPeer", "if"];

    /// <summary>The entry in one line, or nothing when LibreNMS recorded no matched row.</summary>
    public static string For(AlertDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (!detail.HasFaults)
        {
            return string.Empty;
        }

        var fault = detail.Faults[0];
        var subject = Subject(fault);
        var phrases = FleetAlertRow.SelectSummaryFields(detail, fault)
            .Where(f => f.Value.Length <= MaxValueLength)
            .Select(f => Phrase(f, fault))
            .ToList();

        var sentence = (subject, phrases.Count) switch
        {
            ({ } name, > 0) => $"{name}: {string.Join(", ", phrases)}",
            ({ } name, _) => $"{name} matched the rule",
            (null, > 0) => Capitalise(string.Join(", ", phrases)),
            _ => "The device matched the rule",
        };

        return detail.Faults.Count > 1 ? $"{sentence}, and {detail.Faults.Count - 1} more" : sentence;
    }

    /// <summary>
    /// The port, sensor or service it's about. Null when it's the device
    /// itself, whose name heads the page already.
    /// </summary>
    private static string? Subject(AlertFault fault)
    {
        var names = fault.Identity
            .Where(f => !LibreNmsSchema.IsDeviceIdentity(f.Name))
            .Concat(fault.Descriptions.Where(f => !IsReason(f)))
            .Select(f => f.Value.ReplaceLineEndings(" ").Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();

        var subject = names.Count switch
        {
            0 => null,
            1 => names[0],
            _ => $"{names[0]} ({names[1]})",
        };
        return subject?.Length > MaxSubjectLength ? subject[..(MaxSubjectLength - 1)].TrimEnd() + "…" : subject;
    }

    private static bool IsReason(AlertFaultField field) => string.Equals(field.Name, "status_reason", StringComparison.OrdinalIgnoreCase);

    private static string Phrase(AlertFaultField field, AlertFault fault)
    {
        // "icmp" or "snmp": which check the device stopped answering.
        if (string.Equals(field.Name, "status", StringComparison.OrdinalIgnoreCase)
            && field.Value == "0"
            && fault.Fields.FirstOrDefault(IsReason) is { Value.Length: <= MaxValueLength } reason)
        {
            return $"not responding to {reason.Value.ToUpperInvariant()}";
        }

        // A reading in its own unit, when the row says what kind of sensor it is.
        if (string.Equals(field.Name, "sensor_current", StringComparison.OrdinalIgnoreCase)
            && fault.Fields.FirstOrDefault(f => string.Equals(f.Name, "sensor_class", StringComparison.OrdinalIgnoreCase)) is { } kind)
        {
            return field.Value + Unit(kind.Value);
        }

        return Phrases.TryGetValue(field.Name, out var words) ? words(field.Value) : $"{Words(field.Name)} {field.Value}";
    }

    /// <summary>
    /// The unit alone, after the value as recorded. Reading the value back to
    /// format it would misread "12.5" as 125 where the comma is the decimal
    /// mark: LibreNMS sends some numbers as text, which Core leaves as they came.
    /// </summary>
    private static string Unit(string sensorClass)
    {
        var zero = GraphLegend.FormatSensor(0, sensorClass);
        return zero.StartsWith('0') ? zero.TrimStart('0', '.') : string.Empty;
    }

    /// <summary>"sensor_current" as "current", "ifInOctets_rate" as "in octets rate".</summary>
    private static string Words(string column)
    {
        var prefix = TablePrefixes.FirstOrDefault(p => column.Length > p.Length
            && column.StartsWith(p, StringComparison.Ordinal)
            && (p[^1] == '_' || char.IsUpper(column[p.Length])));
        var name = prefix is null ? column : column[prefix.Length..];

        var words = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] is '_' or '-' or '.')
            {
                words.Append(' ');
                continue;
            }

            if (char.IsUpper(name[i]) && i > 0 && char.IsLower(name[i - 1]))
            {
                words.Append(' ');
            }

            words.Append(char.ToLowerInvariant(name[i]));
        }

        return words.ToString().Trim();
    }

    private static string Duration(string seconds)
    {
        if (!long.TryParse(seconds, NumberStyles.Number, CultureInfo.CurrentCulture, out var total) || total < 0 || total > (long)TimeSpan.MaxValue.TotalSeconds)
        {
            return seconds;
        }

        var time = TimeSpan.FromSeconds(total);
        return time switch
        {
            { TotalDays: >= 1 } => $"{(int)time.TotalDays}d {time.Hours}h",
            { TotalHours: >= 1 } => $"{(int)time.TotalHours}h {time.Minutes}m",
            { TotalMinutes: >= 1 } => $"{(int)time.TotalMinutes}m",
            _ => $"{total}s",
        };
    }

    private static string Capitalise(string text) => char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
}
