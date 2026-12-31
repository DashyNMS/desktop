using System.Collections.ObjectModel;
using DesktopNMS.Core.Devices;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>What a Routing page puts a row under when grouped (#876): what tells the group apart, and what heads it.</summary>
public sealed record RoutingGroupKey(string Id, string Title);

/// <summary>What a row in a group says besides its state and device (#876). The group's heading already says what it's grouped by.</summary>
public sealed record RoutingGroupedText(string Main, string Detail, string End);

/// <summary>
/// One row of an open group (#876). A page's rows are new ones after each
/// refresh; this stays and takes the new one, so its button keeps the
/// keyboard focus.
/// </summary>
public sealed class RoutingGroupRowViewModel : ObservableObject
{
    private RoutingItemViewModel _item;
    private RoutingGroupedText _text;
    private bool _isSelected;

    internal RoutingGroupRowViewModel(RoutingItemViewModel item, RoutingGroupedText text)
    {
        _item = item;
        _text = text;
    }

    public RoutingItemViewModel Item => _item;

    public RoutingGroupedText Text => _text;

    /// <summary>It's the one whose details the side pane shows.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>For a screen reader, which has only this to tell the chosen row by.</summary>
    public string AccessibleName => IsSelected ? $"{FullText}, selected" : FullText;

    /// <summary>The whole row in one go.</summary>
    public string FullText => string.Join(", ", new[] { _item.StateText, _item.DeviceName, _text.Main, _text.Detail, _text.End }.Where(t => t.Length > 0));

    internal void Update(RoutingItemViewModel item, RoutingGroupedText text)
    {
        SetProperty(ref _item, item, nameof(Item));
        SetProperty(ref _text, text, nameof(Text));
        OnPropertyChanged(nameof(FullText));
        OnPropertyChanged(nameof(AccessibleName));
    }
}

/// <summary>
/// One card on a grouped Routing page (#876): the sessions with one AS, the
/// adjacencies with one router or the devices one VRF is on. Works like
/// Alerts' <see cref="AlertRuleGroupViewModel"/>.
/// </summary>
public sealed class RoutingGroupViewModel : ObservableObject
{
    private readonly Action<RoutingGroupViewModel> _expandedChanged;
    private bool _isExpanded;

    internal RoutingGroupViewModel(string id, bool isExpanded, Action<RoutingGroupViewModel> expandedChanged)
    {
        Id = id;
        _isExpanded = isExpanded;
        _expandedChanged = expandedChanged;
        ToggleExpandedCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    public string Id { get; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>"2 sessions on 1 device".</summary>
    public string SummaryText { get; private set; } = string.Empty;

    /// <summary>"1 down", "All established". Empty for a VRF, which has no state.</summary>
    public string StateText { get; private set; } = string.Empty;

    public bool HasState => StateText.Length > 0;

    /// <summary>The worst of its rows', to order and colour it by.</summary>
    public RoutingCondition Condition { get; private set; }

    public bool IsUp => Condition == RoutingCondition.Healthy;

    public bool IsCritical => Condition == RoutingCondition.Down;

    public bool IsWarning => Condition is RoutingCondition.Attention or RoutingCondition.DeviceDown;

    public ObservableCollection<RoutingGroupRowViewModel> Rows { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _expandedChanged(this);
                OnPropertyChanged(nameof(ExpandAccessibleName));
            }
        }
    }

    public string ExpandAccessibleName =>
        string.Join(", ", new[] { $"{(IsExpanded ? "Collapse" : "Expand")} {Title}", StateText, SummaryText }.Where(t => t.Length > 0));

    public RelayCommand ToggleExpandedCommand { get; }

    /// <summary>Brings the card in line with a refresh or filter. It stays the same one, as do the rows still in it.</summary>
    internal void Update(string title, string summary, string state, IReadOnlyList<RoutingItemViewModel> items, Func<RoutingItemViewModel, RoutingGroupedText> text)
    {
        (Title, SummaryText, StateText, Condition) = (title, summary, state, items.Min(i => i.Condition));

        var known = Rows.ToDictionary(r => r.Item.Id);
        Rows.SyncTo(items.Select(item =>
        {
            if (!known.TryGetValue(item.Id, out var row))
            {
                return new RoutingGroupRowViewModel(item, text(item));
            }

            row.Update(item, text(item));
            return row;
        }).ToList());

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(HasState));
        OnPropertyChanged(nameof(Condition));
        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(IsCritical));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(ExpandAccessibleName));
    }
}
