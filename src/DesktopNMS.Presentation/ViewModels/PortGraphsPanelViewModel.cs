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
/// The port graphs panel under a table of ports - Device Details' Ports
/// tab (#8) and the Neighbours tab: one port's traffic, unicast packets,
/// broadcast/multicast packets and errors side by side, without their
/// legends (a click opens one full size in Graphs, legend and all), with a time range,
/// and a chevron that folds it down to its header line so the table gets
/// the full height (remembered, shared by both). LibreNMS draws the graphs
/// itself - see <see cref="IGraphsApi.GetPortSvgAsync"/>. The port's PoE
/// draw joins them only where the switch keeps it per port. Under each graph,
/// its values as of the last poll - discards with the errors - from one read
/// of the port when it's picked (#756), never for the port list.
/// </summary>
public sealed class PortGraphsPanelViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly ILogger _logger;

    /// <summary>The graphs fetched for this panel, so going back to a window or port is instant (#749).</summary>
    private readonly GraphImageCache _images = new(capacity: 96);

    private int _deviceId;
    private string? _ifName;
    private string? _problem;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private bool _hasPort;
    private int _version;
    private (int DeviceId, string IfName)? _shown;
    private int? _portId;
    private string? _noStatistics;
    private object? _state;
    private int _statisticsVersion;
    private IUiTimer? _canvasSettle;
    private (int Width, int Height) _drawnFor;
    private int _loads;

    public PortGraphsPanelViewModel(ILibreNmsClient client, ISettingsStore settings, ILogger logger)
    {
        _client = client;
        _settings = settings;
        _logger = logger;

        Graphs = new ObservableCollection<PortGraphViewModel>(
            AllTypes.Select(t => new PortGraphViewModel(t.Name, t.Description, Open, AddToDashboard, isOffered: t != PoeGraph, SubjectOf)));
        Poe = Graphs.Single(g => g.GraphType == PoeGraph.Name);
        ShownGraphs = new ObservableCollection<PortGraphViewModel>(Graphs.Where(g => g.IsOffered));
        Poe.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PortGraphViewModel.IsOffered))
            {
                return;
            }

            if (Poe.IsOffered && !ShownGraphs.Contains(Poe))
            {
                ShownGraphs.Add(Poe);
            }
            else if (!Poe.IsOffered)
            {
                ShownGraphs.Remove(Poe);
            }

            OnPropertyChanged(nameof(ColumnCount));
        };

        TimeRange = new GraphTimeRangeViewModel(navigable: true);
        TimeRange.Changed += (_, _) => _ = LoadAsync();
        TimeRange.Moved += (_, _) => _version++;
        ToggleCommand = new RelayCommand(() => IsCollapsed = !IsCollapsed);
        EditDescriptionCommand = new RelayCommand(() =>
        {
            if (_portId is { } portId)
            {
                EditDescriptionRequested?.Invoke(this, portId);
            }
        });
    }

    /// <summary>The port graphs LibreNMS draws for any port (checked live - the rest, like PAgP or FDB count, only exist on some).</summary>
    public static IReadOnlyList<GraphType> Types { get; } =
    [
        new() { Name = "port_bits", Description = "Traffic" },
        new() { Name = "port_upkts", Description = "Unicast packets" },
        new() { Name = "port_nupkts", Description = "Broadcast and multicast packets" },
        new() { Name = "port_errors", Description = "Errors" },
    ];

    /// <summary>
    /// A port's Power over Ethernet draw - consumption, peak, allocated and
    /// available watts. Most switches don't keep it per port (LibreNMS has no
    /// data for it), so it's offered beside <see cref="Types"/> rather than in them.
    /// </summary>
    public static GraphType PoeGraph { get; } = new() { Name = GraphSeriesNames.PortPoeGraph, Description = "PoE draw" };

    /// <summary>Every port graph a port can have: <see cref="Types"/>, then <see cref="PoeGraph"/>.</summary>
    public static IReadOnlyList<GraphType> AllTypes { get; } = [.. Types, PoeGraph];

    public ObservableCollection<PortGraphViewModel> Graphs { get; }

    /// <summary>The PoE graph's tile - shown only once the switch turns out to keep PoE history for the port.</summary>
    public PortGraphViewModel Poe { get; }

    /// <summary>The graphs the panel shows: <see cref="Graphs"/> without PoE on a port that has no PoE history.</summary>
    public ObservableCollection<PortGraphViewModel> ShownGraphs { get; }

    /// <summary>Four graphs across, or five when the port has PoE history.</summary>
    public int ColumnCount => ShownGraphs.Count;

    /// <summary>A graph clicked: open it full size in Graphs, with its legend - (device, ifName, graph type).</summary>
    public event EventHandler<PortGraphOpenRequest>? OpenRequested;

    private void Open(PortGraphViewModel graph)
    {
        if (_ifName is { } ifName)
        {
            OpenRequested?.Invoke(this, new PortGraphOpenRequest(_deviceId, ifName, graph.GraphType));
        }
    }

    /// <summary>A graph's "Add to dashboard" (#285): (device, ifName, graph type) and a title for the widget.</summary>
    public event EventHandler<PortGraphAddRequest>? AddToDashboardRequested;

    private string? _notice;
    private IUiTimer? _noticeTimer;

    /// <summary>"Traffic added to the dashboard" for a few seconds in the header, after Add to dashboard.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    private void AddToDashboard(PortGraphViewModel graph)
    {
        if (_ifName is not { } ifName)
        {
            return;
        }

        AddToDashboardRequested?.Invoke(this, new PortGraphAddRequest(_deviceId, ifName, graph.GraphType, $"{ifName} · {graph.Title}"));

        Notice = $"{graph.Title} added to the dashboard";
        _noticeTimer?.Stop();
        _noticeTimer = UiThread.CreateTimer(TimeSpan.FromSeconds(4));
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer?.Stop();
            Notice = null;
        };
        _noticeTimer.Start();
    }

    /// <summary>One graph as asked about: the port, which graph and the window on show (#331).</summary>
    private IntelligenceSubject? SubjectOf(PortGraphViewModel graph)
    {
        if (_ifName is not { } ifName) return null;
        var port = _portId is { } id ? new Port { PortId = id, DeviceId = _deviceId, IfName = ifName } : null;
        var target = IntelligenceObjectTargets.From(port) ?? IntelligenceObjectTargets.Create(new("device", _deviceId), "Device");
        return new(target, graph.ShownWindow is { } window
            ? IntelligenceAttachments.ForGraph($"{graph.Title} · {ifName}", graph.GraphType, window, _deviceId, null, port)
            : null);
    }

    public GraphTimeRangeViewModel TimeRange { get; }

    public RelayCommand ToggleCommand { get; }

    /// <summary>The pencil beside the port's name (#839).</summary>
    public RelayCommand EditDescriptionCommand { get; }

    /// <summary>The pencil was pressed, for the port with this LibreNMS ID. Whoever shows the panel opens the editor, then updates its own row.</summary>
    public event EventHandler<int>? EditDescriptionRequested;

    /// <summary>Only a port LibreNMS knows has a description to change.</summary>
    public bool CanEditDescription => _portId is not null;

    /// <summary>A port to show - the panel's hidden until one is picked.</summary>
    public bool HasPort
    {
        get => _hasPort;
        private set => SetProperty(ref _hasPort, value);
    }

    /// <summary>The header's bold part - the port, or the neighbour on it.</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>The header's rest - " - port 5 on sw-access-01", " - uplink".</summary>
    public string Subtitle
    {
        get => _subtitle;
        set => SetProperty(ref _subtitle, value);
    }

    /// <summary>Folded down to its header line - remembered, quietly (nothing else cares).</summary>
    public bool IsCollapsed
    {
        get => _settings.Current.PortGraphsCollapsed;
        set
        {
            if (_settings.Current.PortGraphsCollapsed == value)
            {
                return;
            }

            _settings.Current.PortGraphsCollapsed = value;
            _settings.SaveQuietly();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ToggleGlyph));

            // Folded, nothing was drawn - catch up now it's open.
            if (!value)
            {
                _ = LoadAsync();
            }
        }
    }

    /// <summary>Chevron down while open (fold it away), up while folded (bring it back).</summary>
    public string ToggleGlyph => IsCollapsed ? "" : "";

    /// <summary>
    /// Shows this port's graphs. <paramref name="ifName"/> null means the
    /// port's not known to LibreNMS - <paramref name="problem"/> says so in
    /// place of the graphs.
    /// </summary>
    /// <param name="portId">The port's LibreNMS ID, for the values under its graphs; null when it isn't known.</param>
    /// <param name="noStatistics">Why those values would mislead, shown instead of them; null to show them.</param>
    /// <param name="state">What the caller last read of the port, where it keeps that current: when it changes, so may the values, so they are read again.</param>
    public void Show(int deviceId, string? ifName, string title, string subtitle, string? problem = null, int? portId = null, string? noStatistics = null, object? state = null)
    {
        var name = string.IsNullOrWhiteSpace(ifName) ? null : ifName;
        var samePort = HasPort && _deviceId == deviceId && _ifName == name && _portId == portId && _noStatistics == noStatistics;
        var sameState = Equals(_state, state);
        _deviceId = deviceId;
        _portId = portId;
        _noStatistics = noStatistics;
        _state = state;
        _ifName = name;
        _problem = problem;
        Title = title;
        Subtitle = subtitle;
        HasPort = true;
        OnPropertyChanged(nameof(CanEditDescription));
        _ = LoadAsync();
        if (!samePort)
        {
            _ = LoadStatisticsAsync();
        }
        else if (!sameState)
        {
            // The last ones stay up until the new ones come, rather than blink with every refresh.
            _ = LoadStatisticsAsync(keepValues: true);
        }
    }

    /// <summary>The size graphs are asked for at.</summary>
    public (int Width, int Height) Canvas { get; private set; } = (400, 150);

    /// <summary>
    /// The room each graph has. LibreNMS draws them to fit it, so they fill
    /// their tiles and their labels aren't shrunk with them. Rounded, and
    /// loaded once a resize pauses, so dragging a window's edge doesn't ask
    /// for a picture of every size on the way.
    /// </summary>
    public void SetCanvas(double width, double height)
    {
        const int step = 40;
        if (width < step || height < 1)
        {
            return;
        }

        var canvas = ((int)Math.Round(width / step) * step, (int)Math.Round(height));
        if (canvas == Canvas)
        {
            return;
        }

        Canvas = canvas;
        if (_canvasSettle is null)
        {
            _canvasSettle = UiThread.CreateTimer(GraphTimeRangeViewModel.SettleDelay);
            _canvasSettle.Tick += (_, _) =>
            {
                // PoE's tile makes room for itself or gives it back once its graph is answered, so wait for that.
                if (_loads > 0)
                {
                    return;
                }

                _canvasSettle.Stop();
                if (_drawnFor != Canvas)
                {
                    _ = LoadAsync();
                }
            };
        }

        _canvasSettle.Stop();
        _canvasSettle.Start();
    }

    public void Clear()
    {
        _version++;
        _statisticsVersion++;
        _shown = null;
        HasPort = false;
        _ifName = null;
        _portId = null;
        foreach (var graph in Graphs)
        {
            graph.Show(null, null);
            graph.Facts.Clear();
        }

        Poe.IsOffered = false;
    }

    /// <summary>
    /// The values under every graph: one request for this one port when it's
    /// picked, not with each time window - LibreNMS keeps only its latest poll's.
    /// </summary>
    private async Task LoadStatisticsAsync(bool keepValues = false)
    {
        var version = ++_statisticsVersion;
        if (_portId is not { } portId)
        {
            ShowFacts(facts => facts.ShowMessage("LibreNMS doesn't know this port."));
            return;
        }

        if (_noStatistics is { } reason)
        {
            ShowFacts(facts => facts.ShowMessage(reason));
            return;
        }

        if (!keepValues)
        {
            ShowFacts(facts => facts.BeginLoad());
        }

        try
        {
            var statistics = await _client.Ports.GetStatisticsAsync(portId).ConfigureAwait(true);
            if (version == _statisticsVersion)
            {
                ShowFacts(statistics is null
                    ? facts => facts.ShowMessage("LibreNMS no longer has this port.")
                    : facts => facts.Show(statistics));
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not read port {PortId}'s current values", portId);
            if (version == _statisticsVersion)
            {
                var message = ex.IsPermissionDenied ? "This account can't read this port's current values." : "Couldn't read current values.";
                ShowFacts(facts => facts.ShowMessage(message));
            }
        }
    }

    private void ShowFacts(Action<PortGraphFactsViewModel> show)
    {
        foreach (var graph in Graphs)
        {
            show(graph.Facts);
        }
    }

    /// <summary>Every graph at once; a newer port or time range wins over one still loading.</summary>
    private async Task LoadAsync()
    {
        var version = ++_version;

        // Folded away: nothing to draw them in - they load when it's opened.
        if (!HasPort || IsCollapsed)
        {
            return;
        }

        if (_ifName is not { } ifName)
        {
            Poe.IsOffered = false;
            foreach (var graph in Graphs)
            {
                graph.Show(null, _problem ?? "LibreNMS doesn't know this port.");
            }

            return;
        }

        _drawnFor = Canvas;
        var deviceId = _deviceId;
        var range = TimeRange.ToFixedRange();

        // Another window of the same port: keep its graphs up until the new ones come.
        var samePort = _shown == (deviceId, ifName);
        _shown = (deviceId, ifName);

        // A new port's PoE tile stays away until its graph turns out to exist.
        if (!samePort)
        {
            Poe.IsOffered = false;
        }

        async Task LoadOne(PortGraphViewModel graph)
        {
            graph.BeginLoad(keepImage: samePort);
            try
            {
                var image = await _images.GetAsync(_client, new GraphImageRequest(GraphTarget.Port(deviceId, ifName, graph.GraphType), range, Canvas.Width, Canvas.Height, Legend: false)).ConfigureAwait(true);

                // A newer port or window has been asked for since: this reply is stale.
                if (version == _version)
                {
                    graph.Show(GraphSvgTheming.ApplyCurrentTheme(image.Svg), null, GraphPlotArea.Find(image.Svg), range);
                    graph.IsOffered = true;
                }
            }
            catch (LibreNmsApiException ex) when (graph == Poe)
            {
                // No PoE history (LibreNMS's "No Data files"), or none this account may see:
                // the tile stays away rather than taking a fifth of the row to say so.
                _logger.LogDebug(ex, "No PoE graph for port {IfName} on device {DeviceId}", ifName, deviceId);
                if (version == _version)
                {
                    graph.Show(null, null);
                    graph.IsOffered = false;
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not load the {GraphType} graph for port {IfName} on device {DeviceId}", graph.GraphType, ifName, deviceId);
                if (version == _version)
                {
                    graph.Show(null, GraphErrors.Describe(ex));
                }
            }
        }

        _loads++;
        try
        {
            await Task.WhenAll(Graphs.Select(LoadOne)).ConfigureAwait(true);
        }
        finally
        {
            _loads--;
        }
    }
}

/// <summary>One of the port graphs panel's graphs.</summary>
public sealed class PortGraphViewModel : ObservableObject
{
    private string? _svg;
    private bool _isLoading;
    private string? _errorMessage;
    private GraphPlotArea _plotArea = GraphPlotArea.Whole;

    private bool _isOffered;
    private readonly Func<PortGraphViewModel, IntelligenceSubject?>? _subject;

    public PortGraphViewModel(string graphType, string title, Action<PortGraphViewModel>? open = null, Action<PortGraphViewModel>? addToDashboard = null, bool isOffered = true,
        Func<PortGraphViewModel, IntelligenceSubject?>? subject = null)
    {
        _subject = subject;
        GraphType = graphType;
        Title = title;
        _isOffered = isOffered;
        Facts = new PortGraphFactsViewModel(graphType, title);
        OpenCommand = new RelayCommand(() => open?.Invoke(this), () => open is not null && Svg is not null);
        AddToDashboardCommand = new RelayCommand(() => addToDashboard?.Invoke(this), () => addToDashboard is not null);
    }

    /// <summary>This graph as asked about, or null when its port isn't known.</summary>
    public IntelligenceSubject? IntelligenceSubject => _subject?.Invoke(this);

    /// <summary>Opens this graph full size in Graphs.</summary>
    public RelayCommand OpenCommand { get; }

    /// <summary>Puts this graph on the dashboard as a Graph widget (#285).</summary>
    public RelayCommand AddToDashboardCommand { get; }

    /// <summary>LibreNMS's graph name, e.g. "port_errors".</summary>
    public string GraphType { get; }

    /// <summary>Under the graph: its values as of the last poll, in and out.</summary>
    public PortGraphFactsViewModel Facts { get; }

    /// <summary>Whether the panel shows this graph at all - false for PoE on a port without PoE history.</summary>
    public bool IsOffered
    {
        get => _isOffered;
        set => SetProperty(ref _isOffered, value);
    }

    public string Title { get; }

    public string? Svg
    {
        get => _svg;
        private set
        {
            if (SetProperty(ref _svg, value))
            {
                OpenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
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

    /// <summary>Where the time axis runs across the graph, for a drag or wheel over it.</summary>
    public GraphPlotArea PlotArea
    {
        get => _plotArea;
        private set => SetProperty(ref _plotArea, value);
    }

    /// <summary>Starts loading a new port's graph, or another window of this one.</summary>
    /// <param name="keepImage">Another window of the same port: the old image stays until the new one comes, so moving through windows doesn't flash the graph empty.</param>
    public void BeginLoad(bool keepImage = false)
    {
        if (!keepImage)
        {
            Svg = null;
        }

        ErrorMessage = null;
        IsLoading = true;
    }

    /// <summary>The window the image on show covers, which can be the last one while another loads. Null without an image.</summary>
    public GraphTimeRange? ShownWindow => Svg is null ? null : _shownWindow;

    private GraphTimeRange? _shownWindow;

    public void Show(string? svg, string? error, GraphPlotArea? plotArea = null, GraphTimeRange? window = null)
    {
        _shownWindow = window;
        Svg = svg;
        ErrorMessage = error;
        PlotArea = plotArea ?? GraphPlotArea.Whole;
        IsLoading = false;
    }
}

/// <summary>A port graph to open full size in Graphs.</summary>
public sealed record PortGraphOpenRequest(int DeviceId, string IfName, string GraphType);

/// <summary>A port graph to put on the dashboard (#285), with the widget's title.</summary>
public sealed record PortGraphAddRequest(int DeviceId, string IfName, string GraphType, string Title);
