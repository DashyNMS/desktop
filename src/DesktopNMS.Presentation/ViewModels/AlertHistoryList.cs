using System.Globalization;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>Which entries of a device's alert history show.</summary>
public enum AlertHistoryState
{
    All,
    Alerted,
    Acknowledged,
    Recovered,
}

/// <summary>One of the history's state chips, with how many entries it would show.</summary>
public sealed class AlertHistoryFilter(AlertHistoryState state, string label) : ObservableObject
{
    private int _count;
    private bool _isActive;

    public AlertHistoryState State { get; } = state;

    public string Label { get; } = label;

    public int Count
    {
        get => _count;
        internal set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(IsOffered));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        internal set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(IsOffered));
            }
        }
    }

    /// <summary>A state with no entries has nothing to show, so its chip stays away - unless it's the one chosen.</summary>
    public bool IsOffered => State == AlertHistoryState.All || Count > 0 || IsActive;

    public string AccessibleName => $"{Label}, {Count} {(Count == 1 ? "alert" : "alerts")}";
}

/// <summary>
/// A device's alert history, narrowed by one state chip at a time (#690).
/// "Alerted" rather than "Active", as on the network Alert log: an entry says
/// what happened then, and the alert it records may have cleared since.
/// </summary>
public sealed class AlertHistoryList : ObservableObject
{
    private readonly BatchObservableCollection<AlertLogItemViewModel> _entries;
    private AlertHistoryState _state = AlertHistoryState.All;

    public AlertHistoryList(BatchObservableCollection<AlertLogItemViewModel> entries)
    {
        _entries = entries;
        Filters =
        [
            new AlertHistoryFilter(AlertHistoryState.All, "All") { IsActive = true },
            new AlertHistoryFilter(AlertHistoryState.Alerted, "Alerted"),
            new AlertHistoryFilter(AlertHistoryState.Acknowledged, "Acknowledged"),
            new AlertHistoryFilter(AlertHistoryState.Recovered, "Recovered"),
        ];
        View = new FilteredView(entries) { Filter = item => Shows((AlertLogItemViewModel)item) };
        ClearFilterCommand = new RelayCommand(() => State = AlertHistoryState.All);

        // After the view's own handler, so its count is up to date.
        entries.CollectionChanged += (_, _) => Recount();
    }

    public IReadOnlyList<AlertHistoryFilter> Filters { get; }

    public FilteredView View { get; }

    public RelayCommand ClearFilterCommand { get; }

    public AlertHistoryState State
    {
        get => _state;
        set
        {
            if (!SetProperty(ref _state, value))
            {
                return;
            }

            foreach (var filter in Filters)
            {
                filter.IsActive = filter.State == value;
            }

            View.Refresh();
            RaiseShown();
        }
    }

    public bool HasRows => View.Count > 0;

    /// <summary>There is history, but none in the chosen state.</summary>
    public bool ShowNoMatches => _entries.Count > 0 && !HasRows;

    /// <summary>"24 alerts".</summary>
    public string CountText => _entries.Count == 1 ? "1 alert" : string.Create(CultureInfo.CurrentCulture, $"{_entries.Count:N0} alerts");

    /// <summary>Puts an entry opened from elsewhere in view, whatever chip was chosen.</summary>
    public void Reveal(AlertLogItemViewModel entry)
    {
        if (!Shows(entry))
        {
            State = AlertHistoryState.All;
        }
    }

    private bool Shows(AlertLogItemViewModel entry) => _state == AlertHistoryState.All || StateOf(entry) == _state;

    private static AlertHistoryState StateOf(AlertLogItemViewModel entry) => entry.State switch
    {
        AlertState.Recovered => AlertHistoryState.Recovered,
        AlertState.Acknowledged => AlertHistoryState.Acknowledged,

        // Better as well as Worse: fewer faults than before, but still firing.
        _ => AlertHistoryState.Alerted,
    };

    private void Recount()
    {
        foreach (var filter in Filters)
        {
            filter.Count = filter.State == AlertHistoryState.All ? _entries.Count : _entries.Count(e => StateOf(e) == filter.State);
        }

        OnPropertyChanged(nameof(CountText));
        RaiseShown();
    }

    private void RaiseShown()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
