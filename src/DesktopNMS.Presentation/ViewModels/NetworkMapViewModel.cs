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

/// <summary>
/// One device on the network map. Position is mutable (layout, and the user
/// dragging it); everything else is refreshed from each device poll. Plain
/// data, not INotifyPropertyChanged: <see cref="Views.NetworkMapCanvas"/>
/// draws the whole map itself and redraws when told to.
/// </summary>
public sealed class MapNode : ObservableObject
{
    private string _name = string.Empty;
    private DeviceState _state = DeviceState.Down;
    private string? _ip;
    private string? _location;
    private string? _hardware;
    private int _connectionCount;

    public MapNode(int deviceId)
    {
        DeviceId = deviceId;
    }

    public int DeviceId { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(OpenAccessibleName));
            }
        }
    }

    /// <summary>The last change of status, for the map to show happening (#834).</summary>
    public DeviceStateChange? StateChange { get; private set; }

    private bool _hasStatus;

    /// <summary>Sets the status from a poll. The first one isn't a change: until then a node only looks down.</summary>
    internal void Refresh(DeviceState state)
    {
        StateChange = DeviceStateChange.Between(_state, state, _hasStatus, StateChange);
        _hasStatus = true;
        State = state;
    }

    /// <summary>Takes over from the node that stood for the same device, so a change arriving with a new layout is still a change.</summary>
    internal void CarryOnFrom(MapNode previous)
    {
        (_state, _hasStatus, StateChange) = (previous._state, previous._hasStatus, previous.StateChange);
    }

    public DeviceState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsAlerting));
                OnPropertyChanged(nameof(IsUp));
                OnPropertyChanged(nameof(IsDown));
                OnPropertyChanged(nameof(IsMaintenance));
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public string? Ip
    {
        get => _ip;
        set
        {
            if (SetProperty(ref _ip, value))
            {
                OnPropertyChanged(nameof(SecondaryDetail));
                OnPropertyChanged(nameof(AddressOrMac));
            }
        }
    }

    public string? Location
    {
        get => _location;
        set
        {
            if (SetProperty(ref _location, value))
            {
                OnPropertyChanged(nameof(SecondaryDetail));
                OnPropertyChanged(nameof(LocationOrView));
            }
        }
    }

    public string? Hardware
    {
        get => _hardware;
        set => SetProperty(ref _hardware, value);
    }

    public int ConnectionCount
    {
        get => _connectionCount;
        set => SetProperty(ref _connectionCount, value);
    }

    /// <summary>Set for a switch neighbour from a Neighbours view (#55) rather than a LibreNMS device - its <see cref="DeviceId"/> is then a negative id of the map's own (see <see cref="Neighbours.NodeId"/>).</summary>
    public Neighbour? Neighbour { get; init; }

    /// <summary>The view that put it on the map - where double-clicking it opens.</summary>
    public string? NeighbourViewId { get; init; }

    public string? NeighbourViewName { get; init; }

    public bool IsNeighbour => Neighbour is not null;

    public bool IsAlerting => State == DeviceState.Down;

    public bool IsUp => State == DeviceState.Up;

    public bool IsDown => State == DeviceState.Down;

    public bool IsMaintenance => State == DeviceState.Maintenance;

    public string StateText => IsNeighbour
        ? State switch
        {
            DeviceState.Up => "Up",
            DeviceState.Down => "Down",
            _ => "Unknown",
        }
        : State switch
        {
            DeviceState.Up => "Up",
            DeviceState.Down => "Down",
            DeviceState.Maintenance => "Maintenance",
            DeviceState.Disabled => "Disabled",
            DeviceState.Ignored => "Ignored",
            _ => "Unknown",
        };

    /// <summary>Compact address and location (or neighbour details) for the map hover card (#675).</summary>
    public string SecondaryDetail => IsNeighbour
        ? string.Join(" · ", new[] { Neighbour?.Description, Neighbour?.Mac }.Where(s => !string.IsNullOrWhiteSpace(s)))
        : string.Join(" · ", new[] { Ip, Location }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string AddressOrMac => IsNeighbour
        ? (string.IsNullOrWhiteSpace(Neighbour?.Mac) ? "–" : Neighbour.Mac)
        : (string.IsNullOrWhiteSpace(Ip) ? "–" : Ip);

    public string LocationOrView => IsNeighbour
        ? (string.IsNullOrWhiteSpace(NeighbourViewName) ? "Neighbour" : NeighbourViewName)
        : (string.IsNullOrWhiteSpace(Location) ? "–" : Location);

    public string OpenAccessibleName => $"Open {Name}";

    public double X { get; set; }

    public double Y { get; set; }
}

/// <summary>A connection on the map - one line between two nodes, however many cables it stands for.</summary>
public sealed class MapEdge
{
    public MapEdge(MapNode a, MapNode b, TopologyEdge source)
    {
        A = a;
        B = b;
        Source = source;
    }

    public MapNode A { get; }

    public MapNode B { get; }

    public TopologyEdge Source { get; }

    public int LinkCount => Source.LinkCount;

    /// <summary>
    /// Either end is down - drawn dotted, so a link to something that's
    /// gone offline reads differently from a working one. Maintenance and
    /// disabled devices aren't "down" here: the first is still up, and the
    /// second isn't polled, so there's no telling.
    /// </summary>
    public bool IsToOfflineDevice => A.State == DeviceState.Down || B.State == DeviceState.Down;

