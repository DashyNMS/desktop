using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One rule's collapsible group in the Alerts tab's "Group by rule" view (#671).
/// Aggregates all currently visible alerts raised by the same rule so hundreds
/// of identical rows can be triaged, filtered or acknowledged together.
/// </summary>
public sealed class AlertRuleGroupViewModel : ObservableObject
{
    private readonly Action<int, bool> _onExpandedChanged;
    private bool _isExpanded;

    public AlertRuleGroupViewModel(
        int ruleId,
        string ruleName,
        IReadOnlyList<AlertItemViewModel> alerts,
        bool isExpanded,
        Action<int, bool> onExpandedChanged,
        Action<AlertRuleGroupViewModel> onToggleSelectAll,
        Action<AlertRuleGroupViewModel> onFilterByRule,
        Func<AlertRuleGroupViewModel, Task> onAcknowledgeRule,
        Func<bool> canExecuteActions)
    {
        RuleId = ruleId;
        RuleName = ruleName;
        Alerts = alerts;
        _isExpanded = isExpanded;
        _onExpandedChanged = onExpandedChanged;

        Severity = alerts.Any(a => a.Severity == AlertSeverity.Critical)
            ? AlertSeverity.Critical
            : alerts.Any(a => a.Severity == AlertSeverity.Warning)
                ? AlertSeverity.Warning
                : alerts.FirstOrDefault()?.Severity ?? AlertSeverity.Unknown;

        ActiveCount = alerts.Count(a => a.State != AlertState.Acknowledged);
        AcknowledgedCount = alerts.Count - ActiveCount;

        OldestAgeText = alerts
            .Where(a => a.LocalTimestamp.HasValue)
            .OrderBy(a => a.LocalTimestamp)
            .Select(a => a.AgeText)
            .FirstOrDefault() ?? string.Empty;

        ToggleExpandedCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        ToggleSelectAllCommand = new RelayCommand(() => onToggleSelectAll(this));
        FilterByRuleCommand = new RelayCommand(() => onFilterByRule(this));
        AcknowledgeRuleCommand = new AsyncRelayCommand(
            () => onAcknowledgeRule(this),
            () => CanAcknowledge && canExecuteActions());
    }

    public int RuleId { get; }

    public string RuleName { get; }

    public IReadOnlyList<AlertItemViewModel> Alerts { get; }

    public int AlertCount => Alerts.Count;

    public int ActiveCount { get; }

    public int AcknowledgedCount { get; }

    public int UnacknowledgedCount => ActiveCount;

    public AlertSeverity Severity { get; }

    public string SeverityText => Severity.ToDisplayString();

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    public string CountText => AlertCount.ToString(CultureInfo.CurrentCulture);

    /// <summary>Breakdown of active and acknowledged alerts within this rule group.</summary>
    public string SummaryText
    {
        get
        {
            if (ActiveCount > 0 && AcknowledgedCount > 0)
            {
                return $"{ActiveCount} active · {AcknowledgedCount} acknowledged";
            }

            if (ActiveCount > 0)
            {
                return $"{ActiveCount} active";
            }

            return $"{AcknowledgedCount} acknowledged";
        }
    }

    public string OldestAgeText { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _onExpandedChanged(RuleId, value);
                OnPropertyChanged(nameof(ExpandAccessibleName));
            }
        }
    }

    /// <summary>Tri-state selection state across all alerts in this rule group.</summary>
    public bool? IsAllSelected
    {
        get
        {
            var selected = Alerts.Count(a => a.IsSelected);
            if (selected == 0)
            {
                return false;
            }

            return selected == Alerts.Count ? true : null;
        }
    }

    public bool CanAcknowledge => UnacknowledgedCount > 0;

    public string AcknowledgeButtonLabel => UnacknowledgedCount == 1
        ? "Acknowledge"
        : $"Acknowledge {UnacknowledgedCount}";

    public string AcknowledgeAccessibleName => UnacknowledgedCount == 1
        ? $"Acknowledge 1 active alert for {RuleName}"
        : $"Acknowledge all {UnacknowledgedCount} active alerts for {RuleName}";

    public string AcknowledgeToolTip => UnacknowledgedCount == 1
        ? $"Acknowledge the visible active alert for {RuleName}"
        : $"Acknowledge all {UnacknowledgedCount} visible active alerts for {RuleName}";

    public string SelectGroupAccessibleName => $"Select all {AlertCount} alerts for {RuleName}";

    public string ExpandAccessibleName => IsExpanded
        ? $"Collapse alerts for {RuleName}"
        : $"Expand alerts for {RuleName}";

    public string FilterAccessibleName => $"Filter flat list by rule {RuleName}";

    public RelayCommand ToggleExpandedCommand { get; }

    public RelayCommand ToggleSelectAllCommand { get; }

    public RelayCommand FilterByRuleCommand { get; }

    public AsyncRelayCommand AcknowledgeRuleCommand { get; }

    /// <summary>Re-evaluates the tri-state checkbox and command state after selection or busy changes.</summary>
    public void RefreshState()
    {
        OnPropertyChanged(nameof(IsAllSelected));
        AcknowledgeRuleCommand.RaiseCanExecuteChanged();
    }
}
