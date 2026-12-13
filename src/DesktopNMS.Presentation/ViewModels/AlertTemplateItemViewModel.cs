using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>One rule a template drives, for the Templates tab's Attached rules list (#683).</summary>
public sealed record AttachedRuleItem(string Name, AlertSeverity Severity)
{
    public string SeverityText => Severity.ToDisplayString();

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    public bool IsOk => Severity == AlertSeverity.Ok;

    /// <summary>What a screen reader announces for the list item: "Critical: Device offline".</summary>
    public override string ToString() => $"{SeverityText}: {Name}";
}

/// <summary>One template in the Templates tab's list, and what its detail pane shows - see <see cref="TemplatesViewModel"/>.</summary>
public sealed class AlertTemplateItemViewModel : ObservableObject
{
    private readonly IReadOnlyList<AttachedRuleItem> _attachedRules;
    private string _ruleFilter = string.Empty;

    /// <param name="attachedRules">The rules this template drives - resolved by <see cref="TemplatesViewModel"/>, since for the default template LibreNMS derives them rather than storing them.</param>
    public AlertTemplateItemViewModel(AlertTemplate template, IReadOnlyList<AttachedRuleItem> attachedRules, Action<AlertTemplateItemViewModel> onEdit)
    {
        Template = template;
        _attachedRules = attachedRules;
        EditCommand = new RelayCommand(() => onEdit(this));
        AttachedRuleNames = string.Join(Environment.NewLine, attachedRules.Select(r => r.Name));
    }

    public AlertTemplate Template { get; }

    public int Id => Template.Id;

    public string Name => Template.Name ?? $"Template {Template.Id}";

    public string? Title => Template.Title;

    public string? RecoveryTitle => Template.TitleRec;

    /// <summary>The detail pane shows the titles only when set (#683): the old Title column was blank for most templates.</summary>
    public bool HasTitles => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(RecoveryTitle);

    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);

    public bool HasRecoveryTitle => !string.IsNullOrWhiteSpace(RecoveryTitle);

    /// <summary>The Blade template as stored, for the detail pane's preview.</summary>
    public string Body => Template.Template ?? string.Empty;

    public int RuleCount => _attachedRules.Count;

    /// <summary>The list's second line: "28 rules attached".</summary>
    public string RuleCountText => RuleCount == 1 ? "1 rule attached" : $"{RuleCount} rules attached";

    /// <summary>The attached rules' names, one per line - for CSV export and search.</summary>
    public string AttachedRuleNames { get; }

    /// <summary>Narrows <see cref="FilteredRules"/> by name or severity.</summary>
    public string RuleFilter
    {
        get => _ruleFilter;
        set
        {
            if (SetProperty(ref _ruleFilter, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(FilteredRules));
                OnPropertyChanged(nameof(HasNoMatchingRules));
                OnPropertyChanged(nameof(HasMatchingRules));
                OnPropertyChanged(nameof(RuleCountLabel));
                OnPropertyChanged(nameof(IsRuleFiltered));
            }
        }
    }

    /// <summary>The attached rules, most severe first, then by name.</summary>
    public IReadOnlyList<AttachedRuleItem> FilteredRules => _attachedRules
        .Where(r => _ruleFilter.Length == 0
            || r.Name.Contains(_ruleFilter, StringComparison.OrdinalIgnoreCase)
            || r.SeverityText.Contains(_ruleFilter, StringComparison.OrdinalIgnoreCase))
        .ToList();

    public bool HasRules => RuleCount > 0;

    public bool HasNoMatchingRules => HasRules && FilteredRules.Count == 0;

    public bool HasMatchingRules => FilteredRules.Count > 0;

    public bool IsRuleFiltered => _ruleFilter.Length > 0;

    /// <summary>The Attached rules header's count: "9", or "2 of 9" while filtered.</summary>
    public string RuleCountLabel => IsRuleFiltered ? $"{FilteredRules.Count} of {RuleCount}" : RuleCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public bool HasBody => !string.IsNullOrWhiteSpace(Template.Template);

    /// <summary>Clears the Attached rules filter.</summary>
    public RelayCommand ClearRuleFilterCommand => _clearRuleFilter ??= new RelayCommand(() => RuleFilter = string.Empty);

    private RelayCommand? _clearRuleFilter;

    public RelayCommand EditCommand { get; }

    /// <summary>Accessible name for the detail pane's Edit button.</summary>
    public string EditName => $"Edit {Name}";

    /// <summary>What a screen reader announces for the list item: "Default Alert Template, 9 rules attached".</summary>
    public override string ToString() => $"{Name}, {RuleCountText}";

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (Title?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (Template.Template?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || AttachedRuleNames.Contains(term, StringComparison.OrdinalIgnoreCase);
}
