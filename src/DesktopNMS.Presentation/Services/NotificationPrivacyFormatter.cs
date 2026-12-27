using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Services;

/// <summary>
/// Redacts device names, alert rule text, CVE IDs and summaries when lock-screen
/// notification privacy is enabled (#750), so Windows, macOS and Linux backends
/// produce identical safe wording.
/// </summary>
public static class NotificationPrivacyFormatter
{
    public const string PrivateBody = "Open DashyNMS to view details.";

    /// <summary>
    /// Formats an alert notification, redacting device/rule/note details when
    /// <paramref name="hideDetails"/> is true.
    /// </summary>
    public static (string Title, string Body, string? Detail, bool CanAcknowledge) FormatAlert(
        PlannedNotification planned,
        bool canAcknowledge,
        bool hideDetails)
    {
        if (!hideDetails)
        {
            return (planned.Title, planned.Body, planned.Detail, canAcknowledge);
        }

        if (planned.Change is not { } change)
        {
            return ("New network alerts", PrivateBody, null, false);
        }

        var title = change.Kind switch
        {
            AlertChangeKind.Recovered => "Alert recovered",
            AlertChangeKind.Acknowledged => "Alert acknowledged",
            AlertChangeKind.Unacknowledged => "Alert returned to active",
            _ => change.Alert.Severity switch
            {
                AlertSeverity.Critical => "Critical alert",
                AlertSeverity.Warning => "Warning alert",
                AlertSeverity.Ok => "OK alert",
                _ => "Network alert",
            },
        };

        // Never expose direct Acknowledge actions on a privacy-redacted toast:
        // the user cannot see which device or rule they would be acknowledging.
        return (title, PrivateBody, null, false);
    }

    /// <summary>
    /// Formats a single firmware advisory notification, redacting device name,
    /// CVE identifier and advisory summary when <paramref name="hideDetails"/> is true.
    /// </summary>
    public static (string Title, string Body, string? Detail) FormatAdvisory(
        string cveId,
        string deviceName,
        AdvisorySeverityInfo severity,
        bool isKev,
        string? summary,
        bool hideDetails)
    {
        if (hideDetails)
        {
            var title = severity.Level switch
            {
                AdvisorySeverityLevel.Critical => "Critical firmware advisory",
                AdvisorySeverityLevel.High => "High firmware advisory",
                AdvisorySeverityLevel.Medium => "Medium firmware advisory",
                AdvisorySeverityLevel.Low => "Low firmware advisory",
                _ => "New firmware advisory",
            };
            return (title, PrivateBody, null);
        }

        var sevText = severity.BaseScore is { } score
            ? $"{severity.SeverityLabel} ({score:0.0})"
            : severity.SeverityLabel;
        var kevSuffix = isKev ? " · CISA KEV" : string.Empty;
        var detail = string.IsNullOrWhiteSpace(summary) ? null : AlertNotificationPlanner.FirstLine(summary);
        return ($"{cveId} on {deviceName}", $"{sevText}{kevSuffix}", detail);
    }

    /// <summary>Formats a collapsed summary notification for multiple newly matched advisories.</summary>
    public static (string Title, string Body, string? Detail) FormatAdvisorySummary(
        int matchCount,
        int distinctDeviceCount,
        int kevCount,
        bool hideDetails)
    {
        if (hideDetails)
        {
            return ("New firmware advisories", PrivateBody, null);
        }

        var deviceWord = distinctDeviceCount == 1 ? "device" : "devices";
        var body = kevCount > 0
            ? $"{matchCount} new advisories across {distinctDeviceCount} {deviceWord} ({kevCount} CISA KEV)."
            : $"{matchCount} new advisories across {distinctDeviceCount} {deviceWord}.";
        return ("New firmware advisories", body, null);
    }
}
