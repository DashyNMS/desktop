using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// View model behind the Rules tab (issues #21/#22/#28): lists every LibreNMS
/// alert rule and lets them be created/edited/deleted, enabled/disabled in
/// place, and filtered by severity. Like <see cref="GroupsViewModel"/>, the
/// rule list itself has no background poll - rules change far less often
/// than device/sensor state - but each row's "alerts raised" badge does
/// follow the app-wide <see cref="AlertMonitor"/> so it stays live.
/// </summary>
public sealed class RulesViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly IWindowService _windows;
    private readonly AlertMonitor _monitor;
    private readonly ILogger<RulesViewModel> _logger;
    private readonly NotificationRuleService _notificationRules;
    private NotificationMenuItem? _notificationChoice;

    /// <summary>Latest per-rule count of active + acknowledged alerts, kept between rule reloads so a fresh row can be stamped immediately.</summary>
    private Dictionary<int, int> _alertCounts = new();

    private bool _hasLoadedOnce;
    private bool _isBusy;
    private string? _errorMessage;
    private bool _showCritical = true;
    private bool _showWarning = true;
    private bool _showOk = true;

    public RulesViewModel(ILibreNmsClient client, ISessionService session, IWindowService windows, AlertMonitor monitor, NotificationRuleService notificationRules, ILogger<RulesViewModel> logger)
    {
        _notificationRules = notificationRules;
        _client = client;
        _session = session;
        _windows = windows;
        _monitor = monitor;
        _logger = logger;

        Rules = new BatchObservableCollection<RuleItemViewModel>();
        Rules.CollectionChanged += (_, _) => RaiseCounts();
        Filtered = new FilteredListViewModel(Rules, (item, term) => MatchesFilter((RuleItemViewModel)item, term));
        Filtered.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Filtered.VisibleCount))
            {
                LoadState.UpdateVisibleCount(Filtered.VisibleCount);
            }
            else if (e.PropertyName == nameof(Filtered.SearchText))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
            }
        };

        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => _session.IsConnected && !IsBusy);
        AddRuleCommand = new RelayCommand(AddRule);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        EnableSelectedCommand = new AsyncRelayCommand(() => SetSelectedDisabledAsync(false), () => HasSelection && !_isBulkUpdating);
        DisableSelectedCommand = new AsyncRelayCommand(() => SetSelectedDisabledAsync(true), () => HasSelection && !_isBulkUpdating);

        Csv = new CsvExport(
            "alert-rules",
            new[] { "Name", "Severity", "Enabled", "Condition", "Target", "Template", "Active alerts", "Notes" },
            () => Filtered.View.Cast<RuleItemViewModel>().Select(r => CsvExport.Row(
                r.Name, r.SeverityText, r.IsDisabled ? "No" : "Yes", r.ConditionText, r.TargetSummary, r.TemplateName, r.ActiveAlertCount, r.Notes)));

        _monitor.Polled += OnPolled;
    }

    /// <summary>Raised when a row's alert badge is clicked - the main view model switches to the Alerts tab filtered to that rule.</summary>
    public event EventHandler<AlertRule>? ShowAlertsRequested;

    public BatchObservableCollection<RuleItemViewModel> Rules { get; }

    /// <summary>Search box (issue #28) + filtered view - see <see cref="FilteredListViewModel"/>'s own doc comment for why this is a separate class rather than an FilteredView property declared directly here.</summary>
    public FilteredListViewModel Filtered { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand AddRuleCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>Copy / Save as CSV of the rules shown (#142).</summary>
    public CsvExport Csv { get; }

    // -------------------------------------------------------------- selection (#144)

    private IReadOnlyList<RuleItemViewModel> _selectedRules = Array.Empty<RuleItemViewModel>();
    private bool _isBulkUpdating;

    /// <summary>Enables every selected rule - only the ones not already enabled are written.</summary>
    public AsyncRelayCommand EnableSelectedCommand { get; }

    /// <summary>Disables every selected rule - only the ones not already disabled are written.</summary>
    public AsyncRelayCommand DisableSelectedCommand { get; }

    public bool HasSelection => _selectedRules.Count > 0;

    /// <summary>Several rows selected: the toolbar offers Enable / Disable for all of them.</summary>
    public bool HasMultipleSelection => _selectedRules.Count > 1;

    public string SelectionText => $"{_selectedRules.Count} selected";

    /// <summary>The right-click menu's notifications choice for the one selected rule, on every device (#268).</summary>
    public NotificationMenuItem? NotificationChoice
    {
        get => _notificationChoice;
        private set => SetProperty(ref _notificationChoice, value);
    }

    /// <summary>Called as the rule's right-click menu opens, so it reflects what's already chosen.</summary>
    public void RefreshNotificationMenu() => NotificationChoice = _selectedRules is [var rule]
        ? _notificationRules.ChoiceFor(rule.Id, rule.Name)
        : null;

    /// <summary>The grid's selection changed - set by the view.</summary>
    public void SetSelection(IEnumerable<RuleItemViewModel> rules)
    {
        _selectedRules = rules.ToList();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasMultipleSelection));
        OnPropertyChanged(nameof(SelectionText));
        EnableSelectedCommand.RaiseCanExecuteChanged();
        DisableSelectedCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Enables or disables the selected rules together (#144). LibreNMS has
    /// no toggle route, so each is a full edit_rule write built from the rule
    /// as loaded, then re-read - four at a time; one failing doesn't stop the
    /// rest, and failures are reported together.
    /// </summary>
    private async Task SetSelectedDisabledAsync(bool disable)
    {
        var items = _selectedRules.Where(r => r.IsDisabled != disable).ToList();
        if (items.Count == 0)
        {
            return;
        }

        var verb = disable ? "Disable" : "Enable";
        if (items.Count > Confirmations.BulkThreshold
            && !_windows.Confirm($"{verb} rules", $"{verb} all {items.Count} selected alert rules in LibreNMS?", verb))
        {
            return;
        }

        _isBulkUpdating = true;
        EnableSelectedCommand.RaiseCanExecuteChanged();
        DisableSelectedCommand.RaiseCanExecuteChanged();

        var failures = new List<string>();
        using var gate = new System.Threading.SemaphoreSlim(4);
        await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync().ConfigureAwait(true);
            item.IsToggling = true;
            try
            {
                var request = AlertRuleWriteRequest.FromRule(item.Rule);
                request.Disabled = disable ? 1 : 0;
                await _client.Rules.UpdateAsync(request).ConfigureAwait(true);

                var fresh = await _client.Rules.GetAsync(item.Id).ConfigureAwait(true);
                if (fresh is not null)
                {
                    item.Update(fresh);
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not {Verb} alert rule {RuleId}", verb.ToLowerInvariant(), item.Id);
                failures.Add($"{item.Name}: {ex.ToUserMessage()}");
            }
            finally
            {
                item.IsToggling = false;
                gate.Release();
            }
        })).ConfigureAwait(true);

        _isBulkUpdating = false;
        EnableSelectedCommand.RaiseCanExecuteChanged();
        DisableSelectedCommand.RaiseCanExecuteChanged();
        Filtered.Refresh();
        RaiseCounts();

        if (failures.Count > 0)
        {
            _windows.ShowError($"{verb} failed", failures.Count == 1
                ? failures[0]
                : $"{failures.Count} of {items.Count} rules couldn't be changed:\n\n{string.Join("\n", failures.Take(8))}");
        }
    }

    // -------------------------------------------------------------- page header and counts (#682)

    /// <summary>Rules of each severity, for the filter chips - every rule, whatever the filters.</summary>
    public int CriticalCount => Rules.Count(r => r.Severity == AlertSeverity.Critical);

    public int WarningCount => Rules.Count(r => r.Severity == AlertSeverity.Warning);

    public int OkCount => Rules.Count(r => r.Severity == AlertSeverity.Ok);

    /// <summary>The page header's summary: "32 rules · 30 on · 2 off".</summary>
    public string SummaryText
    {
        get
        {
            var off = Rules.Count(r => r.IsDisabled);
            var total = Rules.Count == 1 ? "1 rule" : $"{Rules.Count} rules";
            return $"{total} · {Rules.Count - off} on · {off} off";
        }
    }

    /// <summary>A severity hidden or a search typed: the toolbar offers to clear them.</summary>
    public bool HasActiveFilters => !_showCritical || !_showWarning || !_showOk || !string.IsNullOrEmpty(Filtered.SearchText);

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(OkCount));
        OnPropertyChanged(nameof(SummaryText));
    }

    // -------------------------------------------------------------- severity filter

    public bool ShowCritical
    {
        get => _showCritical;
        set
        {
            if (SetProperty(ref _showCritical, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                Filtered.Refresh();
            }
        }
    }

    public bool ShowWarning
    {
        get => _showWarning;
        set
        {
            if (SetProperty(ref _showWarning, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                Filtered.Refresh();
            }
        }
    }

    public bool ShowOk
    {
        get => _showOk;
        set
        {
            if (SetProperty(ref _showOk, value))
            {
                OnPropertyChanged(nameof(HasActiveFilters));
                Filtered.Refresh();
            }
        }
    }

    /// <summary>Shift-click on a severity pill: show only that severity - same gesture as the Alerts and Devices tabs.</summary>
    public void IsolateSeverity(AlertSeverity severity)
    {
        _showCritical = severity == AlertSeverity.Critical;
        _showWarning = severity == AlertSeverity.Warning;
        _showOk = severity == AlertSeverity.Ok;

        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        OnPropertyChanged(nameof(HasActiveFilters));
        Filtered.Refresh();
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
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
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Drives the loading/empty/no-matches split on the grid (issue #16).</summary>
    public ListLoadState LoadState { get; } = new();

    /// <summary>Loads the rule list once, lazily, the first time the tab is actually shown - same convention as every other tab.</summary>
    public void OnShown()
    {
        if (_hasLoadedOnce)
        {
            return;
        }

        _hasLoadedOnce = true;
        _ = LoadAsync();
    }

    private bool MatchesFilter(RuleItemViewModel item, string term)
    {
        var severityAllowed = item.Severity switch
        {
            AlertSeverity.Critical => ShowCritical,
            AlertSeverity.Warning => ShowWarning,
            AlertSeverity.Ok => ShowOk,
            _ => true,
        };

        return severityAllowed && (string.IsNullOrWhiteSpace(term) || item.Matches(term));
    }

    private void ClearFilters()
    {
        _showCritical = true;
        _showWarning = true;
        _showOk = true;
        OnPropertyChanged(nameof(ShowCritical));
        OnPropertyChanged(nameof(ShowWarning));
        OnPropertyChanged(nameof(ShowOk));
        Filtered.SearchText = string.Empty;
        OnPropertyChanged(nameof(HasActiveFilters));
        Filtered.Refresh();
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        LoadState.BeginLoad();

        try
        {
            var rulesTask = _client.Rules.ListAsync();
            var templatesTask = TryLoadTemplatesAsync();
            await Task.WhenAll(rulesTask, templatesTask).ConfigureAwait(true);

            // Each rule's template (#140), as LibreNMS derives it: the
            // template listing the rule, else the Default Alert Template -
            // whose own mappings are never stored (see TemplatesViewModel).
            var templateByRule = new Dictionary<int, string>();
            foreach (var template in templatesTask.Result)
            {
                foreach (var ruleId in template.AlertRules)
                {
                    templateByRule.TryAdd(ruleId, template.Name ?? $"Template {template.Id}");
                }
            }

            using (Rules.BeginBatch())
            {
                Rules.Clear();
                foreach (var rule in rulesTask.Result.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var item = new RuleItemViewModel(rule, EditRule, DeleteRule, ToggleDisabled, ShowAlerts, DuplicateRule)
                    {
                        ActiveAlertCount = _alertCounts.GetValueOrDefault(rule.Id),
                        TemplateName = templateByRule.GetValueOrDefault(rule.Id, DefaultTemplateName),
                        ServerVersion = _client.Permissions.ServerVersion,
                    };
                    Rules.Add(item);
                }
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load alert rules");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsBusy = false;
            LoadState.CompleteLoad(Rules.Count, Filtered.VisibleCount);
        }
    }

    /// <summary>
    /// Re-stamps every row's alert badge from the monitor's latest poll.
    /// Counts active and acknowledged alerts - anything still raised - and
    /// ignores recovered ones. The monitor raises this on its own thread.
    /// </summary>
    private void OnPolled(object? sender, AlertPollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        var counts = result.Alerts
            .Where(a => a.State != AlertState.Recovered)
            .GroupBy(a => a.RuleId)
            .ToDictionary(g => g.Key, g => g.Count());

        UiThread.Dispatcher.InvokeAsync(() =>
        {
            _alertCounts = counts;
            foreach (var item in Rules)
            {
                item.ActiveAlertCount = counts.GetValueOrDefault(item.Id);
            }
        });
    }

    private void AddRule()
    {
        if (_windows.ShowAddRuleDialog())
        {
            _ = LoadAsync();
        }
    }

    internal const string DefaultTemplateName = "Default Alert Template";

    /// <summary>The templates, for the Template column - without them the column just says Default, rather than the rules failing to load.</summary>
    private async Task<IReadOnlyList<AlertTemplate>> TryLoadTemplatesAsync()
    {
        try
        {
            return await _client.AlertTemplates.ListAsync().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load alert templates for the Rules tab's Template column");
            return Array.Empty<AlertTemplate>();
        }
    }

    private void DuplicateRule(RuleItemViewModel item)
    {
        if (_windows.ShowDuplicateRuleDialog(item.Rule))
        {
            _ = LoadAsync();
        }
    }

    private void EditRule(RuleItemViewModel item)
    {
        if (_windows.ShowEditRuleDialog(item.Rule))
        {
            _ = LoadAsync();
        }
    }

    private void ShowAlerts(RuleItemViewModel item) => ShowAlertsRequested?.Invoke(this, item.Rule);

    private void ToggleDisabled(RuleItemViewModel item) => _ = ToggleDisabledAsync(item);

    /// <summary>
    /// Flips one rule's disabled flag in place. LibreNMS has no toggle route,
    /// so this is a full edit_rule write built from the rule exactly as
    /// loaded (<see cref="AlertRuleWriteRequest.FromRule"/>), then the row is
    /// refreshed from the server rather than trusted locally.
    /// </summary>
    private async Task ToggleDisabledAsync(RuleItemViewModel item)
    {
        item.IsToggling = true;

        try
        {
            var request = AlertRuleWriteRequest.FromRule(item.Rule);
            request.Disabled = item.IsDisabled ? 0 : 1;
            await _client.Rules.UpdateAsync(request).ConfigureAwait(true);

            var fresh = await _client.Rules.GetAsync(item.Id).ConfigureAwait(true);
            if (fresh is not null)
            {
                item.Update(fresh);
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not toggle alert rule {RuleId}", item.Id);
            _windows.ShowError(item.IsDisabled ? "Enable failed" : "Disable failed", ex.ToUserMessage());
        }
        finally
        {
            item.IsToggling = false;
            RaiseCounts();
        }
    }

    private void DeleteRule(RuleItemViewModel item) => _ = DeleteRuleAsync(item);

    private async Task DeleteRuleAsync(RuleItemViewModel item)
    {
        if (!_windows.Confirm("Delete rule", $"Delete the rule \"{item.Name}\" from LibreNMS? It stops raising alerts, and its conditions and targeting are removed with it. {Confirmations.CannotBeUndone}", "Delete rule", destructive: true))
        {
            return;
        }

        try
        {
            await _client.Rules.DeleteAsync(item.Id).ConfigureAwait(true);
            Rules.Remove(item);
            Filtered.Refresh();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not delete alert rule {RuleId}", item.Id);
            _windows.ShowError("Delete failed", ex.ToUserMessage());
        }
    }
}
