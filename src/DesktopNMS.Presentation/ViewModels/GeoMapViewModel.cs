using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A device listed under a pin in the Geographical map's details panel.</summary>
public sealed record GeoDeviceRow(int DeviceId, string Name, DeviceState State)
{
    /// <summary>The state in words when it isn't up, so the dot's colour is never the only cue (#689).</summary>
    public string StateText => State == DeviceState.Up ? string.Empty : State.ToString();

    /// <summary>"north-edge-02, Down" - what a screen reader says for the row (#689).</summary>
    public string AccessibleName => $"{Name}, {State}";
}

/// <summary>
/// One location pin on the Geographical map, with how many of its devices
/// are in each state. The pin shows the mix (see <see cref="Views.GeoMapCanvas"/>)
/// rather than just the worst device - a site with two of forty devices down
/// isn't a site that's offline.
/// </summary>
public sealed class GeoPin
{
    public GeoPin(LocationPin location, IReadOnlyList<GeoDeviceRow> devices)
    {
        Location = location;
        Devices = devices;
        World = location.World;
        UpCount = devices.Count(d => d.State == DeviceState.Up);
        DownCount = devices.Count(d => d.State == DeviceState.Down);
        MaintenanceCount = devices.Count(d => d.State == DeviceState.Maintenance);
    }

    public LocationPin Location { get; }

    public string Name => Location.Name;

    public IReadOnlyList<GeoDeviceRow> Devices { get; }

    public int DeviceCount => Devices.Count;

    public int UpCount { get; }

    public int DownCount { get; }

    public int MaintenanceCount { get; }

    /// <summary>Disabled or ignored - not being monitored, so neither up nor down.</summary>
    public int InactiveCount => DeviceCount - UpCount - DownCount - MaintenanceCount;

    public MapPoint World { get; }

    /// <summary>The state that most needs attention, for the location list's dot; <see cref="SummaryText"/> says the same in words.</summary>
    public DeviceState WorstState =>
        DownCount > 0 ? DeviceState.Down :
        MaintenanceCount > 0 ? DeviceState.Maintenance :
        UpCount > 0 ? DeviceState.Up :
        DeviceState.Disabled;

    /// <summary>"40 devices · 2 down · 1 in maintenance"</summary>
    public string SummaryText => string.Join(" · ", Counts([this]));

    /// <summary>"Branch-North, 42 devices, 1 down" - what a screen reader says for the location (#689).</summary>
    public string AccessibleName => Describe([this]);

    /// <summary>
    /// The spoken name of a pin on the map (#689), which may be several
    /// locations drawn as one: "2 locations: Branch-North, Warehouse-1,
    /// 104 devices, 1 down".
    /// </summary>
    public static string Describe(IReadOnlyList<GeoPin> pins)
    {
        var names = string.Join(", ", pins.Select(p => p.Name));
        return $"{(pins.Count == 1 ? names : $"{pins.Count} locations: {names}")}, {string.Join(", ", Counts(pins))}";
    }

    /// <summary>The device total, then each state worth mentioning.</summary>
    internal static IReadOnlyList<string> Counts(IReadOnlyList<GeoPin> pins)
    {
        var devices = pins.Sum(p => p.DeviceCount);
        var parts = new List<string> { $"{devices} {(devices == 1 ? "device" : "devices")}" };

        foreach (var (count, state) in new[]
        {
            (pins.Sum(p => p.DownCount), "down"),
            (pins.Sum(p => p.MaintenanceCount), "in maintenance"),
            (pins.Sum(p => p.InactiveCount), "disabled or ignored"),
        })
        {
            if (count > 0)
            {
                parts.Add($"{count} {state}");
            }
        }

        return parts;
    }

    /// <summary>
    /// Whether a rebuilt pin says nothing new. Polls keep the old instance
    /// then, so the list and pins under the user's focus aren't replaced.
    /// </summary>
    internal bool IsSameAs(GeoPin other) =>
        Location.LocationId == other.Location.LocationId
        && Name == other.Name
        && World == other.World
        && Devices.SequenceEqual(other.Devices);
}

