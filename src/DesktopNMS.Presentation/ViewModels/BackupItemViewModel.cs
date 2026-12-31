using System.Globalization;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One device on the Backups page (#870): whether its configuration is backed
/// up, since when, and when it last changed.
/// </summary>
public sealed class BackupItemViewModel : ObservableObject
{
    private readonly Device _device;
    private bool _isSelected;

    public BackupItemViewModel(Device device, DeviceBackupStatus status, DeviceNameStyle style, DateTime nowUtc, TimeSpan overdueAfter)
    {
        _device = device;
        Status = status;
        Name = style.Resolve(device, device.Hostname);
        State = status.StateAt(nowUtc, overdueAfter);
        LastBackupDetail = State switch
        {
            ConfigBackupState.NotFound => "Not on the backup server",
            ConfigBackupState.Ambiguous => "Matches more than one device",
            _ => status.Latest is { } latest ? BackupText.Age(latest.LastSeenUtc, nowUtc) : "Never",
        };
    }

    public DeviceBackupStatus Status { get; }

    public int DeviceId => _device.DeviceId;

    public string Name { get; }

    public string Ip => _device.Ip ?? string.Empty;

    public string Location => _device.Location ?? string.Empty;

    public ConfigBackupState State { get; }

    public string StateText => BackupText.State(State);

    public string StateHint => State switch
    {
        ConfigBackupState.Failed => "The last backup job failed",
        ConfigBackupState.Overdue => "The last backup is older than the limit in Settings",
        ConfigBackupState.Missing => "The backup server has this device but no backup of it",
        ConfigBackupState.Ambiguous => "Several devices on the backup server have this device's address or name, so DashyNMS won't guess which is right",
        ConfigBackupState.NotFound => "No device on the backup server has this device's address or name",
        _ => "Backed up",
    };

    /// <summary>What needs looking at first, for sorting.</summary>
    public int StateOrder => (int)State;

    public bool IsFailed => State == ConfigBackupState.Failed;

    public bool IsWarning => State is ConfigBackupState.Overdue or ConfigBackupState.Missing;

    public bool IsUnmatched => State is ConfigBackupState.Ambiguous or ConfigBackupState.NotFound;

    public bool IsOk => State == ConfigBackupState.Ok;

    public bool HasBackup => Status.Latest is not null;

    /// <summary>The backup server knows which device this is, so it can be asked for a backup.</summary>
    public bool CanBackUp => Status.SourceDeviceId is not null;

    public DateTime? LastBackupUtc => Status.Latest?.LastSeenUtc;

    public string LastBackupText => BackupText.Date(LastBackupUtc);

    /// <summary>How long ago, or why there is no date.</summary>
    public string LastBackupDetail { get; }

    public string LastBackupFullText => LastBackupUtc is null ? LastBackupDetail : $"{LastBackupText}, {LastBackupDetail}";

    public DateTime? ChangedUtc => Status.Latest?.ChangedUtc;

    public string ChangedText => BackupText.Date(ChangedUtc);

    public string TypeText => Status.Latest is { IsText: false } ? "Binary, can't be compared" : "Text, can be compared";

    /// <summary>Ticked for a change to several devices at once.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string SelectionAccessibleName => $"Select {Name}, {StateText}";

    public string OpenAccessibleName => $"Open {Name}";

    /// <summary>What a screen reader calls the row.</summary>
    public override string ToString() => $"{Name}, {StateText}, last backup {LastBackupFullText}";

    public bool Matches(string text) =>
        Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Ip.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Location.Contains(text, StringComparison.OrdinalIgnoreCase)
        || _device.Hostname?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
        || _device.SysName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>A configuration that changed lately, on the Backups page's Recent changes.</summary>
public sealed class ConfigChangeItemViewModel
{
    private readonly BackupItemViewModel _device;

    public ConfigChangeItemViewModel(ConfigChange change, BackupItemViewModel device, DateTime nowUtc)
    {
        Change = change;
        _device = device;
        Age = BackupText.Age(change.Backup.ChangedUtc, nowUtc);
    }

    public ConfigChange Change { get; }

    public int DeviceId => _device.DeviceId;

    public string DeviceName => _device.Name;

    public string Location => _device.Location;

    public DateTime ChangedUtc => Change.Backup.ChangedUtc;

    public string ChangedText => BackupText.Date(ChangedUtc);

    public string Age { get; }

    public DateTime? PreviousUtc => Change.Previous?.ChangedUtc;

    public string PreviousText => BackupText.Date(PreviousUtc);

    public string SeeAccessibleName => $"See what changed on {DeviceName}, {ChangedText}";

    public bool Matches(string text) => _device.Matches(text);

    /// <summary>What a screen reader calls the row.</summary>
    public override string ToString() => $"{DeviceName}, changed {ChangedText}";
}

/// <summary>How the Backups page and its comparisons word states and times.</summary>
internal static class BackupText
{
    public static string State(ConfigBackupState state) => state switch
    {
        ConfigBackupState.Failed => "Failed",
        ConfigBackupState.Overdue => "Overdue",
        ConfigBackupState.Missing => "No backup",
        ConfigBackupState.Ambiguous => "Several matches",
        ConfigBackupState.NotFound => "Not found",
        _ => "OK",
    };

    public static string Date(DateTime? utc) => utc is { } at
        ? DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture)
        : "–";

    public static string Age(DateTime utc, DateTime nowUtc)
    {
        var age = nowUtc - utc;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? Count((int)age.TotalMinutes, "minute") + " ago"
            : age.TotalDays < 1 ? Count((int)age.TotalHours, "hour") + " ago"
            : Count((int)age.TotalDays, "day") + " ago";
    }

    public static string Count(int count, string one) => $"{count:N0} {one}{(count == 1 ? string.Empty : "s")}";
}
