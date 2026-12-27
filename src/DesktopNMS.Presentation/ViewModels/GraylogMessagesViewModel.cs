using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A syslog level choice - "(4) Warning" - for the Graylog level filter and its default in Settings. A null level is "Any level".</summary>
public sealed record GraylogLevelOption(int? Level, string Label)
{
    /// <summary>Levels 0-7 - what Settings offers as the device tab's default.</summary>
    public static IReadOnlyList<GraylogLevelOption> All { get; } =
        Enumerable.Range(0, 8).Select(l => new GraylogLevelOption(l, GraylogQuery.LevelText(l))).ToList();

    public static GraylogLevelOption Any { get; } = new(null, "Any level");

    /// <summary>"Any level" then 0-7 - the Logs tab's filter, since LibreNMS's fleet-wide page has no level filter until one is picked.</summary>
    public static IReadOnlyList<GraylogLevelOption> AnyAndAll { get; } = new[] { Any }.Concat(All).ToList();

    /// <summary>The option for a level, or "(7) Debug" (every level) for anything out of range.</summary>
    public static GraylogLevelOption For(int level) => All.FirstOrDefault(o => o.Level == level) ?? All[^1];

    public override string ToString() => Label;
}

/// <summary>A stream filter choice; a null <see cref="Id"/> is "All streams".</summary>
public sealed record GraylogStreamOption(string? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A time range filter choice, in seconds (0 = all time).</summary>
public sealed record GraylogRangeOption(int Seconds, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A device filter choice on the Logs tab; a null <see cref="Device"/> is "All devices".</summary>
public sealed record GraylogDeviceOption(Device? Device, string Label)
{
    public int? DeviceId => Device?.DeviceId;

    public override string ToString() => Label;
}

/// <summary>An auto-update interval choice on the Logs tab.</summary>
public sealed record GraylogIntervalOption(int Seconds, string Label)
{
    public static IReadOnlyList<GraylogIntervalOption> All { get; } = new[]
    {
        new GraylogIntervalOption(10, "Every 10 seconds"),
        new GraylogIntervalOption(30, "Every 30 seconds"),
        new GraylogIntervalOption(60, "Every minute"),
        new GraylogIntervalOption(300, "Every 5 minutes"),
    };

    public override string ToString() => Label;
}

/// <summary>
/// Graylog messages, found and filtered the way LibreNMS's own Graylog pages
/// find them (see <see cref="GraylogQuery"/>) - by stream, level, time range
/// and message text, a page at a time, newest first (issue #114). Backs two
/// places:
/// <list type="bullet">
/// <item>Device Details' Integrations, Graylog tab (<see cref="ForDevice"/>) - fixed to one device, like LibreNMS's device Graylog tab.</item>
/// <item>The Logs tab (<see cref="ForFleet"/>) - every device, with a device filter and auto-update, like LibreNMS's Overview, Graylog page.</item>
/// </list>
/// Nothing is fetched until the view is first shown (see <see cref="EnsureLoaded"/>),
/// and only when Graylog is set up at all.
/// </summary>
public sealed class GraylogMessagesViewModel : ObservableObject, IDisposable
{
    /// <summary>Upper bound on cursor depth so live-stream paging never displays million-page counts (#678).</summary>
    public const int MaxPageNumber = 1000;

    private const string NewestFirst = "timestamp:desc";

    /// <summary>Longest query sent - Graylog's search is a GET, and servers and proxies commonly cap a request line at 8 KB; the query roughly doubles once URL-encoded.</summary>
    private const int MaxQueryLength = 3500;

    /// <summary>How long to wait for the hostname lookup LibreNMS does (gethostbyname) before carrying on without it.</summary>
    private static readonly TimeSpan HostnameLookupTimeout = TimeSpan.FromSeconds(3);

    private readonly Func<Device?>? _fixedDevice;
    private readonly IGraylogApi _graylog;
    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _deviceCache;
    private readonly ISettingsStore _settings;
    private readonly IWindowService? _windows;
    private readonly ILogger _logger;
    private readonly CancellationToken _ownerToken;
    private readonly IUiDispatcher _dispatcher;
    private readonly IUiTimer? _autoUpdateTimer;
    private readonly Dictionary<int, IReadOnlyList<string>> _addressesByDevice = new();
    private readonly Dictionary<string, (string Name, int? DeviceId)> _sourceNames = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _searchCts;
    private bool _hasLoaded;
    private bool _hasStarted;
    private bool _suppressReload;
    private bool _isActive;
    private DateTimeOffset? _lastUpdated;
    private string _matchingKey;

    private GraylogStreamOption _selectedStream;
    private GraylogLevelOption _selectedLevel;
    private GraylogRangeOption _selectedRange;
    private GraylogDeviceOption _selectedDevice;
    private int _selectedPageSize;
    private string? _searchText;
    private int _page = 1;
    private long _totalResults;
    private bool _isLoading;
    private bool _isUpdating;
    private string? _errorMessage;
    private string? _updateErrorMessage;
    private GraylogMessageItemViewModel? _selectedMessage;
    private string? _messageToShow;
    private int _pagesSearchedForMessage;

    private GraylogMessagesViewModel(
        int? fixedDeviceId,
        Func<Device?>? fixedDevice,
        IGraylogApi graylog,
        ILibreNmsClient client,
        IDeviceCache deviceCache,
        ISettingsStore settings,
        IWindowService? windows,
        ILogger logger,
        CancellationToken ownerToken)
    {
        FixedDeviceId = fixedDeviceId;
        _fixedDevice = fixedDevice;
        _graylog = graylog;
        _client = client;
        _deviceCache = deviceCache;
        _settings = settings;
        _windows = windows;
        _logger = logger;
        _ownerToken = ownerToken;
        _dispatcher = UiThread.Dispatcher;

        var options = settings.Current.Graylog;

        Streams = new ObservableCollection<GraylogStreamOption> { new(null, "All streams") };
        _selectedStream = Streams[0];

        DeviceOptions = new ObservableCollection<GraylogDeviceOption> { new(null, "All devices") };
        _selectedDevice = DeviceOptions[0];

        RangeOptions = GraylogQuery.Ranges.Select(r => new GraylogRangeOption(r.Seconds, r.Label)).ToList();
        _selectedRange = RangeOptions[0];

        int rows;
        if (IsFleet)
        {
            // LibreNMS's fleet page has no level filter until one is picked.
            LevelOptions = GraylogLevelOption.AnyAndAll;
            _selectedLevel = GraylogLevelOption.Any;
            rows = GraylogSettings.DefaultLogsRowCount;
        }
        else
        {
            // The device tab starts from LibreNMS's device-page settings.
            LevelOptions = GraylogLevelOption.AnyAndAll;
            _selectedLevel = GraylogLevelOption.For(options.DeviceLogLevel);
            rows = Math.Clamp(options.DeviceRowCount, 1, GraylogSettings.MaxRowCount);
        }

        // The starting row count, then LibreNMS's own fixed page sizes.
        PageSizeOptions = new[] { rows, 25, 50, 100, 250 }.Distinct().OrderBy(n => n).ToList();
        _selectedPageSize = rows;

        Messages = new BatchObservableCollection<GraylogMessageItemViewModel>();
        SelectedMessageFields = Array.Empty<GraylogFieldViewModel>();

        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(silent: false), () => !IsLoading);
        NewerPageCommand = new AsyncRelayCommand(() => GoToPageAsync(Page - 1), () => !IsLoading && Page > 1);
        OlderPageCommand = new AsyncRelayCommand(() => GoToPageAsync(Page + 1), () => !IsLoading && CanGoOlder);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        FilterToDeviceCommand = new RelayCommand(p => FilterToDevice(p as GraylogMessageItemViewModel), p => IsFleet && (p as GraylogMessageItemViewModel)?.DeviceId is not null);
        OpenDeviceCommand = new RelayCommand(p => OpenDevice(p as GraylogMessageItemViewModel), p => _windows is not null && (p as GraylogMessageItemViewModel)?.DeviceId is not null);

        if (IsFleet)
        {
            _autoUpdateTimer = UiThread.CreateTimer(TimeSpan.FromSeconds(SelectedAutoUpdateInterval.Seconds));
            _autoUpdateTimer.Tick += OnAutoUpdateTick;
        }

        _matchingKey = MatchingKey(options);
        _settings.Changed += OnSettingsChanged;
        _graylog.ConfigurationChanged += OnConfigurationChanged;
    }

    /// <summary>For Device Details' Graylog tab - this one device's messages.</summary>
    public static GraylogMessagesViewModel ForDevice(
        int deviceId,
        Func<Device?> device,
        IGraylogApi graylog,
        ILibreNmsClient client,
        IDeviceCache deviceCache,
        ISettingsStore settings,
        IWindowService windows,
        ILogger logger,
        CancellationToken windowToken) =>
        new(deviceId, device, graylog, client, deviceCache, settings, windows, logger, windowToken);

    /// <summary>For the Logs tab - every device's messages, with a device filter and auto-update.</summary>
    public static GraylogMessagesViewModel ForFleet(
        IGraylogApi graylog,
        ILibreNmsClient client,
        IDeviceCache deviceCache,
        ISettingsStore settings,
        IWindowService windows,
        ILogger logger) =>
        new(null, null, graylog, client, deviceCache, settings, windows, logger, CancellationToken.None);

    /// <summary>The device this view is fixed to, or null on the Logs tab.</summary>
    public int? FixedDeviceId { get; }

    /// <summary>True on the Logs tab - shows the device filter, auto-update and row actions.</summary>
    public bool IsFleet => FixedDeviceId is null;

    /// <summary>Live, so turning Graylog on or off in Settings is picked up (see <see cref="OnSettingsChanged"/>).</summary>
    public bool IsConfigured => _graylog.IsConfigured;

    public ObservableCollection<GraylogStreamOption> Streams { get; }

    public ObservableCollection<GraylogDeviceOption> DeviceOptions { get; }

    public IReadOnlyList<GraylogLevelOption> LevelOptions { get; }

    public IReadOnlyList<GraylogRangeOption> RangeOptions { get; }

    public IReadOnlyList<int> PageSizeOptions { get; }

    public IReadOnlyList<GraylogIntervalOption> AutoUpdateIntervalOptions => GraylogIntervalOption.All;

    public BatchObservableCollection<GraylogMessageItemViewModel> Messages { get; }

    /// <summary>The current page, already restricted by the Graylog query.</summary>
    public CsvExport Csv => _csv ??= new CsvExport(
        () => FixedDeviceId is { } id ? $"device-{id}-graylog" : "graylog",
        new[] { "Origin", "Timestamp", "Level", "Source", "Message", "Facility" },
        () => Messages.Select(m => CsvExport.Row(m.OriginText, m.TimestampText, m.LevelText, m.SourceText, m.FullText, m.FacilityText)));

    private CsvExport? _csv;

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Moves toward newer messages in the live stream (#678).</summary>
    public AsyncRelayCommand NewerPageCommand { get; }

    /// <summary>Moves toward older messages, capped at <see cref="MaxPageNumber"/> (#678).</summary>
    public AsyncRelayCommand OlderPageCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>Row action on the Logs tab: filter to the device the message came from.</summary>
    public RelayCommand FilterToDeviceCommand { get; }

    /// <summary>Row action: open the device the message came from in Device Details.</summary>
    public RelayCommand OpenDeviceCommand { get; }

    public GraylogStreamOption SelectedStream
    {
        get => _selectedStream;
        set
        {
            if (value is not null && SetProperty(ref _selectedStream, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                ReloadFromFirstPage();
            }
        }
    }

    public GraylogDeviceOption SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (value is not null && SetProperty(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));

                // A device renamed by a poll is swapped in here without a new search.
                RaiseEmptyMessage();
                ReloadFromFirstPage();
            }
        }
    }

    public GraylogLevelOption SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (value is not null && SetProperty(ref _selectedLevel, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                ReloadFromFirstPage();
            }
        }
    }

    public GraylogRangeOption SelectedRange
    {
        get => _selectedRange;
        set
        {
            if (value is not null && SetProperty(ref _selectedRange, value))
            {
                OnPropertyChanged(nameof(HasTimeFilter));
                OnPropertyChanged(nameof(HasActiveFilters));
                OnPropertyChanged(nameof(SubtitleText));
                OnPropertyChanged(nameof(PageSummaryText));
                ReloadFromFirstPage();
            }
        }
    }

    public int SelectedPageSize
    {
        get => _selectedPageSize;
        set
        {
            if (value > 0 && SetProperty(ref _selectedPageSize, value))
            {
                ReloadFromFirstPage();
            }
        }
    }

    /// <summary>Searched for in the message text (LibreNMS's <c>message:"..."</c>) - bound with a short delay, so each keystroke doesn't search.</summary>
    public string? SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                ReloadFromFirstPage();
            }
        }
    }

    /// <summary>The Logs tab's Auto-update toggle - remembered in settings.</summary>
    public bool AutoUpdate
    {
        get => _settings.Current.Graylog.LogsAutoUpdate;
        set
        {
            if (_settings.Current.Graylog.LogsAutoUpdate == value)
            {
                return;
            }

            _settings.Current.Graylog.LogsAutoUpdate = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPaused));
            OnPropertyChanged(nameof(IsActivelyLive));
            OnPropertyChanged(nameof(IsLivePausedOnOlder));
            OnPropertyChanged(nameof(AutoUpdateIntervalAccessibleName));
            UpdateAutoUpdateTimer();

            // Turning it back on catches up straight away rather than after
            // a full interval.
            if (value && _isActive && _hasLoaded && Page == 1)
            {
                _ = LoadAsync(silent: true);
            }
        }
    }

    /// <summary>True when Live auto-update is actively polling the newest messages (page 1) (#678).</summary>
    public bool IsActivelyLive => AutoUpdate && Page == 1;

    /// <summary>True when Live auto-update is enabled, but temporarily held while viewing older messages (#678).</summary>
    public bool IsLivePausedOnOlder => AutoUpdate && Page > 1;

    /// <summary>Inverse of <see cref="AutoUpdate"/> for the Live / Paused segmented control (#678).</summary>
    public bool IsPaused
    {
        get => !AutoUpdate;
        set => AutoUpdate = !value;
    }

    public GraylogIntervalOption SelectedAutoUpdateInterval
    {
        get => GraylogIntervalOption.All.FirstOrDefault(o => o.Seconds == _settings.Current.Graylog.LogsAutoUpdateSeconds)
               ?? GraylogIntervalOption.All.First(o => o.Seconds == GraylogSettings.DefaultLogsAutoUpdateSeconds);
        set
        {
            if (value is null || _settings.Current.Graylog.LogsAutoUpdateSeconds == value.Seconds)
            {
                return;
            }

            _settings.Current.Graylog.LogsAutoUpdateSeconds = value.Seconds;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoUpdateIntervalShortText));
            OnPropertyChanged(nameof(AutoUpdateIntervalAccessibleName));

            if (_autoUpdateTimer is not null)
            {
                _autoUpdateTimer.Interval = TimeSpan.FromSeconds(value.Seconds);
            }
        }
    }

    /// <summary>Compact cadence label beside the Live / Paused control (e.g. "every 30 s") so the interval never clips (#678).</summary>
    public string AutoUpdateIntervalShortText => FormatShortInterval(SelectedAutoUpdateInterval.Seconds);

    /// <summary>Screen-reader name for the cadence picker button.</summary>
    public string AutoUpdateIntervalAccessibleName => $"Auto-update interval, {SelectedAutoUpdateInterval.Label}";

    private static string FormatShortInterval(int seconds) => seconds switch
    {
        < 60 => $"every {seconds} s",
        60 => "every 1 min",
        _ => $"every {seconds / 60} min",
    };

    /// <summary>True when a bounded time window is selected; when false ("All time"), totals are hidden (#678).</summary>
    public bool HasTimeFilter => SelectedRange.Seconds > 0;

    /// <summary>True when a search or any filter is narrowing the messages, the device tab's starting level included.</summary>
    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(SearchText)
        || SelectedStream.Id is not null
        || (IsFleet && SelectedDevice.DeviceId is not null)
        || SelectedRange != RangeOptions[0]
        || SelectedLevel.Level is not null;

    /// <summary>Page header subtitle: hides total when no time filter is set (#678).</summary>
    public string SubtitleText
    {
        get
        {
            if (!_hasLoaded)
            {
                return "Newest first";
            }

            if (!HasTimeFilter)
            {
                return "All time · newest first";
            }

            var count = FormatCompactCount(TotalResults);
            var noun = TotalResults == 1 ? "message" : "messages";
            return $"{count} {noun} · newest first";
        }
    }

    private static string FormatCompactCount(long count) => count switch
    {
        >= 1_000_000 => string.Create(CultureInfo.CurrentCulture, $"{count / 1_000_000.0:0.#} million"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{count:N0}"),
    };

    /// <summary>"Updated 14:32:05", or why the last automatic update failed (the messages already shown are kept).</summary>
    public string LastUpdatedText
    {
        get
        {
            if (_updateErrorMessage is not null)
            {
                return "Couldn't update: " + _updateErrorMessage;
            }

            if (_lastUpdated is not { } updated)
            {
                return string.Empty;
            }

            var text = "Updated " + updated.ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
            return IsFleet && AutoUpdate && Page > 1 ? text + " · live updates resume on newest" : text;
        }
    }

    public bool HasUpdateError => _updateErrorMessage is not null;

    public int Page
    {
        get => _page;
        private set
        {
            if (SetProperty(ref _page, value))
            {
                RaisePagingChanged();
            }
        }
    }

    public long TotalResults
    {
        get => _totalResults;
        private set
        {
            if (SetProperty(ref _totalResults, value))
            {
                RaisePagingChanged();
            }
        }
    }

    public int PageCount => TotalResults <= 0 ? 1 : (int)Math.Min(MaxPageNumber, (TotalResults + SelectedPageSize - 1) / SelectedPageSize);

    private bool CanGoOlder => Messages.Count > 0 && Page < MaxPageNumber && TotalResults > (long)Page * SelectedPageSize;

    /// <summary>Tooltip for the Older button, explaining why paging stops at <see cref="MaxPageNumber"/>.</summary>
    public string OlderPageToolTip => Page >= MaxPageNumber
        ? "Narrow the time range or filters to search further back"
        : "Show older messages";

    /// <summary>"Showing newest 50", or a bounded range with total when a time filter is active (#678).</summary>
    public string PageSummaryText
    {
        get
        {
            if (!_hasLoaded || (IsLoading && Messages.Count == 0))
            {
                return string.Empty;
            }

            if (Messages.Count == 0)
            {
                return "No messages";
            }

            if (Page == 1)
            {
                if (!HasTimeFilter)
                {
                    return string.Create(CultureInfo.CurrentCulture, $"Showing newest {Messages.Count:N0}");
                }

                if (TotalResults > Messages.Count)
                {
                    return string.Create(CultureInfo.CurrentCulture, $"Showing newest {Messages.Count:N0} of {TotalResults:N0}");
                }

                var noun = Messages.Count == 1 ? "message" : "messages";
                return string.Create(CultureInfo.CurrentCulture, $"Showing {Messages.Count:N0} {noun}");
            }

            var first = ((long)(Page - 1) * SelectedPageSize) + 1;
            var last = first + Messages.Count - 1;
            var range = HasTimeFilter
                ? string.Create(CultureInfo.CurrentCulture, $"Showing {first:N0}–{last:N0} of {TotalResults:N0}")
                : string.Create(CultureInfo.CurrentCulture, $"Showing {first:N0}–{last:N0}");
            return Page >= MaxPageNumber
                ? range + " · narrow filters to go further back"
                : range;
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
                RaisePagingChanged();
                RaiseEmptyMessage();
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
                RaiseEmptyMessage();
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool ShowEmptyMessage => _hasLoaded && !IsLoading && !HasError && Messages.Count == 0;

    public string EmptyTitle => HasActiveFilters ? "No messages match your filters" : "No Graylog messages";

    /// <summary>
    /// Names every filter in the way, so it's clear which one to change
    /// (#690): the device tab starts at a level, which nobody chose there.
    /// </summary>
    public string EmptyHint
    {
        get
        {
            var filters = new List<string>();
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                filters.Add($"search \u201C{SearchText.Trim()}\u201D");
            }

            if (IsFleet && SelectedDevice.DeviceId is not null)
            {
                filters.Add($"device {SelectedDevice.Label}");
            }

            if (SelectedStream.Id is not null)
            {
                filters.Add($"stream {SelectedStream.Label}");
            }

            if (SelectedLevel.Level is not null)
            {
                filters.Add($"level {SelectedLevel.Label}");
            }

            if (HasTimeFilter)
            {
                filters.Add($"time {SelectedRange.Label}");
            }

            return filters.Count > 0
                ? $"Filters: {string.Join(" · ", filters)}"
                : IsFleet ? "Graylog has no messages yet." : "Graylog has no messages for this device.";
        }
    }

    /// <summary>The way out, when there's a filter to clear.</summary>
    public string? EmptyAction => HasActiveFilters ? "Clear filters" : null;

    public GraylogMessageItemViewModel? SelectedMessage
    {
        get => _selectedMessage;
        set
        {
            if (SetProperty(ref _selectedMessage, value))
            {
                SelectedMessageFields = value?.Fields ?? Array.Empty<GraylogFieldViewModel>();
                OnPropertyChanged(nameof(SelectedMessageFields));
                OnPropertyChanged(nameof(HasSelectedMessage));
            }
        }
    }

    public bool HasSelectedMessage => _selectedMessage is not null;

    /// <summary>Every field of the selected message, for the details pane.</summary>
    public IReadOnlyList<GraylogFieldViewModel> SelectedMessageFields { get; private set; }

    /// <summary>First load, when the view is first shown - later visits keep what's there (Refresh fetches again).</summary>
    public void EnsureLoaded()
    {
        if (_hasLoaded || IsLoading || !_graylog.IsConfigured)
        {
            return;
        }

        _ = LoadStreamsAsync();
        _ = LoadAsync(silent: false);
    }

    /// <summary>The Logs tab has been shown: load if needed, catch up if an auto-update was missed while away, and start auto-updating.</summary>
    public void Activate()
    {
        _isActive = true;

        if (!_hasLoaded)
        {
            EnsureLoaded();
        }
        else if (IsFleet && AutoUpdate && Page == 1 && _graylog.IsConfigured
                 && (_lastUpdated is null || DateTimeOffset.Now - _lastUpdated >= TimeSpan.FromSeconds(SelectedAutoUpdateInterval.Seconds)))
        {
            _ = LoadAsync(silent: true);
        }

        UpdateAutoUpdateTimer();
    }

    /// <summary>The Logs tab has been left (or the window hidden) - stops auto-updating until it's shown again.</summary>
    public void Deactivate()
    {
        _isActive = false;
        UpdateAutoUpdateTimer();
    }

    /// <summary>
    /// Selects <paramref name="message"/> and shows its details - a message
    /// clicked on the dashboard's Graylog widget (#304). If it isn't showing,
    /// the filters are widened just enough to include it (its time, its
    /// level, every stream, no search) and up to <see cref="MaxPagesToFind"/>
    /// pages are searched for it.
    /// </summary>
    public void ShowMessage(GraylogMessage message)
    {
        if (message.Id is not { } id || !_graylog.IsConfigured)
        {
            return;
        }

        if (!IsLoading && Messages.FirstOrDefault(m => m.Id == id) is { } showing)
        {
            SelectedMessage = showing;
            return;
        }

        _messageToShow = id;
        _pagesSearchedForMessage = 0;

        _suppressReload = true;
        try
        {
            SearchText = null;
            SelectedStream = Streams[0];
            if (IsFleet)
            {
                SelectedDevice = DeviceOptions[0];
            }

            if (message.Level is { } level && SelectedLevel.Level is { } max && level > max)
            {
                SelectedLevel = GraylogLevelOption.For(level);
            }

            SelectedRange = RangeIncluding(message.Timestamp);
        }
        finally
        {
            _suppressReload = false;
        }

        _page = 1;
        OnPropertyChanged(nameof(Page));
        if (!_hasLoaded)
        {
            _ = LoadStreamsAsync();
        }

        _ = LoadAsync(silent: false);
    }

    private const int MaxPagesToFind = 5;

    /// <summary>The current range if it reaches back to <paramref name="timestamp"/>, else the shortest one that does.</summary>
    private GraylogRangeOption RangeIncluding(DateTimeOffset? timestamp)
    {
        if (timestamp is not { } at)
        {
            return SelectedRange;
        }

        // A minute's grace for clock differences between here and Graylog.
        var needed = (DateTimeOffset.Now - at).TotalSeconds + 60;
        bool Covers(GraylogRangeOption range) => range.Seconds == 0 || range.Seconds >= needed;

        return Covers(SelectedRange)
            ? SelectedRange
            : RangeOptions.Where(r => r.Seconds > 0 && Covers(r)).OrderBy(r => r.Seconds).FirstOrDefault()
              ?? RangeOptions.FirstOrDefault(r => r.Seconds == 0)
              ?? SelectedRange;
    }

    /// <summary>Device Details' own Refresh - only re-fetches once the tab has actually been opened.</summary>
    public Task RefreshIfLoadedAsync() => _hasLoaded && _graylog.IsConfigured ? LoadAsync(silent: false) : Task.CompletedTask;

    /// <summary>
    /// Replaces the Logs tab's device filter choices with the current device
    /// list (from the shared device poll), keeping the selected device when
    /// it's still there.
    /// </summary>
    public void UpdateDevices(IReadOnlyList<Device> devices)
    {
        if (!IsFleet)
        {
            return;
        }

        var style = _settings.Current.DeviceNameStyle;
        var options = devices
            .Select(d => new GraylogDeviceOption(d, style.Resolve(d, d.Hostname)))
            .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // Unchanged (the usual case for a poll) - leave the list alone so an
        // open drop-down isn't disturbed.
        if (options.Count == DeviceOptions.Count - 1
            && options.Zip(DeviceOptions.Skip(1)).All(p => p.First.DeviceId == p.Second.DeviceId && p.First.Label == p.Second.Label))
        {
            return;
        }

        _suppressReload = true;
        try
        {
            var selectedId = SelectedDevice.DeviceId;
            while (DeviceOptions.Count > 1)
            {
                DeviceOptions.RemoveAt(DeviceOptions.Count - 1);
            }

            foreach (var option in options)
            {
                DeviceOptions.Add(option);
            }

            SelectedDevice = DeviceOptions.FirstOrDefault(o => o.DeviceId == selectedId) ?? DeviceOptions[0];
        }
        finally
        {
            _suppressReload = false;
        }

        _sourceNames.Clear();
    }

    /// <summary>Selects a device in the Logs tab's device filter (e.g. from "Show logs" elsewhere).</summary>
    public void SelectDevice(int deviceId)
    {
        var option = DeviceOptions.FirstOrDefault(o => o.DeviceId == deviceId);
        if (option is not null)
        {
            SelectedDevice = option;
        }
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _graylog.ConfigurationChanged -= OnConfigurationChanged;

        if (_autoUpdateTimer is not null)
        {
            _autoUpdateTimer.Stop();
            _autoUpdateTimer.Tick -= OnAutoUpdateTick;
        }

        _searchCts?.Cancel();
    }

    private void RaiseEmptyMessage()
    {
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(EmptyAction));
        OnPropertyChanged(nameof(ShowEmptyMessage));
    }

    private void ClearFilters()
    {
        _suppressReload = true;
        try
        {
            SearchText = null;
            SelectedStream = Streams[0];
            SelectedDevice = DeviceOptions[0];
            SelectedRange = RangeOptions[0];
            SelectedLevel = GraylogLevelOption.Any;
        }
        finally
        {
            _suppressReload = false;
        }

        ReloadFromFirstPage();
    }

    private void FilterToDevice(GraylogMessageItemViewModel? item)
    {
        if (item?.DeviceId is { } deviceId)
        {
            SelectDevice(deviceId);
        }
    }

    private void OpenDevice(GraylogMessageItemViewModel? item)
    {
        if (item?.DeviceId is { } deviceId)
        {
            _windows?.ShowDeviceDetail(deviceId);
        }
    }

    /// <summary>
    /// Graylog was switched on or off, or pointed somewhere else, in
    /// Settings: show or hide accordingly and, if the Logs tab is showing,
    /// search again against the new server.
    /// </summary>
    private void OnConfigurationChanged(object? sender, EventArgs e)
    {
        _dispatcher.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(IsConfigured));
            UpdateAutoUpdateTimer();

            if (!_graylog.IsConfigured)
            {
                _searchCts?.Cancel();
                return;
            }

            // Only the Logs tab reacts on its own; a device window picks the
            // change up on its next Refresh.
            if (IsFleet && _isActive)
            {
                _hasLoaded = false;
                _ = LoadStreamsAsync();
                _ = LoadAsync(silent: false);
            }
        });
    }

    /// <summary>
    /// Settings are saved for all sorts of reasons (window placement, filter
    /// chips, this tab's own auto-update toggle) - only a change to how
    /// messages are matched or shown (query field, match any address, time
    /// zone) forgets the worked-out addresses and searches again.
    /// </summary>
    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        _dispatcher.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(AutoUpdate));
            OnPropertyChanged(nameof(IsPaused));
            OnPropertyChanged(nameof(IsActivelyLive));
            OnPropertyChanged(nameof(IsLivePausedOnOlder));
            OnPropertyChanged(nameof(SelectedAutoUpdateInterval));
            OnPropertyChanged(nameof(AutoUpdateIntervalShortText));
            OnPropertyChanged(nameof(AutoUpdateIntervalAccessibleName));
            UpdateAutoUpdateTimer();

            var key = MatchingKey(_settings.Current.Graylog);
            if (key == _matchingKey)
            {
                return;
            }

            _matchingKey = key;
            _addressesByDevice.Clear();
            _sourceNames.Clear();

            if (IsFleet && _isActive && _hasLoaded && _graylog.IsConfigured)
            {
                _ = LoadAsync(silent: false);
            }
        });
    }

    private static string MatchingKey(GraylogSettings settings) =>
        string.Join('\n', settings.QueryField, settings.MatchAnyAddress, settings.Timezone);

    private void UpdateAutoUpdateTimer()
    {
        if (_autoUpdateTimer is null)
        {
            return;
        }

        var run = _isActive && AutoUpdate && _graylog.IsConfigured;
        if (run && !_autoUpdateTimer.IsEnabled)
        {
            _autoUpdateTimer.Start();
        }
        else if (!run && _autoUpdateTimer.IsEnabled)
        {
            _autoUpdateTimer.Stop();
        }

        OnPropertyChanged(nameof(LastUpdatedText));
    }

    /// <summary>Only page 1 auto-updates - newer messages arriving would otherwise shift an older page out from under whoever's reading it.</summary>
    private void OnAutoUpdateTick(object? sender, EventArgs e)
    {
        if (!_isActive || !_hasLoaded || IsLoading || _isUpdating || Page != 1 || !_graylog.IsConfigured)
        {
            return;
        }

        _ = LoadAsync(silent: true);
    }

    private void ReloadFromFirstPage()
    {
        if (_suppressReload || !_hasStarted)
        {
            return;
        }

        _page = 1;
        OnPropertyChanged(nameof(Page));
        _ = LoadAsync(silent: false);
    }

    private Task GoToPageAsync(int page)
    {
        if (page < 1 || page > MaxPageNumber || page > PageCount)
        {
            return Task.CompletedTask;
        }

        _page = page;
        OnPropertyChanged(nameof(Page));
        return LoadAsync(silent: false);
    }

    private async Task LoadStreamsAsync()
    {
        try
        {
            var streams = await _graylog.GetStreamsAsync(_ownerToken).ConfigureAwait(true);

            _suppressReload = true;
            try
            {
                var selectedId = SelectedStream.Id;
                while (Streams.Count > 1)
                {
                    Streams.RemoveAt(Streams.Count - 1);
                }

                foreach (var stream in streams.Where(s => !s.Disabled).OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase))
                {
                    Streams.Add(new GraylogStreamOption(stream.Id, stream.DisplayText));
                }

                SelectedStream = Streams.FirstOrDefault(s => s.Id == selectedId) ?? Streams[0];
            }
            finally
            {
                _suppressReload = false;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (GraylogApiException ex)
        {
            // Not fatal - searching every stream still works without the list.
            _logger.LogWarning(ex, "Could not load Graylog streams");
        }
    }

    /// <summary>
    /// Searches with the current filters and page. A silent search is an
    /// auto-update: no loading overlay, the selected message stays selected
    /// if it's still on the page, and a failure keeps what's already shown
    /// (saying so beside the toggle) rather than emptying the list every
    /// time Graylog has a blip.
    /// </summary>
    private async Task LoadAsync(bool silent)
    {
        // A user-driven search always wins; an auto-update never interrupts one.
        if (silent && (IsLoading || _isUpdating))
        {
            return;
        }

        _searchCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_ownerToken);
        _searchCts = cts;

        _hasStarted = true;
        if (silent)
        {
            _isUpdating = true;
        }
        else
        {
            IsLoading = true;
            ErrorMessage = null;
        }

        try
        {
            IReadOnlyList<string>? addresses = null;
            var device = CurrentDevice();

            if (!IsFleet || device is not null)
            {
                if (device is null)
                {
                    // Without an address, the query would match every
                    // device's messages - never show those as this device's.
                    ErrorMessage = "This device's details haven't loaded yet, so there's nothing to search Graylog for. Try Refresh in a moment.";
                    return;
                }

                addresses = await GetAddressesAsync(device, cts.Token).ConfigureAwait(true);
            }

            var options = _settings.Current.Graylog;
            var query = GraylogQuery.WithMaxLevel(
                GraylogQuery.BuildSimpleQuery(SearchText, options.QueryField, addresses?.ToList()),
                SelectedLevel.Level);

            // A device with "match any address" on and a great many interface
            // addresses can make a query longer than Graylog (or a proxy in
            // front of it) accepts in a URL - say so plainly rather than
            // failing with an obscure HTTP error.
            if (query.Length > MaxQueryLength)
            {
                ErrorMessage = "This device has too many addresses to search Graylog for in one go. Turning off \"Match any address\" in Settings, Integrations, Graylog searches its main addresses only.";
                _hasLoaded = true;
                Messages.Clear();
                TotalResults = 0;
                return;
            }

            var result = await _graylog.SearchAsync(
                query,
                SelectedRange.Seconds,
                SelectedPageSize,
                (Page - 1) * SelectedPageSize,
                NewestFirst,
                GraylogQuery.StreamFilter(SelectedStream.Id),
                cts.Token).ConfigureAwait(true);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            var zone = GraylogQuery.FindTimeZone(options.Timezone);
            var selectedId = SelectedMessage?.Id;

            SelectedMessage = null;
            using (Messages.BeginBatch())
            {
                Messages.Clear();
                foreach (var envelope in result.Messages)
                {
                    Messages.Add(new GraylogMessageItemViewModel(envelope, zone, DeviceFor));
                }
            }

            if (silent && selectedId is not null)
            {
                SelectedMessage = Messages.FirstOrDefault(m => m.Id == selectedId);
            }

            // A message asked for by ShowMessage: select it, or look on the next page.
            if (!silent && _messageToShow is { } wanted)
            {
                if (Messages.FirstOrDefault(m => m.Id == wanted) is { } found)
                {
                    SelectedMessage = found;
                    _messageToShow = null;
                }
                else if (++_pagesSearchedForMessage < MaxPagesToFind && Page < (int)Math.Ceiling(result.TotalResults / (double)SelectedPageSize))
                {
                    _dispatcher.InvokeAsync(() => GoToPageAsync(Page + 1));
                }
                else
                {
                    _messageToShow = null;
                }
            }

            _hasLoaded = true;
            _lastUpdated = DateTimeOffset.Now;
            _updateErrorMessage = null;
            ErrorMessage = null;
            TotalResults = result.TotalResults;
            RaisePagingChanged();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer search, or the owner closed.
        }
        catch (GraylogApiException ex)
        {
            _logger.LogWarning(ex, "Could not search Graylog");

            if (silent && _hasLoaded)
            {
                _updateErrorMessage = ex.ToUserMessage();
            }
            else
            {
                _hasLoaded = true;
                Messages.Clear();
                TotalResults = 0;
                ErrorMessage = ex.ToUserMessage();
            }
        }
        finally
        {
            if (silent)
            {
                _isUpdating = false;
            }

            // Only the newest search owns the loading state. Each search
            // disposes its own token source once it's done with it - a newer
            // search only ever cancels the one still in _searchCts.
            if (ReferenceEquals(_searchCts, cts))
            {
                _searchCts = null;
                IsLoading = false;
                RaiseEmptyMessage();
                RaisePagingChanged();
            }

            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(HasUpdateError));
            cts.Dispose();
        }
    }

    /// <summary>The fixed device, or the Logs tab's chosen one (null for all devices).</summary>
    private Device? CurrentDevice() => _fixedDevice is not null ? _fixedDevice() : SelectedDevice.Device;

    /// <summary>
    /// A device's addresses for the query field (see
    /// <see cref="GraylogQuery.DeviceAddresses"/>), worked out once per
    /// device until settings change.
    /// </summary>
    private async Task<IReadOnlyList<string>> GetAddressesAsync(Device device, CancellationToken cancellationToken)
    {
        if (_addressesByDevice.TryGetValue(device.DeviceId, out var cached))
        {
            return cached;
        }

        var resolved = await ResolveHostnameAsync(device.Hostname, cancellationToken).ConfigureAwait(true);

        IReadOnlyList<DeviceIpAddress>? interfaceAddresses = null;
        if (_settings.Current.Graylog.MatchAnyAddress)
        {
            try
            {
                interfaceAddresses = await _client.Ports.ListIpAddressesAsync(device.DeviceId, cancellationToken).ConfigureAwait(true);
            }
            catch (LibreNmsApiException ex)
            {
                // Still worth searching by the primary addresses alone.
                _logger.LogWarning(ex, "Could not load IP addresses for device {DeviceId}; Graylog will match its primary addresses only", device.DeviceId);
            }
        }

        var addresses = GraylogQuery.DeviceAddresses(device, resolved, interfaceAddresses);
        _addressesByDevice[device.DeviceId] = addresses;
        return addresses;
    }

    /// <summary>LibreNMS's <c>gethostbyname($device->hostname)</c> - the first IPv4 address, or null if it doesn't resolve in time.</summary>
    private static async Task<string?> ResolveHostnameAsync(string? hostname, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(hostname))
        {
            return null;
        }

        if (IPAddress.TryParse(hostname, out var literal))
        {
            return literal.AddressFamily == AddressFamily.InterNetwork ? literal.ToString() : null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HostnameLookupTimeout);

            var addresses = await Dns.GetHostAddressesAsync(hostname, AddressFamily.InterNetwork, timeout.Token).ConfigureAwait(true);
            return addresses.FirstOrDefault()?.ToString();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>A known device's name and id for a message's source or origin address, or the address itself.</summary>
    private (string Name, int? DeviceId) DeviceFor(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return (string.Empty, null);
        }

        if (_sourceNames.TryGetValue(address, out var cached))
        {
            return cached;
        }

        var device = _deviceCache.FindByAddress(address)
                     ?? DeviceOptions.Select(o => o.Device).FirstOrDefault(d =>
                         d is not null
                         && (string.Equals(d.Ip, address, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(d.Hostname, address, StringComparison.OrdinalIgnoreCase)));

        var result = device is null
            ? (address, (int?)null)
            : (_settings.Current.DeviceNameStyle.Resolve(device, device.Hostname), device.DeviceId);

        _sourceNames[address] = result;
        return result;
    }

    private void RaisePagingChanged()
    {
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(IsActivelyLive));
        OnPropertyChanged(nameof(IsLivePausedOnOlder));
        OnPropertyChanged(nameof(SubtitleText));
        OnPropertyChanged(nameof(PageSummaryText));
        OnPropertyChanged(nameof(OlderPageToolTip));
        OnPropertyChanged(nameof(LastUpdatedText));
        NewerPageCommand.RaiseCanExecuteChanged();
        OlderPageCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One Graylog message row - LibreNMS's columns: level colour, Origin, Timestamp, Level, Source, Message, Facility.</summary>
