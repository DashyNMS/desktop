using System.Collections.ObjectModel;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>The device group and location a page about devices can be narrowed to: Dependencies and its map, Ports and Wireless.</summary>
public sealed class DeviceScope : ObservableObject
{
    private static readonly MapScopeOption AllLocations = new("all", "All locations", null);

    private readonly IDeviceGroupMembershipService _membership;
    private readonly Action _changed;
    private MapScopeOption _group = MapScopes.AllDevices;
    private MapScopeOption _location = AllLocations;

    public DeviceScope(IDeviceGroupMembershipService membership, Action changed)
    {
        _membership = membership;
        _changed = changed;
        Groups = [_group];
        Locations = [_location];
        ResetCommand = new RelayCommand(Reset);
    }

    public ObservableCollection<MapScopeOption> Groups { get; }

    public ObservableCollection<MapScopeOption> Locations { get; }

    public RelayCommand ResetCommand { get; }

    public MapScopeOption SelectedGroup
    {
        get => _group;
        set
        {
            // A combo box writes null while its list is being changed.
            if (value is not null && SetProperty(ref _group, value))
            {
                RaiseChanged();
            }
        }
    }

    public MapScopeOption SelectedLocation
    {
        get => _location;
        set
        {
            if (value is not null && SetProperty(ref _location, value))
            {
                RaiseChanged();
            }
        }
    }

    public int ActiveCount => (_group.GroupName is null ? 0 : 1) + (_location.GroupName is null ? 0 : 1);

    public bool IsActive => ActiveCount > 0;

    public string FiltersButtonName => IsActive ? $"Filters, {ActiveCount} active" : "Filters";

    /// <summary>A group looks empty until who belongs to it has loaded.</summary>
    public bool IsWaitingForGroups => _group.GroupName is not null && !_membership.HasLoaded;

    public bool Includes(DependencyItemViewModel item) => Includes(item.DeviceId, item.Location);

    public bool Includes(int deviceId, string? location) =>
        (_group.GroupName is not { } group || _membership.GroupsFor(deviceId).Contains(group))
        && (_location.GroupName is not { } wanted || string.Equals(location?.Trim(), wanted, StringComparison.OrdinalIgnoreCase));

    public void Reset()
    {
        SelectedGroup = MapScopes.AllDevices;
        SelectedLocation = AllLocations;
    }

    /// <summary>Lists the groups and locations there are now. One that has gone stops narrowing anything.</summary>
    internal void Sync(IReadOnlyCollection<Device> devices)
    {
        Sync(Groups, _membership.GroupNames, ref _group, nameof(SelectedGroup), keepWhenMissing: !_membership.HasLoaded);
        var locations = devices.Select(d => d.Location?.Trim()).OfType<string>().Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        Sync(Locations, locations, ref _location, nameof(SelectedLocation), keepWhenMissing: devices.Count == 0);
    }

    private void Sync(ObservableCollection<MapScopeOption> options, IReadOnlyList<string> names, ref MapScopeOption selected, string property, bool keepWhenMissing)
    {
        if (keepWhenMissing)
        {
            return;
        }

        var key = selected.Key;
        if (!MapScopes.Sync(options, names))
        {
            return;
        }

        selected = options.FirstOrDefault(o => o.Key == key) ?? options[0];

        // The combo box emptied itself while its list changed, so it's told even when this is the same choice.
        OnPropertyChanged(property);
        RaiseActive();
    }

    private void RaiseChanged()
    {
        RaiseActive();
        _changed();
    }

    private void RaiseActive()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(FiltersButtonName));
    }
}