/// <summary>
/// The Maps tab's Geographical map: every LibreNMS location with
/// coordinates as a pin on a real map (OpenStreetMap tiles by default, as
/// LibreNMS's own Leaflet world map uses), for the whole fleet or one device
/// group. Device states come from the shared <see cref="DeviceMonitor"/>
/// poll; the location list from one <c>resources/locations</c> call on
/// first show and on Refresh.
/// </summary>
public sealed class GeoMapViewModel : ObservableObject, IDisposable
{
    private readonly DeviceMonitor _deviceMonitor;
    private readonly ILibreNmsClient _client;
    private readonly IDeviceGroupMembershipService _groupMembership;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly ILogger<GeoMapViewModel> _logger;
    private readonly IUiDispatcher _dispatcher;

    private IReadOnlyList<Device> _devices = Array.Empty<Device>();
    private IReadOnlySet<int> _maintenanceIds = new HashSet<int>();
    private IReadOnlyList<Location>? _locations;
    private bool _hasDevices;

    private IReadOnlyList<GeoPin> _pins = Array.Empty<GeoPin>();
    private IReadOnlyList<GeoPin> _selectedPins = Array.Empty<GeoPin>();
    private MapScopeOption _selectedScope;
    private string _searchText = string.Empty;
    private IReadOnlyList<GeoPin> _listedPins = Array.Empty<GeoPin>();
    private IReadOnlyList<int> _devicesWithoutLocation = Array.Empty<int>();
    private int _devicesMissingCoordinates;
    private bool _reloadLocationsOnShow;
    private bool _isLoading;
    private string? _errorMessage;

    public GeoMapViewModel(
        DeviceMonitor deviceMonitor,
        ILibreNmsClient client,
        IDeviceGroupMembershipService groupMembership,
        IMapTiles tiles,
        ISessionService session,
        ISettingsStore settings,
        IWindowService windows,
        ILogger<GeoMapViewModel> logger)
    {
        _deviceMonitor = deviceMonitor;
        _client = client;
        _groupMembership = groupMembership;
        Tiles = tiles;
        _session = session;
        _settings = settings;
        _windows = windows;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;

        _selectedScope = MapScopes.AllDevices;
        Scopes = new ObservableCollection<MapScopeOption> { _selectedScope };

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _session.IsConnected && !IsLoading);
        FitToViewCommand = new RelayCommand(() => FitToViewRequested?.Invoke(this, EventArgs.Empty));
        OpenDeviceCommand = new RelayCommand(p =>
        {
            if (p is GeoDeviceRow row)
            {
                _windows.ShowDeviceDetail(row.DeviceId);
            }
        });
        OpenAttributionCommand = new RelayCommand(() => _windows.OpenUrl(new Uri("https://www.openstreetmap.org/copyright")));
        ShowInDevicesCommand = new RelayCommand(() =>
        {
            if (_selectedPins.Count > 0)
            {
                _windows.ShowDevicesFilteredByLocations(_selectedPins.Select(p => p.Name).ToList());
            }
        });
        SelectLocationCommand = new RelayCommand(p =>
        {
            if (p is GeoPin pin)
            {
                Select(pin);
            }
        });
        ClearSelectionCommand = new RelayCommand(() => SelectedPins = Array.Empty<GeoPin>());
        FixLocationsCommand = new RelayCommand(() =>
        {
            // Coordinates added there should show on the way back, without a Refresh.
            _reloadLocationsOnShow = true;
            _windows.ShowLocationsNeedingCoordinates();
        });
        ShowDevicesWithoutLocationCommand = new RelayCommand(() => _windows.ShowDevicesByIds(_devicesWithoutLocation));
        ClearFiltersCommand = new RelayCommand(() => SearchText = string.Empty);

        _deviceMonitor.Polled += OnDevicesPolled;
        _groupMembership.Changed += OnGroupMembershipChanged;
        _session.StateChanged += OnSessionStateChanged;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>How to use the map, for the status bar while it's on screen - as the network map does.</summary>
    public const string StatusBarHint = "Scroll to zoom · drag to pan · click a pin for its devices · double-click a merged pin to zoom in";

    public event EventHandler? FitToViewRequested;

    /// <summary>A location was chosen from the list: bring its pin into view if it isn't already.</summary>
    public event EventHandler<GeoPin>? RevealRequested;

