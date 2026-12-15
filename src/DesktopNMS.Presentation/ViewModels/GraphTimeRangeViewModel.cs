using System;
using System.Globalization;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs the shared time-range picker (issue #13) - one instance per
/// graph-hosting view, reused as-is so every graph in the app offers the
/// same 1h/1d/1w/1m/1y/custom choice rather than each inventing its own.
/// </summary>
/// <remarks>
/// A navigable one (#749) also explores from there: previous and next
/// interval, zoom, pan, back, forward and reset, over Core's fixed UTC
/// windows (DashyNMS/core#152). A preset is resolved to a fixed window once,
/// on the first step away from it, so every later step starts from the same
/// end. Gestures (a drag, the wheel) move the window at once but load it only
/// once they pause, so a burst of them makes one request.
/// </remarks>
public sealed class GraphTimeRangeViewModel : ObservableObject
{
    /// <summary>How long gestures must pause before the window loads.</summary>
    public static TimeSpan SettleDelay { get; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The share of the window a keyboard pan moves.</summary>
    public const double PanStep = 0.25;

    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private GraphTimeRangePreset _preset;
    private DateTime _customFrom;
    private DateTime _customTo;
    private GraphTimeRangeHistory _history;
    private IUiTimer? _settle;
    private string? _customError;
    private GraphTimeRange? _resolved;

    /// <param name="initialPreset">Defaults to Day - every existing caller relied on that default.</param>
    /// <param name="initialCustomFrom">Only meaningful when <paramref name="initialPreset"/> is Custom (a Dashboard Graph widget persists this - see issue #12); otherwise defaults as before.</param>
    /// <param name="navigable">Offers previous, next, zoom, back, forward and reset - an expanded graph's picker, not a dashboard widget's.</param>
    /// <param name="time">The clock - for tests.</param>
    /// <param name="zone">Where custom times are picked and windows are shown - the computer's own zone unless a test says otherwise.</param>
    /// <param name="settleTimer">Waits for gestures to pause - a UI timer unless a test gives its own.</param>
    public GraphTimeRangeViewModel(
        GraphTimeRangePreset initialPreset = GraphTimeRangePreset.Day,
        DateTime? initialCustomFrom = null,
        DateTime? initialCustomTo = null,
        bool navigable = false,
        TimeProvider? time = null,
        TimeZoneInfo? zone = null,
        IUiTimer? settleTimer = null)
    {
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
        IsNavigable = navigable;
        _preset = initialPreset;
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone).DateTime;
        _customFrom = WholeMinutes(initialCustomFrom ?? now.AddDays(-1));
        _customTo = WholeMinutes(initialCustomTo ?? now);
        _history = new GraphTimeRangeHistory(BaseRange());

        SetHourCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Hour));
        SetDayCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Day));
        SetWeekCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Week));
        SetMonthCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Month));
        SetYearCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Year));
        SetCustomCommand = new RelayCommand(() => SelectPreset(GraphTimeRangePreset.Custom));

        PreviousCommand = new RelayCommand(() => Step(-1));
        NextCommand = new RelayCommand(() => Step(1), () => !EndsNow);
        ZoomInCommand = new RelayCommand(() => ZoomAt(0.5, 0.5), () => CanZoomIn);
        ZoomOutCommand = new RelayCommand(() => ZoomAt(2, 0.5), () => CanZoomOut);
        BackCommand = new RelayCommand(Back, () => _history.CanGoBack);
        ForwardCommand = new RelayCommand(Forward, () => _history.CanGoForward);
        ResetCommand = new RelayCommand(Reset, () => _history.CanReset);

        if (settleTimer is not null)
        {
            _settle = Settling(settleTimer);
        }
    }

    /// <summary>
    /// Raised whenever the effective range changes - a graph-hosting view
    /// model reloads on this. After a gesture, only once gestures pause.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised as soon as the window shown moves, before <see cref="Changed"/>
    /// when a gesture's load waits for a pause - so a graph still loading for
    /// the old window can be dropped rather than shown under the new one.
    /// </summary>
    public event EventHandler? Moved;

    /// <summary>Offers the navigation controls and gestures.</summary>
    public bool IsNavigable { get; }

    public GraphTimeRangePreset Preset
    {
        get => _preset;
        private set
        {
            if (SetProperty(ref _preset, value))
            {
                OnPropertyChanged(nameof(IsCustom));
                OnPropertyChanged(nameof(IsHourSelected));
                OnPropertyChanged(nameof(IsDaySelected));
                OnPropertyChanged(nameof(IsWeekSelected));
                OnPropertyChanged(nameof(IsMonthSelected));
                OnPropertyChanged(nameof(IsYearSelected));
                OnPropertyChanged(nameof(IsCustomSelected));
                Restart();
            }
        }
    }

    public bool IsCustom => Preset == GraphTimeRangePreset.Custom;

    /// <summary>Drives each preset button's "selected" look - plain Buttons rather than ToggleButtons/RadioButtons, since these are read-only/derived, not something the control itself should be able to set.</summary>
    /// <remarks>None is shown selected once the window has been explored away from it, so "1d" never labels a six-hour zoom.</remarks>
    public bool IsHourSelected => Preset == GraphTimeRangePreset.Hour && !IsExplored;

    public bool IsDaySelected => Preset == GraphTimeRangePreset.Day && !IsExplored;

    public bool IsWeekSelected => Preset == GraphTimeRangePreset.Week && !IsExplored;

    public bool IsMonthSelected => Preset == GraphTimeRangePreset.Month && !IsExplored;

    public bool IsYearSelected => Preset == GraphTimeRangePreset.Year && !IsExplored;

    public bool IsCustomSelected => Preset == GraphTimeRangePreset.Custom && !IsExplored;

    /// <summary>A custom range's start, as a wall-clock time where the person is.</summary>
    public DateTime CustomFrom
    {
        get => _customFrom;
        set
        {
            if (SetProperty(ref _customFrom, WholeMinutes(value)))
            {
                CustomChanged();
            }
        }
    }

    /// <summary>A custom range's end, as a wall-clock time where the person is.</summary>
    public DateTime CustomTo
    {
        get => _customTo;
        set
        {
            if (SetProperty(ref _customTo, WholeMinutes(value)))
            {
                CustomChanged();
            }
        }
    }

    /// <summary>The custom start's date, for a date picker.</summary>
    public DateTime? CustomFromDate
    {
        get => CustomFrom.Date;
        set
        {
            if (value is { } date)
            {
                CustomFrom = date.Date + CustomFrom.TimeOfDay;
            }
        }
    }

    /// <summary>The custom start's time of day, 24-hour ("09:30"), as the maintenance window takes it.</summary>
    public string CustomFromTime
    {
        get => CustomFrom.ToString("HH:mm", CultureInfo.InvariantCulture);
        set
        {
            if (ParseTime(value) is { } time)
            {
                var next = CustomFrom.Date + time;
                if (next == CustomFrom)
                {
                    // The same time again, after a mistyped one: clear the error it left.
                    CustomChanged();
                }

                CustomFrom = next;
            }
        }
    }

    /// <summary>The custom end's date, for a date picker.</summary>
    public DateTime? CustomToDate
    {
        get => CustomTo.Date;
        set
        {
            if (value is { } date)
            {
                CustomTo = date.Date + CustomTo.TimeOfDay;
            }
        }
    }

    /// <summary>The custom end's time of day, 24-hour ("17:00").</summary>
    public string CustomToTime
    {
        get => CustomTo.ToString("HH:mm", CultureInfo.InvariantCulture);
        set
        {
            if (ParseTime(value) is { } time)
            {
                var next = CustomTo.Date + time;
                if (next == CustomTo)
                {
                    CustomChanged();
                }

                CustomTo = next;
            }
        }
    }

    // "9:30", "09:30" or "0930"; anything else says how to write it and changes nothing.
    private TimeSpan? ParseTime(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (TimeSpan.TryParseExact(trimmed, [@"h\:mm", @"hh\:mm", "hhmm"], CultureInfo.InvariantCulture, out var time) && time < TimeSpan.FromDays(1))
        {
            return time;
        }

        CustomError = "Use a 24-hour time, such as 09:00 or 17:30.";
        return null;
    }

    /// <summary>"The end must be after the start" while a custom range can't be shown; the last good one stays.</summary>
    public string? CustomError
    {
        get => _customError;
        private set
        {
            if (SetProperty(ref _customError, value))
            {
                OnPropertyChanged(nameof(HasCustomError));
            }
        }
    }

    public bool HasCustomError => _customError is not null;

    public RelayCommand SetHourCommand { get; }

    public RelayCommand SetDayCommand { get; }

    public RelayCommand SetWeekCommand { get; }

    public RelayCommand SetMonthCommand { get; }

    public RelayCommand SetYearCommand { get; }

    public RelayCommand SetCustomCommand { get; }

    /// <summary>The interval of the same length before this one.</summary>
    public RelayCommand PreviousCommand { get; }

    /// <summary>The interval of the same length after this one - not past now.</summary>
    public RelayCommand NextCommand { get; }

    public RelayCommand ZoomInCommand { get; }

    public RelayCommand ZoomOutCommand { get; }

    /// <summary>The window shown before the last change.</summary>
    public RelayCommand BackCommand { get; }

    /// <summary>The window gone back from.</summary>
    public RelayCommand ForwardCommand { get; }

    /// <summary>The preset or custom range chosen, again.</summary>
    public RelayCommand ResetCommand { get; }

    /// <summary>Moved away from the range chosen with the pills or custom times.</summary>
    public bool IsExplored => _history.Current != _history.Initial;

    /// <summary>
    /// The window reaches the present - within a poll or so of now - so
    /// readings taken now belong beside it. A window in the past, explored
    /// to or picked as a custom range, doesn't.
    /// </summary>
    public bool ShowsPresent => ToFixedRange().End >= WholeSeconds(Now) - TimeSpan.FromMinutes(15);

    /// <summary>
    /// The window shown, where the person is: "8 Oct 2026, 00:00 – 15 Oct
    /// 2026, 00:00", or "Last 24 hours" for an unexplored preset.
    /// </summary>
    public string WindowText => Describe(_history.Current);

    /// <summary>The window shown, for a screen reader - "Showing" and the window, spelled out.</summary>
    public string WindowDescription => "Showing " + WindowText.Replace("–", "to", StringComparison.Ordinal);

    /// <summary>The range to load: the window explored to, or the range chosen.</summary>
    public GraphTimeRange ToTimeRange() => _history.Current;

    /// <summary>
    /// The window as a fixed interval. A preset is resolved the first time
    /// it's asked for, then kept - going back to it shows the same seconds,
    /// so its graphs come from the cache - until the preset is picked again
    /// or reset.
    /// </summary>
    public GraphTimeRange ToFixedRange()
    {
        var current = _history.Current;
        if (current.IsFixed)
        {
            return current;
        }

        return _resolved ??= current.Resolve(Now);
    }

    /// <summary>Previous (-1) or next (1) whole interval.</summary>
    public void Step(int intervals) => Go(range => range.Step(intervals, Now), settle: false);

    /// <summary>Moves by <paramref name="fraction"/> of the window, positive later - a drag or arrow key.</summary>
    public void Pan(double fraction, bool settle = true) => Go(range => range.Pan(fraction, Now), settle);

    /// <summary>Zooms by <paramref name="factor"/> (below 1 is in) around <paramref name="anchor"/>, 0 the start and 1 the end.</summary>
    public void ZoomAt(double factor, double anchor, bool settle = false) => Go(range => range.Zoom(factor, anchor, Now), settle);

    /// <summary>Zooms to the part of the window between two shares of it - a selection on the graph.</summary>
    public void ZoomTo(double from, double to)
    {
        var fixedRange = ToFixedRange();
        var length = fixedRange.Duration!.Value;
        Go(_ => GraphTimeRange.Within(
            fixedRange.Start!.Value + length * Math.Clamp(from, 0, 1),
            fixedRange.Start!.Value + length * Math.Clamp(to, 0, 1),
            Now), settle: false);
    }

    /// <summary>Shows a window explored to elsewhere - a port graph opened full size from the panel under the ports.</summary>
    public void ShowWindow(GraphTimeRange window)
    {
        if (window.IsFixed)
        {
            Go(_ => window, settle: false);
        }
    }

    public void Back() => Show(_history.Back());

    public void Forward() => Show(_history.Forward());

    /// <summary>The range chosen again; a preset ends at the current time again.</summary>
    public void Reset()
    {
        _resolved = null;
        Show(_history.Reset());
    }

    /// <summary>Loads a window a gesture moved to now, rather than when gestures pause - a drag's release.</summary>
    public void Settle()
    {
        if (_settle is { IsEnabled: true } timer)
        {
            timer.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    // Within a second of now: a resolved preset has already been stepped as far as it can go.
    private bool EndsNow => ToFixedRange().End >= WholeSeconds(Now).AddSeconds(-1);

    private bool CanZoomIn => ToFixedRange().Duration > GraphTimeRange.MinimumDuration;

    private bool CanZoomOut => ToFixedRange().Duration < GraphTimeRange.MaximumDuration;

    private void Go(Func<GraphTimeRange, GraphTimeRange> move, bool settle)
    {
        if (!IsNavigable)
        {
            return;
        }

        var next = move(ToFixedRange());
        if (next == ToFixedRange())
        {
            return;
        }

        if (settle)
        {
            // One history entry for a whole drag or burst of wheel turns.
            if (_settle is { IsEnabled: true })
            {
                _history.Back();
            }

            _history.Navigate(next);
            Refresh();
            _settle ??= Settling(UiThread.CreateTimer(SettleDelay));
            _settle.Stop();
            _settle.Start();
            return;
        }

        Show(_history.Navigate(next));
    }

    private IUiTimer Settling(IUiTimer timer)
    {
        timer.Interval = SettleDelay;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        return timer;
    }

    private void Show(GraphTimeRange _)
    {
        // A pending gesture's load is replaced by this one.
        _settle?.Stop();
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A preset picked - again, after exploring away from it, to go back to it.</summary>
    private void SelectPreset(GraphTimeRangePreset preset)
    {
        if (Preset == preset)
        {
            Restart();
            return;
        }

        Preset = preset;
    }

    /// <summary>A new range chosen: history starts again from it.</summary>
    private void Restart()
    {
        _settle?.Stop();
        _resolved = null;
        _history = new GraphTimeRangeHistory(BaseRange());
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CustomChanged()
    {
        OnPropertyChanged(nameof(CustomFromDate));
        OnPropertyChanged(nameof(CustomFromTime));
        OnPropertyChanged(nameof(CustomToDate));
        OnPropertyChanged(nameof(CustomToTime));
        if (!IsCustom)
        {
            return;
        }

        if (CustomRange() is null)
        {
            CustomError = "The end must be after the start.";
            return;
        }

        CustomError = null;
        Restart();
    }

    private GraphTimeRange BaseRange() => Preset switch
    {
        GraphTimeRangePreset.Custom => CustomRange() ?? _history?.Current ?? GraphTimeRange.LastDay,
        GraphTimeRangePreset.Hour => GraphTimeRange.LastHour,
        GraphTimeRangePreset.Week => GraphTimeRange.LastWeek,
        GraphTimeRangePreset.Month => GraphTimeRange.LastMonth,
        GraphTimeRangePreset.Year => GraphTimeRange.LastYear,
        _ => GraphTimeRange.LastDay,
    };

    // Wall-clock times where the person is, so a daylight-saving change in the range is counted.
    private GraphTimeRange? CustomRange()
    {
        try
        {
            return GraphTimeRange.FromLocal(_customFrom, _customTo, _zone);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void Refresh()
    {
        Moved?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(IsExplored));
        OnPropertyChanged(nameof(IsHourSelected));
        OnPropertyChanged(nameof(IsDaySelected));
        OnPropertyChanged(nameof(IsWeekSelected));
        OnPropertyChanged(nameof(IsMonthSelected));
        OnPropertyChanged(nameof(IsYearSelected));
        OnPropertyChanged(nameof(IsCustomSelected));
        OnPropertyChanged(nameof(WindowText));
        OnPropertyChanged(nameof(WindowDescription));
        PreviousCommand.RaiseCanExecuteChanged();
        NextCommand.RaiseCanExecuteChanged();
        ZoomInCommand.RaiseCanExecuteChanged();
        ZoomOutCommand.RaiseCanExecuteChanged();
        BackCommand.RaiseCanExecuteChanged();
        ForwardCommand.RaiseCanExecuteChanged();
        ResetCommand.RaiseCanExecuteChanged();
    }

    /// <summary>A window where the person is: "8 Oct, 00:00 – 15 Oct, 00:00", or "Last 24 hours" for a preset.</summary>
    public string Describe(GraphTimeRange range)
    {
        if (!range.IsFixed)
        {
            return range.Preset switch
            {
                GraphTimeRangePreset.Hour => "Last hour",
                GraphTimeRangePreset.Week => "Last 7 days",
                GraphTimeRangePreset.Month => "Last month",
                GraphTimeRangePreset.Year => "Last year",
                _ => "Last 24 hours",
            };
        }

        var start = TimeZoneInfo.ConvertTime(range.Start!.Value, _zone);
        var end = TimeZoneInfo.ConvertTime(range.End!.Value, _zone);
        var culture = CultureInfo.GetCultureInfo("en-GB");
        var endFormat = start.Date == end.Date ? "HH:mm" : start.Year == end.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm";
        var startFormat = start.Year == end.Year && start.Year == TimeZoneInfo.ConvertTime(Now, _zone).Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm";
        return $"{start.ToString(startFormat, culture)} – {end.ToString(endFormat, culture)}";
    }

    private static DateTime WholeMinutes(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMinute));

    private static DateTimeOffset WholeSeconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));
}
