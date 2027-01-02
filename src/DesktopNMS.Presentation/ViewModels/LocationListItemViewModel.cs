using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>One row in the Locations tab - see <see cref="LocationsViewModel"/>.</summary>
public sealed class LocationListItemViewModel : ObservableObject
{
    private int? _memberCount;
    private IReadOnlyList<string> _sharedWith = [];

    public LocationListItemViewModel(
        Location location,
        Action<LocationListItemViewModel> onViewDevices,
        Action<LocationListItemViewModel> onEdit,
        Action<LocationListItemViewModel> onDelete,
        Action<LocationListItemViewModel> onScheduleMaintenance)
    {
        Location = location;
        ViewDevicesCommand = new RelayCommand(() => onViewDevices(this));
        EditCommand = new RelayCommand(() => onEdit(this));
        DeleteCommand = new RelayCommand(() => onDelete(this));
        ScheduleMaintenanceCommand = new RelayCommand(() => onScheduleMaintenance(this), () => MaintenanceUnavailableReason is null);
    }

    public Location Location { get; }

    public string Name => Location.Name;

    // Always four places (#686), so the decimal points line up down the column.
    public string LatitudeText => Location.Latitude?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "-";

    public string LongitudeText => Location.Longitude?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "-";

    public string FixedCoordinatesText => Location.FixedCoordinates ? "Yes" : "No";

    /// <summary>
    /// Both coordinates set and possible - else the location has no pin on the
    /// geographical map. The map's own rule (Core's GeoLocations): 0,0 is what
    /// an unset location often holds, so a location it leaves out is listed
    /// here as needing coordinates (#689).
    /// </summary>
    public bool HasCoordinates =>
        Location is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 }
        && !(Location.Latitude == 0 && Location.Longitude == 0);

    /// <summary>
    /// The Coordinates column's tag (#686): whether the location has a pin,
    /// and whether a device's own reported position can move it.
    /// </summary>
    public string CoordinatesStatus => !HasCoordinates ? "No coordinates" : Location.FixedCoordinates ? "Locked" : "Not locked";

    public string CoordinatesToolTip => !HasCoordinates
        ? "No coordinates, so this location has no pin on the geographical map. Edit it to add them."
        : Location.FixedCoordinates
            ? "Locked: these coordinates stay as set, whatever devices report."
            : "Not locked: a device's own reported position can update these coordinates.";

    public bool IsLocked => HasCoordinates && Location.FixedCoordinates;

    /// <summary>
    /// Other locations with the same coordinates (#686), set by
    /// <see cref="LocationsViewModel"/>: their pins stack on the
    /// geographical map, which usually means coordinates copied by mistake.
    /// </summary>
    public IReadOnlyList<string> SharedWith
    {
        get => _sharedWith;
        set
        {
            if (SetProperty(ref _sharedWith, value))
            {
                OnPropertyChanged(nameof(SharesCoordinates));
                OnPropertyChanged(nameof(SharedToolTip));
                OnPropertyChanged(nameof(NeedsAttention));
            }
        }
    }

    public bool SharesCoordinates => _sharedWith.Count > 0;

    public string? SharedToolTip => SharesCoordinates
        ? $"Same coordinates as {string.Join(", ", _sharedWith.Take(3))}{(_sharedWith.Count > 3 ? $" and {_sharedWith.Count - 3} more" : string.Empty)}: their pins stack on the geographical map."
        : null;

    /// <summary>For the Missing or shared filter: no pin, or one stacked on another's.</summary>
    public bool NeedsAttention => !HasCoordinates || SharesCoordinates;

    /// <summary>Spoken names for the row's actions (#686).</summary>
    public string EditName => $"Edit {Name}";

    public string MoreActionsName => $"More actions for {Name}";

    /// <summary>Null until <see cref="LocationsViewModel"/> resolves it via a separate pass over the device list (not part of the initial location list load).</summary>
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
            }
        }
    }

    public string MemberCountText => MemberCount?.ToString(CultureInfo.InvariantCulture) ?? "...";

    public RelayCommand ViewDevicesCommand { get; }

    public RelayCommand EditCommand { get; }

    public RelayCommand DeleteCommand { get; }

    /// <summary>One maintenance window for the whole location (#838).</summary>
    public RelayCommand ScheduleMaintenanceCommand { get; }

    /// <summary>Why <see cref="ScheduleMaintenanceCommand"/> is off, as its tooltip and for a screen reader; null when it's on.</summary>
    public string? MaintenanceUnavailableReason => MaintenanceScope.UnavailableReason(MaintenanceScopeKind.Location, MemberCount);
}
