using System.Globalization;
using DesktopNMS.Core.Devices;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>One chip over a Routing page's table (#132), with how many rows it lists.</summary>
public sealed class RoutingStateOption : ObservableObject
{
    private readonly Action<RoutingStateOption> _select;
    private readonly RoutingCondition[] _conditions;
    private int _count;
    private bool _isSelected;

    internal RoutingStateOption(string label, string toolTip, RoutingCondition[] conditions, Action<RoutingStateOption> select)
    {
        Label = label;
        ToolTip = toolTip;
        _conditions = conditions;
        _select = select;
    }

    public string Label { get; }

    public string ToolTip { get; }

    public int Count
    {
        get => _count;
        internal set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string AccessibleName => $"{Label}, {Count.ToString("N0", CultureInfo.CurrentCulture)}";

    /// <summary>Only picking a chip changes the filter: its button also writes false as another is picked.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value)
            {
                _select(this);
            }
        }
    }

    /// <summary>With no conditions of its own it lists everything.</summary>
    internal bool Includes(RoutingCondition condition) => _conditions.Length == 0 || _conditions.Contains(condition);

    internal void Mark(bool selected) => SetProperty(ref _isSelected, selected, nameof(IsSelected));
}

/// <summary>The chips over a Routing page's table (#132): All, then one for each state that kind of routing can be in.</summary>
public sealed class RoutingStateFilter
{
    private readonly Action _changed;

    internal RoutingStateFilter(Action changed, params (string Label, string ToolTip, RoutingCondition[] Conditions)[] states)
    {
        _changed = changed;
        Options = states.Select(s => new RoutingStateOption(s.Label, s.ToolTip, s.Conditions, Select)).ToList();
        Selected = Options[0];
        Selected.Mark(true);
    }

    public IReadOnlyList<RoutingStateOption> Options { get; }

    public RoutingStateOption Selected { get; private set; }

    /// <summary>A VRF has no state, so its page has nothing to choose between.</summary>
    public bool HasChoice => Options.Count > 1;

    public bool IsFiltering => Selected != Options[0];

    public void ShowAll() => Select(Options[0]);

    internal void Count(IReadOnlyCollection<RoutingCondition> rows)
    {
        foreach (var option in Options)
        {
            option.Count = rows.Count(option.Includes);
        }
    }

    private void Select(RoutingStateOption option)
    {
        if (option == Selected)
        {
            return;
        }

        Selected = option;
        foreach (var other in Options)
        {
            other.Mark(other == option);
        }

        _changed();
    }
}