public sealed class GraylogMessageItemViewModel
{
    public GraylogMessageItemViewModel(GraylogMessageEnvelope envelope, TimeZoneInfo? zone, Func<string?, (string Name, int? DeviceId)> device)
    {
        var message = envelope.Message;

        Id = message.Id;
        Level = message.Level;
        Timestamp = message.Timestamp;
        LevelText = GraylogQuery.LevelText(message.Level);
        TimestampText = message.Timestamp is { } timestamp ? GraylogQuery.FormatTimestamp(timestamp, zone) : string.Empty;

        var origin = device(message.RemoteIp);
        var source = device(message.Source);
        OriginText = origin.Name;
        SourceText = source.Name;

        // The device the message is about: its source, or failing that the
        // address it arrived from.
        DeviceId = source.DeviceId ?? origin.DeviceId;

        MessageText = (message.Text ?? string.Empty).ReplaceLineEndings(" ");
        FullText = message.FullMessage ?? message.Text ?? string.Empty;
        FacilityText = GraylogQuery.FacilityText(message.Facility);

        Fields = message.Fields
            .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .Select(f => new GraylogFieldViewModel(f.Key, message.GetText(f.Key) ?? string.Empty))
            .ToList();
    }

    public string? Id { get; }

    public DateTimeOffset? Timestamp { get; }

