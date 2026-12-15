using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// What happened to a device during the graph's window, marked along the
/// graph (#753): LibreNMS's event log, alert log and outages, and Graylog
/// and Unimus when they're set up and turned on here. Read by Core's
/// <see cref="GraphEventReader"/> (DashyNMS/core#156, #157).
/// </summary>
/// <remarks>
/// <para>
/// LibreNMS is read first and shown at once; each integration is read on its
/// own and added as it arrives, so a slow or failing one never holds the
/// others up. A window, source or device left behind cancels its reads, and
/// a reply for one is dropped.
/// </para>
/// <para>
/// Markers are placed against the window of the graph that's shown, not the
/// one being loaded, so they stay on the plot through a pan or zoom. Those
/// closer than <see cref="MarkerSpacing"/> pixels are grouped. Where the
/// graph's time axis can't be found, the events are listed in time order
/// instead, as placing them would be a guess.
/// </para>
/// </remarks>
public sealed class GraphEventsViewModel : ObservableObject, IDisposable
{
    /// <summary>Markers closer than this many pixels share one: a marker is 28 wide, so nearer than this they'd overlap.</summary>
    public const double MarkerSpacing = 32;

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");

    private readonly Func<Device> _device;
    private readonly ILibreNmsClient _client;
    private readonly IGraylogApi _graylog;
    private readonly IUnimusApi _unimus;
    private readonly ISettingsStore _settings;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;

    private GraphEventReader? _reader;
    private GraphEventOptions? _readerOptions;
    private CancellationTokenSource? _loading;
    private GraphEventRequest? _request;
    private GraphEventBatch? _batch;
    private int _pending;

    private bool _isEnabled = true;
    private bool _showLibreNms = true;
    private bool _showGraylog;
    private bool _showUnimus;
    private bool _isListShown;
    private GraphTimeRange? _shownRange;
    private GraphPlotArea _plotArea = GraphPlotArea.Whole;
    private bool _axisFound;
    private double _plotWidth;
    private int? _portId;
    private GraphEventMarkerViewModel? _selectedMarker;
    private bool _notesDismissed;
    private bool _disposed;

    public GraphEventsViewModel(
        Func<Device> device,
        ILibreNmsClient client,
        IGraylogApi graylog,
        IUnimusApi unimus,
        ISettingsStore settings,
        ILogger logger,
        TimeProvider? time = null,
        TimeZoneInfo? zone = null)
    {
        _device = device;
        _client = client;
        _graylog = graylog;
        _unimus = unimus;
        _settings = settings;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;

        Categories = new ReadOnlyCollection<GraphEventCategoryFilter>(
        [
            new("Availability", "Down and back up", [GraphEventCategory.Availability], this),
            new("Reboots", "Uptime reset", [GraphEventCategory.Reboot], this),
            new("Interfaces", "Port changes", [GraphEventCategory.Interface], this),
            new("Sensors", "Sensors added or changed", [GraphEventCategory.Sensor], this),
            new("Alerts", "Raised, acknowledged and recovered", [GraphEventCategory.Alert, GraphEventCategory.Recovery, GraphEventCategory.Acknowledgement], this),
            new("Config changes", "From Unimus", [GraphEventCategory.ConfigChange, GraphEventCategory.ConfigBackup], this, appliesTo: () => CanShowUnimus),
            new("Logs", "Graylog messages", [GraphEventCategory.Log], this, appliesTo: () => CanShowGraylog),
            new("Other", "Everything else in the event log", [GraphEventCategory.Other], this, isShown: false),
        ]);

        ClosePanelCommand = new RelayCommand(ClosePanel);
    }

    /// <summary>Asks Device Details to show an event where it came from - the event log, alert history, Graylog or Config.</summary>
    public event EventHandler<GraphEvent>? OpenRequested;

    // --------------------------------------------------------------- what to show