    public bool Touches(MapNode node) => ReferenceEquals(A, node) || ReferenceEquals(B, node);
}

/// <summary>An entry in the scope picker - the whole fleet, or one device group.</summary>
public sealed record MapScopeOption(string Key, string DisplayName, string? GroupName)
{
    public override string ToString() => DisplayName;
}

/// <summary>The "All devices / each device group" scope list both maps share.</summary>
public static class MapScopes
{
    public static MapScopeOption AllDevices { get; } = new("all", "All devices", null);

    /// <summary>
    /// Brings the list in line with the current group names (after
    /// <see cref="AllDevices"/>). Only touches it when the groups actually
    /// changed - clearing it would momentarily remove a selected group.
    /// Returns true if it changed, so the caller can re-select by key.
    /// </summary>
    public static bool Sync(ObservableCollection<MapScopeOption> scopes, IReadOnlyList<string> groupNames)
    {
        if (scopes.Skip(1).Select(s => s.GroupName).SequenceEqual(groupNames))
        {
            return false;
        }

        while (scopes.Count > 1)
        {
            scopes.RemoveAt(scopes.Count - 1);
        }

        foreach (var name in groupNames)
        {
            scopes.Add(new MapScopeOption("group:" + name, name, name));
        }

        return true;
    }
}

/// <summary>One line in the selected device's connection list: "Gi1/0/48 → sw-core-02 (1/1/1)".</summary>
public sealed class MapConnectionItem
{
    public MapConnectionItem(MapNode neighbour, string? localPort, string? remotePort)
    {
        Neighbour = neighbour;
        LocalPort = localPort ?? "?";
        RemotePort = remotePort ?? "?";
    }

    public MapNode Neighbour { get; }

    public string NeighbourName => Neighbour.Name;

    public string LocalPort { get; }

    public string RemotePort { get; }
}

/// <summary>
/// The Maps tab's Network map (issue #56): LibreNMS's discovered LLDP/CDP links drawn as a
/// network map, for the whole fleet or one device group. Nodes are coloured
/// by device up/down state from the shared <see cref="DeviceMonitor"/> poll;
/// links come from one fleet-wide <c>resources/links</c> call, re-fetched on
/// Refresh and when the tab is shown again after a while. Devices LibreNMS
/// monitors appear, plus the neighbours of Neighbours views set to show on it (see
/// <see cref="ShowNeighbours"/>) - other neighbours it doesn't monitor are
/// left out. Positions are auto-laid-out, then remembered per scope (and per
/// server) once laid out or dragged, until Reset layout.
/// </summary>
public sealed class NetworkMapViewModel : ObservableObject, IDisposable
{
    /// <summary>How stale the link list can get before showing the tab again re-fetches it - links change far less often than device state.</summary>
    private static readonly TimeSpan LinksMaxAge = TimeSpan.FromMinutes(10);

    private readonly DeviceMonitor _deviceMonitor;
    private readonly ILibreNmsClient _client;
    private readonly IFleetLinks _fleetLinks;
    private readonly IDeviceGroupMembershipService _groupMembership;
    private readonly IMapLayoutStore _layouts;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly ILogger<NetworkMapViewModel> _logger;
    private readonly INeighbourDirectory _neighbourDirectory;
    private readonly IUiDispatcher _dispatcher;

    private IReadOnlyList<Device> _devices = Array.Empty<Device>();
    private IReadOnlySet<int> _maintenanceIds = new HashSet<int>();
    private IReadOnlyList<NetworkLink>? _links;
    private IReadOnlyDictionary<int, string>? _portNames;
    private DateTimeOffset _linksFetchedAt;
    private bool _hasDevices;

    private IReadOnlyList<MapNode> _nodes = Array.Empty<MapNode>();
    private IReadOnlyList<MapEdge> _edges = Array.Empty<MapEdge>();
    private MapScopeOption _selectedScope;
    private MapNode? _selectedNode;
    private MapNode? _hoveredNode;
    private bool _isListView;
    private int _zoomPercent = 100;
    private bool _allLabelsVisible = true;
    private int _hiddenLabelCount;
    private bool _showUnlinkedDevices;
    private bool _showNeighbours = true;
    private NeighbourSnapshot? _neighbours;
    private string _mapViewsSignature = string.Empty;
    private string _searchText = string.Empty;
    private bool _isLoading;
    private string? _errorMessage;
    private int _renderVersion;

    /// <summary>Guards against an older layout (e.g. for a scope since switched away from) landing after a newer one.</summary>
    private int _buildVersion;