    public int? Level { get; }

    /// <summary>LibreNMS's colour bands: 0-3 danger, 4 warning, 5-6 info, 7 muted; no level counts as info.</summary>
    public string Severity => Level switch
    {
        >= 0 and <= 3 => "Critical",
        4 => "Warning",
        7 => "Debug",
        _ => "Info",
    };

    /// <summary>Compact syslog level label for the semantic tag pill so it never clips (#678).</summary>
    public string LevelTagText => Level switch
    {
        0 => "Emerg",
        1 => "Alert",
        2 => "Crit",
        3 => "Err",
        4 => "Warn",
        5 => "Notice",
        6 => "Info",
        7 => "Debug",
        _ => "Info",
    };

    public bool IsCriticalLevel => Level is >= 0 and <= 3;

    public bool IsWarningLevel => Level == 4;

    public string LevelText { get; }

    public string TimestampText { get; }

    public string OriginText { get; }

    public string SourceText { get; }

    /// <summary>The LibreNMS device this message came from, when its source or origin matches one.</summary>
    public int? DeviceId { get; }

    public bool HasDevice => DeviceId is not null;

    /// <summary>On one line for the grid; <see cref="FullText"/> keeps any line breaks for the details pane.</summary>
    public string MessageText { get; }

    public string FullText { get; }

    public string FacilityText { get; }

    public IReadOnlyList<GraylogFieldViewModel> Fields { get; }
}

public sealed record GraylogFieldViewModel(string Name, string Value);
