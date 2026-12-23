using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Makes live custom map viewers for the Dashboard (#787, #788): everything
/// a viewer needs, gathered once, so the dashboard and its widgets don't
/// each take the map store, client and window service.
/// </summary>
public sealed class CustomMapViewers
{
    private readonly CustomMapLiveSource _source;
    private readonly ICustomMapStore _store;
    private readonly ILibreNmsClient _client;
    private readonly IWindowService _windows;
    private readonly ISettingsStore _settings;
    private readonly CustomMapsViewModel _customMaps;
    private readonly ILogger<CustomMapViewers> _logger;

    public CustomMapViewers(CustomMapLiveSource source, ICustomMapStore store, ILibreNmsClient client, IMapTiles tiles,
        IWindowService windows, ISettingsStore settings, CustomMapsViewModel customMaps, ILogger<CustomMapViewers> logger)
    {
        _source = source;
        _store = store;
        _client = client;
        Tiles = tiles;
        _windows = windows;
        _settings = settings;
        _customMaps = customMaps;
        _logger = logger;
    }

    public IMapTiles Tiles { get; }

    /// <summary>The tile server for a geographic map background - Settings, Maps.</summary>
    public string TileTemplate => _customMaps.TileTemplate;

    /// <summary>Every saved map, for a picker - grouped and named as the Custom maps list shows them.</summary>
    public IReadOnlyList<CustomMapSummary> Maps => _store.List();

    public event EventHandler? MapsChanged
    {
        add => _store.Changed += value;
        remove => _store.Changed -= value;
    }

    public CustomMapViewerViewModel Create(string? mapId) =>
        new(mapId, this, new CustomMapLiveView(_source, _store, _client, _logger));

    internal ICustomMapStore Store => _store;

    internal IWindowService Windows => _windows;

    internal ISettingsStore Settings => _settings;

    /// <summary>Opens a map on the Custom maps tab - a linked map followed from a dashboard.</summary>
    internal void OpenInCustomMaps(string mapId)
    {
        _windows.ShowMainTab(MainTab.MapsCustom);
        _customMaps.OpenMap(mapId);
    }

    /// <summary>Opens a map on the Custom maps tab, ready to edit (#788's Edit in Custom maps).</summary>
    internal void EditInCustomMaps(string mapId)
    {
        _windows.ShowMainTab(MainTab.MapsCustom);
        _customMaps.EditMap(mapId);
    }

    /// <summary>The Custom maps tab, to make a first map.</summary>
    internal void ShowCustomMaps() => _windows.ShowMainTab(MainTab.MapsCustom);
}

/// <summary>
/// One saved custom map drawn live away from the Custom maps tab: in a
/// dashboard widget (#787) or as a whole dashboard (#788). It follows the
/// saved map - an edit on the Custom maps tab shows here on save - and says
/// plainly when the map has been deleted instead of leaving a blank tile.
/// </summary>
public sealed class CustomMapViewerViewModel : ObservableObject, IDisposable
{
    private readonly CustomMapViewers _viewers;
    private string? _mapId;
    private bool _isMissing;

    internal CustomMapViewerViewModel(string? mapId, CustomMapViewers viewers, CustomMapLiveView live)
    {
        _viewers = viewers;
        Live = live;
        Actions = new CustomMapActions(live, viewers.Store, viewers.Windows, viewers.Settings, viewers.OpenInCustomMaps, EditMap);
        Live.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CustomMapLiveView.Visuals))
            {
                OnPropertyChanged(nameof(Visuals));
            }
        };
        EditMapCommand = new RelayCommand(EditMap, () => Map is not null);
        ShowCustomMapsCommand = new RelayCommand(viewers.ShowCustomMaps);
        viewers.MapsChanged += OnMapsChanged;
        viewers.Settings.Changed += OnSettingsChanged;
        _mapId = mapId;
        Reload();
    }

    /// <summary>Raised when a different map (or a fresh copy after a save) is shown, so the view fits it.</summary>
    public event EventHandler? MapReplaced;

    public CustomMapLiveView Live { get; }

    public CustomMapActions Actions { get; }

    public CustomMapDocument? Map => Live.Map;

    public CustomMapVisuals Visuals => Live.Visuals;

    public IMapTiles Tiles => _viewers.Tiles;

    public string TileTemplate => _viewers.TileTemplate;

    public string? MapId => _mapId;

    public bool HasMap => Map is not null;

    /// <summary>No map is picked yet - a new widget.</summary>
    public bool IsUnset => _mapId is null;

    /// <summary>A map was picked, but it has been deleted (or came with an imported dashboard and isn't here).</summary>
    public bool IsMissing
    {
        get => _isMissing;
        private set => SetProperty(ref _isMissing, value);
    }

    public string Name => Map?.Name ?? string.Empty;

    public bool HasAnyMaps => _viewers.Maps.Count > 0;

    private bool _autoFit = true;
    private bool _showLegend = true;

    /// <summary>Refit the whole map whenever its space changes, until someone zooms (#787).</summary>
    public bool AutoFit
    {
        get => _autoFit;
        set => SetProperty(ref _autoFit, value);
    }

    public bool ShowLegend
    {
        get => _showLegend;
        set => SetProperty(ref _showLegend, value);
    }

    public RelayCommand EditMapCommand { get; }

    /// <summary>A builder preview (#771): no double-click, menu or keyboard actions, so trying it out can't navigate away.</summary>
    public bool IsPreview { get; set; }

    public RelayCommand ShowCustomMapsCommand { get; }

    /// <summary>Shows another map, or none.</summary>
    public void ShowMap(string? mapId)
    {
        if (_mapId == mapId)
        {
            return;
        }

        _mapId = mapId;
        Reload();
    }

    /// <summary>Port traffic is only fetched while this is on screen.</summary>
    public bool IsActive
    {
        get => Live.IsActive;
        set => Live.IsActive = value;
    }

    public CustomMapHoverText? Describe(string? nodeId, string? edgeId) =>
        nodeId is not null ? Live.DescribeNode(nodeId, _viewers.Settings.Current.DeviceNameStyle)
        : edgeId is not null ? Live.DescribeEdge(edgeId)
        : null;

    public IReadOnlyList<CustomMapMenuItem> NodeMenu(string nodeId) => Actions.NodeMenu(nodeId);

    public object? SubjectOf(string? nodeId, string? edgeId) => Actions.SubjectOf(nodeId, edgeId);

    public IReadOnlyList<CustomMapMenuItem> EdgeMenu(string edgeId) => Actions.EdgeMenu(edgeId);

    private void EditMap()
    {
        if (_mapId is not null && Map is not null)
        {
            _viewers.EditInCustomMaps(_mapId);
        }
    }

    /// <summary>A new tile server in Settings, Maps: geographic backgrounds use it straight away.</summary>
    private void OnSettingsChanged(object? sender, AppSettings settings) =>
        UiThread.Dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(TileTemplate)));

    /// <summary>A save on the Custom maps tab replaces the file, so the copy shown here is read again.</summary>
    private void OnMapsChanged(object? sender, EventArgs e) => UiThread.Dispatcher.InvokeAsync(() =>
    {
        Reload();
        OnPropertyChanged(nameof(HasAnyMaps));
    });

    private void Reload()
    {
        var map = _mapId is null ? null : _viewers.Store.Load(_mapId);

        // Another map's save changes nothing here but a linked map's status:
        // keep this copy, and the zoom, rather than refitting.
        if (map is not null && Live.Map is { } shown && shown.Id == map.Id && shown.Modified == map.Modified)
        {
            Live.Rebuild();
            return;
        }

        var replaced = !ReferenceEquals(map, Live.Map);
        Live.Map = map;
        IsMissing = _mapId is not null && map is null;
        OnPropertyChanged(nameof(MapId));
        OnPropertyChanged(nameof(Map));
        OnPropertyChanged(nameof(HasMap));
        OnPropertyChanged(nameof(IsUnset));
        OnPropertyChanged(nameof(Name));
        EditMapCommand.RaiseCanExecuteChanged();
        if (replaced && map is not null)
        {
            MapReplaced?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _viewers.MapsChanged -= OnMapsChanged;
        _viewers.Settings.Changed -= OnSettingsChanged;
        Live.Dispose();
    }
}