    public NetworkMapViewModel(
        DeviceMonitor deviceMonitor,
        ILibreNmsClient client,
        IDeviceGroupMembershipService groupMembership,
        IMapLayoutStore layouts,
        ISessionService session,
        ISettingsStore settings,
        IWindowService windows,
        INeighbourDirectory neighbourDirectory,
        IFleetLinks fleetLinks,
        ILogger<NetworkMapViewModel> logger)
    {
        _deviceMonitor = deviceMonitor;
        _client = client;
        _groupMembership = groupMembership;
        _layouts = layouts;
        _session = session;
        _settings = settings;
        _windows = windows;
        _neighbourDirectory = neighbourDirectory;
        _fleetLinks = fleetLinks;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;

        _selectedScope = MapScopes.AllDevices;
        Scopes = new ObservableCollection<MapScopeOption> { _selectedScope };

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _session.IsConnected && !IsLoading);
        ResetLayoutCommand = new RelayCommand(ResetLayout);
        FitToViewCommand = new RelayCommand(() => FitToViewRequested?.Invoke(this, EventArgs.Empty));
        ZoomInCommand = new RelayCommand(() => ZoomInRequested?.Invoke(this, EventArgs.Empty));
        ZoomOutCommand = new RelayCommand(() => ZoomOutRequested?.Invoke(this, EventArgs.Empty));
        OpenSelectedDeviceCommand = new RelayCommand(OpenSelectedDevice);
        OpenNodeCommand = new RelayCommand(p =>
        {
            if (p is MapNode node)
            {
                OpenDevice(node);
            }
        });
        ClearSelectionCommand = new RelayCommand(() => SelectedNode = null);
        SelectNeighbourCommand = new RelayCommand(p =>
        {
            if (p is MapConnectionItem item)
            {
                SelectedNode = item.Neighbour;
                if (IsMapView)
                {
                    CenterOnRequested?.Invoke(this, item.Neighbour);
                }
            }
        });
        ClearFiltersCommand = new RelayCommand(() => SearchText = string.Empty);

