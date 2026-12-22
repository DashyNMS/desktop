using DesktopNMS.Core.Alerting;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// An alert log row whose raw values open beneath it: the network Alert log's
/// and a device's Alert history share the drawer and its keys (#677, #690).
/// </summary>
public abstract class ExpandableAlertRow : ObservableObject
{
    private bool _isExpanded;
    private RelayCommand? _toggleExpandedCommand;

    protected ExpandableAlertRow(AlertDetail detail, bool isExpanded = false)
    {
        Detail = detail;
        _isExpanded = isExpanded && detail.HasFaults;
    }

    protected AlertDetail Detail { get; }

    public bool HasDetail => Detail.HasFaults;

    public bool RuleConditionKnown => Detail.RuleConditionKnown;

    /// <summary>True when the drawer shows every recorded field because the rule's condition couldn't be read.</summary>
    public bool ShowUnknownConditionNote => HasDetail && !RuleConditionKnown;

    public IReadOnlyList<AlertFault> Faults => Detail.Faults;

    /// <summary>Whether this row's raw detail drawer is open.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            var next = value && HasDetail;
            if (SetProperty(ref _isExpanded, next))
            {
                OnPropertyChanged(nameof(ExpandAccessibleName));
                OnPropertyChanged(nameof(ExpandToolTip));
                OnExpandedChanged(next);
            }
        }
    }

    public RelayCommand ToggleExpandedCommand =>
        _toggleExpandedCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded, () => HasDetail);

    /// <summary>What the row is, for a screen reader to tell one row's button from the next.</summary>
    protected abstract string ExpandSubject { get; }

    public string ExpandAccessibleName => $"{ExpandToolTip} for {ExpandSubject}";

    public string ExpandToolTip => IsExpanded ? "Hide raw detail" : "Show raw detail";

    protected virtual void OnExpandedChanged(bool expanded)
    {
    }
}
