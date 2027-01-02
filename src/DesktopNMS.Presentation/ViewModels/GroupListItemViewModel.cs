using System;
using System.Globalization;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>One row in the Groups tab - see <see cref="GroupsViewModel"/>.</summary>
public sealed class GroupListItemViewModel : ObservableObject
{
    private int? _memberCount;

    public GroupListItemViewModel(
        DeviceGroup group,
        Action<GroupListItemViewModel> onViewDevices,
        Action<GroupListItemViewModel> onEdit,
        Action<GroupListItemViewModel> onDelete,
        Action<GroupListItemViewModel> onRediscover,
        Action<GroupListItemViewModel> onScheduleMaintenance)
    {
        Group = group;
        ViewDevicesCommand = new RelayCommand(() => onViewDevices(this));
        EditCommand = new RelayCommand(() => onEdit(this), () => CanEdit);
        DeleteCommand = new RelayCommand(() => onDelete(this));
        ScheduleMaintenanceCommand = new RelayCommand(() => onScheduleMaintenance(this), () => MaintenanceUnavailableReason is null);
        RediscoverCommand = new RelayCommand(() => onRediscover(this));
    }

    public DeviceGroup Group { get; }

    public string Name => Group.Name;

    public string? Description => Group.Description;

    /// <summary>Either type can be edited (#116), but only one the server names: see <see cref="DeviceGroup.IsEditableAsStatic"/>.</summary>
    public bool CanEdit => Group.IsEditableAsStatic || Group.IsDynamic;

    public string TypeText => Group.Type switch
    {
        { } t when string.Equals(t, "static", StringComparison.OrdinalIgnoreCase) => "Static",
        { } t when string.Equals(t, "dynamic", StringComparison.OrdinalIgnoreCase) => "Dynamic",
        _ => "Unknown",
    };

    /// <summary>A human-readable rendering of <see cref="DeviceGroup.Rules"/> - see <see cref="DeviceGroupRuleFormatter"/>. Null for a static group, or if the rules JSON could not be parsed.</summary>
    public string? Pattern => DeviceGroupRuleFormatter.Format(Group.Rules);

    public bool IsStatic => TypeText == "Static";

    public bool IsDynamic => TypeText == "Dynamic";

    /// <summary>
    /// The Pattern column (#685): a dynamic group's rule, or for a static one
    /// how its members were chosen, so the column is never blank.
    /// </summary>
    public string PatternText => Pattern is { Length: > 0 } pattern
        ? pattern
        : IsStatic
            ? MemberCount is { } count ? $"Chosen manually ({(count == 1 ? "1 device" : $"{count} devices")})" : "Chosen manually"
            : "No rule";

    /// <summary>There's a rule to copy - the More menu's Copy pattern.</summary>
    public bool HasPattern => !string.IsNullOrWhiteSpace(Pattern);

    /// <summary>The Type tag's tooltip: how the group gets its devices.</summary>
    public string TypeToolTip => IsDynamic
        ? "Dynamic: LibreNMS adds every device that matches its conditions."
        : IsStatic
            ? "Static: you choose its devices."
            : "LibreNMS doesn't say how this group gets its devices, so it can't be edited here.";

    /// <summary>Spoken names for the row's actions (#685).</summary>
    public string EditName => $"Edit {Name}";

    public string MoreActionsName => $"More actions for {Name}";

    /// <summary>Null until <see cref="GroupsViewModel"/> resolves it via a separate bounded-concurrency fetch (not part of the initial group list load).</summary>
    public int? MemberCount
    {
        get => _memberCount;
        set
        {
            if (SetProperty(ref _memberCount, value))
            {
                OnPropertyChanged(nameof(MemberCountText));
                OnPropertyChanged(nameof(MaintenanceUnavailableReason));
                ScheduleMaintenanceCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(PatternText));
            }
        }
    }

    public string MemberCountText => MemberCount?.ToString(CultureInfo.InvariantCulture) ?? "...";

    public RelayCommand ViewDevicesCommand { get; }

    public RelayCommand EditCommand { get; }

    public RelayCommand DeleteCommand { get; }

    /// <summary>One maintenance window for the whole group (#838).</summary>
    public RelayCommand ScheduleMaintenanceCommand { get; }

    /// <summary>Why <see cref="ScheduleMaintenanceCommand"/> is off, as its tooltip and for a screen reader; null when it's on.</summary>
    public string? MaintenanceUnavailableReason => MaintenanceScope.UnavailableReason(MaintenanceScopeKind.Group, MemberCount);

    /// <summary>Rediscovers every device currently in this group - works for either group type, since it only needs the member device ids, not the rules.</summary>
    public RelayCommand RediscoverCommand { get; }
}
