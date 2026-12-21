using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>A minimum CVSS severity option in Settings › Notifications › Firmware advisories (#750).</summary>
public sealed record AdvisoryMinimumSeverityOption(AdvisorySeverityLevel Value, string Label, string Description)
{
    public override string ToString() => Label;
}

/// <summary>Settings › Notifications controls for opt-in firmware advisory notifications and lock-screen privacy (#750).</summary>
public sealed partial class SettingsViewModel
{
    private IAdvisoryNotificationPreferencesStore? _advisoryNotificationStore;
    private IAdvisoryService? _advisories;
    private AdvisoryNotificationOptions _advisoryNotificationDraft = AdvisoryNotificationOptions.Default;

    public IReadOnlyList<AdvisoryMinimumSeverityOption> AdvisorySeverityOptions { get; } = new[]
    {
        new AdvisoryMinimumSeverityOption(AdvisorySeverityLevel.Critical, "Critical only", "Notify only for newly matched CVEs rated Critical (CVSS 9.0+)."),
        new AdvisoryMinimumSeverityOption(AdvisorySeverityLevel.High, "High & Critical", "Notify for newly matched High and Critical CVEs (CVSS 7.0+)."),
        new AdvisoryMinimumSeverityOption(AdvisorySeverityLevel.Medium, "Medium & above", "Notify for newly matched Medium, High and Critical CVEs (CVSS 4.0+)."),
        new AdvisoryMinimumSeverityOption(AdvisorySeverityLevel.Low, "All severities", "Notify for every newly matched CVE regardless of CVSS score."),
    };

    private void InitialiseAdvisoryNotifications(
        IAdvisoryNotificationPreferencesStore? store,
        IAdvisoryService? advisories)
    {
        _advisoryNotificationStore = store;
        _advisories = advisories;
        _advisoryNotificationDraft = (store?.Current ?? AdvisoryNotificationOptions.Default).Normalise();
    }

    /// <summary>True when vulnerability checks are currently enabled for this LibreNMS connection.</summary>
    public bool IsVulnerabilityCheckingEnabled => _advisories?.IsEnabled ?? false;

    /// <summary>Shows a subtle prompt when the user opts into advisory alerts while vulnerability checks are still off.</summary>
    public bool ShowVulnerabilityChecksDisabledHint => AdvisoryNotificationsEnabled && !IsVulnerabilityCheckingEnabled;

    public bool AdvisoryNotificationsEnabled
    {
        get => _advisoryNotificationDraft.Enabled;
        set
        {
            if (_advisoryNotificationDraft.Enabled == value)
            {
                return;
            }

            _advisoryNotificationDraft = _advisoryNotificationDraft with { Enabled = value };
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowVulnerabilityChecksDisabledHint));
        }
    }

    public AdvisoryMinimumSeverityOption SelectedAdvisoryMinimumSeverity
    {
        get => AdvisorySeverityOptions.FirstOrDefault(o => o.Value == _advisoryNotificationDraft.MinimumSeverity)
            ?? AdvisorySeverityOptions[1];
        set
        {
            if (value is null || _advisoryNotificationDraft.MinimumSeverity == value.Value)
            {
                return;
            }

            _advisoryNotificationDraft = _advisoryNotificationDraft with { MinimumSeverity = value.Value };
            OnPropertyChanged();
        }
    }

    public bool AdvisoryNotificationsKevOnly
    {
        get => _advisoryNotificationDraft.KevOnly;
        set
        {
            if (_advisoryNotificationDraft.KevOnly == value)
            {
                return;
            }

            _advisoryNotificationDraft = _advisoryNotificationDraft with { KevOnly = value };
            OnPropertyChanged();
        }
    }

    public bool HideNotificationDetailsOnLockScreen
    {
        get => _advisoryNotificationDraft.HideDetailsOnLockScreen;
        set
        {
            if (_advisoryNotificationDraft.HideDetailsOnLockScreen == value)
            {
                return;
            }

            _advisoryNotificationDraft = _advisoryNotificationDraft with { HideDetailsOnLockScreen = value };
            OnPropertyChanged();
        }
    }

    private int CountPendingAdvisoryNotificationChanges()
    {
        var baseline = (_advisoryNotificationStore?.Current ?? AdvisoryNotificationOptions.Default).Normalise();
        var count = 0;
        if (baseline.Enabled != _advisoryNotificationDraft.Enabled) count++;
        if (baseline.MinimumSeverity != _advisoryNotificationDraft.MinimumSeverity) count++;
        if (baseline.KevOnly != _advisoryNotificationDraft.KevOnly) count++;
        if (baseline.HideDetailsOnLockScreen != _advisoryNotificationDraft.HideDetailsOnLockScreen) count++;
        return count;
    }

    private void ApplyAdvisoryNotifications()
    {
        _advisoryNotificationStore?.Save(_advisoryNotificationDraft);
    }

    private void RevertAdvisoryNotifications()
    {
        _advisoryNotificationDraft = (_advisoryNotificationStore?.Current ?? AdvisoryNotificationOptions.Default).Normalise();
    }
}
