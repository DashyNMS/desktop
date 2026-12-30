using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A node's status changing, for the map to ease from the colours it had (#834).</summary>
public sealed class CustomMapStatusChange(CustomMapNodeStatus from, CustomMapNodeStatus to) : StateChange(from.ToString())
{
    public CustomMapNodeVisual From { get; } = CustomMapStatus.Style(from);

    public CustomMapNodeStatus To { get; } = to;
}

/// <summary>
/// How a node is drawn right now: its own colours or its status colours
/// (#783), the <see cref="Status"/> behind them for the canvas's non-colour
/// cues, and the <see cref="Label"/> to show - null for the node's own,
/// empty for none (a compact widget), "Node 3" in screenshot mode.
/// </summary>
public sealed record CustomMapNodeVisual(string Background, string Border, string Text, CustomMapNodeStatus Status = CustomMapNodeStatus.None, string? Label = null, CustomMapStatusChange? Change = null);

/// <summary>How each half of a link is drawn right now: "from" is node 1 → midpoint, "to" is node 2 → midpoint.</summary>
public sealed record CustomMapEdgeVisual(string ColourFrom, string ColourTo, double WidthFrom, double WidthTo, string LabelFrom, string LabelTo);

/// <summary>Everything live the canvas needs on top of the map document itself.</summary>
public sealed record CustomMapVisuals(
    IReadOnlyDictionary<string, CustomMapNodeVisual> Nodes,
    IReadOnlyDictionary<string, CustomMapEdgeVisual> Edges)
{
    public static CustomMapVisuals Empty { get; } = new(new Dictionary<string, CustomMapNodeVisual>(), new Dictionary<string, CustomMapEdgeVisual>());
}

/// <summary>What clicking on the map does while editing.</summary>
public enum CustomMapTool
{
    Select,
    AddNode,
    AddLink,
}

/// <summary>
/// The Maps tab's Custom Maps: hand-drawn maps of devices and links, the
/// same idea (and options) as LibreNMS's own Custom Maps, kept locally as
/// one ".map" file each (see <see cref="ICustomMapStore"/>) that can be
/// exported and imported. Viewing shows live device state and link
/// utilisation; editing works on a copy until Save.
/// </summary>
public sealed class CustomMapsViewModel : ObservableObject, IDisposable
{
    private readonly ICustomMapStore _store;
    private readonly CustomMapLiveView _live;
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly IDashboardLayoutService _dashboards;
    private readonly ILogger<CustomMapsViewModel> _logger;
    private readonly IUiDispatcher _dispatcher;

    private CustomMapSummary? _selectedSummary;
    private CustomMapDocument? _map;
    private CustomMapDocument? _savedMap;
    private bool _isEditing;
    private bool _isDirty;

    /// <summary>A new map that only exists here until its first Save (#684) - Cancel drops it.</summary>
    private bool _isUnsaved;
    private bool _isLoadingGroups;
    private bool _isStartingFromGroup;
    private CustomMapTool _tool;
    private string? _pendingLinkNodeId;
    private string? _selectedNodeId;
    private IReadOnlySet<string> _selectedNodeIds = new HashSet<string>();
    private string? _selectedEdgeId;
    private int _selectedBend = -1;
    private object? _editor;
    private int _renderVersion;
    private bool _suppressSelectionLoad;

