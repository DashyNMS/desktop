using System;
using DesktopNMS.Core.Models;

namespace DesktopNMS.Services;

/// <summary>What the user clicked on a toast.</summary>
public enum ToastAction
{
    /// <summary>The toast body was clicked: bring the window up and select the alert.</summary>
    Show,

    /// <summary>The "Acknowledge" button was clicked.</summary>
    Acknowledge,

    /// <summary>"Restart to update" on the update-ready toast.</summary>
    InstallUpdate,

    /// <summary>Open Settings, Updates for release and installation options.</summary>
    OpenUpdates,

    /// <summary>Open Devices › Vulnerabilities for a newly matched advisory (#750).</summary>
    OpenAdvisory,
}

/// <summary>A toast activation, marshalled onto the UI thread by the app.</summary>
public sealed class ToastActionRequest : EventArgs
{
    public ToastActionRequest(ToastAction action, AlertKey? alert)
        : this(action, alert, advisoryScopeKey: null, advisoryDeviceId: null, advisoryCveId: null)
    {
    }

    private ToastActionRequest(
        ToastAction action,
        AlertKey? alert,
        string? advisoryScopeKey,
        int? advisoryDeviceId,
        string? advisoryCveId)
    {
        Action = action;
        Alert = alert;
        AdvisoryScopeKey = advisoryScopeKey;
        AdvisoryDeviceId = advisoryDeviceId;
        AdvisoryCveId = advisoryCveId;
    }

    /// <summary>Creates an advisory click request scoped to the account/connection that raised it.</summary>
    public static ToastActionRequest ForAdvisory(string? scopeKey, int? deviceId = null, string? cveId = null) =>
        new(ToastAction.OpenAdvisory, alert: null, scopeKey, deviceId, cveId);

    public ToastAction Action { get; }

    /// <summary>
    /// The alert or fault the toast was about - "fault:12", never a bare id,
    /// so a toast from before LibreNMS 26.10 can't act on an unrelated fault
    /// (DashyNMS/core#5). Null for toasts that are not about a specific alert.
    /// </summary>
    public AlertKey? Alert { get; }

    /// <summary>The account/connection scope key that produced an advisory notification (#750).</summary>
    public string? AdvisoryScopeKey { get; }

    /// <summary>The affected device ID for a single-match advisory notification, or null for a summary.</summary>
    public int? AdvisoryDeviceId { get; }

    /// <summary>The affected CVE identifier for a single-match advisory notification, or null for a summary.</summary>
    public string? AdvisoryCveId { get; }
}