    /// <summary>Events are marked on the graph at all.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                if (value)
                {
                    Reload();
                }
                else
                {
                    Cancel();
                    _batch = null;
                    Rebuild();
                }
            }
        }
    }

    /// <summary>LibreNMS's event log, alert log and outages.</summary>
    public bool ShowLibreNms
    {
        get => _showLibreNms;
        set => SetSource(ref _showLibreNms, value, GraphEventSource.EventLog, GraphEventSource.AlertLog, GraphEventSource.Outages);
    }

    /// <summary>The device's Graylog messages. Off until turned on: it's another server to ask.</summary>
    public bool ShowGraylog
    {
        get => _showGraylog;
        set => SetSource(ref _showGraylog, value, GraphEventSource.Graylog);
    }

    /// <summary>Configuration changes Unimus saw. Off until turned on: it's another server to ask.</summary>
    public bool ShowUnimus
    {
        get => _showUnimus;
        set => SetSource(ref _showUnimus, value, GraphEventSource.Unimus);
    }

    /// <summary>Graylog is set up in Settings, so it can be offered.</summary>
    public bool CanShowGraylog => _graylog.IsConfigured;

    /// <summary>Unimus is set up in Settings, so it can be offered.</summary>
    public bool CanShowUnimus => _unimus.IsConfigured;

    /// <summary>The kinds of event to mark, each turned on or off.</summary>
    public IReadOnlyList<GraphEventCategoryFilter> Categories { get; }

    /// <summary>The kinds offered: Graylog's and Unimus's only once they're set up.</summary>
    public IReadOnlyList<GraphEventCategoryFilter> OfferedCategories => Categories.Where(c => c.Applies).ToList();

    /// <summary>"6 of 8 kinds" - for the categories button.</summary>
    public string CategoriesText
    {
        get
        {
            var offered = OfferedCategories;
            return $"{offered.Count(c => c.IsShown)} of {offered.Count} kinds";
        }
    }

    /// <summary>"Kinds of event shown, 6 of 8 kinds" - the button's name, with its count.</summary>
    public string CategoriesAccessibleName => "Kinds of event shown, " + CategoriesText;

    /// <summary>The events are listed in time order under the graph, as well as marked on it.</summary>
    public bool IsListShown
    {
        get => _isListShown;
        set
        {
            if (SetProperty(ref _isListShown, value))
            {
                OnPropertyChanged(nameof(ShowsList));
                OnPropertyChanged(nameof(HasPanel));
                OnPropertyChanged(nameof(CanClosePanel));
            }
        }
    }

    /// <summary>The list is shown: asked for, or because the markers can't be placed.</summary>
    public bool ShowsList => IsEnabled && (_isListShown || !CanPlaceMarkers);

    /// <summary>The graph's time axis was found, so a marker's place on it is known.</summary>
    public bool CanPlaceMarkers => _axisFound;

    /// <summary>The markers' strip is shown under the graph.</summary>
    public bool ShowsMarkers => IsEnabled && CanPlaceMarkers;

    /// <summary>Why the events are listed rather than marked, when that's why.</summary>
    public string? UnplacedText => IsEnabled && !CanPlaceMarkers && Listed.Count > 0
        ? "This graph's time axis can't be found, so its events are listed in time order instead of marked on it."
        : null;

    // --------------------------------------------------------------- where the graph is

    /// <summary>
    /// The graph shown: its window and where its time axis runs. Markers are
    /// placed against this, not the window still loading.
    /// </summary>
    public void SetGraph(GraphTimeRange window, GraphPlotArea? plotArea)
    {
        _shownRange = window;
        _axisFound = plotArea is not null;
        _plotArea = plotArea ?? GraphPlotArea.Whole;
        OnPropertyChanged(nameof(CanPlaceMarkers));
        OnPropertyChanged(nameof(ShowsMarkers));
        OnPropertyChanged(nameof(PlotArea));
        Rebuild();
    }

    /// <summary>Where the time axis runs across the graph image.</summary>
    public GraphPlotArea PlotArea => _plotArea;

    /// <summary>The plot's width on screen, in pixels - so markers too close to tell apart are grouped. Set by the view as it's laid out.</summary>
    public double PlotWidth
    {
        get => _plotWidth;
        set
        {
            // Sub-pixel layout changes regroup nothing.
            if (Math.Abs(value - _plotWidth) >= 1)
            {
                _plotWidth = value;
                OnPropertyChanged();
                Rebuild();
            }
        }
    }

    /// <summary>
    /// The port the graph is of, or null for the device's own. On a port's
    /// graph, other ports' interface events are left out: they're not about it.
    /// </summary>
    public int? PortId
    {
        get => _portId;
        set
        {
            if (SetProperty(ref _portId, value))
            {
                Rebuild();
            }
        }
    }

    /// <summary>A port's name by its ID, for an interface event's detail; null when it isn't known.</summary>
    public Func<int, string?> PortName { get; set; } = _ => null;

    // --------------------------------------------------------------- what's shown

    /// <summary>The markers along the graph, oldest first.</summary>
    public ObservableCollection<GraphEventMarkerViewModel> Markers { get; } = new();

    /// <summary>Every event shown, oldest first - the list, and the way to every marker without a pointer.</summary>
    public ObservableCollection<GraphEventItemViewModel> Listed { get; } = new();

    public bool HasEvents => Listed.Count > 0;

    /// <summary>"12 events" or "No events in this window" - beside the controls.</summary>
    public string SummaryText => !IsEnabled ? string.Empty
        : IsLoading && Listed.Count == 0 ? "Loading events…"
        : Listed.Count == 0 ? NothingShownText
        : (Listed.Count == 1 ? "1 event" : $"{Listed.Count.ToString("N0", Culture)} events") + (IsLoading ? " · loading more…" : string.Empty);

    /// <summary>Why nothing is marked: no source or kind on, every event filtered out, or a quiet window.</summary>
    private string NothingShownText
        => NoSourceOn ? "Turn on a source to see events"
        : !OfferedCategories.Any(c => c.IsShown) ? "Turn on a kind to see events"
        : _batch?.Events.Count > 0 ? "No events of the kinds chosen"
        : "No events in this window";

    private bool NoSourceOn => !_showLibreNms && !(_showGraylog && CanShowGraylog) && !(_showUnimus && CanShowUnimus);

    /// <summary>What wasn't read, or couldn't be: one line each, so a gap is never taken for a quiet spell.</summary>
    public ObservableCollection<string> Notes { get; } = new();

    public bool HasNotes => Notes.Count > 0;

    public bool IsLoading => _pending > 0;

    /// <summary>The marker whose events are shown beside the graph.</summary>
    public GraphEventMarkerViewModel? SelectedMarker
    {
        get => _selectedMarker;
        set
        {
            var previous = _selectedMarker;
            if (SetProperty(ref _selectedMarker, value))
            {
                if (previous is not null)
                {
                    previous.IsSelected = false;
                }

                if (value is not null)
                {
                    value.IsSelected = true;
                }

                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasPanel));
                OnPropertyChanged(nameof(CanClosePanel));
                OnPropertyChanged(nameof(ShowsSelectionTitle));
                OnPropertyChanged(nameof(SelectedMarkers));
                OnPropertyChanged(nameof(SelectedEvents));
                OnPropertyChanged(nameof(SelectionTitle));
            }
        }
    }

    public bool HasSelection => _selectedMarker is not null;

    /// <summary>The selected marker on its own, for the guide line drawn up through the graph at its time.</summary>
    public IReadOnlyList<GraphEventMarkerViewModel> SelectedMarkers => _selectedMarker is { } marker ? [marker] : [];

    public IReadOnlyList<GraphEventItemViewModel> SelectedEvents => _selectedMarker?.Events ?? [];

    /// <summary>"3 events, 14:02 – 14:09" - the selected marker's heading.</summary>
    public string SelectionTitle => _selectedMarker?.Title ?? string.Empty;

    /// <summary>A group's heading is shown; one event's would only repeat it.</summary>
    public bool ShowsSelectionTitle => _selectedMarker?.IsGroup == true;

    /// <summary>Closes a marker's details and the list.</summary>
    public RelayCommand ClosePanelCommand { get; }

    /// <summary>The events card beside the graph has something to show: a marker's events, the list, or what wasn't read.</summary>
    public bool HasPanel => IsEnabled && (HasSelection || ShowsList || ShowsNotes);

    /// <summary>The notes on what wasn't read are shown: until closed, and again for the next window.</summary>
    public bool ShowsNotes => HasNotes && !_notesDismissed;

    /// <summary>Close does something: there's a selection, the list, or notes to put away. A list shown because markers can't be placed stays.</summary>
    public bool CanClosePanel => HasSelection || _isListShown || ShowsNotes;

    /// <summary>Closes a marker's details, the list and the notes - Esc closes the details first.</summary>
    private void ClosePanel()
    {
        SelectedMarker = null;
        IsListShown = false;
        _notesDismissed = true;
        RaisePanel();
    }

    private void RaisePanel()
    {
        OnPropertyChanged(nameof(ShowsNotes));
        OnPropertyChanged(nameof(HasPanel));
        OnPropertyChanged(nameof(CanClosePanel));
    }

    // --------------------------------------------------------------- loading

    /// <summary>Reads the events for a window - the graph's, as it starts loading.</summary>
    public Task LoadAsync(GraphTimeRange window)
    {
        if (_disposed || !window.IsFixed)
        {
            return Task.CompletedTask;
        }

        Cancel();
        _notesDismissed = false;
        _request = new GraphEventRequest(_device(), window.Start!.Value.UtcDateTime, window.End!.Value.UtcDateTime);
        if (!IsEnabled)
        {
            return Task.CompletedTask;
        }

        // What's marked now stays until its replacement arrives, placed against the graph still shown.
        var cancel = _loading = new CancellationTokenSource();
        return ReadAsync(_request, Wanted(), cancel.Token);
    }

    private void Reload()
    {
        if (!_disposed && _request is { } request)
        {
            Cancel();
            var cancel = _loading = new CancellationTokenSource();
            _ = ReadAsync(request, Wanted(), cancel.Token);
        }
    }

    /// <summary>The source groups turned on and available.</summary>
    private IEnumerable<GraphEventSource> Wanted()
    {
        if (_showLibreNms)
        {
            yield return GraphEventSource.EventLog;
        }

        if (_showGraylog && CanShowGraylog)
        {
            yield return GraphEventSource.Graylog;
        }

        if (_showUnimus && CanShowUnimus)
        {
            yield return GraphEventSource.Unimus;
        }
    }

    private async Task ReadAsync(GraphEventRequest request, IEnumerable<GraphEventSource> groups, CancellationToken cancellationToken)
    {
        var reader = Reader();
        var reads = groups.Select(group => group switch
        {
            GraphEventSource.Graylog => reader.ReadGraylogAsync(request, cancellationToken),
            GraphEventSource.Unimus => reader.ReadUnimusAsync(request, cancellationToken),
            _ => reader.ReadLibreNmsAsync(request, cancellationToken),
        }).ToList();

        if (reads.Count == 0)
        {
            Merge(new GraphEventBatch(request, []), replace: true);
            return;
        }

        var first = true;
        SetPending(_pending + reads.Count);
        while (reads.Count > 0)
        {
            var done = await Task.WhenAny(reads).ConfigureAwait(true);
            reads.Remove(done);

            // A cancelled read's count was already cleared with it.
            if (!cancellationToken.IsCancellationRequested)
            {
                SetPending(_pending - 1);
            }
            try
            {
                var batch = await done.ConfigureAwait(true);
                if (!_disposed && !cancellationToken.IsCancellationRequested && Equals(request, _request))
                {
                    // A source turned off while its read was in flight stays off, notes and all.
                    var kept = batch.Sources.Where(s => IsSourceShown(s.Source)).ToList();
                    var replace = first && !Equals(_batch?.Request, request);
                    if (kept.Count > 0 || replace)
                    {
                        var filtered = kept.Count == batch.Sources.Count ? batch : new GraphEventBatch(batch.Request, kept);
                        // The first answer for a new window replaces the last window's events.
                        Merge(filtered, replace);
                        first = false;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Left behind: a window, source or device since moved on from.
            }
            catch (Exception ex)
            {
                // Core reports a source's own failure in its result; this is something else.
                _logger.LogWarning(ex, "Could not read graph events for device {DeviceId}", request.Device.DeviceId);
            }
        }
    }

    private GraphEventReader Reader()
    {
        // Rebuilt when the settings it reads change: Graylog's field or Unimus's domain, say.
        var options = GraphEventOptions.FromSettings(_settings.Current);
        if (_reader is null || !Equals(options, _readerOptions))
        {
            _reader = new GraphEventReader(_client, _graylog, _unimus, options, _time);
            _readerOptions = options;
        }

        return _reader;
    }

    private void SetPending(int pending)
    {
        _pending = Math.Max(0, pending);
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(SummaryText));
    }

    private void Merge(GraphEventBatch batch, bool replace)
    {
        _batch = replace || _batch is null || !Equals(_batch.Request, batch.Request) ? batch : _batch.With(batch);
        Rebuild();
    }

    private void SetSource(ref bool field, bool value, params GraphEventSource[] sources)
    {
        if (!SetProperty(ref field, value, sources[0] switch
        {
            GraphEventSource.Graylog => nameof(ShowGraylog),
            GraphEventSource.Unimus => nameof(ShowUnimus),
            _ => nameof(ShowLibreNms),
        }))
        {
            return;
        }

        if (!value)
        {
            // Off: its events go, and the others stay.
            if (_batch is { } batch)
            {
                _batch = new GraphEventBatch(batch.Request, batch.Sources.Where(s => !sources.Contains(s.Source)).ToList());
            }

            Rebuild();
            return;
        }

        if (!_disposed && IsEnabled && _request is { } request)
        {
            // On: only it is read, and added to what's there.
            _loading ??= new CancellationTokenSource();
            _ = ReadAsync(request, [sources[0]], _loading.Token);
        }
    }

    private bool IsSourceShown(GraphEventSource source) => source switch
    {
        GraphEventSource.Graylog => _showGraylog,
        GraphEventSource.Unimus => _showUnimus,
        _ => _showLibreNms,
    };

    private void Cancel()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        SetPending(0);
    }

    /// <summary>The device the window shows has changed: nothing marked for the last one stays.</summary>
    public void Clear()
    {
        Cancel();
        _request = null;
        _batch = null;
        Rebuild();
    }

    // --------------------------------------------------------------- markers

    /// <summary>The marked events, the markers and the notes, from what's been read and what's chosen.</summary>
    internal void Rebuild()
    {
        var events = Visible();
        var selectedTime = _selectedMarker?.Events.FirstOrDefault()?.Event.Id;

        Listed.Clear();
        foreach (var e in events)
        {
            Listed.Add(new GraphEventItemViewModel(e, Describe(e), FormatTime(e.Time), this));
        }

        Markers.Clear();
        if (_shownRange is { IsFixed: true } range && CanPlaceMarkers)
        {
            foreach (var marker in Group(Listed, range))
            {
                Markers.Add(marker);
            }
        }

        // The same events stay selected across a rebuild, when they're still there.
        SelectedMarker = selectedTime is null ? null : Markers.FirstOrDefault(m => m.Events.Any(i => i.Event.Id == selectedTime));

        Notes.Clear();
        foreach (var note in CoverageNotes())
        {
            Notes.Add(note);
        }

        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ShowsList));
        OnPropertyChanged(nameof(ShowsMarkers));
        OnPropertyChanged(nameof(UnplacedText));
        OnPropertyChanged(nameof(CategoriesText));
        OnPropertyChanged(nameof(CategoriesAccessibleName));
        OnPropertyChanged(nameof(OfferedCategories));
        RaisePanel();
    }

    private List<GraphEvent> Visible()
    {
        if (!IsEnabled || _batch is not { } batch)
        {
            return [];
        }

        var categories = Categories.Where(c => c.IsShown).SelectMany(c => c.Members).ToHashSet();
        var (start, end) = _shownRange is { IsFixed: true } shown
            ? (shown.Start!.Value.UtcDateTime, shown.End!.Value.UtcDateTime)
            : (batch.Request.StartUtc, batch.Request.EndUtc);

        return batch.Events
            .Where(e => IsSourceShown(e.Source))
            .Where(e => categories.Contains(e.Category))
            .Where(e => e.Time >= start && e.Time <= end)
            .Where(e => _portId is not { } port || e.Category != GraphEventCategory.Interface || e.PortId is null || e.PortId == port)
            .ToList();
    }

    /// <summary>Markers too close to tell apart on the plot as it's drawn now, grouped.</summary>
    private List<GraphEventMarkerViewModel> Group(IReadOnlyList<GraphEventItemViewModel> items, GraphTimeRange range)
    {
        var start = range.Start!.Value.UtcDateTime;
        var length = (range.End!.Value.UtcDateTime - start).TotalSeconds;
        var markers = new List<GraphEventMarkerViewModel>();
        if (length <= 0)
        {
            return markers;
        }

        // Without a width yet, grouping is by share: about a 60th of the plot for single markers.
        var scale = _plotWidth > 0 ? 1.0 / _plotWidth : 1.0 / (60 * MarkerSpacing);
        var gap = MarkerSpacing - SingleMarkerWidth;
        var clusters = new List<(List<GraphEventItemViewModel> Items, double Share)>();

        foreach (var item in items)
        {
            var share = Math.Clamp((item.Event.Time - start).TotalSeconds / length, 0, 1);
            clusters.Add(([item], share));

            // Merge against the final centred positions (including group-count width) so markers never overlap.
            while (clusters.Count >= 2)
            {
                var right = clusters[^1];
                var left = clusters[^2];
                var needed = (((MarkerWidth(left.Items.Count) + MarkerWidth(right.Items.Count)) / 2.0) + gap) * scale;
                if (right.Share - left.Share > needed)
                {
                    break;
                }

                left.Items.AddRange(right.Items);
                clusters[^2] = (left.Items, ShareOf(left.Items, start, length));
                clusters.RemoveAt(clusters.Count - 1);
            }
        }

        foreach (var (group, share) in clusters)
        {
            markers.Add(new GraphEventMarkerViewModel(group, share, this));
        }

        return markers;
    }

    private const double SingleMarkerWidth = 28;

    private static double MarkerWidth(int count)
    {
        if (count <= 1)
        {
            return SingleMarkerWidth;
        }

        var digits = count < 10 ? 1 : count < 100 ? 2 : count < 1000 ? 3 : 4;
        return 33 + (digits * 7);
    }

    private static double ShareOf(List<GraphEventItemViewModel> group, DateTime start, double length)
        => Math.Clamp(group.Average(i => (i.Event.Time - start).TotalSeconds) / length, 0, 1);

    internal string FormatTime(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone);
        return local.ToString(local.Year == now.Year ? "d MMM, HH:mm:ss" : "d MMM yyyy, HH:mm:ss", Culture);
    }

    internal string FormatShortTime(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone).ToString("HH:mm", Culture);

    /// <summary>The event's heading: what it was, in a few words.</summary>
    internal string Describe(GraphEvent e) => e.Category switch
    {
        GraphEventCategory.Availability when e.Source == GraphEventSource.Outages
            => e.Id.EndsWith(":up", StringComparison.Ordinal) ? "Came back up" + DurationText(e.Duration, " after ") : "Went down" + DurationText(e.Duration, ", for "),
        GraphEventCategory.Availability => string.Equals(e.EventType, "up", StringComparison.OrdinalIgnoreCase) ? "Came back up" : "Went down",
        GraphEventCategory.Reboot => "Rebooted",
        GraphEventCategory.Interface => e.PortId is { } port && PortName(port) is { } name ? "Port " + name : "Port change",
        GraphEventCategory.Sensor => "Sensor change",
        GraphEventCategory.Alert or GraphEventCategory.Recovery or GraphEventCategory.Acknowledgement => AlertText(e),
        GraphEventCategory.ConfigChange => "Configuration changed",
        GraphEventCategory.ConfigBackup => "First known backup",
        GraphEventCategory.Log => "Log message",
        _ => string.IsNullOrWhiteSpace(e.EventType) ? "Event" : Culture.TextInfo.ToTitleCase(e.EventType.Trim()) + " event",
    };

    private static string AlertText(GraphEvent e)
    {
        var what = e.AlertChange switch
        {
            AlertLogChange.Raised => "Alert raised",
            AlertLogChange.FaultAdded => "Alert fault opened",
            AlertLogChange.FaultCleared => "Alert fault cleared",
            AlertLogChange.Recovered => "Alert recovered",
            AlertLogChange.Acknowledged => "Alert acknowledged",
            AlertLogChange.Worse => "Alert got worse",
            AlertLogChange.Better => "Alert got better",
            _ => "Alert changed",
        };
        return e.RuleName is { } rule ? $"{what}: {rule}" : e.RuleId is { } id ? $"{what}: rule {id.ToString(CultureInfo.InvariantCulture)}" : what;
    }

    private static string DurationText(TimeSpan? duration, string lead) => duration is not { } d ? string.Empty
        : d.TotalDays >= 1 ? lead + (int)d.TotalDays + "d " + d.Hours + "h"
        : d.TotalHours >= 1 ? lead + (int)d.TotalHours + "h " + d.Minutes + "m"
        : lead + Math.Max(1, (int)Math.Round(d.TotalMinutes)) + "m";

    /// <summary>One line for each source that didn't read the whole window, or couldn't be read.</summary>
    private IEnumerable<string> CoverageNotes()
    {
        if (!IsEnabled || _batch is not { } batch)
        {
            yield break;
        }

        foreach (var source in batch.Sources)
        {
            var name = SourceName(source.Source);
            switch (source.State)
            {
                case GraphEventSourceState.Partial when source.Source == GraphEventSource.Graylog:
                    yield return source.Gap == GraphEventGap.OldestSample
                        ? $"Graylog: only the oldest {Count(source.Events.Count)} of {Count(source.Total ?? 0)} messages could be read. Narrow the window to see its newest."
                        : $"Graylog: the newest {Count(source.Events.Count)} of {Count(source.Total ?? 0)} messages are shown.";
                    break;
                case GraphEventSourceState.Partial when source.Source == GraphEventSource.Unimus:
                    yield return "Unimus: older backups weren't read, so the earliest change shown may only be a backup.";
                    break;
                case GraphEventSourceState.Partial:
                    yield return source.CoveredSince is { } since
                        ? $"{name}: only read back to {FormatTime(since)}{GapReason(source.Gap)} - earlier events in this window aren't shown."
                        : $"{name}: not read in full{GapReason(source.Gap)}.";
                    break;
                case GraphEventSourceState.Denied:
                    yield return $"{name}: this account isn't allowed to read it.";
                    break;
                case GraphEventSourceState.Failed:
                    yield return $"{name} couldn't be read: {ErrorText(source.Error)}";
                    break;
                case GraphEventSourceState.DeviceNotFound:
                    yield return source.Source == GraphEventSource.Graylog
                        ? "Graylog: this device has no name or address to search for."
                        : "Unimus: no device there matches this one.";
                    break;
                case GraphEventSourceState.AmbiguousDevice:
                    yield return "Unimus: several devices match this one, so none is used.";
                    break;
            }
        }
    }

    private static string GapReason(GraphEventGap? gap) => gap switch
    {
        GraphEventGap.ReadLimit => " (too many events to read at once)",
        GraphEventGap.TimeLimit => " (reading further took too long)",
        GraphEventGap.SourceFailed => " (LibreNMS stopped answering)",
        GraphEventGap.DepthLimit => " (this server can't be read further back)",
        _ => string.Empty,
    };

    private static string ErrorText(Exception? error) => error switch
    {
        LibreNmsApiException api => api.ToUserMessage(),
        GraylogApiException graylog => graylog.ToUserMessage(),
        UnimusApiException unimus => unimus.ToUserMessage(),
        OperationCanceledException => "it took too long to answer.",
        _ => "something went wrong.",
    };

    internal static string SourceName(GraphEventSource source) => source switch
    {
        GraphEventSource.EventLog => "Event log",
        GraphEventSource.AlertLog => "Alert history",
        GraphEventSource.Outages => "Outages",
        GraphEventSource.Graylog => "Graylog",
        _ => "Unimus",
    };

    private static string Count(long n) => n.ToString("N0", Culture);

    internal void RequestOpen(GraphEvent e) => OpenRequested?.Invoke(this, e);

    internal void Select(GraphEventMarkerViewModel marker) => SelectedMarker = ReferenceEquals(marker, _selectedMarker) ? null : marker;

    internal void CategoryChanged() => Rebuild();

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}

