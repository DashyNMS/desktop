using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// View model behind the Locations tab: lists every LibreNMS location and
/// lets them be created/edited/deleted. Simpler than <see cref="GroupsViewModel"/>:
/// there is no static/dynamic split (every location is always fully
/// editable) and no membership API - a device counts as "at" a location
/// purely by its own free-text <see cref="Core.Models.Device.Location"/>
/// matching this location's name, so the Devices column is computed with a
/// single device-list fetch rather than one call per row.
/// </summary>
public sealed class LocationsViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly IWindowService _windows;
    private readonly DeviceMonitor _deviceMonitor;
    private readonly ILogger<LocationsViewModel> _logger;

    private bool _hasLoadedOnce;
    private bool _isBusy;
    private string? _errorMessage;
    private string _searchText = string.Empty;
    private bool _showOnlyNeedingAttention;

    public LocationsViewModel(
        ILibreNmsClient client,
        ISessionService session,
        IWindowService windows,
        DeviceMonitor deviceMonitor,
        ILogger<LocationsViewModel> logger)
    {
        _client = client;
        _session = session;
        _windows = windows;
        _deviceMonitor = deviceMonitor;
        _logger = logger;

        Locations = new BatchObservableCollection<LocationListItemViewModel>();
        LocationsView = new FilteredView(Locations);
        LocationsView.Filter = FilterLocation;
        LocationsView.Sort = FilteredView.By<LocationListItemViewModel, string>(i => i.Name, comparer: StringComparer.CurrentCultureIgnoreCase);

        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => _session.IsConnected && !IsBusy);
        AddLocationCommand = new RelayCommand(AddLocation);
        ClearFiltersCommand = new RelayCommand(() =>
        {
            SearchText = string.Empty;
            ShowOnlyNeedingAttention = false;
        });
    }

    public BatchObservableCollection<LocationListItemViewModel> Locations { get; }

    public FilteredView LocationsView { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand AddLocationCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                LocationsView.Refresh();
                OnPropertyChanged(nameof(HasAnyFilterApplied));
                LoadState.UpdateVisibleCount(LocationsView.Count);
            }
        }
    }

    public bool HasAnyFilterApplied => !string.IsNullOrEmpty(SearchText) || _showOnlyNeedingAttention;

    /// <summary>The Missing or shared chip (#686): only locations with no pin, or one stacked on another's.</summary>
    public bool ShowOnlyNeedingAttention
    {
        get => _showOnlyNeedingAttention;
        set
        {
            if (SetProperty(ref _showOnlyNeedingAttention, value))
            {
                OnPropertyChanged(nameof(ShowAll));
                OnPropertyChanged(nameof(HasAnyFilterApplied));
                LocationsView.Refresh();
                LoadState.UpdateVisibleCount(LocationsView.Count);
            }
        }
    }

    /// <summary>The All chip - every location.</summary>
    public bool ShowAll => !_showOnlyNeedingAttention;

    public int MissingCount => Locations.Count(l => !l.HasCoordinates);

    public int SharedCount => Locations.Count(l => l.SharesCoordinates);

    public int NeedsAttentionCount => Locations.Count(l => l.NeedsAttention);

    /// <summary>The page header's summary: "24 locations · 6 without coordinates · 4 sharing coordinates".</summary>
    public string SummaryText
    {
        get
        {
            var parts = new List<string> { Locations.Count == 1 ? "1 location" : $"{Locations.Count} locations" };
            if (MissingCount > 0)
            {
                parts.Add($"{MissingCount} without coordinates");
            }

            if (SharedCount > 0)
            {
                parts.Add($"{SharedCount} sharing coordinates");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool HasLocations => Locations.Count > 0;

    /// <summary>Drives the loading/empty/no-matches split on the grid (issue #16).</summary>
    public ListLoadState LoadState { get; } = new();

    /// <summary>Loads the location list once, lazily, the first time the tab is actually shown - same convention as every other tab.</summary>
    public void OnShown()
    {
        if (_hasLoadedOnce)
        {
            return;
        }

        _hasLoadedOnce = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        LoadState.BeginLoad();

        try
        {
            var locations = await _client.Locations.ListAsync().ConfigureAwait(true);

            using (Locations.BeginBatch())
            {
                Locations.Clear();
                foreach (var location in locations.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
                {
                    Locations.Add(new LocationListItemViewModel(location, ViewDevices, EditLocation, DeleteLocation, ScheduleMaintenance));
                }
            }

            OnPropertyChanged(nameof(HasLocations));

            // After the batch has already filtered the list: re-filter, or the
            // Missing or shared view would miss every shared location (#686).
            MarkSharedCoordinates();
            LocationsView.Refresh();
            LoadState.UpdateVisibleCount(LocationsView.Count);

            // A second pass, not part of the row above: one Devices.ListAsync
            // call, matched client-side against each location's name - there
            // is no bulk "devices per location" endpoint, but unlike Device
            // Groups' per-group membership fetch this only ever costs one
            // request regardless of how many locations there are. Non-fatal
            // on failure - the Devices column just stays at "...".
            try
            {
                var devices = await _client.Devices.ListAsync().ConfigureAwait(true);
                var counts = devices
                    .Where(d => !string.IsNullOrWhiteSpace(d.Location))
                    .GroupBy(d => d.Location!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                foreach (var item in Locations)
                {
                    item.MemberCount = counts.TryGetValue(item.Name, out var count) ? count : 0;
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not load devices to count locations' members");
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load locations");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsBusy = false;
            LoadState.CompleteLoad(Locations.Count, LocationsView.Count);
            OnPropertyChanged(nameof(MissingCount));
            OnPropertyChanged(nameof(SharedCount));
            OnPropertyChanged(nameof(NeedsAttentionCount));
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    /// <summary>
    /// Flags locations that share a coordinate pair, to four decimal places
    /// (about 11 m) as the table shows them (#686): their pins stack on the
    /// geographical map, which usually means coordinates copied by mistake.
    /// Grouped by the shown text itself, so two rows flagged Shared always
    /// read the same and two that read the same are always flagged.
    /// </summary>
    private void MarkSharedCoordinates()
    {
        var byPosition = Locations
            .Where(l => l.HasCoordinates)
            .GroupBy(l => (l.LatitudeText, l.LongitudeText))
            .ToList();

        foreach (var group in byPosition)
        {
            foreach (var item in group)
            {
                item.SharedWith = group.Count() > 1
                    ? group.Where(other => !ReferenceEquals(other, item)).Select(other => other.Name).ToList()
                    : [];
            }
        }
    }

    private void AddLocation()
    {
        if (_windows.ShowAddLocationDialog())
        {
            _ = LoadAsync();
        }
    }

    private void EditLocation(LocationListItemViewModel item)
    {
        if (_windows.ShowEditLocationDialog(item.Location))
        {
            _ = LoadAsync();
        }
    }

    private void ViewDevices(LocationListItemViewModel item) => _windows.ShowDevicesFilteredByLocation(item.Name);

    /// <summary>
    /// Schedules one window for the whole location (#838), then polls so its
    /// devices show as in maintenance as soon as LibreNMS reports it.
    /// </summary>
    private void ScheduleMaintenance(LocationListItemViewModel item)
    {
        if (_windows.ShowScheduleMaintenanceDialog(new MaintenanceScope(MaintenanceScopeKind.Location, item.Location.Id, item.Name)) is not { } message)
        {
            return;
        }

        _windows.ShowInformation("Maintenance scheduled", message);
        _deviceMonitor.RequestMaintenanceRefresh();
    }

    private void DeleteLocation(LocationListItemViewModel item) => _ = DeleteLocationAsync(item);

    private async Task DeleteLocationAsync(LocationListItemViewModel item)
    {
        // Say how many devices lose their location (#686), when that's known yet.
        var affected = item.MemberCount switch
        {
            null => "DashyNMS couldn't count the devices that use it, so some may lose their location. ",
            0 => "No devices use this location. ",
            1 => "1 device uses this location and will have none. ",
            var count => $"{count} devices use this location and will have none. ",
        };

        if (!_windows.Confirm("Delete location", $"Delete the location \"{item.Name}\" from LibreNMS? {affected}Its name and coordinates are removed; the devices themselves stay in LibreNMS. {Confirmations.CannotBeUndone}", "Delete location", destructive: true))
        {
            return;
        }

        try
        {
            await _client.Locations.DeleteAsync(item.Location.Id).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not delete location {LocationName}", item.Name);
            _windows.ShowError("Delete failed", ex.ToUserMessage());
        }
    }

    private bool FilterLocation(object item)
    {
        if (item is not LocationListItemViewModel location)
        {
            return false;
        }

        if (_showOnlyNeedingAttention && !location.NeedsAttention)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(SearchText)
            || location.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
