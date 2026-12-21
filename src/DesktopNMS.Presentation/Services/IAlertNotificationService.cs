using DesktopNMS.Core.Models;

namespace DesktopNMS.Services;

/// <summary>A platform-independent newly matched firmware advisory notification (#750).</summary>
public sealed record AdvisoryNotification(
    string Id,
    string Title,
    string Body,
    string? Detail,
    AlertSeverity Severity,
    bool Persistent,
    bool PlaySound,
    string ScopeKey,
    int? DeviceId,
    string? CveId,
    bool HideDetailsOnLockScreen = false);

/// <summary>Turns alert and advisory changes into native desktop notifications.</summary>
public interface IAlertNotificationService
{
    /// <summary>Raised when the user clicks a toast or one of its buttons.</summary>
    event EventHandler<ToastActionRequest>? ActionRequested;

    /// <summary>Decides which of the changes deserve a toast, and shows them.</summary>
    void Handle(AlertPollResult result);

    /// <summary>Shows a newly matched firmware advisory notification (#750).</summary>
    void ShowAdvisory(AdvisoryNotification notification) { }

    /// <summary>Removes advisory notifications from the notification centre without touching alert toasts.</summary>
    void WithdrawAdvisoryNotifications() { }

    /// <summary>Shows a sample toast so the user can see what a severity's settings look like.</summary>
    void ShowPreview(AlertSeverity severity);

    /// <summary>Removes DashyNMS toasts from the notification centre.</summary>
    void ClearHistory();
}