/// <summary>A kind of event to mark, and whether it's marked.</summary>
public sealed class GraphEventCategoryFilter : ObservableObject
{
    private readonly GraphEventsViewModel _owner;
    private bool _isShown;

    private readonly Func<bool>? _appliesTo;

    internal GraphEventCategoryFilter(string label, string detail, IReadOnlyList<GraphEventCategory> members, GraphEventsViewModel owner, bool isShown = true, Func<bool>? appliesTo = null)
    {
        _appliesTo = appliesTo;
        Label = label;
        Detail = detail;
        Members = members;
        _owner = owner;
        _isShown = isShown;
    }

    public string Label { get; }

    public string Detail { get; }

    public IReadOnlyList<GraphEventCategory> Members { get; }

    /// <summary>Its source is set up, so it's offered.</summary>
    public bool Applies => _appliesTo?.Invoke() ?? true;

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (SetProperty(ref _isShown, value))
            {
                _owner.CategoryChanged();
            }
        }
    }
}

/// <summary>A place on the graph with one event or more - several when they're too close to mark apart.</summary>
public sealed class GraphEventMarkerViewModel : ObservableObject
{
    private readonly GraphEventsViewModel _owner;
    private bool _isSelected;

    internal GraphEventMarkerViewModel(IReadOnlyList<GraphEventItemViewModel> events, double share, GraphEventsViewModel owner)
    {
        Events = events;
        Share = share;
        _owner = owner;
        Severity = events.Max(e => e.Event.Severity);
        var categories = events.Select(e => e.Event.Category).Distinct().ToList();
        Category = categories.Count == 1 ? categories[0] : null;
        SelectCommand = new RelayCommand(() => _owner.Select(this));
    }