    /// <summary>A poll is about to replace rows in the side panel: remember which one has the keyboard focus.</summary>
    public event EventHandler? ListsRebuilding;

    /// <summary>For the canvas to fetch tiles through.</summary>
    public IMapTiles Tiles { get; }

    public ObservableCollection<MapScopeOption> Scopes { get; }

    public MapScopeOption SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (value is not null && SetProperty(ref _selectedScope, value))
            {
                SelectedPins = Array.Empty<GeoPin>();
                Rebuild();
                FitToViewRequested?.Invoke(this, EventArgs.Empty);
                RaiseLoadingState();
            }
        }
    }

    public IReadOnlyList<GeoPin> Pins
    {
        get => _pins;
        private set
        {
            if (SetProperty(ref _pins, value))
            {
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(IsEmpty));
                UpdateListedPins();
            }
        }
    }

    /// <summary>The side list (#689): every location, or those the search matches, ones with devices down first.</summary>
    public IReadOnlyList<GeoPin> ListedPins
    {
        get => _listedPins;
        private set
        {
            if (SetProperty(ref _listedPins, value))
            {
                OnPropertyChanged(nameof(HasNoSearchMatches));
            }
        }
    }

    public bool HasNoSearchMatches => _pins.Count > 0 && _listedPins.Count == 0;

    /// <summary>The clicked pin - or several, when pins drawn as one cluster were clicked together.</summary>
    public IReadOnlyList<GeoPin> SelectedPins
    {
        get => _selectedPins;
        set
        {
            if (SetProperty(ref _selectedPins, value ?? Array.Empty<GeoPin>()))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ShowInDevicesLabel));
                OnPropertyChanged(nameof(SelectionTitle));
                OnPropertyChanged(nameof(SelectionSummary));
                OnPropertyChanged(nameof(IsMergedSelection));
            }
        }
    }

    public bool HasSelection => _selectedPins.Count > 0;

    /// <summary>Several locations drawn as one pin, so each needs its own heading above its devices.</summary>
    public bool IsMergedSelection => _selectedPins.Count > 1;

    public string SelectionTitle => IsMergedSelection ? $"{_selectedPins.Count} locations" : _selectedPins.FirstOrDefault()?.Name ?? string.Empty;

    public string SelectionSummary => HasSelection ? string.Join(" · ", GeoPin.Counts(_selectedPins)) : string.Empty;

    /// <summary>Opens a location from the list.</summary>
    public RelayCommand SelectLocationCommand { get; }

    /// <summary>Back to the list of every location.</summary>
    public RelayCommand ClearSelectionCommand { get; }

    /// <summary>Devices in scope with no pin (#689) - the side panel's warning, with a way to fix it.</summary>
    public bool HasUnplacedDevices => UnplacedCount > 0;

    /// <summary>Some are at a location without usable coordinates, which is fixed in Locations.</summary>
    public bool HasLocationsToFix => _devicesMissingCoordinates > 0;

    /// <summary>Some have no location at all, so nothing in Locations would show them.</summary>
    public bool HasDevicesWithoutLocation => _devicesWithoutLocation.Count > 0;

    public string UnplacedText => $"{UnplacedCount} {(UnplacedCount == 1 ? "device" : "devices")} without coordinates";

    public string UnplacedHint =>
        !HasDevicesWithoutLocation ? "Add coordinates to their location to put them on the map." :
        !HasLocationsToFix ? "Give them a location with coordinates to put them on the map." :
        $"{_devicesMissingCoordinates} at a location without coordinates, {_devicesWithoutLocation.Count} with no location.";

    /// <summary>Opens the Locations tab on the locations that need coordinates.</summary>
    public RelayCommand FixLocationsCommand { get; }

    /// <summary>Lists the devices with no location in the Devices tab.</summary>
    public RelayCommand ShowDevicesWithoutLocationCommand { get; }

    private int UnplacedCount => _devicesMissingCoordinates + _devicesWithoutLocation.Count;

    /// <summary>Opens the Devices tab filtered to the selected location(s) - every location under the pin, when it's a merged one.</summary>
    public RelayCommand ShowInDevicesCommand { get; }

    public string ShowInDevicesLabel => _selectedPins.Count > 1
        ? $"Show these {_selectedPins.Count} locations in Devices"
        : "Show in Devices";

    /// <summary>The tile server in use - the setting, or OpenStreetMap's standard tiles when that's unset or unusable.</summary>
    public string TileTemplate => TileUrlTemplate.Normalise(_settings.Current.MapTileUrl) ?? TileUrlTemplate.Default;

    public bool IsOpenStreetMap => TileUrlTemplate.IsOpenStreetMap(TileTemplate);

    /// <summary>Credit for a non-OpenStreetMap tile server - just which server it is.</summary>
    public string OtherTilesCredit => Uri.TryCreate(TileUrlTemplate.Format(TileTemplate, 0, 0, 0), UriKind.Absolute, out var uri)
        ? $"Map tiles: {uri.Host}"
        : string.Empty;

    /// <summary>"36 locations · 495 devices · 88 without coordinates"</summary>
    public string SummaryText
    {
        get
        {
            if (_pins.Count == 0 && UnplacedCount == 0)
            {
                return string.Empty;
            }

            var devices = _pins.Sum(p => p.DeviceCount);
            var text = $"{_pins.Count} {(_pins.Count == 1 ? "location" : "locations")} · {devices} {(devices == 1 ? "device" : "devices")}";
            return UnplacedCount > 0 ? $"{text} · {UnplacedCount} without coordinates" : text;
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                UpdateListedPins();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                RaiseLoadingState();
            }
        }
    }

    /// <summary>What the map is still waiting for - null once devices, locations and (for a group) membership are all in.</summary>
    public string? LoadingText =>
        !_session.IsConnected || HasError ? null :
        !_hasDevices ? "Loading devices..." :
        _isLoading || _locations is null ? "Loading locations..." :
        _selectedScope.GroupName is not null && !_groupMembership.HasLoaded ? "Loading device groups..." :
        null;

    public bool ShowLoading => LoadingText is not null;

    private void RaiseLoadingState()
    {
        OnPropertyChanged(nameof(LoadingText));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(IsEmpty));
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

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool IsEmpty => !ShowLoading && !HasError && _locations is not null && _hasDevices && _pins.Count == 0;

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand FitToViewCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenAttributionCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public void OnShown()
    {
        _deviceMonitor.Start();
        _groupMembership.EnsureStarted();

        if (!_hasDevices)
        {
            _deviceMonitor.RequestRefresh();
        }

        // Every visit starts with every pin in view (#689).
        FitToViewRequested?.Invoke(this, EventArgs.Empty);

        if (_locations is null || _reloadLocationsOnShow)
        {
            _reloadLocationsOnShow = false;
            _ = LoadLocationsAsync();
        }
    }

    private async Task RefreshAsync()
    {
        _deviceMonitor.RequestRefresh();
        _ = _groupMembership.RefreshAsync();
        await LoadLocationsAsync().ConfigureAwait(true);
    }

    private async Task LoadLocationsAsync()
    {
        if (!_session.IsConnected)
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            _locations = await _client.Locations.ListAsync().ConfigureAwait(true);
            Rebuild();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load locations for the geographical map");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void OnDevicesPolled(object? sender, DevicePollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        _dispatcher.InvokeAsync(() =>
        {
            _devices = result.Devices;
            _maintenanceIds = result.DeviceIdsUnderMaintenance;
            _hasDevices = true;
            Rebuild();
            RaiseLoadingState();
        });
    }

    private void OnGroupMembershipChanged(object? sender, EventArgs e)
    {
        var previousKey = _selectedScope.Key;

        if (MapScopes.Sync(Scopes, _groupMembership.GroupNames))
        {
            _selectedScope = Scopes.FirstOrDefault(s => s.Key == previousKey) ?? Scopes[0];
            OnPropertyChanged(nameof(SelectedScope));
        }

        if (_selectedScope.GroupName is not null)
        {
            Rebuild();
        }

        RaiseLoadingState();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        OnPropertyChanged(nameof(TileTemplate));
        OnPropertyChanged(nameof(IsOpenStreetMap));
        OnPropertyChanged(nameof(OtherTilesCredit));

        // The name style may have changed.
        Rebuild();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        if (!_session.IsConnected)
        {
            _locations = null;
            _devices = Array.Empty<Device>();
            _hasDevices = false;
            UpdateUnplaced(Array.Empty<int>());
            SelectedPins = Array.Empty<GeoPin>();
            Pins = Array.Empty<GeoPin>();
        }

        RaiseLoadingState();
    });

    /// <summary>Cheap (tens of locations), so it simply rebuilds every pin on each poll. The canvas keeps its own view: fitted until the user moves it.</summary>
    private void Rebuild()
    {
        if (_locations is null || !_hasDevices)
        {
            return;
        }

        if (_selectedScope.GroupName is not null && !_groupMembership.HasLoaded)
        {
            // Without membership the group would look empty - wait (the
            // loading overlay says so) until OnGroupMembershipChanged rebuilds.
            Pins = Array.Empty<GeoPin>();
            UpdateUnplaced(Array.Empty<int>());
            RaiseLoadingState();
            return;
        }

        var scoped = _selectedScope.GroupName is { } group
            ? _devices.Where(d => _groupMembership.GroupsFor(d.DeviceId).Contains(group, StringComparer.OrdinalIgnoreCase))
            : _devices;

        var placement = GeoLocations.Build(scoped, _locations);
        var byId = _devices.ToDictionary(d => d.DeviceId);
        var nameStyle = _settings.Current.DeviceNameStyle;

        var pins = placement.Pins.Select(p => new GeoPin(p, p.DeviceIds
                .Select(id => byId[id])
                .Select(d => new GeoDeviceRow(
                    d.DeviceId,
                    nameStyle.Resolve(d, d.Hostname),
                    _maintenanceIds.Contains(d.DeviceId) ? DeviceState.Maintenance : d.State))
                .OrderBy(r => r.State == DeviceState.Down ? 0 : 1)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()))
            .Select(p => _pins.FirstOrDefault(p.IsSameAs) ?? p)
            .ToList();

        if (!pins.SequenceEqual(_pins))
        {
            // Keep the selection across a refresh, matched by location.
            var selectedIds = _selectedPins.Select(p => p.Location.LocationId).ToHashSet();
            var selected = pins.Where(p => selectedIds.Contains(p.Location.LocationId)).ToList();
            ListsRebuilding?.Invoke(this, EventArgs.Empty);
            Pins = pins;
            if (!selected.SequenceEqual(_selectedPins))
            {
                SelectedPins = selected;
            }
        }

        UpdateUnplaced(placement.UnplacedDeviceIds);
    }

    private void UpdateUnplaced(IReadOnlyList<int> deviceIds)
    {
        var ids = deviceIds.ToHashSet();
        _devicesWithoutLocation = _devices.Where(d => d.LocationId is null && ids.Contains(d.DeviceId)).Select(d => d.DeviceId).ToList();
        _devicesMissingCoordinates = ids.Count - _devicesWithoutLocation.Count;
        OnPropertyChanged(nameof(HasUnplacedDevices));
        OnPropertyChanged(nameof(HasLocationsToFix));
        OnPropertyChanged(nameof(HasDevicesWithoutLocation));
        OnPropertyChanged(nameof(UnplacedText));
        OnPropertyChanged(nameof(UnplacedHint));
        OnPropertyChanged(nameof(SummaryText));
    }

    /// <summary>Filters the side list by location name, or by the name of a device there.</summary>
    private void UpdateListedPins()
    {
        var term = _searchText.Trim();
        var listed = _pins
            .Where(p => term.Length == 0
                || p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || p.Devices.Any(d => d.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p.DownCount > 0 ? 0 : 1)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!listed.SequenceEqual(_listedPins))
        {
            ListedPins = listed;
        }

        OnPropertyChanged(nameof(HasNoSearchMatches));
    }

    private void Select(GeoPin pin)
    {
        SelectedPins = new[] { pin };
        RevealRequested?.Invoke(this, pin);
    }

    public void Dispose()
    {
        _deviceMonitor.Polled -= OnDevicesPolled;
        _groupMembership.Changed -= OnGroupMembershipChanged;
        _session.StateChanged -= OnSessionStateChanged;
        _settings.Changed -= OnSettingsChanged;
    }
}
