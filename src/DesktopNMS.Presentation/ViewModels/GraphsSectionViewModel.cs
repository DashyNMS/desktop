using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs the Device Details "Graphs" section (issues #14/#13/#17/#20) -
/// device-wide graphs only, fetched as LibreNMS's own rendered SVG and
/// recoloured for the current theme (see Infrastructure.GraphSvgTheming),
/// rendered via SharpVectors' SvgViewbox (bound directly to the SVG markup
/// via its SvgSource property - no temp file needed). Ports and per-sensor
/// graphs are out of scope - neither is reachable via the API token this
/// app authenticates with (confirmed live, see issue #8's own
/// investigation and this issue's own follow-up testing).
/// </summary>
public sealed class GraphsSectionViewModel : ObservableObject
{
    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;

    /// <summary>LibreNMS's graphs as sent, per graph, window, size and comparison, kept for this view model's lifetime - the Device Details window's (issue #20) - so going back to a window needs no new request (#749). Re-opening the same device later is a fresh, deliberate re-fetch.</summary>
    private readonly GraphImageCache _images = new();
    private readonly ISettingsStore _settings;

    private bool _hasLoadedOnce;
    private Task? _loadTypesTask;
    private GraphType? _selectedGraph;
    private bool _isLoading;
    private string? _errorMessage;
    private string? _currentSvg;
    private bool _isComparing;
    private bool _isFullScreen;
    private GraphPlotArea _plotArea = GraphPlotArea.Whole;
    private GraphPlotArea? _aggregateAxis;
    private GraphTimeRange? _shownRange;
    private GraphTimeRange? _comparedWith;

    /// <param name="events">The device's events to mark on its graphs (#753); null where there are none to mark.</param>
    public GraphsSectionViewModel(int deviceId, ILibreNmsClient client, ISettingsStore settings, ILogger logger, GraphEventsViewModel? events = null)
    {
        _deviceId = deviceId;
        Events = events;
        if (events is not null)
        {
            events.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraphEventsViewModel.HasPanel))
                {
                    OnPropertyChanged(nameof(HasSidePanel));
                }
            };
        }
        _settings = settings;
        _client = client;
        _logger = logger;

        AvailableGraphs = new ObservableCollection<GraphType>();
        TimeRange = new GraphTimeRangeViewModel(navigable: true);
        TimeRange.Changed += (_, _) => _ = LoadSelectedGraphAsync();

        // A graph still loading for the window just left is dropped when it comes.
        TimeRange.Moved += (_, _) => _loadVersion++;
        TimeRange.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphTimeRangeViewModel.WindowText))
            {
                OnPropertyChanged(nameof(GraphTitle));
            }
        };
        FullScreenCommand = new RelayCommand(() => IsFullScreen = !IsFullScreen);
        RetryCommand = new RelayCommand(Retry);
    }

    /// <summary>What happened to the device, marked along the graph (#753).</summary>
    public GraphEventsViewModel? Events { get; }

    public bool HasEvents => Events is not null;

    /// <summary>The column beside the graph: the legend, the events card, or both - and where the legend will be, while the first graph loads.</summary>
    public bool HasSidePanel => HasLegend || ShowSkeleton || Events?.HasPanel == true;

    /// <summary>The window the events were last asked for - a new graph for the same window asks for none.</summary>
    private GraphTimeRange? _eventsWindow;

    // --------------------------------------------------------------- comparison and full screen

    /// <summary>
    /// Draws the interval of the same length before the window alongside it
    /// (#749) - where <see cref="CanCompare"/> says LibreNMS can. Kept while
    /// moving between windows and graphs, so a comparison can be followed.
    /// </summary>
    public bool IsComparing
    {
        get => _isComparing;
        set
        {
            if (SetProperty(ref _isComparing, value))
            {
                _ = LoadSelectedGraphAsync();
            }
        }
    }

    /// <summary>
    /// The selected graph can show the previous period on this server -
    /// traffic graphs on LibreNMS 26.12 and later (DashyNMS/core#152). Older
    /// servers and other graphs are drawn as before, with no comparison offered.
    /// </summary>
    public bool CanCompare => SelectedGraph is { } graph && _client.Graphs.SupportsComparison(TargetOf(graph, SelectedSource));

    /// <summary>The graph shown has its previous period drawn in it.</summary>
    public bool IsCompared => _comparedWith is not null;

    /// <summary>"Dashed: 1 Oct, 00:00 – 8 Oct, 00:00" - what the dashed lines show.</summary>
    public string ComparedText => _comparedWith is { } previous ? "Dashed: " + TimeRange.Describe(previous) : string.Empty;

    /// <summary>The graph fills the screen, with its range, navigation and legend.</summary>
    public bool IsFullScreen
    {
        get => _isFullScreen;
        set => SetProperty(ref _isFullScreen, value);
    }

    public RelayCommand FullScreenCommand { get; }

    /// <summary>Where the time axis runs across the graph, for gestures over it.</summary>
    public GraphPlotArea PlotArea
    {
        get => _plotArea;
        private set => SetProperty(ref _plotArea, value);
    }

    private GraphTarget TargetOf(GraphType graph, GraphSource? source)
        => source?.IfName is { } ifName ? GraphTarget.Port(_deviceId, ifName, graph.Name) : GraphTarget.Device(_deviceId, graph.Name);

    /// <summary>
    /// The graph on show as asked about: whose it is, which one and its window
    /// (#331). Set with the image, which stays up while another one loads.
    /// </summary>
    public IntelligenceSubject? IntelligenceSubject { get; private set; }

    /// <summary>What the image being rendered was loaded for.</summary>
    private (GraphType Graph, GraphSource? Source, GraphTimeRange Window)? _loaded;

    /// <summary>Puts an image on show, along with what it's of - one sensor's own graph included.</summary>
    private void Display(string svg, GraphLegendEntry? sensor = null, GraphTimeRange? window = null)
    {
        CurrentSvg = svg;
        if (_loaded is not var (graph, source, loadedWindow)) return;
        var title = graph.Description + (source?.IfName is { } port ? " · " + port : null) + (sensor is null ? null : " · " + sensor.Name);
        IntelligenceSubject = new(IntelligenceObjectTargets.From(source?.Port) ?? IntelligenceObjectTargets.Create(new("device", _deviceId), "Device"),
            IntelligenceAttachments.ForGraph(title, graph.Name, window ?? loadedWindow, _deviceId, null, source?.Port, sensor?.SensorId, sensor?.Name));
    }

    private void ClearDisplay()
    {
        CurrentSvg = null;
        IntelligenceSubject = null;
    }

    public ObservableCollection<GraphType> AvailableGraphs { get; }

    public GraphTimeRangeViewModel TimeRange { get; }

    public GraphType? SelectedGraph
    {
        get => _selectedGraph;
        set
        {
            if (SetProperty(ref _selectedGraph, value))
            {
                OnPropertyChanged(nameof(GraphTitle));
                OnPropertyChanged(nameof(GraphHeading));
                OnPropertyChanged(nameof(LegendTitle));
                OnPropertyChanged(nameof(CanCompare));

                // Mid-switch between the device and a port, the picker's list is refilled - one load once it's done.
                if (!_switchingSource)
                {
                    if (value is not null && SelectedSource?.IsPort != true)
                    {
                        _lastDeviceGraph = value;
                    }

                    _ = LoadSelectedGraphAsync();
                }
            }
        }
    }

    // --------------------------------------------------------------- device or port

    private readonly List<GraphType> _deviceGraphs = new();
    private GraphSource _deviceSource = new("Device graphs", null);
    private GraphSource? _selectedSource;
    private GraphType? _lastDeviceGraph;
    private bool _switchingSource;

    /// <summary>What the graphs are of: the device, or one of its ports - each with its own graphs in the picker.</summary>
    public ObservableCollection<GraphSource> Sources { get; } = new();

    public GraphSource? SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (value is not null && !ReferenceEquals(value, _selectedSource))
            {
                SelectSource(value, _selectedGraph?.Name);
            }
        }
    }

    /// <summary>Shows a port's graph - a click on one under the Ports table.</summary>
    public async Task ShowPortGraphAsync(string ifName, string graphType)
    {
        var request = (ifName, graphType);
        if (!_hasLoadedOnce)
        {
            await StartLoadingTypes(graphName: null, request).ConfigureAwait(true);
            return;
        }

        if (_loadTypesTask is { } task)
        {
            await task.ConfigureAwait(true);
            if (!_hasLoadedOnce)
            {
                _requested = (null, request);
                return;
            }
        }

        SelectPortGraph(request);
    }

    private void SelectPortGraph((string IfName, string GraphType) request)
    {
        var source = Sources.FirstOrDefault(s => s.IfName == request.IfName);
        if (source is null)
        {
            // Not in the list (it didn't load) - shown all the same, just without values.
            source = new GraphSource(request.IfName, new Port { IfName = request.IfName });
            Sources.Add(source);
        }

        SelectSource(source, request.GraphType);
    }

    /// <summary>Switches the picker to <paramref name="source"/>'s graphs, keeping <paramref name="graphName"/> where it has one.</summary>
    private void SelectSource(GraphSource source, string? graphName)
    {
        _selectedSource = source;
        OnPropertyChanged(nameof(SelectedSource));
        if (Events is { } events)
        {
            // A port graph whose port ID isn't known (port list failed to load) uses 0 so other ports' interface events stay excluded.
            events.PortId = source.IsPort ? (source.Port is { PortId: > 0 } port ? port.PortId : 0) : null;
        }

        IReadOnlyList<GraphType> graphs = source.IsPort ? PortGraphsPanelViewModel.AllTypes : _deviceGraphs;
        _switchingSource = true;
        try
        {
            AvailableGraphs.Clear();
            foreach (var graph in graphs)
            {
                AvailableGraphs.Add(graph);
            }

            SelectedGraph = graphs.FirstOrDefault(g => g.Name == graphName)
                ?? (source.IsPort ? null : _lastDeviceGraph)
                ?? graphs.FirstOrDefault();
        }
        finally
        {
            _switchingSource = false;
        }

        OnPropertyChanged(nameof(GraphTitle));
        OnPropertyChanged(nameof(GraphHeading));
        OnPropertyChanged(nameof(LegendTitle));
        OnPropertyChanged(nameof(CanCompare));
        _ = LoadSelectedGraphAsync();
    }

    /// <summary>"Te1/1/1 · edge-fw-01 uplink" - a port's name and its description, when it has one of its own.</summary>
    internal static string PortLabel(Port port)
    {
        var name = port.IfName ?? port.IfDescr ?? $"Port {port.PortId}";
        return port.IfAlias is { Length: > 0 } alias && alias != name && alias != port.IfDescr ? $"{name} · {alias}" : name;
    }

    /// <summary>The graph as cached and remembered: a port's graph has the port in it.</summary>
    private static string GraphKey(GraphType graph, GraphSource? source)
        => source?.IfName is { } ifName ? $"{graph.Name}:{ifName}" : graph.Name;

    /// <summary>The graph card's heading: "TEMPERATURE · LAST 24 HOURS".</summary>
    public string GraphTitle
    {
        get
        {
            var range = TimeRange.WindowText.ToUpperInvariant();
            var port = _selectedSource?.IfName is { } ifName ? ifName.ToUpperInvariant() + " · " : string.Empty;
            return _selectedGraph is { } graph ? $"{port}{graph.Description.ToUpperInvariant()} · {range}" : range;
        }
    }

    /// <summary>The graph card's heading, "TE1/1/1 · TRAFFIC" - the window it shows is in the navigation bar under it.</summary>
    public string GraphHeading
        => _selectedGraph is { } graph
            ? (_selectedSource?.IfName is { } ifName ? ifName.ToUpperInvariant() + " · " : string.Empty) + graph.Description.ToUpperInvariant()
            : "GRAPH";

    /// <summary>The series card's heading.</summary>
    public string LegendTitle => _selectedSource?.IsPort == true ? "SERIES" : _selectedGraph?.Name switch
    {
        GraphLegend.ProcessorGraph => "PROCESSORS",
        { } name when GraphLegend.SensorClassOf(name) is not null => "SENSORS",
        _ => "SERIES",
    };

    /// <summary>The recoloured SVG markup, bound directly to SvgViewbox.SvgSource - null while loading/on error/before anything is selected.</summary>
    public string? CurrentSvg
    {
        get => _currentSvg;
        private set
        {
            if (SetProperty(ref _currentSvg, value))
            {
                RaiseLoadingChanged();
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
                RaiseLoadingChanged();
            }
        }
    }

    /// <summary>Nothing drawn yet: a skeleton the size of the graph and its legend, so neither moves the page when it arrives (#688).</summary>
    public bool ShowSkeleton => IsLoading && CurrentSvg is null;

    /// <summary>Another graph or window is on its way; the one being left stays until it comes.</summary>
    public bool ShowReloading => IsLoading && CurrentSvg is not null;

    private void RaiseLoadingChanged()
    {
        OnPropertyChanged(nameof(ShowSkeleton));
        OnPropertyChanged(nameof(ShowReloading));
        OnPropertyChanged(nameof(HasSidePanel));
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

    /// <summary>Asks again for whatever failed (#688).</summary>
    public RelayCommand RetryCommand { get; }

    /// <summary>What the graph list was being loaded to show, so a retry after it fails still opens the graph that was asked for.</summary>
    private (string? GraphName, (string IfName, string GraphType)? PortGraph) _requested;

    private void Retry()
    {
        if (!_hasLoadedOnce)
        {
            StartLoadingTypes(_requested.GraphName, _requested.PortGraph);
            return;
        }

        _ = LoadSelectedGraphAsync();
    }

    private Task StartLoadingTypes(string? graphName, (string IfName, string GraphType)? portGraph = null)
    {
        _hasLoadedOnce = true;
        _requested = (graphName, portGraph);
        return _loadTypesTask = LoadGraphTypesAsync(graphName, portGraph);
    }

    /// <summary>
    /// Loads the available graph types on first visit to this section only
    /// - same lazy-on-first-visit shape as DeviceDetailViewModel's own
    /// poller-group list, rather than paying for this on every device
    /// window open regardless of whether Graphs is ever looked at.
    /// </summary>
    public void EnsureLoaded()
    {
        if (_hasLoadedOnce)
        {
            return;
        }

        // After a failure, what was asked for then is still what to show.
        _ = StartLoadingTypes(_requested.GraphName, _requested.PortGraph);
    }

    /// <summary>
    /// Switches to the graph named <paramref name="graphName"/> - used by a
    /// "view graph" quick link elsewhere in Device Details (e.g. Resources'
    /// Processor/Memory/Storage cards). If the type list has never been
    /// loaded, this drives that load itself and selects the match directly
    /// - rather than defaulting to the first graph and then immediately
    /// correcting to this one, which would fetch and briefly show the wrong
    /// graph first. If a load from <see cref="EnsureLoaded"/> is already in
    /// flight, awaits that instead of racing it.
    /// </summary>
    public async Task SelectGraphByNameAsync(string graphName)
    {
        if (!_hasLoadedOnce)
        {
            await StartLoadingTypes(graphName).ConfigureAwait(true);
            return;
        }

        if (_loadTypesTask is { } task)
        {
            await task.ConfigureAwait(true);
            if (!_hasLoadedOnce)
            {
                _requested = (graphName, null);
                return;
            }
        }

        if (SelectedSource?.IsPort == true)
        {
            SelectSource(_deviceSource, graphName);
        }
        else if (AvailableGraphs.FirstOrDefault(g => g.Name == graphName) is { } match)
        {
            SelectedGraph = match;
        }
    }

    /// <param name="selectGraphName">
    /// Selects this specific graph once loaded, if the device has it;
    /// falls back to the first graph (the plain first-visit default) when
    /// null or not found.
    /// </param>
    /// <param name="selectPortGraph">Or a port's graph instead.</param>
    private async Task LoadGraphTypesAsync(string? selectGraphName, (string IfName, string GraphType)? selectPortGraph = null)
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            // Device-wide graphs (poller time, ping, uptime, netstat, ...)
            // and health-category graphs (processor, mempool, storage,
            // temperature, ...) are two distinct listings - confirmed live
            // neither ever includes the other - though both render through
            // the same /devices/{id}/{graphName} mechanism, so they can
            // simply be combined into one picker.
            var deviceWideTask = _client.Graphs.ListAsync(_deviceId);
            var healthTask = _client.Graphs.ListHealthAsync(_deviceId);
            var wirelessTask = ListWirelessGraphsAsync(_client, _deviceId, _logger);
            var portsTask = ListPortsAsync();
            await Task.WhenAll(deviceWideTask, healthTask, wirelessTask, portsTask).ConfigureAwait(true);

            _deviceGraphs.Clear();
            _deviceGraphs.AddRange(deviceWideTask.Result.Concat(healthTask.Result).Concat(wirelessTask.Result).OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase));

            Sources.Clear();
            _deviceSource = new GraphSource("Device graphs", null);
            Sources.Add(_deviceSource);
            foreach (var port in portsTask.Result)
            {
                Sources.Add(new GraphSource(PortLabel(port), port));
            }

            if (Events is { } events)
            {
                // An interface event names its port by ID; the ports listed say which that is.
                var names = portsTask.Result.GroupBy(p => p.PortId).ToDictionary(g => g.Key, g => g.First().IfName);
                events.PortName = id => names.GetValueOrDefault(id);
            }

            if (selectPortGraph is { } portGraph)
            {
                SelectPortGraph(portGraph);
                return;
            }

            _selectedSource = _deviceSource;
            OnPropertyChanged(nameof(SelectedSource));
            AvailableGraphs.Clear();
            foreach (var type in _deviceGraphs)
            {
                AvailableGraphs.Add(type);
            }

            // Selecting a graph triggers its own load (see SelectedGraph's
            // setter), which will clear IsLoading itself - only clear it
            // here when there was nothing to select at all.
            var toSelect = (selectGraphName is not null ? AvailableGraphs.FirstOrDefault(g => g.Name == selectGraphName) : null)
                ?? AvailableGraphs.FirstOrDefault();

            if (toSelect is not null)
            {
                SelectedGraph = toSelect;
            }
            else
            {
                IsLoading = false;
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load graph types for device {DeviceId}", _deviceId);
            _hasLoadedOnce = false;
            ErrorMessage = GraphErrors.Describe(ex);
            IsLoading = false;
        }
    }

    /// <summary>The device's ports, for the Show picker - best effort, as the wireless graphs: without them, it's the device's graphs only.</summary>
    private async Task<IReadOnlyList<Port>> ListPortsAsync()
    {
        try
        {
            return (await _client.Ports.ListForDeviceAsync(_deviceId).ConfigureAwait(true))
                .Where(p => !p.Deleted && !string.IsNullOrEmpty(p.IfName))
                .OrderBy(p => p.IfIndex ?? int.MaxValue)
                .ThenBy(p => p.IfName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not list the ports of device {DeviceId} for its graphs", _deviceId);
            return Array.Empty<Port>();
        }
    }

    /// <summary>
    /// The device's wireless graphs (#55) - a third listing besides the
    /// device-wide and health ones. Best effort: most devices have none, and
    /// a failure here shouldn't take the other graphs down with it.
    /// </summary>
    internal static async Task<IReadOnlyList<GraphType>> ListWirelessGraphsAsync(ILibreNmsClient client, int deviceId, ILogger logger)
    {
        try
        {
            return await client.Graphs.ListWirelessAsync(deviceId).ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            logger.LogDebug(ex, "Could not list wireless graphs for device {DeviceId}", deviceId);
            return Array.Empty<GraphType>();
        }
    }

    private async Task LoadSelectedGraphAsync()
    {
        if (SelectedGraph is not { } graph)
        {
            return;
        }

        var source = SelectedSource;
        var range = TimeRange.ToFixedRange();
        var version = ++_loadVersion;

        IsLoading = true;
        ErrorMessage = null;

        // The events are read alongside the graph, once for each window.
        if (Events is { } events && !Equals(range, _eventsWindow))
        {
            _eventsWindow = range;
            _ = events.LoadAsync(range);
        }

        try
        {
            // LibreNMS draws its legend; its entries (a colour square each)
            // say how many series there are and in what colours. Our own
            // legend replaces it where they can be named - from the API
            // (sensors, processors, traffic, with values), from LibreNMS's own
            // graph definitions (GraphSeriesNames), or the graph's own name
            // for a lone series - and LibreNMS's stays otherwise.
            var image = await ImageAsync(graph, source, range).ConfigureAwait(true);

            // A reply for a window, graph or comparison since left behind.
            if (version != _loadVersion)
            {
                return;
            }

            var raw = image.Svg;
            var styled = GraphSvgTheming.Restyle(raw, comparison: image.ComparedWith is not null);
            var entries = await NameSeriesAsync(graph, source, styled, image.ComparedWith).ConfigureAwait(true);
            if (entries is null)
            {
                _logger.LogDebug("Can't name the {Count} series of {GraphName} for device {DeviceId} - showing LibreNMS's legend", styled.LegendColours.Count, graph.Name, _deviceId);
            }

            if (version != _loadVersion)
            {
                return;
            }

            _raw = raw;
            _comparedWith = image.ComparedWith;
            OnPropertyChanged(nameof(IsCompared));
            OnPropertyChanged(nameof(ComparedText));
            OnPropertyChanged(nameof(CanCompare));
            var axis = GraphPlotArea.Find(raw);
            _aggregateAxis = axis;
            _shownRange = range;
            _loaded = (graph, source, range);
            PlotArea = axis ?? GraphPlotArea.Whole;
            Events?.SetGraph(range, axis);
            _entries = entries;
            _hidden = new HashSet<string>(
                entries is null ? Enumerable.Empty<string>() : HiddenSetting(GraphKey(graph, source)).Where(n => entries.Any(e => e.Name == n)),
                StringComparer.Ordinal);
            await RenderAsync(version).ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex) when (version == _loadVersion)
        {
            _logger.LogWarning(ex, "Could not load graph {GraphName} for device {DeviceId}", graph.Name, _deviceId);
            ErrorMessage = GraphErrors.Describe(ex);
            ClearDisplay();
            Legend.Clear();
            RaiseLegendChanged();
        }
        catch (LibreNmsApiException ex)
        {
            // A failure for a window, graph or comparison since left behind: the current one stands.
            _logger.LogDebug(ex, "A graph no longer shown failed to load for device {DeviceId}", _deviceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && version == _loadVersion)
        {
            _logger.LogWarning(ex, "Could not display graph {GraphName} for device {DeviceId}", graph.Name, _deviceId);
            ErrorMessage = "This graph couldn't be displayed. Try refreshing it or opening it in LibreNMS.";
            ClearDisplay();
            Legend.Clear();
            RaiseLegendChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any other failure for a graph no longer shown: noted, and the current one stands.
            _logger.LogDebug(ex, "A graph no longer shown couldn't be displayed for device {DeviceId}", _deviceId);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    // --------------------------------------------------------------- legend

    private const int GraphWidth = 1000;
    // About the graph card's shape beside the series card, so the graph fills it.
    private const int GraphHeight = 520;

    private int _loadVersion;
    private string? _raw;
    private IReadOnlyList<GraphLegendEntry>? _entries;
    private HashSet<string> _hidden = new(StringComparer.Ordinal);
    private IReadOnlyList<Sensor>? _sensors;

    /// <summary>The app's own legend (see GraphLegend) - empty when LibreNMS's legend is in the graph instead.</summary>
    public ObservableCollection<GraphLegendItemViewModel> Legend { get; } = new();

    public bool HasLegend => Legend.Count > 0;

    /// <summary>Counted from the legend, not the saved names - a remembered sensor that has since gone hides nothing.</summary>
    public bool HasHiddenSeries => Legend.Any(i => !i.IsShown);

    /// <summary>"4 of 6 shown".</summary>
    public string ShownText => $"{Legend.Count(i => i.IsShown)} of {Legend.Count} shown";

    public RelayCommand ShowAllCommand => _showAll ??= new RelayCommand(() => SetHidden(Array.Empty<string>()));

    private RelayCommand? _showAll;

    /// <summary>Hides or shows one series.</summary>
    internal void Toggle(string name)
        => SetHidden(_hidden.Contains(name) ? _hidden.Where(n => n != name) : _hidden.Append(name));

    /// <summary>Shows only this series.</summary>
    internal void ShowOnly(string name)
        => SetHidden(Legend.Select(i => i.Name).Where(n => n != name));

    private void SetHidden(IEnumerable<string> hidden)
    {
        var next = new HashSet<string>(hidden, StringComparer.Ordinal);

        // Turning the last one off too would leave an empty graph - not something to ask for.
        if (_entries is null || _entries.All(e => next.Contains(e.Name)))
        {
            return;
        }

        _hidden = next;
        if (SelectedGraph is { } graph)
        {
            var key = HiddenKey(GraphKey(graph, SelectedSource));
            if (_hidden.Count == 0)
            {
                _settings.Current.GraphHiddenSeries.Remove(key);
            }
            else
            {
                _settings.Current.GraphHiddenSeries[key] = _hidden.ToList();
            }

            _settings.SaveQuietly();
        }

        _ = RenderAsync(_loadVersion);
    }

    /// <summary>The graph as it should look now: the series shown, and the scale fitted to a lone sensor.</summary>
    private async Task RenderAsync(int version)
    {
        try { await RenderCoreAsync(version).ConfigureAwait(true); }
        catch (Exception ex) when (ex is not OperationCanceledException && version != _loadVersion)
        {
            // A render for a window or graph since left: the current one stands.
            _logger.LogDebug(ex, "A graph no longer shown couldn't be rendered for device {DeviceId}", _deviceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not render a graph for device {DeviceId}", _deviceId);
            ErrorMessage = "This graph couldn't be displayed. Try refreshing it or opening it in LibreNMS.";
            ClearDisplay();
            Legend.Clear();
            RaiseLegendChanged();
        }
    }

    private async Task RenderCoreAsync(int version)
    {
        if (_raw is not { } raw)
        {
            return;
        }

        var compared = IsCompared;
        if (_entries is not { } entries)
        {
            Legend.Clear();
            Display(GraphSvgTheming.Restyle(raw, comparison: compared).Svg);
            RaiseLegendChanged();
            return;
        }

        var hiddenIndexes = entries.Select((e, i) => (e, i)).Where(x => _hidden.Contains(x.e.Name)).Select(x => x.i).ToHashSet();
        var styled = GraphSvgTheming.Restyle(raw, hiddenIndexes, cropLegend: true, comparison: compared);

        if (styled.SeriesColours.Count != entries.Count)
        {
            // An all-NaN sensor may have a legend entry but no drawn series.
            // Their indices no longer agree: keep LibreNMS's complete legend
            // and drawing rather than colouring or hiding the wrong series.
            _entries = null;
            _hidden.Clear();
            Legend.Clear();
            Display(GraphSvgTheming.Restyle(raw, comparison: compared).Svg);
            RaiseLegendChanged();
            return;
        }

        // The values are each series' reading now: beside a window in the past they'd be read as its own.
        SyncLegend(!TimeRange.ShowsPresent ? entries.Select(e => e with { Value = null }).ToList() : entries, styled.SeriesColours, styled.ComparisonSeries);

        var shown = entries.Where(e => !_hidden.Contains(e.Name)).ToList();
        if (shown is [{ SensorId: { } sensorId } only] && entries.Count > 1 && _loaded is var (graph, _, singleRange))
        {
            // One sensor left: its own graph, so the scale fits it rather than every sensor. Of the graph on show, not one just chosen and still loading.
            try
            {
                var colour = styled.SeriesColours[entries.ToList().IndexOf(only)];
                var single = await SensorRawAsync(graph.Name, sensorId, singleRange).ConfigureAwait(true);
                if (version != _loadVersion || !_hidden.SetEquals(entries.Where(e => e != only).Select(e => e.Name)))
                {
                    return;
                }

                var singleAxis = GraphPlotArea.Find(single);
                PlotArea = singleAxis ?? GraphPlotArea.Whole;
                Events?.SetGraph(singleRange, singleAxis);
                Display(GraphSvgTheming.Restyle(single, mainColour: colour).Svg, only, singleRange);
                return;
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogDebug(ex, "Could not load sensor {SensorId}'s own graph - keeping the shared scale", sensorId);
            }

            // The sensor's graph failed after the window, graph or series changed: what's shown now stands.
            if (version != _loadVersion || !_hidden.SetEquals(entries.Where(e => e != only).Select(e => e.Name)))
            {
                return;
            }
        }

        PlotArea = _aggregateAxis ?? GraphPlotArea.Whole;
        if (_shownRange is { } shownRange)
        {
            Events?.SetGraph(shownRange, _aggregateAxis);
        }

        Display(styled.Svg);
    }

    private void SyncLegend(IReadOnlyList<GraphLegendEntry> entries, IReadOnlyList<string> colours, IReadOnlySet<int> comparison)
    {
        // Rebuilt when anything shown changes - a new window changes a comparison's dates.
        if (Legend.Count != entries.Count
            || Legend.Select((item, i) => item.Name != entries[i].Name || item.Detail != entries[i].Detail || item.Value != entries[i].Value || item.Colour != colours[i]).Any(changed => changed))
        {
            Legend.Clear();
            for (var i = 0; i < entries.Count; i++)
            {
                Legend.Add(new GraphLegendItemViewModel(entries[i], colours[i], this, comparison.Contains(i)));
            }
        }

        foreach (var item in Legend)
        {
            item.IsShown = !_hidden.Contains(item.Name);
        }

        RaiseLegendChanged();
    }

    private void RaiseLegendChanged()
    {
        OnPropertyChanged(nameof(HasLegend));
        OnPropertyChanged(nameof(HasSidePanel));
        OnPropertyChanged(nameof(HasHiddenSeries));
        OnPropertyChanged(nameof(ShownText));
    }

    /// <summary>The series names for this graph, in LibreNMS's drawing order - or null when it isn't a graph we can name the series of.</summary>
    /// <summary>
    /// Names for each of the graph's series (one per LibreNMS legend entry,
    /// in its colours) - the API's where it has them, then LibreNMS's own
    /// graph definitions, then the graph's own name for a lone series. Null
    /// when none of them fits, so LibreNMS's legend stays.
    /// </summary>
    /// <remarks>
    /// With the previous period drawn (#749), its entries are "Previous in"
    /// and "Previous out", by the side of the axis LibreNMS draws them on - a
    /// device's traffic compares its totals, not each port - and the rest are
    /// named as without it.
    /// </remarks>
    private async Task<IReadOnlyList<GraphLegendEntry>?> NameSeriesAsync(GraphType graph, GraphSource? source, StyledGraph styled, GraphTimeRange? comparedWith)
    {
        var legendColours = styled.LegendColours;
        if (comparedWith is null || styled.ComparisonSeries.Count == 0)
        {
            return await NameSeriesAsync(graph, source, legendColours).ConfigureAwait(true);
        }

        var own = legendColours.Where((_, i) => !styled.ComparisonSeries.Contains(i)).ToList();
        if (own.Count == 0 || await NameSeriesAsync(graph, source, own).ConfigureAwait(true) is not { } ownEntries || ownEntries.Count != own.Count)
        {
            return null;
        }

        var window = TimeRange.Describe(comparedWith);
        var entries = new List<GraphLegendEntry>(legendColours.Count);
        var next = 0;
        for (var i = 0; i < legendColours.Count; i++)
        {
            entries.Add(styled.ComparisonSeries.Contains(i)
                ? new GraphLegendEntry(IsAboveAxis(legendColours[i]) ? "Previous in" : "Previous out", window, null)
                : ownEntries[next++]);
        }

        return entries;
    }

    /// <summary>LibreNMS 26.12 draws the previous period's inbound line above the axis in #333300 (#C8C870 dark), outbound below it.</summary>
    private static bool IsAboveAxis(string legendColour)
        => legendColour.Equals("#333300", StringComparison.OrdinalIgnoreCase) || legendColour.Equals("#C8C870", StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<GraphLegendEntry>?> NameSeriesAsync(GraphType graph, GraphSource? source, IReadOnlyList<string> legendColours)
    {
        if (legendColours.Count == 0)
        {
            return null;
        }

        if (source?.Port is { } port)
        {
            // A port's graph: named from LibreNMS's port graphs, its values the port's own, as of now.
            if (GraphSeriesNames.Resolve(graph.Name, legendColours) is { } portNames)
            {
                // Errors and broadcast/multicast take their counters from the port's statistics,
                // which carry its fresh row too; the other graphs need only the row.
                if (graph.Name is "port_errors" or "port_nupkts" && await StatisticsAsync(port).ConfigureAwait(true) is { } statistics)
                {
                    return GraphLegend.ForPort(graph.Name, portNames, statistics.Port, statistics);
                }

                return GraphLegend.ForPort(graph.Name, portNames, await FreshPortAsync(port).ConfigureAwait(true));
            }

            return legendColours.Count == 1 ? [new GraphLegendEntry(graph.Description, null, null)] : null;
        }

        if (await LegendEntriesAsync(graph.Name).ConfigureAwait(true) is { } fromApi && fromApi.Count == legendColours.Count)
        {
            return fromApi;
        }

        if (GraphSeriesNames.Resolve(graph.Name, legendColours) is { } names)
        {
            return names.Select(n => new GraphLegendEntry(n, null, null)).ToList();
        }

        return legendColours.Count == 1 ? [new GraphLegendEntry(graph.Description ?? graph.Name, null, null)] : null;
    }

    private async Task<IReadOnlyList<GraphLegendEntry>?> LegendEntriesAsync(string graphName)
    {
        try
        {
            if (graphName == GraphLegend.TrafficGraph)
            {
                return GraphLegend.ForTraffic(await _client.Ports.ListForDeviceAsync(_deviceId).ConfigureAwait(true));
            }

            if (graphName == GraphLegend.ProcessorGraph)
            {
                return GraphLegend.ForProcessors(await _client.Health.ListProcessorsAsync(_deviceId).ConfigureAwait(true));
            }

            if (GraphLegend.SensorClassOf(graphName) is { } sensorClass)
            {
                _sensors ??= (await _client.Sensors.ListAsync().ConfigureAwait(true)).Where(s => s.DeviceId == _deviceId).ToList();
                var entries = GraphLegend.ForSensors(_sensors, sensorClass);
                return entries.Count > 0 ? entries : null;
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not name the series of {GraphName} - showing LibreNMS's legend", graphName);
        }

        return null;
    }

    /// <summary>The port and its counters for the errors and broadcast/multicast legends (#756); null when they can't be read.</summary>
    private async Task<PortStatistics?> StatisticsAsync(Port port)
    {
        if (port.PortId <= 0)
        {
            return null;
        }

        try
        {
            return await _client.Ports.GetStatisticsAsync(port.PortId).ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not read port {PortId}'s statistics on device {DeviceId}", port.PortId, _deviceId);
            return null;
        }
    }

    /// <summary>The port as LibreNMS has it now - for its current rates; as listed when that fails.</summary>
    private async Task<Port> FreshPortAsync(Port port)
    {
        try
        {
            var ports = await _client.Ports.ListForDeviceAsync(_deviceId).ConfigureAwait(true);
            return ports.FirstOrDefault(p => p.IfName == port.IfName) ?? port;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not refresh port {IfName}'s rates on device {DeviceId}", port.IfName, _deviceId);
            return port;
        }
    }

    /// <summary>LibreNMS's graph with its legend - the device's, or the port's - and its previous period when comparing.</summary>
    private Task<GraphImage> ImageAsync(GraphType graph, GraphSource? source, GraphTimeRange range)
    {
        var comparison = IsComparing && CanCompare ? GraphComparison.PreviousPeriod : GraphComparison.None;
        return _images.GetAsync(_client, new GraphImageRequest(TargetOf(graph, source), range, GraphWidth, GraphHeight, Legend: true, Comparison: comparison));
    }

    private async Task<string> SensorRawAsync(string graphName, int sensorId, GraphTimeRange range)
        => (await _images.GetAsync(_client, new GraphImageRequest(GraphTarget.Sensor(_deviceId, graphName, sensorId), range, GraphWidth, GraphHeight, Legend: false)).ConfigureAwait(true)).Svg;

    private string HiddenKey(string graphName) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{_deviceId}:{graphName}");

    private IReadOnlyList<string> HiddenSetting(string graphName)
        => _settings.Current.GraphHiddenSeries.TryGetValue(HiddenKey(graphName), out var hidden) ? hidden : Array.Empty<string>();
}

/// <summary>One series in the Graphs section's legend: click to hide or show it, shift-click for only it.</summary>
public sealed class GraphLegendItemViewModel : ObservableObject
{
    private readonly GraphsSectionViewModel _owner;
    private bool _isShown = true;

    public GraphLegendItemViewModel(GraphLegendEntry entry, string colour, GraphsSectionViewModel owner, bool isComparison = false)
    {
        _owner = owner;
        IsComparison = isComparison;
        Name = entry.Name;
        Detail = entry.Detail;
        Value = entry.Value;
        Colour = colour;
        ToggleCommand = new RelayCommand(() => _owner.Toggle(Name));
        OnlyCommand = new RelayCommand(() => _owner.ShowOnly(Name));
    }

    public string Name { get; }

    /// <summary>The previous period, drawn dashed - its swatch is dashed too, so it reads without colour.</summary>
    public bool IsComparison { get; }

    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public string? Value { get; }

    /// <summary>The series' colour as "#RRGGBB" - views turn it into a brush.</summary>
    public string Colour { get; }

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (SetProperty(ref _isShown, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>"Previous in, hidden" - the name and whether it's drawn, for a screen reader.</summary>
    public string AccessibleName => $"{Name}, {(IsShown ? "shown" : "hidden")}";

    public RelayCommand ToggleCommand { get; }

    public RelayCommand OnlyCommand { get; }
}

/// <summary>What the Graphs section's graphs are of: the device (no port), or one of its ports.</summary>
public sealed class GraphSource
{
    public GraphSource(string name, Port? port)
    {
        Name = name;
        Port = port;
    }

    public string Name { get; }

    public Port? Port { get; }

    public string? IfName => Port?.IfName;

    public bool IsPort => Port is not null;

    /// <summary>The picker's closed display - see <see cref="GraphType.ToString"/>.</summary>
    public override string ToString() => Name;
}