    public IReadOnlyList<GraphEventItemViewModel> Events { get; }

    /// <summary>How far along the window it is, 0 its start and 1 its end.</summary>
    public double Share { get; }

    /// <summary>The most severe of its events.</summary>
    public GraphEventSeverity Severity { get; }

    /// <summary>What its events are, when they're all one kind; null for a mix.</summary>
    public GraphEventCategory? Category { get; }

    public int Count => Events.Count;

    public bool IsGroup => Events.Count > 1;

    /// <summary>"3" - shown on a group's marker.</summary>
    public string CountText => Events.Count > 99 ? "99+" : Events.Count.ToString(CultureInfo.InvariantCulture);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>"Rebooted, 14:02" or "3 events, 14:02 – 14:09".</summary>
    public string Title
    {
        get
        {
            var first = Events[0].Event.Time;
            var last = Events[^1].Event.Time;
            if (Events.Count == 1)
            {
                return $"{Events[0].Title}, {_owner.FormatShortTime(first)}";
            }

            var span = _owner.FormatShortTime(first) == _owner.FormatShortTime(last)
                ? _owner.FormatShortTime(first)
                : $"{_owner.FormatShortTime(first)} – {_owner.FormatShortTime(last)}";
            return $"{Events.Count} events, {span}";
        }
    }