        _mapViewsSignature = MapViewsSignature(settings.Current);
        _deviceMonitor.Polled += OnDevicesPolled;
        _settings.Changed += OnSettingsChanged;
        _groupMembership.Changed += OnGroupMembershipChanged;
        _session.StateChanged += OnSessionStateChanged;
    }

    /// <summary>Asks the view to fit the whole map in the window - after a new scope is laid out, or from the toolbar.</summary>
    public event EventHandler? FitToViewRequested;

    /// <summary>Asks the view to zoom the map canvas in one step (#675).</summary>
    public event EventHandler? ZoomInRequested;

    /// <summary>Asks the view to zoom the map canvas out one step (#675).</summary>
    public event EventHandler? ZoomOutRequested;

    /// <summary>Asks the view to bring a node into the centre - search hits and neighbour clicks.</summary>
    public event EventHandler<MapNode>? CenterOnRequested;

    public ObservableCollection<MapScopeOption> Scopes { get; }

    public MapScopeOption SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (value is not null && SetProperty(ref _selectedScope, value))
            {
                SelectedNode = null;
                _ = RebuildAsync(fit: true);
            }
        }
    }

    public IReadOnlyList<MapNode> Nodes
    {
        get => _nodes;
        private set => SetProperty(ref _nodes, value);
    }

    public IReadOnlyList<MapEdge> Edges
    {
        get => _edges;
        private set => SetProperty(ref _edges, value);
    }

    /// <summary>Bumped whenever something the canvas draws changes without the collections themselves being replaced (states, names) - the canvas redraws on it.</summary>
    public int RenderVersion
    {
        get => _renderVersion;
        private set => SetProperty(ref _renderVersion, value);
    }

    public MapNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value))
            {
                OnPropertyChanged(nameof(HasSelectedNode));
                OnPropertyChanged(nameof(SelectedNodeStateText));
                OnPropertyChanged(nameof(SelectedNodeDetail));
                RebuildSelectedConnections();
            }
        }
    }

    public bool HasSelectedNode => _selectedNode is not null;

    /// <summary>The node under the pointer on the map canvas, driving the hover card (#675).</summary>
    public MapNode? HoveredNode
    {
        get => _hoveredNode;
        set
        {
            if (SetProperty(ref _hoveredNode, value))
            {
                OnPropertyChanged(nameof(HasHoveredNode));
            }
        }
    }

    public bool HasHoveredNode => _hoveredNode is not null;

    /// <summary>Accessible list view alongside the topology canvas (#675).</summary>
    public bool IsListView
    {
        get => _isListView;
        set
        {
            if (SetProperty(ref _isListView, value))
            {
                if (value)
                {
                    HoveredNode = null;
                }

                OnPropertyChanged(nameof(IsMapView));
                OnPropertyChanged(nameof(StatusBarText));
            }
        }
    }

    public bool IsMapView
    {
        get => !_isListView;
        set => IsListView = !value;
    }

    /// <summary>Nodes in scope filtered by <see cref="SearchText"/> and sorted alerting-first for the List view (#675).</summary>
    public ObservableCollection<MapNode> FilteredNodes { get; } = new();

    public bool HasNoSearchMatches => !IsEmpty && !ShowLoading && !HasError && !string.IsNullOrWhiteSpace(_searchText) && FilteredNodes.Count == 0;

    public int ZoomPercent
    {
        get => _zoomPercent;
        private set
        {
            if (SetProperty(ref _zoomPercent, value))
            {
                OnPropertyChanged(nameof(ZoomText));
                OnPropertyChanged(nameof(LabelModeHint));
                OnPropertyChanged(nameof(StatusBarText));
            }
        }
    }

    public bool AllLabelsVisible
    {
        get => _allLabelsVisible;
        private set
        {
            if (SetProperty(ref _allLabelsVisible, value))
            {
                OnPropertyChanged(nameof(LabelModeHint));
                OnPropertyChanged(nameof(StatusBarText));
            }
        }
    }

    public int HiddenLabelCount
    {
        get => _hiddenLabelCount;
        private set
        {
            if (SetProperty(ref _hiddenLabelCount, value))
            {
                OnPropertyChanged(nameof(LabelModeHint));
                OnPropertyChanged(nameof(StatusBarText));
            }
        }
    }

    public string ZoomText => $"{_zoomPercent}%";

    public string LabelModeHint => _allLabelsVisible
        ? _hiddenLabelCount > 0
            ? $"Zoom {_zoomPercent}% · {_hiddenLabelCount} {(_hiddenLabelCount == 1 ? "label" : "labels")} hidden"
            : $"Zoom {_zoomPercent}% · all labels"
        : $"Zoom {_zoomPercent}% · alerting labels only (100% for all)";

    /// <summary>Left-hand text shown in <c>MainWindow</c>'s unified status bar beside Refresh now (#728).</summary>
    public string StatusBarText => IsListView
        ? _nodes.Count == 0
            ? "No items to show"
            : FilteredNodes.Count == _nodes.Count
                ? $"{_nodes.Count} shown · Enter or double-click to open"
                : $"{FilteredNodes.Count} of {_nodes.Count} shown · Enter or double-click to open"
        : $"{LabelModeHint} · Scroll to zoom · drag to pan · arrows to select";

    /// <summary>Called by the view when the canvas zoom or collision-hidden label count changes.</summary>
    public void UpdateZoomState(double scale, bool allLabelsVisible, int hiddenLabelCount = 0)
    {
        var nextZoom = Math.Max(1, (int)Math.Round(scale * 100));
        var nextHidden = Math.Max(0, hiddenLabelCount);
        var zoomChanged = nextZoom != _zoomPercent;
        var allChanged = allLabelsVisible != _allLabelsVisible;
        var hiddenChanged = nextHidden != _hiddenLabelCount;
        if (!zoomChanged && !allChanged && !hiddenChanged)
        {
            return;
        }

        _zoomPercent = nextZoom;
        _allLabelsVisible = allLabelsVisible;
        _hiddenLabelCount = nextHidden;

        if (zoomChanged)
        {
            OnPropertyChanged(nameof(ZoomPercent));
            OnPropertyChanged(nameof(ZoomText));
        }

        if (allChanged)
        {
            OnPropertyChanged(nameof(AllLabelsVisible));
        }

        if (hiddenChanged)
        {
            OnPropertyChanged(nameof(HiddenLabelCount));
        }

        OnPropertyChanged(nameof(LabelModeHint));
        OnPropertyChanged(nameof(StatusBarText));
    }

    public string SelectedNodeStateText => _selectedNode is { IsNeighbour: true } neighbour
        ? neighbour.State switch
        {
            DeviceState.Up => $"{neighbour.NeighbourViewName} - up",
            DeviceState.Down => $"{neighbour.NeighbourViewName} - down",
            _ => neighbour.NeighbourViewName ?? string.Empty,
        }
        : _selectedNode?.State switch
    {
        null => string.Empty,
        DeviceState.Up => "Up",
        DeviceState.Down => "Down",
        DeviceState.Maintenance => "In maintenance",
        DeviceState.Disabled => "Disabled",
        DeviceState.Ignored => "Ignored",
        _ => string.Empty,
    };

    /// <summary>"192.0.2.33 · Aruba JL320A" - IP and hardware for the details panel.</summary>
    public string SelectedNodeDetail
    {
        get
        {
            if (_selectedNode?.Neighbour is { } neighbour)
            {
                return string.Join(" · ", new[] { neighbour.Description, neighbour.Mac }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }

            if (_selectedNode is null || _devices.FirstOrDefault(d => d.DeviceId == _selectedNode.DeviceId) is not { } device)
            {
                return string.Empty;
            }

            return string.Join(" · ", new[] { device.Ip, device.Hardware }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }

    public ObservableCollection<MapConnectionItem> SelectedConnections { get; } = new();

    /// <summary>Include devices in scope that have no links at all - off by default, since on a whole fleet they'd far outnumber the connected ones. Laid out in a grid below the connected map.</summary>
    public bool ShowUnlinkedDevices
    {
        get => _showUnlinkedDevices;
        set
        {
            if (SetProperty(ref _showUnlinkedDevices, value))
            {
                _ = RebuildAsync(fit: true);
            }
        }
    }

    /// <summary>
    /// Draw the neighbours of every Neighbours view set to show on the map
    /// (#55), each joined to its switch - on by default. Only the ones
    /// LibreNMS doesn't monitor (those are on the map as devices already);
    /// drawn smaller and square, coloured by their switch port's state.
    /// </summary>
    public bool ShowNeighbours
    {
        get => _showNeighbours;
        set
        {
            if (SetProperty(ref _showNeighbours, value))
            {
                if (value && _neighbours is null)
                {
                    _ = LoadNeighboursAsync(refresh: false);
                }

                _ = RebuildAsync(fit: false);
            }
        }
    }

    /// <summary>Finds the first device whose name contains this and centres the map on it, or filters the list view.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RebuildFilteredNodes();
                if (IsMapView)
                {
                    FindSearchMatch();
                }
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

    private bool _isLayingOut;

    /// <summary>
    /// What the map is still waiting for before it's complete - null once
    /// everything's in. Devices, links and (for a group) group membership
    /// all arrive separately, then the layout runs; the map isn't worth
    /// showing until all of them have.
    /// </summary>
    public string? LoadingText =>
        !_session.IsConnected || HasError ? null :
        !_hasDevices ? "Loading devices..." :
        _isLoading || _links is null ? "Loading links..." :
        _selectedScope.GroupName is not null && !_groupMembership.HasLoaded ? "Loading device groups..." :
        _isLayingOut ? "Laying out the map..." :
        null;

    public bool ShowLoading => LoadingText is not null;

    private void RaiseLoadingState()
    {
        OnPropertyChanged(nameof(LoadingText));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasNoSearchMatches));
        OnPropertyChanged(nameof(StatusBarText));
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

    /// <summary>Loaded, nothing to draw - e.g. a group whose members have no links between them.</summary>
    public bool IsEmpty => !ShowLoading && !HasError && _links is not null && _hasDevices && _nodes.Count == 0;

    /// <summary>"42 devices · 51 connections"</summary>
    public string SummaryText
    {
        get
        {
            if (_nodes.Count == 0)
            {
                return string.Empty;
            }

            var neighbours = _nodes.Count(n => n.IsNeighbour);
            var devices = _nodes.Count - neighbours;
            var text = $"{devices} {(devices == 1 ? "device" : "devices")} · {_edges.Count} {(_edges.Count == 1 ? "connection" : "connections")}";
            return neighbours > 0 ? text + $" · {neighbours} {(neighbours == 1 ? "neighbour" : "neighbours")}" : text;
        }
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand ResetLayoutCommand { get; }

    public RelayCommand FitToViewCommand { get; }

    public RelayCommand ZoomInCommand { get; }

    public RelayCommand ZoomOutCommand { get; }

    public RelayCommand OpenSelectedDeviceCommand { get; }

    public RelayCommand OpenNodeCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand SelectNeighbourCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public void OnShown()
    {
        _deviceMonitor.Start();
        _groupMembership.EnsureStarted();

        if (!_hasDevices)
        {
            _deviceMonitor.RequestRefresh();
        }

        if (_links is null || DateTimeOffset.Now - _linksFetchedAt > LinksMaxAge)
        {
            _ = LoadLinksAsync();

            if (_showNeighbours)
            {
                _ = LoadNeighboursAsync(refresh: false);
            }
        }
    }

    /// <summary>Called by the view after the user drops a dragged node - remembers the whole scope's layout.</summary>
    public void OnNodeMoved(MapNode node) => SaveLayout();

    /// <summary>Double-clicking a node - a neighbour opens on its Neighbours view.</summary>
    public void OpenDevice(MapNode node)
    {
        if (node is { IsNeighbour: true, NeighbourViewId: { } viewId })
        {
            _windows.ShowNeighbour(viewId, node.Name, node.Neighbour?.Mac);
        }
        else
        {
            _windows.ShowDeviceDetail(node.DeviceId);
        }
    }

    private async Task RefreshAsync()
    {
        _deviceMonitor.RequestRefresh();
        _ = _groupMembership.RefreshAsync();
        if (_showNeighbours)
        {
            _ = LoadNeighboursAsync(refresh: true);
        }

        await LoadLinksAsync(refresh: true).ConfigureAwait(true);
    }

    /// <summary>The switch neighbours and their ports' state - shared with the Neighbours tab. Not worth failing the map over.</summary>
    private async Task LoadNeighboursAsync(bool refresh)
    {
        try
        {
            _neighbours = await _neighbourDirectory.GetAsync(refresh).ConfigureAwait(true);
            if (_showNeighbours)
            {
                await RebuildAsync(fit: false).ConfigureAwait(true);
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load switch neighbours for the network map");
        }
    }

    /// <summary>Which views are on the map, and what they match - a change to it means a rebuild.</summary>
    private static string MapViewsSignature(AppSettings settings) => string.Join(
        "\n",
        settings.NeighbourViews
            .Where(v => v.ShowOnMap)
            .Select(v => v.Id + "|" + v.Name + "|" + v.MatchAll + "|" + string.Join(";", v.Rules.Select(r => $"{r.Field}:{r.Operator}:{r.Value}"))));

    /// <summary>Settings, Maps, "Jiggle physics" (#207, #220).</summary>
    public bool JigglePhysics => _settings.Current.JigglePhysicsOnMaps;

    private void OnSettingsChanged(object? sender, AppSettings settings) => _dispatcher.InvokeAsync(() =>
    {
        OnPropertyChanged(nameof(JigglePhysics));

        var signature = MapViewsSignature(settings);
        if (signature == _mapViewsSignature)
        {
            return;
        }

        _mapViewsSignature = signature;
        if (_showNeighbours && _neighbours is not null)
        {
            _ = RebuildAsync(fit: false);
        }
        else if (_showNeighbours && _hasDevices)
        {
            _ = LoadNeighboursAsync(refresh: false);
        }
    });

    private async Task LoadLinksAsync(bool refresh = false)
    {
        if (!_session.IsConnected)
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            // Port names are fetched alongside, so each end of a link can be
            // named from its own port - see NetworkTopology.Build.
            var portsTask = LoadPortNamesAsync();
            _links = await _fleetLinks.GetAsync(refresh).ConfigureAwait(true);
            _portNames = await portsTask.ConfigureAwait(true);
            _linksFetchedAt = DateTimeOffset.Now;
            await RebuildAsync(fit: _nodes.Count == 0).ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load network links for the map");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Every port's name by id. Not worth failing the map over - without
    /// them, a link reported from one side only just shows "?" for that
    /// side's own port, as it did before.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, string>?> LoadPortNamesAsync()
    {
        try
        {
            var ports = await _client.Ports.ListAllNamesAsync().ConfigureAwait(false);
            var names = new Dictionary<int, string>(ports.Count);
            foreach (var port in ports)
            {
                if (PortLabels.ForPort(port) is { } name)
                {
                    names[port.PortId] = name;
                }
            }

            return names;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load port names for the network map; one-sided links will show ? for their own port");
            return null;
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
            var previousIds = _devices.Select(d => d.DeviceId).ToHashSet();
            _devices = result.Devices;
            _maintenanceIds = result.DeviceIdsUnderMaintenance;
            _hasDevices = true;
            RaiseLoadingState();

            // A device added or removed changes the graph itself; otherwise
            // just repaint states and names in place, keeping the layout.
            if (!previousIds.SetEquals(_devices.Select(d => d.DeviceId)))
            {
                _ = RebuildAsync(fit: _nodes.Count == 0);
            }
            else
            {
                ApplyDeviceDetails();
            }
        });
    }

    private void OnGroupMembershipChanged(object? sender, EventArgs e)
    {
        var current = _selectedScope;

        if (MapScopes.Sync(Scopes, _groupMembership.GroupNames))
        {
            // Keep the selection by key where that group still exists.
            _selectedScope = Scopes.FirstOrDefault(s => s.Key == current.Key) ?? Scopes[0];
            OnPropertyChanged(nameof(SelectedScope));
        }

        // Membership decides which devices a group's map covers.
        if (_selectedScope.GroupName is not null)
        {
            _ = RebuildAsync(fit: current.Key != _selectedScope.Key || _nodes.Count == 0);
        }

        RaiseLoadingState();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        if (!_session.IsConnected)
        {
            _links = null;
            _portNames = null;
            _neighbours = null;
            _devices = Array.Empty<Device>();
            _hasDevices = false;
            SelectedNode = null;
            HoveredNode = null;
            Nodes = Array.Empty<MapNode>();
            Edges = Array.Empty<MapEdge>();
            RebuildFilteredNodes();
            OnPropertyChanged(nameof(SummaryText));
        }

        RaiseLoadingState();
    });

    /// <summary>
    /// Rebuilds the graph for the current scope and lays out whatever isn't
    /// already positioned. Layout runs off the UI thread (it's O(n²) per
    /// step); a newer rebuild started meanwhile wins.
    /// </summary>
    private async Task RebuildAsync(bool fit)
    {
        if (_links is null || !_hasDevices)
        {
            return;
        }

        var version = ++_buildVersion;
        var scope = _selectedScope;

        if (scope.GroupName is not null && !_groupMembership.HasLoaded)
        {
            // Without membership a group would lay out as empty; clear the
            // previous scope's map and wait - OnGroupMembershipChanged
            // rebuilds once it's in, and the loading overlay says so meanwhile.
            Nodes = Array.Empty<MapNode>();
            Edges = Array.Empty<MapEdge>();
            _isLayingOut = false;
            RaiseLoadingState();
            return;
        }
        var scopeIds = scope.GroupName is { } group
            ? _devices.Where(d => _groupMembership.GroupsFor(d.DeviceId).Contains(group, StringComparer.OrdinalIgnoreCase)).Select(d => d.DeviceId)
            : _devices.Select(d => d.DeviceId);

        var graph = NetworkTopology.Build(scopeIds, _links, _portNames);

        // Neighbours of the views set to show on the map (#55): one node
        // each, joined to the switches in scope they're plugged into - which
        // makes those switches linked, even with nothing else connected to
        // them. Ones LibreNMS monitors are on the map as devices already.
        var scopeSet = graph.DeviceIds.ToHashSet();
        var mapNeighbours = MapNeighbours(scopeSet);
        var neighbourEdges = Neighbours.MapEdges(mapNeighbours.Select(m => m.Neighbour), _portNames);
        var neighbourNodes = mapNeighbours
            .GroupBy(m => Neighbours.NodeId(m.Neighbour))
            .ToDictionary(g => g.Key, g => g.ToList());

        var allEdges = graph.Edges.Concat(neighbourEdges).ToList();
        var linkedIds = graph.DeviceIds.Except(graph.UnlinkedDeviceIds)
            .Concat(neighbourEdges.Select(e => e.DeviceB))
            .Distinct()
            .Concat(neighbourNodes.Keys)
            .ToList();
        var linkedSet = linkedIds.ToHashSet();
        var unlinkedIds = _showUnlinkedDevices ? graph.UnlinkedDeviceIds.Where(id => !linkedSet.Contains(id)).ToList() : new List<int>();
        var saved = _layouts.Get(LayoutKey(scope));
        var edgePairs = allEdges.Select(e => (e.DeviceA, e.DeviceB)).ToList();

        _isLayingOut = true;
        RaiseLoadingState();

        var positions = await Task.Run(() =>
        {
            var laidOut = ForceDirectedLayout.Compute(linkedIds, edgePairs, Pinned(saved, linkedIds));

            var gridIds = unlinkedIds.Where(id => !saved.ContainsKey(id)).ToList();
            foreach (var (id, point) in ForceDirectedLayout.Grid(gridIds, laidOut.Values.ToList()))
            {
                laidOut[id] = point;
            }

            foreach (var id in unlinkedIds.Where(saved.ContainsKey))
            {
                laidOut[id] = saved[id];
            }

            return laidOut;
        }).ConfigureAwait(true);

        if (version != _buildVersion)
        {
            // Superseded - the newer rebuild owns the loading state now.
            return;
        }

        _isLayingOut = false;

        var nodes = new Dictionary<int, MapNode>();
        foreach (var id in linkedIds.Concat(unlinkedIds))
        {
            var point = positions[id];
            nodes[id] = neighbourNodes.TryGetValue(id, out var found)
                ? new MapNode(id)
                {
                    X = point.X,
                    Y = point.Y,
                    Neighbour = found[0].Neighbour,
                    NeighbourViewId = found[0].View.Id,
                    NeighbourViewName = found[0].View.Name,
                    Name = found[0].Neighbour.Name,
                    State = NeighbourNodeState(found.Select(f => f.Neighbour).ToList()),
                }
                : new MapNode(id) { X = point.X, Y = point.Y };
        }

        var edges = allEdges.Select(e => new MapEdge(nodes[e.DeviceA], nodes[e.DeviceB], e)).ToList();

        foreach (var previous in _nodes)
        {
            if (nodes.TryGetValue(previous.DeviceId, out var node))
            {
                node.CarryOnFrom(previous);
            }
        }

        var selectedId = _selectedNode?.DeviceId;
        Nodes = nodes.Values.ToList();
        Edges = edges;
        ApplyDeviceDetails();
        SelectedNode = selectedId is { } sid && nodes.TryGetValue(sid, out var reselect) ? reselect : null;

        OnPropertyChanged(nameof(SummaryText));
        RaiseLoadingState();

        // Remember the result so it stays put from now on - the first layout
        // for a scope included.
        SaveLayout();

        if (fit)
        {
            FitToViewRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The neighbours to draw: those of every view set to show on the map,
    /// on a switch in scope, that LibreNMS doesn't already monitor as a
    /// device. One found by two views belongs to the first.
    /// </summary>
    private List<(Neighbour Neighbour, NeighbourViewDefinition View)> MapNeighbours(IReadOnlySet<int> scope)
    {
        var found = new List<(Neighbour, NeighbourViewDefinition)>();
        if (!_showNeighbours || _neighbours is not { } snapshot)
        {
            return found;
        }

        var seen = new HashSet<Neighbour>();
        var names = _devices.ToDictionary(d => d.DeviceId, d => d.BestName);
        foreach (var view in _settings.Current.NeighbourViews.Where(v => v.ShowOnMap))
        {
            foreach (var neighbour in snapshot.For(view, id => names.GetValueOrDefault(id)))
            {
                if (!neighbour.IsMonitored && scope.Contains(neighbour.SwitchDeviceId) && seen.Add(neighbour))
                {
                    found.Add((neighbour, view));
                }
            }
        }

        // One neighbour seen on several ports is only drawn to its live
        // switch(es) - not also to one that's gone offline. Judged across
        // the whole fleet, so a live link outside this scope still counts.
        var byId = _devices.ToDictionary(d => d.DeviceId);
        NeighbourItemViewModel Row(Neighbour n) =>
            new(n, snapshot.PortOf(n), byId.GetValueOrDefault(n.SwitchDeviceId), null);

        var keys = found.Select(f => Neighbours.IdentityKey(f.Item1)).ToHashSet(StringComparer.Ordinal);
        var allLinks = snapshot.Neighbours.Where(n => keys.Contains(Neighbours.IdentityKey(n)));
        var kept = Neighbours.PreferLiveLinks(allLinks, n => n, n => Row(n).IsLinkUp, n => !Row(n).IsSwitchDown).ToHashSet();

        return found.Where(f => kept.Contains(f.Item1)).ToList();
    }

    /// <summary>A neighbour node's colour: up if any of its switch ports is up, down if one is down, otherwise unknown (grey) - as the Neighbours tab reads it.</summary>
    private DeviceState NeighbourNodeState(IReadOnlyList<Neighbour> neighbours)
    {
        var states = neighbours
            .Select(n => new NeighbourItemViewModel(n, _neighbours?.PortOf(n), _devices.FirstOrDefault(d => d.DeviceId == n.SwitchDeviceId), null).State)
            .ToList();

        return states.Contains(NeighbourState.Up) ? DeviceState.Up
            : states.Contains(NeighbourState.Down) ? DeviceState.Down
            : DeviceState.Disabled;
    }

    private static Dictionary<int, MapPoint> Pinned(IReadOnlyDictionary<int, MapPoint> saved, IEnumerable<int> ids) =>
        ids.Where(saved.ContainsKey).ToDictionary(id => id, id => saved[id]);

    /// <summary>Names and up/down state from the latest device poll, onto the existing nodes.</summary>
    private void ApplyDeviceDetails()
    {
        var byId = _devices.ToDictionary(d => d.DeviceId);
        var nameStyle = _settings.Current.DeviceNameStyle;
        var connectionCounts = new Dictionary<MapNode, int>(_nodes.Count);
        foreach (var edge in _edges)
        {
            connectionCounts[edge.A] = connectionCounts.GetValueOrDefault(edge.A) + 1;
            connectionCounts[edge.B] = connectionCounts.GetValueOrDefault(edge.B) + 1;
        }

        foreach (var node in _nodes)
        {
            node.ConnectionCount = connectionCounts.GetValueOrDefault(node);
            if (byId.TryGetValue(node.DeviceId, out var device))
            {
                node.Name = nameStyle.Resolve(device, device.Hostname);
                node.Refresh(_maintenanceIds.Contains(node.DeviceId) ? DeviceState.Maintenance : device.State);
                node.Ip = device.Ip;
                node.Location = device.Location;
                node.Hardware = device.Hardware;
            }
            else if (node.IsNeighbour && _neighbours is { } snapshot)
            {
                // A neighbour follows its switch - down with it, see NeighbourItemViewModel.
                node.Refresh(NeighbourNodeState(snapshot.Neighbours.Where(n => Neighbours.NodeId(n) == node.DeviceId).ToList()));
            }
        }

        RenderVersion++;
        RebuildFilteredNodes();
        OnPropertyChanged(nameof(SelectedNodeStateText));
        OnPropertyChanged(nameof(SelectedNodeDetail));
        RebuildSelectedConnections();
    }

    private void RebuildFilteredNodes()
    {
        var term = _searchText.Trim();
        var ordered = _nodes
            .Where(n => term.Length == 0 || MatchesSearch(n, term))
            .OrderBy(StateSortRank)
            .ThenByDescending(n => n.ConnectionCount)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!FilteredNodes.SequenceEqual(ordered))
        {
            var previousSelected = _selectedNode;
            FilteredNodes.Clear();
            foreach (var node in ordered)
            {
                FilteredNodes.Add(node);
            }

            if (previousSelected is not null && ordered.Contains(previousSelected) && !ReferenceEquals(_selectedNode, previousSelected))
            {
                SelectedNode = previousSelected;
            }
        }

        OnPropertyChanged(nameof(HasNoSearchMatches));
        OnPropertyChanged(nameof(StatusBarText));
    }

    private static bool MatchesSearch(MapNode node, string term) =>
        node.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (node.Ip?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (node.Location?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (node.Hardware?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (node.NeighbourViewName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (node.Neighbour?.Mac?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);

    private static int StateSortRank(MapNode node) => node.State switch
    {
        DeviceState.Down => 0,
        DeviceState.Maintenance => 1,
        DeviceState.Up => 2,
        DeviceState.Disabled => 3,
        DeviceState.Ignored => 4,
        _ => 5,
    };

    private void RebuildSelectedConnections()
    {
        SelectedConnections.Clear();

        if (_selectedNode is not { } node)
        {
            return;
        }

        foreach (var edge in _edges.Where(e => e.Touches(node)).OrderBy(e => (ReferenceEquals(e.A, node) ? e.B : e.A).Name, StringComparer.OrdinalIgnoreCase))
        {
            var isA = ReferenceEquals(edge.A, node);
            var neighbour = isA ? edge.B : edge.A;

            foreach (var connection in edge.Source.Connections)
            {
                SelectedConnections.Add(new MapConnectionItem(
                    neighbour,
                    isA ? connection.PortA : connection.PortB,
                    isA ? connection.PortB : connection.PortA));
            }
        }
    }

    private void ResetLayout()
    {
        if (_nodes.Count == 0)
        {
            return;
        }

        if (!_windows.Confirm("Reset layout", $"Forget the saved positions for \"{_selectedScope.DisplayName}\" and lay the map out again? {Confirmations.CannotBeUndone}", "Reset layout", destructive: true))
        {
            return;
        }

        _layouts.Clear(LayoutKey(_selectedScope));
        _ = RebuildAsync(fit: true);
    }

    private void SaveLayout()
    {
        if (_nodes.Count == 0)
        {
            return;
        }

        // Merged over what's already saved, so positions of devices not
        // currently drawn (e.g. unlinked ones with the toggle off) survive.
        var key = LayoutKey(_selectedScope);
        var merged = new Dictionary<int, MapPoint>(_layouts.Get(key));
        foreach (var node in _nodes)
        {
            merged[node.DeviceId] = new MapPoint(node.X, node.Y);
        }

        _layouts.Save(key, merged);
    }

    /// <summary>Per server as well as per scope - device ids mean nothing on a different LibreNMS.</summary>
    private string LayoutKey(MapScopeOption scope) =>
        $"{_session.Connection?.WebRoot.Host ?? "unknown"}|{scope.Key}";

    private void OpenSelectedDevice()
    {
        if (_selectedNode is { } node)
        {
            OpenDevice(node);
        }
    }

    private void FindSearchMatch()
    {
        var term = _searchText.Trim();
        if (term.Length == 0)
        {
            return;
        }

        var match = _nodes
            .Where(n => MatchesSearch(n, term))
            .OrderBy(n => n.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0
                : n.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ? 1
                : 2)
            .ThenBy(n => n.Name.Length)
            .FirstOrDefault();

        if (match is not null)
        {
            SelectedNode = match;
            CenterOnRequested?.Invoke(this, match);
        }
    }

    public void Dispose()
    {
        _deviceMonitor.Polled -= OnDevicesPolled;
        _settings.Changed -= OnSettingsChanged;
        _groupMembership.Changed -= OnGroupMembershipChanged;
        _session.StateChanged -= OnSessionStateChanged;
    }
}