    public CustomMapsViewModel(
        ICustomMapStore store,
        CustomMapLiveSource liveSource,
        ILibreNmsClient client,
        IMapTiles tiles,
        ISessionService session,
        ISettingsStore settings,
        IWindowService windows,
        IDashboardLayoutService dashboards,
        ILogger<CustomMapsViewModel> logger)
    {
        _store = store;
        _live = new CustomMapLiveView(liveSource, store, client, logger);
        _live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CustomMapLiveView.Visuals))
            {
                OnPropertyChanged(nameof(Visuals));
                RefreshViewSelection();
            }
        };
        Actions = new CustomMapActions(_live, store, windows, settings, OpenMap, editMap: null);
        _client = client;
        Tiles = tiles;
        _session = session;
        _settings = settings;
        _windows = windows;
        _dashboards = dashboards;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;
        _settings.Changed += OnSettingsChanged;

        Maps = new BatchObservableCollection<CustomMapSummary>();
        MapsView = new FilteredView(Maps);

        NewMapCommand = new RelayCommand(NewMap);
        NewMapFromGroupCommand = new RelayCommand(p => _ = NewMapFromGroupAsync(p as DeviceGroup), p => p is DeviceGroup && !_isLoadingGroups && !_isStartingFromGroup);
        LoadGroupsCommand = new RelayCommand(() => _ = LoadGroupsAsync());
        ImportMapCommand = new RelayCommand(ImportMap);
        ExportMapCommand = new RelayCommand(ExportMap, () => _map is not null);
        DuplicateMapCommand = new RelayCommand(DuplicateMap, () => _map is not null && !_isEditing);
        DeleteMapCommand = new RelayCommand(DeleteMap, () => _map is not null && !_isEditing);
        EditMapCommand = new RelayCommand(StartEditing, () => _map is not null && !_isEditing);
        SaveMapCommand = new RelayCommand(SaveEdits, () => _isEditing);
        CancelEditCommand = new RelayCommand(CancelEditing, () => _isEditing);
        SelectToolCommand = new RelayCommand(p => Tool = p is CustomMapTool t ? t : Enum.TryParse<CustomMapTool>(p as string, out var parsed) ? parsed : CustomMapTool.Select);
        DeleteSelectionCommand = new RelayCommand(DeleteSelection, () => _isEditing && (_selectedNodeId is not null || _selectedEdgeId is not null));
        RecentreLinksCommand = new RelayCommand(RecentreLinks, () => _isEditing && _map?.Edges.Count > 0);
        EditNodeDefaultsCommand = new RelayCommand(EditNodeDefaults);
        EditLinkDefaultsCommand = new RelayCommand(EditLinkDefaults);
        ShowMapSettingsCommand = new RelayCommand(() => Select(null, null));
        UseAsNodeDefaultCommand = new RelayCommand(UseAsNodeDefault);
        UseAsLinkDefaultCommand = new RelayCommand(UseAsLinkDefault);
        ChooseNodeImageCommand = new RelayCommand(ChooseNodeImage);
        ChooseBackgroundImageCommand = new RelayCommand(ChooseBackgroundImage);
        OpenSelectedCommand = new RelayCommand(OpenSelected);
        PinToDashboardsCommand = new RelayCommand(PinToDashboards, () => _map is not null && !_isEditing && !_isUnsaved);

        _store.Changed += OnStoreChanged;
        _session.StateChanged += OnSessionStateChanged;

        ReloadList();
    }

    /// <summary>Asks the view to fit the whole map in the window - after opening one.</summary>
    public event EventHandler? FitToViewRequested;

    public IMapTiles Tiles { get; }

    /// <summary>The tile server for a "geographic map" background - the same one the Geographical map uses (Settings → Maps).</summary>
    /// <summary>Settings, Maps, "Jiggle physics" (#207, #220).</summary>
    public bool JigglePhysics => _settings.Current.JigglePhysicsOnMaps;

    private void OnSettingsChanged(object? sender, AppSettings settings)
        => _dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(JigglePhysics)));

    public string TileTemplate => Core.Topology.TileUrlTemplate.Normalise(_settings.Current.MapTileUrl) ?? Core.Topology.TileUrlTemplate.Default;

    public BatchObservableCollection<CustomMapSummary> Maps { get; }

    /// <summary>The map list grouped by menu group, like LibreNMS's Custom Maps menu.</summary>
    public FilteredView MapsView { get; }

    public bool HasMaps => Maps.Count > 0;

    public CustomMapSummary? SelectedSummary
    {
        get => _selectedSummary;
        set
        {
            if (ReferenceEquals(value, _selectedSummary) || _suppressSelectionLoad)
            {
                SetProperty(ref _selectedSummary, value);
                return;
            }

            if (_isEditing && _isDirty && !_windows.Confirm("Discard unsaved changes?", Confirmations.DiscardEditsMessage(_map?.Name), "Discard changes", destructive: true))
            {
                // Put the list selection back on the map still being edited.
                _dispatcher.Post(() => OnPropertyChanged(nameof(SelectedSummary)));
                return;
            }

            SetProperty(ref _selectedSummary, value);
            Open(value?.Id);
        }
    }

    /// <summary>The map on screen - the working copy while editing.</summary>
    public CustomMapDocument? Map
    {
        get => _map;
        private set
        {
            if (SetProperty(ref _map, value))
            {
                _live.Map = value;
                OnPropertyChanged(nameof(HasMap));
                RaiseCommands();
            }
        }
    }

    public bool HasMap => _map is not null;

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(IsViewing));
                RaiseCommands();
                _live.IsEditing = value;
            }
        }
    }

    public bool IsViewing => !_isEditing;

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(TitleText));
            }
        }
    }

    public string TitleText => _map is null ? string.Empty : _isUnsaved ? _map.Name + " (not saved yet)" : _isDirty ? _map.Name + " •" : _map.Name;

    /// <summary>A new map not yet saved: nothing is written until Save, and Cancel leaves nothing behind (#684).</summary>
    public bool IsUnsaved
    {
        get => _isUnsaved;
        private set
        {
            if (SetProperty(ref _isUnsaved, value))
            {
                OnPropertyChanged(nameof(TitleText));
                PinToDashboardsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The server's device groups, for the "From a group" starter (#684) - loaded when it's first opened.</summary>
    public BatchObservableCollection<DeviceGroup> Groups { get; } = new();

    public bool IsLoadingGroups
    {
        get => _isLoadingGroups;
        private set
        {
            if (SetProperty(ref _isLoadingGroups, value))
            {
                NewMapFromGroupCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Why the group list is empty, when it is: loading, signed out, or no groups.</summary>
    public string? GroupsMessage { get; private set; }

    public CustomMapTool Tool
    {
        get => _tool;
        set
        {
            if (SetProperty(ref _tool, value))
            {
                _pendingLinkNodeId = null;
                OnPropertyChanged(nameof(IsSelectTool));
                OnPropertyChanged(nameof(IsAddNodeTool));
                OnPropertyChanged(nameof(IsAddLinkTool));
                OnPropertyChanged(nameof(SelectToolName));
                OnPropertyChanged(nameof(AddNodeToolName));
                OnPropertyChanged(nameof(AddLinkToolName));
                OnPropertyChanged(nameof(ToolHint));
            }
        }
    }

    public bool IsSelectTool => _tool == CustomMapTool.Select;

    public bool IsAddNodeTool => _tool == CustomMapTool.AddNode;

    public bool IsAddLinkTool => _tool == CustomMapTool.AddLink;

    /// <summary>The tool buttons' spoken names, saying which is in use (#684).</summary>
    public string SelectToolName => IsSelectTool ? "Select tool, in use" : "Select tool";

    public string AddNodeToolName => IsAddNodeTool ? "Add node tool, in use" : "Add node tool";

    public string AddLinkToolName => IsAddLinkTool ? "Add link tool, in use" : "Add link tool";

    public string ToolHint => _tool switch
    {
        CustomMapTool.AddNode => "Click on the map to place a node, or press Enter to place one in the middle.",
        CustomMapTool.AddLink when _pendingLinkNodeId is not null => "Now click the node to link it to, or Tab to it and press Enter.",
        CustomMapTool.AddLink => "Click the first node of the link, or Tab to it and press Enter.",
        _ => "Drag nodes, round handles or the legend to move them. Click to edit, Ctrl+click for several nodes.",
    };

    /// <summary>The selected node - the last one picked, when there are several.</summary>
    public string? SelectedNodeId
    {
        get => _selectedNodeId;
        private set => SetProperty(ref _selectedNodeId, value);
    }

    /// <summary>Every selected node (#786): several while editing, otherwise at most one.</summary>
    public IReadOnlySet<string> SelectedNodeIds
    {
        get => _selectedNodeIds;
        private set => SetProperty(ref _selectedNodeIds, value);
    }

    /// <summary>The selected link's bend that the arrow keys move and Delete removes (#757), or -1.</summary>
    public int SelectedBend
    {
        get => _selectedBend;
        private set => SetProperty(ref _selectedBend, value);
    }

    public string? SelectedEdgeId
    {
        get => _selectedEdgeId;
        private set => SetProperty(ref _selectedEdgeId, value);
    }

    /// <summary>
    /// What the right-hand panel edits: a node, a link, or (nothing
    /// selected) the map's own settings. Null while only viewing.
    /// </summary>
    public object? Editor
    {
        get => _editor;
        private set
        {
            if (ReferenceEquals(_editor, value))
            {
                return;
            }

            // Cleared first, so the panel builds fresh boxes for the next one. Reusing them for
            // another item of the same kind would write the last one's choices to it.
            if (_editor is not null && value is not null)
            {
                _editor = null;
                OnPropertyChanged();
            }

            _editor = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasEditor));
        }
    }

    public bool HasEditor => _editor is not null;

    /// <summary>Which of the panel's folded sections are open, kept from one selection to the next.</summary>
    public MapEditorSections Sections { get; } = new();

    /// <summary>While viewing: the clicked device node, for the details panel.</summary>
    public string? ViewSelectionName { get; private set; }

    public string? ViewSelectionState { get; private set; }

    public bool HasViewSelection => !_isEditing && ViewSelectionName is not null;

    /// <summary>The details panel's button: "Open device", "Open linked map" or "Open port", or null when there's nothing to open.</summary>
    public string? ViewSelectionOpenText { get; private set; }

    public bool HasViewSelectionOpen => ViewSelectionOpenText is not null;

    public CustomMapVisuals Visuals => _live.Visuals;

    /// <summary>The live map behind the canvas - status, traffic and tooltips (#787).</summary>
    public CustomMapLiveView Live => _live;

    /// <summary>What double-clicks and right-click menus on the map do (#784).</summary>
    public CustomMapActions Actions { get; }

    public int RenderVersion
    {
        get => _renderVersion;
        private set => SetProperty(ref _renderVersion, value);
    }

    public RelayCommand NewMapCommand { get; }

    /// <summary>Starts a new map with one node per member of a device group, laid out in a grid (#684).</summary>
    public RelayCommand NewMapFromGroupCommand { get; }

    /// <summary>Fills <see cref="Groups"/> for the "From a group" starter.</summary>
    public RelayCommand LoadGroupsCommand { get; }

    public RelayCommand ImportMapCommand { get; }

    public RelayCommand ExportMapCommand { get; }

    public RelayCommand DuplicateMapCommand { get; }

    public RelayCommand DeleteMapCommand { get; }

    public RelayCommand EditMapCommand { get; }

    public RelayCommand SaveMapCommand { get; }

    public RelayCommand CancelEditCommand { get; }

    public RelayCommand SelectToolCommand { get; }

    public RelayCommand DeleteSelectionCommand { get; }

    public RelayCommand RecentreLinksCommand { get; }

    /// <summary>Edits how new nodes on this map start out, without needing one to copy (#786).</summary>
    public RelayCommand EditNodeDefaultsCommand { get; }

    public RelayCommand EditLinkDefaultsCommand { get; }

    /// <summary>Back from the defaults to the map's own settings.</summary>
    public RelayCommand ShowMapSettingsCommand { get; }

    public RelayCommand UseAsNodeDefaultCommand { get; }

    public RelayCommand UseAsLinkDefaultCommand { get; }

    public RelayCommand ChooseNodeImageCommand { get; }

    public RelayCommand ChooseBackgroundImageCommand { get; }

    public RelayCommand OpenSelectedCommand { get; }

    /// <summary>Adds a dashboard showing this map full-page and opens it (#788) - or opens the one that already does.</summary>
    public RelayCommand PinToDashboardsCommand { get; }

    public void OnShown()
    {
        _live.IsActive = true;
    }

    /// <summary>Off screen, the map stops reading port traffic until it's shown again.</summary>
    public void OnHidden() => _live.IsActive = false;

    /// <summary>Opens a specific map - the Default map setting, or a node's "links to map".</summary>
    public void OpenMap(string id)
    {
        var summary = Maps.FirstOrDefault(m => m.Id == id);
        if (summary is not null)
        {
            SelectedSummary = summary;
        }
    }

    /// <summary>Opens a map ready to edit - a dashboard's "Edit in Custom maps" (#788). Unsaved edits to another map are asked about first.</summary>
    public void EditMap(string id)
    {
        if (_map?.Id != id)
        {
            OpenMap(id);
        }

        if (_map?.Id == id && !_isEditing)
        {
            StartEditing();
        }
    }

    public Task RefreshAsync()
    {
        ReloadList();
        return _live.RefreshAsync();
    }

    // ------------------------------------------------------------ canvas input

    /// <summary>A click on empty map space, in map coordinates.</summary>
    public void OnBackgroundClicked(double x, double y)
    {
        if (!_isEditing || _map is null)
        {
            ClearViewSelection();
            return;
        }

        if (_tool == CustomMapTool.AddNode)
        {
            var node = _map.NodeDefaults.CopyStyle();
            node.Label = "New node";
            (node.X, node.Y) = Snap(x, y);
            _map.Nodes.Add(node);
            MarkChanged();
            Select(node.Id, null);

            // One node per click of the tool - back to selecting, so the
            // next click edits rather than adding again.
            Tool = CustomMapTool.Select;
            return;
        }

        _pendingLinkNodeId = null;
        OnPropertyChanged(nameof(ToolHint));
        Select(null, null);
    }

    public void OnNodeClicked(string nodeId)
    {
        if (_map is null)
        {
            return;
        }

        if (!_isEditing)
        {
            ShowViewSelection(nodeId);
            return;
        }

        if (_tool == CustomMapTool.AddLink)
        {
            if (_pendingLinkNodeId is null)
            {
                _pendingLinkNodeId = nodeId;
                OnPropertyChanged(nameof(ToolHint));
                return;
            }

            if (_pendingLinkNodeId != nodeId)
            {
                // Either end may have gone since it was picked: start the link again.
                if (_map.Nodes.FirstOrDefault(n => n.Id == _pendingLinkNodeId) is not { } a
                    || _map.Nodes.FirstOrDefault(n => n.Id == nodeId) is not { } b)
                {
                    _pendingLinkNodeId = _map.Nodes.Any(n => n.Id == nodeId) ? nodeId : null;
                    OnPropertyChanged(nameof(ToolHint));
                    return;
                }

                var edge = _map.EdgeDefaults.CopyStyle();
                edge.Node1Id = a.Id;
                edge.Node2Id = b.Id;
                _map.Edges.Add(edge);

                // Halfway, or beside any links already between the two (#786).
                CustomMapRoutes.Place(_map, edge);
                MarkChanged();
                Tool = CustomMapTool.Select;
                Select(null, edge.Id);
            }

            return;
        }

        Select(nodeId, null);
    }

    /// <summary>Ctrl+click while editing (#786): adds the node to the selection, or takes it out.</summary>
    public void OnNodeToggled(string nodeId)
    {
        if (!_isEditing || _tool != CustomMapTool.Select)
        {
            OnNodeClicked(nodeId);
            return;
        }

        var ids = _selectedNodeIds.ToList();
        if (!ids.Remove(nodeId))
        {
            ids.Add(nodeId);
        }

        SelectNodes(ids);
    }

    /// <summary>Ctrl+A while editing (#786).</summary>
    public void SelectAllNodes()
    {
        if (_isEditing && _map is not null)
        {
            Tool = CustomMapTool.Select;
            SelectNodes(_map.Nodes.Select(n => n.Id).ToList());
        }
    }

    /// <summary>A bend's handle pressed on the map (#757), so the keys act on it.</summary>
    public void OnBendClicked(string edgeId, int bend)
    {
        if (_isEditing && _tool == CustomMapTool.Select)
        {
            if (_selectedEdgeId != edgeId)
            {
                Select(null, edgeId);
            }

            SelectedBend = bend;
        }
    }

    /// <summary>A bend double-clicked on the map: taken out.</summary>
    public void OnBendRemoved(string edgeId, int bend)
    {
        if (_isEditing && _editor is CustomMapEdgeEditor { IsOne: true } editor && editor.Edge.Id == edgeId)
        {
            SelectedBend = -1;
            editor.RemoveBend(bend);
        }
    }

    public void OnEdgeClicked(string edgeId)
    {
        if (!_isEditing)
        {
            ShowEdgeSelection(edgeId);
        }
        else if (_tool == CustomMapTool.Select && _selectedEdgeId != edgeId)
        {
            Select(null, edgeId);
        }
        else
        {
            SelectedBend = -1;
        }
    }

    /// <summary>Double-click while viewing: open the node's device, or jump to the map it links to.</summary>
    public void OnNodeActivated(string nodeId)
    {
        if (!_isEditing)
        {
            Actions.ActivateNode(nodeId);
        }
    }

    /// <summary>Double-click on a link while viewing: open its port (#784).</summary>
    public void OnEdgeActivated(string edgeId)
    {
        if (!_isEditing)
        {
            Actions.ActivateEdge(edgeId);
        }
    }

    /// <summary>
    /// Screenshot mode (#784): device and link names are hidden, so the map
    /// can be shared without naming anything on the network.
    /// </summary>
    public bool IsScreenshotMode
    {
        get => _live.MaskLabels;
        set
        {
            if (_live.MaskLabels != value)
            {
                _live.MaskLabels = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScreenshotModeText));
                ClearViewSelection();
            }
        }
    }

    /// <summary>The tooltip for a node or link under the pointer (#784) - none while editing, where the panel shows it.</summary>
    public CustomMapHoverText? Describe(string? nodeId, string? edgeId) =>
        _isEditing ? null
        : nodeId is not null ? _live.DescribeNode(nodeId, _settings.Current.DeviceNameStyle)
        : edgeId is not null ? _live.DescribeEdge(edgeId)
        : null;

    /// <summary>The screenshot button's words: what pressing it will do.</summary>
    public string ScreenshotModeText => _live.MaskLabels ? "Show names" : "Hide names";

    public RelayCommand ToggleScreenshotModeCommand => _toggleScreenshotMode ??= new RelayCommand(() => IsScreenshotMode = !IsScreenshotMode);

    private RelayCommand? _toggleScreenshotMode;

    /// <summary>The right-click menu for a node or link (#784) - empty while editing, where a click selects instead.</summary>
    public IReadOnlyList<CustomMapMenuItem> NodeMenu(string nodeId) => _isEditing ? [] : Actions.NodeMenu(nodeId);

    public object? SubjectOf(string? nodeId, string? edgeId) => _isEditing ? null : Actions.SubjectOf(nodeId, edgeId);

    public IReadOnlyList<CustomMapMenuItem> EdgeMenu(string edgeId) => _isEditing ? [] : Actions.EdgeMenu(edgeId);

    /// <summary>After a drag in the editor (node, midpoint or legend) - the canvas has already moved it in the working copy.</summary>
    public void OnMoved()
    {
        (_editor as CustomMapEdgeEditor)?.RefreshRoute();
        MarkChanged();
    }

    /// <summary>Grid snapping for node placement - the map's NodeAlign.</summary>
    // ---------------------------------------------------------------- keyboard (#684)

    /// <summary>
    /// Moves the selection to the next (or previous) node in the order they
    /// were added, then while editing the links likewise (#757), for Tab on the map. False at either end, so Tab then
    /// carries on out of the map rather than trapping the keyboard.
    /// </summary>
    public bool SelectNextNode(bool backwards)
    {
        if (_map is null || _map.Nodes.Count == 0)
        {
            return false;
        }

        // Links can only be picked with the Select tool: Add link wants nodes.
        var links = _isEditing && _tool == CustomMapTool.Select ? _map.Edges.Count : 0;
        var count = _map.Nodes.Count + links;
        var index = _selectedNodeId is not null ? _map.Nodes.FindIndex(n => n.Id == _selectedNodeId)
            : _isEditing && _selectedEdgeId is not null ? _map.Nodes.Count + _map.Edges.FindIndex(e => e.Id == _selectedEdgeId)
            : -1;
        var next = index < 0 ? (backwards ? count - 1 : 0) : index + (backwards ? -1 : 1);
        if (next < 0 || next >= count)
        {
            return false;
        }

        if (next >= _map.Nodes.Count)
        {
            Select(null, _map.Edges[next - _map.Nodes.Count].Id);
            return true;
        }

        var id = _map.Nodes[next].Id;
        if (_isEditing)
        {
            Select(id, null);
        }
        else
        {
            SelectedNodeId = id;
            ShowViewSelection(id);
        }

        return true;
    }

    /// <summary>Page Up and Page Down while a link is selected (#757): the next bend along, for the arrow keys to move.</summary>
    public bool SelectNextBend(bool backwards)
    {
        if (!_isEditing || SelectedEdge is not { Waypoints.Count: > 0 } edge)
        {
            return false;
        }

        var count = edge.Waypoints.Count;
        SelectedBend = _selectedBend < 0 ? (backwards ? count - 1 : 0) : (_selectedBend + (backwards ? count - 1 : 1)) % count;
        return true;
    }

    private CustomMapEdge? SelectedEdge => _selectedEdgeId is null ? null : _map?.Edges.FirstOrDefault(e => e.Id == _selectedEdgeId);

    /// <summary>
    /// Enter on the map, as a click would: places a node in the middle of the
    /// map with Add node, or picks the selected node as a link's next end with
    /// Add link; while viewing, opens what the selected node points at.
    /// </summary>
    public void ActivateFromKeyboard()
    {
        if (_map is null)
        {
            return;
        }

        if (!_isEditing)
        {
            if (_selectedNodeId is not null)
            {
                OnNodeActivated(_selectedNodeId);
            }

            return;
        }

        switch (_tool)
        {
            case CustomMapTool.AddNode:
                // The middle of the map, stepped down and right past any node already there.
                // Snapped first, as placing will snap it, so the occupancy check sees where it lands.
                var step = _map.NodeAlign > 0 ? _map.NodeAlign * 2 : 20;
                var (x, y) = Snap(_map.Width / 2.0, _map.Height / 2.0);
                while (_map.Nodes.Any(n => Math.Abs(n.X - x) < 1 && Math.Abs(n.Y - y) < 1))
                {
                    (x, y) = Snap(x + step, y + step);
                }

                OnBackgroundClicked(x, y);
                break;
            case CustomMapTool.AddLink when _selectedNodeId is not null:
                OnNodeClicked(_selectedNodeId);
                break;
        }
    }

    /// <summary>
    /// Arrow keys while editing: moves the selected nodes, or the selected
    /// link's bend or midpoint (#757), a grid step (or 10 px with no grid;
    /// 1 px with Shift).
    /// </summary>
    public void NudgeSelection(int dx, int dy, bool fine)
    {
        if (!_isEditing || _map is null)
        {
            return;
        }

        var step = fine ? 1 : _map.NodeAlign > 0 ? _map.NodeAlign : 10;
        if (_selectedNodeIds.Count > 0)
        {
            CustomMapRoutes.MoveNodes(_map, _selectedNodeIds, dx * step, dy * step);
        }
        else if (SelectedEdge is { Waypoints.Count: > 0 } bent)
        {
            // Nothing picked yet: the first bend, and it's shown as picked.
            var bend = Math.Clamp(_selectedBend, 0, bent.Waypoints.Count - 1);
            SelectedBend = bend;
            var at = bent.Waypoints[bend];
            bent.Waypoints[bend] = new CustomMapPoint(at.X + (dx * step), at.Y + (dy * step));
        }
        else if (SelectedEdge is { } edge)
        {
            edge.MidX += dx * step;
            edge.MidY += dy * step;
        }
        else
        {
            return;
        }

        OnMoved();
    }

    /// <summary>
    /// Tab into the map starts again from the first node, so coming back in
    /// after leaving past the last one doesn't leave again at once.
    /// </summary>
    public void BeginKeyboardTraversal()
    {
        if (_isEditing)
        {
            Select(null, null);
        }
        else
        {
            SelectedNodeId = null;
            ClearViewSelection();
        }
    }

    /// <summary>Esc while editing: back to Select, or else clears the selection, so the map's own settings show.</summary>
    public void Escape()
    {
        if (!_isEditing)
        {
            return;
        }

        if (_tool != CustomMapTool.Select)
        {
            Tool = CustomMapTool.Select;
        }
        else
        {
            Select(null, null);
        }
    }

    public (double X, double Y) Snap(double x, double y)
    {
        var grid = _map?.NodeAlign ?? 0;
        return grid > 0 ? (Math.Round(x / grid) * grid, Math.Round(y / grid) * grid) : (x, y);
    }

    // ------------------------------------------------------------- list/files

    private void ReloadList()
    {
        var currentId = _selectedSummary?.Id;

        _suppressSelectionLoad = true;
        using (Maps.BeginBatch())
        {
            Maps.Clear();
            foreach (var summary in _store.List())
            {
                Maps.Add(summary);
            }
        }

        SelectedSummary = currentId is null ? null : Maps.FirstOrDefault(m => m.Id == currentId);
        _suppressSelectionLoad = false;
        OnPropertyChanged(nameof(HasMaps));
    }

    private void OnStoreChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(ReloadList);

    private void Open(string? id)
    {
        IsUnsaved = false;
        IsEditing = false;
        IsDirty = false;
        Tool = CustomMapTool.Select;
        Select(null, null);
        ClearViewSelection();

        var map = id is null ? null : _store.Load(id);
        _savedMap = map;
        Map = map;

        if (map is not null)
        {
            FitToViewRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void NewMap() => StartNew(new CustomMapDocument { Name = UniqueName("New map") });

    /// <summary>
    /// Opens <paramref name="map"/> for editing without saving it (#684): it
    /// reaches the store, and the list, only on Save, so Cancel - or opening
    /// another map - leaves nothing behind.
    /// </summary>
    private void StartNew(CustomMapDocument map)
    {
        if (_isEditing && _isDirty && !_windows.Confirm("Discard unsaved changes?", Confirmations.DiscardEditsMessage(_map?.Name), "Discard changes", destructive: true))
        {
            return;
        }

        _suppressSelectionLoad = true;
        SelectedSummary = null;
        _suppressSelectionLoad = false;

        ClearViewSelection();
        Tool = CustomMapTool.Select;
        _savedMap = null;
        Map = map;
        IsUnsaved = true;

        // A blank map has nothing to lose; one laid out from a group does.
        IsDirty = map.Nodes.Count > 0;
        IsEditing = true;

        // Nothing's selected yet, so the panel shows the map's own settings -
        // name it first.
        Select(null, null);
        _live.Rebuild();
        FitToViewRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadGroupsAsync()
    {
        if (Groups.Count > 0 || _isLoadingGroups)
        {
            return;
        }

        if (!_session.IsConnected)
        {
            SetGroupsMessage("Sign in to LibreNMS to map a device group.");
            return;
        }

        IsLoadingGroups = true;
        SetGroupsMessage("Loading groups…");
        try
        {
            var groups = await _client.DeviceGroups.ListAsync().ConfigureAwait(true);
            using (Groups.BeginBatch())
            {
                Groups.Clear();
                foreach (var group in groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Groups.Add(group);
                }
            }

            SetGroupsMessage(Groups.Count == 0 ? "No device groups on this server yet." : null);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load device groups for a new custom map");
            SetGroupsMessage(ex.ToUserMessage() + " Close this list and open it again to retry.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            _logger.LogWarning(ex, "Could not load device groups for a new custom map");
            SetGroupsMessage("Couldn't reach LibreNMS. Close this list and open it again to retry.");
        }
        finally
        {
            IsLoadingGroups = false;
        }
    }

    private void SetGroupsMessage(string? message)
    {
        GroupsMessage = message;
        OnPropertyChanged(nameof(GroupsMessage));
    }

    /// <summary>
    /// A new, unsaved map of <paramref name="group"/>'s devices: one node per
    /// member, named as the device list names it, in a grid wide enough to
    /// read - links are left to draw, as LibreNMS knows no group topology.
    /// </summary>
    /// <summary>More devices than this and a group map is hard to read, so it asks first.</summary>
    private const int LargeGroupSize = 100;

    private async Task NewMapFromGroupAsync(DeviceGroup? group)
    {
        if (group is null)
        {
            return;
        }

        IReadOnlyList<int> memberIds;
        _isStartingFromGroup = true;
        NewMapFromGroupCommand.RaiseCanExecuteChanged();
        try
        {
            memberIds = await _client.DeviceGroups.GetMemberDeviceIdsAsync(group.Id).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            _logger.LogWarning(ex, "Could not read device group {GroupId} for a new custom map", group.Id);
            _windows.ShowError("Couldn't read the group", ex is LibreNmsApiException api ? api.ToUserMessage() : "Couldn't reach LibreNMS. Try again in a moment.");
            return;
        }
        finally
        {
            _isStartingFromGroup = false;
            NewMapFromGroupCommand.RaiseCanExecuteChanged();
        }

        if (memberIds.Count == 0)
        {
            _windows.ShowInformation("No devices in this group", $"\"{group.Name}\" has no devices yet, so there's nothing to lay out. Choose Create map to start a blank one.");
            return;
        }

        if (memberIds.Count > LargeGroupSize
            && !_windows.Confirm("Map a large group?", $"\"{group.Name}\" has {memberIds.Count} devices. A map this size is hard to read; you may prefer a smaller group.", "Map all of them"))
        {
            return;
        }

        var nameStyle = _settings.Current.DeviceNameStyle;
        var devices = _live.Devices;
        var members = memberIds
            .Select(id => (Id: id, Name: devices.TryGetValue(id, out var d) ? nameStyle.Resolve(d, d.Hostname) : $"Device {id}"))
            .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var map = new CustomMapDocument { Name = UniqueName(group.Name) };
        var columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(members.Count)));
        const int Spacing = 180, Margin = 120;
        for (var i = 0; i < members.Count; i++)
        {
            var node = map.NodeDefaults.CopyStyle();
            node.Label = members[i].Name;
            node.DeviceId = members[i].Id;
            node.X = Margin + (i % columns) * Spacing;
            node.Y = Margin + (i / columns) * Spacing;
            map.Nodes.Add(node);
        }

        {
            var rows = (members.Count + columns - 1) / columns;
            // Sized to the grid, so fitting the map to the window shows the nodes at a readable size.
            map.Width = Math.Max(600, (2 * Margin) + ((columns - 1) * Spacing));
            map.Height = Math.Max(400, (2 * Margin) + ((rows - 1) * Spacing));
        }

        StartNew(map);
    }

    private void ImportMap()
    {
        var dialogPath = UiPlatform.FileDialogs.PickFileToOpen(new FileDialogOptions(Title: "Import custom map", Filter: "DashyNMS maps (*.map)|*.map|All files (*.*)|*.*"));

        if (dialogPath is null)
        {
            return;
        }

        try
        {
            var imported = _store.Import(dialogPath);
            ReloadList();
            OpenMap(imported.Id);
        }
        catch (Exception ex) when (ex is CustomMapFormatException or IOException or UnauthorizedAccessException)
        {
            _windows.ShowError("Import failed", ex.Message);
        }
    }

    private void ExportMap()
    {
        if (_map is null)
        {
            return;
        }

        if (_isUnsaved || (_isEditing && _isDirty))
        {
            _windows.ShowInformation("Save first", "Save your changes before exporting, so the exported map includes them.");
            return;
        }

        var dialogPath = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(Title: "Export custom map", Filter: "DashyNMS maps (*.map)|*.map", FileName: SafeFileName(_map.Name) + CustomMapSerializer.FileExtension));

        if (dialogPath is null)
        {
            return;
        }

        try
        {
            _store.Export(_map.Id, dialogPath);
        }
        catch (Exception ex) when (ex is CustomMapFormatException or IOException or UnauthorizedAccessException)
        {
            _windows.ShowError("Export failed", ex.Message);
        }
    }

    private void DuplicateMap()
    {
        if (_map is null)
        {
            return;
        }

        var copy = _map.Clone();
        copy.Id = CustomMapDocument.NewId();
        copy.Name = UniqueName(_map.Name + " (copy)");
        _store.Save(copy);
        ReloadList();
        OpenMap(copy.Id);
    }

    private void DeleteMap()
    {
        if (_map is null || !_windows.Confirm("Delete map", $"Delete the map \"{_map.Name}\"? {Confirmations.CannotBeUndone} Export it first if you might want it back.", "Delete map", destructive: true))
        {
            return;
        }

        var id = _map.Id;
        _suppressSelectionLoad = true;
        SelectedSummary = null;
        _suppressSelectionLoad = false;
        Open(null);
        _store.Delete(id);
    }

    private string UniqueName(string name)
    {
        var candidate = name;
        for (var i = 2; Maps.Any(m => string.Equals(m.Name, candidate, StringComparison.OrdinalIgnoreCase)); i++)
        {
            candidate = $"{name} {i}";
        }

        return candidate;
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "map" : safe;
    }

    // ---------------------------------------------------------------- editing

    private void StartEditing()
    {
        if (_map is null)
        {
            return;
        }

        // A copy, so Cancel just drops it.
        Map = _map.Clone();
        IsDirty = false;
        IsEditing = true;
        ClearViewSelection();
        Select(null, null);
    }

    private void SaveEdits()
    {
        if (_map is null)
        {
            return;
        }

        try
        {
            // The working copy becomes the saved map; editing again starts a
            // fresh copy of it.
            _store.Save(_map);
            _savedMap = _map;
            IsDirty = false;

            // A new map's first Save is when it joins the list (#684).
            if (_isUnsaved)
            {
                IsUnsaved = false;
                ReloadList();
                _suppressSelectionLoad = true;
                SelectedSummary = Maps.FirstOrDefault(m => m.Id == _map.Id);
                _suppressSelectionLoad = false;
            }

            IsEditing = false;
            Tool = CustomMapTool.Select;
            Select(null, null);
            _ = _live.RefreshPortsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CustomMapFormatException)
        {
            _windows.ShowError("Save failed", ex.Message);
        }
    }

    private void CancelEditing()
    {
        if (_isDirty && !_windows.Confirm("Discard unsaved changes?", Confirmations.DiscardEditsMessage(null), "Discard changes", destructive: true))
        {
            return;
        }

        // A map never saved has nothing to go back to: it simply goes (#684).
        if (_isUnsaved)
        {
            IsUnsaved = false;
            Open(null);
            return;
        }

        Map = _savedMap;
        IsDirty = false;
        IsEditing = false;
        Tool = CustomMapTool.Select;
        Select(null, null);
    }

    private void Select(string? nodeId, string? edgeId)
    {
        SelectedNodeIds = nodeId is null ? new HashSet<string>() : new HashSet<string> { nodeId };
        SelectedNodeId = nodeId;
        SelectedEdgeId = edgeId;
        SelectedBend = -1;
        DeleteSelectionCommand.RaiseCanExecuteChanged();

        if (!_isEditing || _map is null)
        {
            Editor = null;
            return;
        }

        if (nodeId is not null && _map.Nodes.FirstOrDefault(n => n.Id == nodeId) is { } node)
        {
            Editor = NodeEditor([node], MapEditorScope.One);
        }
        else if (edgeId is not null && _map.Edges.FirstOrDefault(e => e.Id == edgeId) is { } edge)
        {
            var editor = LinkEditor(edge, MapEditorScope.One);
            editor.PortsNeeded += (_, _) => OfferPorts(editor);
            editor.BendPicked += (_, bend) => SelectedBend = bend;
            Editor = editor;
            OfferPorts(editor);
        }
        else if (_editor is not CustomMapSettingsEditor settings || !settings.IsFor(_map))
        {
            Editor = new CustomMapSettingsEditor(_map, MarkChanged);
        }
    }

    /// <summary>Selects several nodes to move, change or delete together (#786).</summary>
    private void SelectNodes(IReadOnlyList<string> ids)
    {
        if (ids.Count < 2)
        {
            Select(ids.FirstOrDefault(), null);
            return;
        }

        SelectedNodeIds = ids.ToHashSet();
        SelectedNodeId = ids[^1];
        SelectedEdgeId = null;
        SelectedBend = -1;
        DeleteSelectionCommand.RaiseCanExecuteChanged();
        Editor = NodeEditor(_map!.Nodes.Where(n => _selectedNodeIds.Contains(n.Id)).ToList(), MapEditorScope.Several);
    }

    private CustomMapNodeEditor NodeEditor(IReadOnlyList<CustomMapNode> nodes, MapEditorScope scope) =>
        new(nodes, scope, scope == MapEditorScope.Defaults ? CustomMapNode.CreateDefault() : _map!.NodeDefaults,
            scope == MapEditorScope.One ? DeviceOptions("(none)") : [], scope == MapEditorScope.One ? LinkOptions() : [], MarkChanged);

    private CustomMapEdgeEditor LinkEditor(CustomMapEdge edge, MapEditorScope scope) =>
        new(_map!, edge, scope, scope == MapEditorScope.Defaults ? CustomMapEdge.CreateDefault() : _map!.EdgeDefaults,
            scope == MapEditorScope.One ? DeviceOptions("Either end of the link") : [], MarkChanged);

    private void EditNodeDefaults()
    {
        if (_isEditing && _map is not null)
        {
            Select(null, null);
            Editor = NodeEditor([_map.NodeDefaults], MapEditorScope.Defaults);
        }
    }

    private void EditLinkDefaults()
    {
        if (_isEditing && _map is not null)
        {
            Select(null, null);
            Editor = LinkEditor(_map.EdgeDefaults, MapEditorScope.Defaults);
        }
    }

    private void DeleteSelection()
    {
        if (_map is null)
        {
            return;
        }

        if (_selectedNodeIds.Count > 0)
        {
            var ids = _selectedNodeIds;
            _map.Nodes.RemoveAll(n => ids.Contains(n.Id));
            _map.Edges.RemoveAll(e => ids.Contains(e.Node1Id) || ids.Contains(e.Node2Id));

            // A link half-made from one of these has nothing to start from now.
            if (_pendingLinkNodeId is not null && ids.Contains(_pendingLinkNodeId))
            {
                _pendingLinkNodeId = null;
                OnPropertyChanged(nameof(ToolHint));
            }
        }
        else if (_selectedEdgeId is { } edgeId)
        {
            _map.Edges.RemoveAll(e => e.Id == edgeId);
        }

        Select(null, null);
        MarkChanged();
    }

    /// <summary>The Delete key on the map: a picked bend goes before the link it's on (#757).</summary>
    public void DeleteFromKeyboard()
    {
        if (_selectedBend >= 0 && _selectedEdgeId is { } edgeId)
        {
            OnBendRemoved(edgeId, _selectedBend);
        }
        else
        {
            DeleteSelection();
        }
    }

    /// <summary>LibreNMS's "Re-Render Map": puts every link's midpoint back halfway between its nodes, parallel ones side by side. Bends were placed on purpose, so they stay.</summary>
    private void RecentreLinks()
    {
        if (_map is null)
        {
            return;
        }

        foreach (var edge in _map.Edges)
        {
            CustomMapRoutes.Recentre(_map, edge);
        }

        MarkChanged();
    }

    private void UseAsNodeDefault()
    {
        if (_map is not null && _editor is CustomMapNodeEditor { IsOne: true } editor)
        {
            _map.NodeDefaults = editor.Node.CopyStyle();
            MarkChanged();
            Select(editor.Node.Id, null); // the reset buttons go back to the new defaults
            _windows.ShowInformation("Node defaults", "New nodes on this map will now start with this node's look.");
        }
    }

    private void UseAsLinkDefault()
    {
        if (_map is not null && _editor is CustomMapEdgeEditor { IsOne: true } editor)
        {
            _map.EdgeDefaults = editor.Edge.CopyStyle();
            MarkChanged();
            Select(null, editor.Edge.Id); // the reset button goes back to the new defaults
            _windows.ShowInformation("Link defaults", "New links on this map will now start with this link's settings.");
        }
    }

    private void ChooseNodeImage()
    {
        if (_map is null || _editor is not CustomMapNodeEditor editor || ChooseImage() is not { } image)
        {
            return;
        }

        var id = CustomMapDocument.NewId();
        _map.Images[id] = image;
        foreach (var node in editor.Nodes)
        {
            node.ImageId = id;
        }

        MarkChanged();
    }

    private void ChooseBackgroundImage()
    {
        if (_map is null || ChooseImage() is not { } image)
        {
            return;
        }

        var id = CustomMapDocument.NewId();
        _map.Images[id] = image;
        _map.Background.ImageId = id;
        _map.Background.Type = CustomMapBackgroundType.Image;
        MarkChanged();
        Select(null, null);
    }

    /// <summary>An image to embed in the map - PNG, JPEG, GIF or BMP, up to 5 MB, as LibreNMS limits its uploads.</summary>
    private CustomMapImage? ChooseImage()
    {
        var dialogPath = UiPlatform.FileDialogs.PickFileToOpen(new FileDialogOptions(Title: "Choose image", Filter: "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp"));

        if (dialogPath is null)
        {
            return null;
        }

        var info = new FileInfo(dialogPath);
        if (info.Length > 5 * 1024 * 1024)
        {
            _windows.ShowError("Image too large", "Choose an image under 5 MB - it's stored inside the map file.");
            return null;
        }

        var mime = info.Extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            _ => "image/png",
        };

        return new CustomMapImage { MimeType = mime, Data = Convert.ToBase64String(File.ReadAllBytes(dialogPath)) };
    }

    private void MarkChanged()
    {
        RecentreLinksCommand.RaiseCanExecuteChanged();
        IsDirty = true;
        OnPropertyChanged(nameof(TitleText));
        _live.Rebuild();
        RenderVersion++;
    }

    private IReadOnlyList<MapDeviceOption> DeviceOptions(string none)
    {
        var nameStyle = _settings.Current.DeviceNameStyle;
        return new[] { new MapDeviceOption(null, none) }
            .Concat(_live.Devices.Values
                .Select(d => new MapDeviceOption(d.DeviceId, nameStyle.Resolve(d, d.Hostname)))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    private IReadOnlyList<MapLinkOption> LinkOptions() =>
        new[] { new MapLinkOption(null, "(none)") }
            .Concat(Maps.Where(m => m.Id != _map?.Id).Select(m => new MapLinkOption(m.Id, m.Name)))
            .ToList();

    /// <summary>
    /// "(none)" plus every port on either end's device, as LibreNMS's link
    /// editor offers - or on the one device chosen, whether or not it's on the
    /// link (#786).
    /// </summary>
    private IReadOnlyList<MapPortOption> PortOptions(CustomMapEdgeEditor editor)
    {
        var edge = editor.Edge;
        var options = new List<MapPortOption> { new(null, "(none - plain line)") };
        var ends = new[] { edge.Node1Id, edge.Node2Id }
            .Select((id, i) => (End: i + 1, Node: _map?.Nodes.FirstOrDefault(n => n.Id == id)))
            .Where(e => e.Node?.DeviceId is not null)
            .Select(e => (e.End, DeviceId: e.Node!.DeviceId!.Value, Name: e.Node.Label))
            .DistinctBy(e => e.DeviceId) // both nodes can stand for one device
            .ToList();
        var sources = editor.PortDevice?.DeviceId is { } chosen
            ? [ends.FirstOrDefault(e => e.DeviceId == chosen, (End: 0, DeviceId: chosen, editor.PortDevice.Name))]
            : ends;

        foreach (var (end, deviceId, name) in sources)
        {
            if (_live.PortsOf(deviceId) is { } ports)
            {
                options.AddRange(ports
                    .Where(p => !p.Deleted)
                    .OrderBy(p => p.IfIndex ?? int.MaxValue)
                    .Select(p => new MapPortOption(p.PortId, $"{name}: {p.DisplayName}", end)));
            }
        }

        // Keep a port the map already uses selectable even before its
        // device's ports have loaded, or while another device's are listed.
        if (edge.PortId is { } portId && options.All(o => o.PortId != portId))
        {
            var port = _live.PortOf(edge);
            var device = port is null ? null : _live.Devices.GetValueOrDefault(port.DeviceId);
            var end = ends.FirstOrDefault(e => e.DeviceId == port?.DeviceId).End;
            options.Add(new MapPortOption(portId, port is null ? $"Port #{portId}"
                : device is null ? port.DisplayName
                : $"{_settings.Current.DeviceNameStyle.Resolve(device, device.Hostname)}: {port.DisplayName}", end));
        }

        return options;
    }

    /// <summary>Lists the ports already read, then reads any others the editor needs and lists them too.</summary>
    private void OfferPorts(CustomMapEdgeEditor editor)
    {
        editor.Ports = PortOptions(editor);
        _ = LoadPortsForEdgeAsync(editor);
    }

    private async Task LoadPortsForEdgeAsync(CustomMapEdgeEditor editor)
    {
        var chosen = editor.PortDevice?.DeviceId;
        var deviceIds = (chosen is not null ? [chosen] : new[] { editor.Edge.Node1Id, editor.Edge.Node2Id }
                .Select(id => _map?.Nodes.FirstOrDefault(n => n.Id == id)?.DeviceId))
            .OfType<int>()
            .Distinct()
            .Where(id => _live.PortsOf(id) is null)
            .ToList();

        if (deviceIds.Count == 0)
        {
            return;
        }

        await _live.LoadPortsAsync(deviceIds).ConfigureAwait(true);

        if (ReferenceEquals(_editor, editor))
        {
            editor.Ports = PortOptions(editor);
        }
    }

    // ------------------------------------------------------------------ status

    private void OnSessionStateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        // Another server's groups, or none signed out: fetched again on next open.
        Groups.Clear();
        SetGroupsMessage(null);
    });

    private void ShowViewSelection(string nodeId)
    {
        var node = _map?.Nodes.FirstOrDefault(n => n.Id == nodeId);
        var hover = _live.DescribeNode(nodeId, _settings.Current.DeviceNameStyle);

        SelectedNodeIds = new HashSet<string> { nodeId };
        SelectedNodeId = nodeId;
        SelectedEdgeId = null;
        ViewSelectionName = hover?.Title;
        ViewSelectionState = hover?.Detail;
        ViewSelectionOpenText = node?.LinkedMapId is { } linked && Maps.Any(m => m.Id == linked) ? "Open linked map"
            : node?.DeviceId is not null ? "Open device"
            : null;
        RaiseViewSelection();
    }

    /// <summary>A port-linked link clicked while viewing (#784): its port, speed and traffic in the details panel.</summary>
    private void ShowEdgeSelection(string edgeId)
    {
        if (_live.DescribeEdge(edgeId) is not { } hover)
        {
            ClearViewSelection();
            return;
        }

        SelectedNodeIds = new HashSet<string>();
        SelectedNodeId = null;
        SelectedEdgeId = edgeId;
        ViewSelectionName = hover.Title;
        ViewSelectionState = hover.Detail;
        ViewSelectionOpenText = _map?.Edges.FirstOrDefault(e => e.Id == edgeId) is { } edge && _live.PortOf(edge) is not null ? "Open port" : null;
        RaiseViewSelection();
    }

    /// <summary>A port that's just loaded, or a new poll: the details panel says what's true now.</summary>
    private void RefreshViewSelection()
    {
        if (_isEditing || ViewSelectionName is null)
        {
            return;
        }

        if (_selectedNodeId is { } nodeId)
        {
            ShowViewSelection(nodeId);
        }
        else if (_selectedEdgeId is { } edgeId)
        {
            ShowEdgeSelection(edgeId);
        }
    }

    private void ClearViewSelection()
    {
        if (!_isEditing)
        {
            SelectedNodeIds = new HashSet<string>();
            SelectedNodeId = null;
            SelectedEdgeId = null;
        }

        ViewSelectionName = null;
        ViewSelectionState = null;
        ViewSelectionOpenText = null;
        RaiseViewSelection();
    }

    private void RaiseViewSelection()
    {
        OnPropertyChanged(nameof(ViewSelectionName));
        OnPropertyChanged(nameof(ViewSelectionState));
        OnPropertyChanged(nameof(ViewSelectionOpenText));
        OnPropertyChanged(nameof(HasViewSelectionOpen));
        OnPropertyChanged(nameof(HasViewSelection));
    }

    private void OpenSelected()
    {
        if (_selectedNodeId is { } id)
        {
            OnNodeActivated(id);
        }
        else if (_selectedEdgeId is { } edgeId)
        {
            Actions.ActivateEdge(edgeId);
        }
    }

    private void PinToDashboards()
    {
        if (_map is null)
        {
            return;
        }

        var dashboard = _dashboards.Dashboards.FirstOrDefault(d => d.CustomMapId == _map.Id)
            ?? _dashboards.CreateCustomMapDashboard(_map.Name, _map.Id);
        _dashboards.Show(dashboard.Id);
        _windows.ShowMainTab(MainTab.Dashboard);
    }

    private void RaiseCommands()
    {
        PinToDashboardsCommand.RaiseCanExecuteChanged();
        ExportMapCommand.RaiseCanExecuteChanged();
        DuplicateMapCommand.RaiseCanExecuteChanged();
        DeleteMapCommand.RaiseCanExecuteChanged();
        EditMapCommand.RaiseCanExecuteChanged();
        SaveMapCommand.RaiseCanExecuteChanged();
        CancelEditCommand.RaiseCanExecuteChanged();
        DeleteSelectionCommand.RaiseCanExecuteChanged();
        RecentreLinksCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(TitleText));
        OnPropertyChanged(nameof(HasViewSelection));
    }

    public void Dispose()
    {
        _store.Changed -= OnStoreChanged;
        _settings.Changed -= OnSettingsChanged;
        _live.Dispose();
        _session.StateChanged -= OnSessionStateChanged;
    }
}