    /// <summary>What a screen reader says: the title, its severity, and the first few events.</summary>
    public string AccessibleName
    {
        get
        {
            var severity = Severity is GraphEventSeverity.Unknown ? string.Empty : $", {Severity.ToString().ToLowerInvariant()}";
            var shown = string.Join("; ", Events.Take(3).Select(e => e.Title));
            var selected = _isSelected ? ", selected" : string.Empty;
            return Events.Count == 1 ? Title + severity + selected : $"{Title}{severity}{selected}: {shown}{(Events.Count > 3 ? "; and more" : string.Empty)}";
        }
    }

    /// <summary>The tooltip: up to five events, one a line.</summary>
    public string ToolTipText => string.Join(Environment.NewLine, Events.Take(5).Select(e => $"{e.TimeText}  {e.Title}{e.SeverityLabel}"))
        + (Events.Count > 5 ? $"{Environment.NewLine}and {Events.Count - 5} more" : string.Empty);

    public RelayCommand SelectCommand { get; }
}

/// <summary>One event, in the list and a marker's details.</summary>
public sealed class GraphEventItemViewModel
{
    private readonly GraphEventsViewModel _owner;

    internal GraphEventItemViewModel(GraphEvent e, string title, string timeText, GraphEventsViewModel owner)
    {
        Event = e;
        Title = title;
        TimeText = timeText;
        _owner = owner;
        OpenCommand = new RelayCommand(() => _owner.RequestOpen(Event), () => CanOpen);
    }

