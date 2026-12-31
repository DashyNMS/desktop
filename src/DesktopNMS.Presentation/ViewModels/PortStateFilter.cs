using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>Which ports the Ports page lists (#695).</summary>
public enum PortStateChoice
{
    All,
    Up,
    Down,
    Errors,

    /// <summary>Disabled, not monitored or unknown: ports nobody is expected to act on.</summary>
    Other,
}

/// <summary>One segment of the Ports page's state filter, with how many ports it lists.</summary>
public sealed class PortStateOption : ObservableObject
{
    private readonly Action<PortStateOption> _select;
    private int _count;
    private bool _isSelected;

    internal PortStateOption(PortStateChoice choice, string label, string toolTip, Action<PortStateOption> select)
    {
        Choice = choice;
        Label = label;
        ToolTip = toolTip;
        _select = select;
    }

    public PortStateChoice Choice { get; }

    public string Label { get; }

    public string ToolTip { get; }

    public int Count
    {
        get => _count;
        internal set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(Text));
                OnPropertyChanged(nameof(AccessibleName));
                OnPropertyChanged(nameof(IsOffered));
            }
        }
    }

    /// <summary>"Errors 1".</summary>
    public string Text => $"{Label} {Count.ToString("N0", CultureInfo.CurrentCulture)}";

    public string AccessibleName => $"{Label}, {PortStateFilter.Ports(Count)}";

    /// <summary>
    /// Bound to a radio button, which writes false as another is picked; only
    /// picking this one changes the filter.
    /// </summary>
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

    /// <summary>Most devices have no Other ports, so it's offered only when it lists something, or is in use.</summary>
    public bool IsOffered => Choice != PortStateChoice.Other || Count > 0 || IsSelected;

    internal void Mark(bool selected)
    {
        if (SetProperty(ref _isSelected, selected, nameof(IsSelected)))
        {
            OnPropertyChanged(nameof(IsOffered));
        }
    }
}

/// <summary>
/// The Ports page's state filter (#695). It splits ports the way the Status
/// column and Group by Status do (<see cref="PortCondition"/>), so every port is
/// in one segment only and the segments add up to All: a port that is up with
/// errors is under Errors, not Up.
/// </summary>
public sealed class PortStateFilter
{
    private readonly Action _changed;

    public PortStateFilter(Action changed)
    {
        _changed = changed;
        Options =
        [
            new(PortStateChoice.All, "All", "Every port", Select),
            new(PortStateChoice.Up, "Up", "Ports that are up without errors", Select),
            new(PortStateChoice.Down, "Down", "Enabled ports whose link is down", Select),
            new(PortStateChoice.Errors, "Errors", "Ports with errors, up or down", Select),
            new(PortStateChoice.Other, "Other", "Ports that are disabled, not monitored or in an unknown state", Select),
        ];
        Options[0].Mark(true);
    }

    public IReadOnlyList<PortStateOption> Options { get; }

    public PortStateChoice Selected { get; private set; }

    public bool Matches(PortItemViewModel port) => Matches(port.Status.Condition);

    public bool Matches(PortCondition condition) => Selected == PortStateChoice.All || ChoiceOf(condition) == Selected;

    /// <summary>Lists every port again, for a port picked elsewhere that the filter would hide.</summary>
    public void ShowAll() => Select(Options[0]);

    /// <summary>Counts the whole device's ports: a search narrows the list, not what the device has.</summary>
    public void Count(IReadOnlyCollection<PortItemViewModel> ports) => Count(ports.Select(p => p.Status.Condition).ToList());

    public void Count(IReadOnlyCollection<PortCondition> ports)
    {
        foreach (var option in Options)
        {
            option.Count = option.Choice == PortStateChoice.All ? ports.Count : ports.Count(p => ChoiceOf(p) == option.Choice);
        }
    }

    internal static string Ports(int count) => count == 1 ? "1 port" : count.ToString("N0", CultureInfo.CurrentCulture) + " ports";

    private void Select(PortStateOption option)
    {
        if (option.Choice == Selected)
        {
            return;
        }

        Selected = option.Choice;
        foreach (var other in Options)
        {
            other.Mark(ReferenceEquals(other, option));
        }

        _changed();
    }

    private static PortStateChoice ChoiceOf(PortCondition condition) => condition switch
    {
        PortCondition.Up => PortStateChoice.Up,
        PortCondition.Down => PortStateChoice.Down,
        PortCondition.Errored => PortStateChoice.Errors,
        _ => PortStateChoice.Other,
    };
}
