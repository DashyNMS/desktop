using System.Globalization;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core;

namespace DesktopNMS.ViewModels;

/// <summary>One row in a device's alert history (<c>/api/v0/logs/alertlog</c>).</summary>
public sealed class AlertLogItemViewModel : ExpandableAlertRow
{
    private readonly AlertLogEntry _entry;
    private readonly AlertRule? _rule;
    private readonly bool _serverTimestampsAreUtc;

    public AlertLogItemViewModel(AlertLogEntry entry, AlertRule? rule, AlertDetail detail, bool serverTimestampsAreUtc)
        : base(detail)
    {
        _entry = entry;
        _rule = rule;
        _serverTimestampsAreUtc = serverTimestampsAreUtc;
        Sentence = AlertSentence.For(detail);
    }

    public int Id => _entry.Id;

    public int RuleId => _entry.RuleId;

    /// <summary>What the Time column sorts by: its text would order by day of the month.</summary>
    public DateTime? Local => _entry.TimeLogged is { } t ? ServerTime.ToLocal(t, _serverTimestampsAreUtc) : null;

    public string TimeText => Local?.ToString("dd MMM HH:mm:ss", CultureInfo.InvariantCulture) ?? "-";

    public string RuleName => _rule?.Name ?? $"Rule {_entry.RuleId}";

    public AlertSeverity Severity => _rule?.Severity ?? AlertSeverity.Unknown;

    public string SeverityText => Severity == AlertSeverity.Unknown ? "-" : Severity.ToDisplayString();

    public AlertState State => _entry.State;

    /// <summary>As the network Alert log words it: an entry says what happened then, not what's active now.</summary>
    public string StateText => State == AlertState.Active ? "Alerted" : State.ToDisplayString();

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    public bool IsAlertedState => State is AlertState.Active or AlertState.Worse;

    public bool IsRecoveredState => State == AlertState.Recovered;

    public bool IsAcknowledgedState => State == AlertState.Acknowledged;

    /// <summary>What happened, in words: "Eth1/7: 18 inbound errors/s" (#690). Empty when LibreNMS recorded no detail.</summary>
    public string Sentence { get; }

    protected override string ExpandSubject => $"{RuleName}, {TimeText}";

    /// <summary>
    /// The matched row's columns as LibreNMS recorded them, for the CSV export.
    /// Empty when there's no detail for this entry (older rows, or a rule with
    /// no matched-row data).
    /// </summary>
    public string DetailText
    {
        get
        {
            if (!Detail.HasFaults)
            {
                return string.Empty;
            }

            var fault = Detail.Faults[0];
            var fields = fault.PrimaryFields.Count > 0 ? fault.PrimaryFields : fault.Fields;
            var suffix = fields.Count > 0 ? " - " + string.Join(", ", fields.Select(f => $"{f.Name} = {f.Value}")) : string.Empty;
            var more = Detail.Faults.Count > 1 ? $" (+{Detail.Faults.Count - 1} more)" : string.Empty;

            return fault.Title + suffix + more;
        }
    }
}
