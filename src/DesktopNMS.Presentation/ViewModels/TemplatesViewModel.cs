using System;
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
/// View model behind the Templates tab (issue #23): list/create/edit alert
/// templates, one selected at a time with its preview and attached rules
/// beside the list (#683). No delete here - LibreNMS's API has no delete route for
/// templates (confirmed live), so the row context menu only ever offers Edit.
/// </summary>
public sealed class TemplatesViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly IWindowService _windows;
    private readonly ILogger<TemplatesViewModel> _logger;

    private bool _hasLoadedOnce;
    private bool _isBusy;
    private string? _errorMessage;
    private AlertTemplateItemViewModel? _selectedTemplate;

    /// <summary>LibreNMS's built-in template, matched by name the same way its own web UI does.</summary>
    private const string DefaultTemplateName = "Default Alert Template";

    public TemplatesViewModel(ILibreNmsClient client, ISessionService session, IWindowService windows, ILogger<TemplatesViewModel> logger)
    {
        _client = client;
        _session = session;
        _windows = windows;
        _logger = logger;

        Templates = new BatchObservableCollection<AlertTemplateItemViewModel>();
        Filtered = new FilteredListViewModel(Templates, (item, term) => term.Length == 0 || ((AlertTemplateItemViewModel)item).Matches(term));
        Filtered.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Filtered.VisibleCount))
            {
                LoadState.UpdateVisibleCount(Filtered.VisibleCount);

                // A search that hides the open template moves to the first match,
                // or shows none, so the detail pane never describes a hidden one (#683).
                var visible = Filtered.View.Cast<AlertTemplateItemViewModel>().ToList();
                if (SelectedTemplate is null || !visible.Contains(SelectedTemplate))
                {
                    SelectedTemplate = visible.FirstOrDefault();
                }
            }
        };

        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => _session.IsConnected && !IsBusy);
        AddTemplateCommand = new RelayCommand(AddTemplate);
        Csv = new CsvExport(
            "alert-templates",
            new[] { "Name", "Title", "Rules", "Rule names" },
            () => Filtered.View.Cast<AlertTemplateItemViewModel>().Select(t => CsvExport.Row(t.Name, t.Title, t.RuleCount, t.AttachedRuleNames)));
        ClearFiltersCommand = new RelayCommand(() => Filtered.SearchText = string.Empty);
    }

    public BatchObservableCollection<AlertTemplateItemViewModel> Templates { get; }

    /// <summary>The template whose preview and attached rules show beside the list (#683).</summary>
    public AlertTemplateItemViewModel? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (SetProperty(ref _selectedTemplate, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selectedTemplate is not null;

    /// <summary>The page header's summary: "4 templates".</summary>
    public string SummaryText => Templates.Count == 1 ? "1 template" : $"{Templates.Count} templates";

    /// <summary>Search box (issue #28's pattern applied here too) - see <see cref="FilteredListViewModel"/>'s own doc comment for why this is a separate class rather than an FilteredView property declared directly here.</summary>
    public FilteredListViewModel Filtered { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand AddTemplateCommand { get; }

    /// <summary>Copy / Save as CSV of the templates shown (#142).</summary>
    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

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

    public ListLoadState LoadState { get; } = new();

    public void OnShown()
    {
        if (_hasLoadedOnce)
        {
            return;
        }

        _hasLoadedOnce = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        LoadState.BeginLoad();

        try
        {
            // Rules are fetched alongside so each row can name the rules it's
            // attached to rather than just count them.
            var templatesTask = _client.AlertTemplates.ListAsync();
            var rulesTask = _client.Rules.ListAsync();
            await Task.WhenAll(templatesTask, rulesTask).ConfigureAwait(true);

            var rules = rulesTask.Result
                .GroupBy(r => r.Id)
                .ToDictionary(g => g.Key, g => new AttachedRuleItem(g.First().Name ?? $"Rule {g.Key}", g.First().Severity));

            // The default template's alert_rules comes back empty from the
            // API: LibreNMS doesn't store its mappings, it derives them as
            // "every rule not attached to some other template" (see its
            // print-alert-templates.php). Same derivation here.
            var mappedRuleIds = templatesTask.Result.SelectMany(t => t.AlertRules).ToHashSet();

            var selectedId = SelectedTemplate?.Id;
            using (Templates.BeginBatch())
            {
                Templates.Clear();
                foreach (var template in templatesTask.Result.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var attached = string.Equals(template.Name, DefaultTemplateName, StringComparison.Ordinal)
                        ? rules.Where(r => !mappedRuleIds.Contains(r.Key)).Select(r => r.Value)
                        // An id with no matching rule (deleted since) still shows,
                        // as "Rule 123", rather than silently vanishing from the count.
                        : template.AlertRules.Select(id => rules.GetValueOrDefault(id, new AttachedRuleItem($"Rule {id}", AlertSeverity.Unknown)));

                    // Most severe first, then by name, so what pages someone leads (#683).
                    var ordered = attached
                        .OrderBy(r => r.Severity switch { AlertSeverity.Critical => 0, AlertSeverity.Warning => 1, AlertSeverity.Ok => 2, _ => 3 })
                        .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    Templates.Add(new AlertTemplateItemViewModel(template, ordered, EditTemplate));
                }
            }

            // Keep the same template open across a reload, else open the first.
            SelectedTemplate = Templates.FirstOrDefault(t => t.Id == selectedId) ?? Templates.FirstOrDefault();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load alert templates");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsBusy = false;
            LoadState.CompleteLoad(Templates.Count, Filtered.VisibleCount);
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    private void AddTemplate()
    {
        if (_windows.ShowAddAlertTemplateDialog())
        {
            _ = LoadAsync();
        }
    }

    private void EditTemplate(AlertTemplateItemViewModel item)
    {
        if (_windows.ShowEditAlertTemplateDialog(item.Template))
        {
            _ = LoadAsync();
        }
    }
}