    public GraphEvent Event { get; }

    public string Title { get; }

    public string TimeText { get; }

    public GraphEventSeverity Severity => Event.Severity;

    public GraphEventCategory Category => Event.Category;

    /// <summary>The source's own words - device data, shown as it came.</summary>
    public string? Message => string.IsNullOrWhiteSpace(Event.Message) ? Event.User is { } user ? "By " + user : null : Event.Message.Trim();

    public bool HasMessage => Message is not null;

    /// <summary>"Event log", "Graylog" - where it came from.</summary>
    public string SourceText => GraphEventsViewModel.SourceName(Event.Source);

    /// <summary>"15 Dec, 14:02:38 · Event log · Critical" - so severity is read, not only seen in colour.</summary>
    public string MetaText => $"{TimeText} · {SourceText}{(Severity is GraphEventSeverity.Unknown ? string.Empty : " · " + SeverityText)}";

    /// <summary>"Critical", "OK" - the severity as the rest of the app writes it.</summary>
    public string SeverityText => Severity is GraphEventSeverity.Ok ? "OK" : Severity.ToString();

    /// <summary>" (critical)" after a title in a tooltip; empty when it isn't known.</summary>
    internal string SeverityLabel => Severity is GraphEventSeverity.Unknown ? string.Empty : $" ({Severity.ToString().ToLowerInvariant()})";

    /// <summary>"Show in event log: Rebooted, 15 Dec, 14:02:38" - which event the button is for, read aloud.</summary>
    public string OpenAccessibleName => $"{OpenText}: {Title}, {TimeText}";

    /// <summary>Where it can be opened: every source has a place in Device Details except outages.</summary>
    public bool CanOpen => Event.Source != GraphEventSource.Outages;

    /// <summary>"Show in event log" - the open button's words.</summary>
    public string OpenText => Event.Source switch
    {
        GraphEventSource.EventLog => "Show in event log",
        GraphEventSource.AlertLog => "Show in alert history",
        GraphEventSource.Graylog => "Open Graylog",
        GraphEventSource.Unimus => Event.PreviousUnimusBackupId is null ? "Show backup" : "Compare in Config",
        _ => string.Empty,
    };

    public string AccessibleName => $"{TimeText}, {Title}, from {SourceText}{(Severity is GraphEventSeverity.Unknown ? string.Empty : ", " + Severity.ToString().ToLowerInvariant())}";

    public RelayCommand OpenCommand { get; }
}
