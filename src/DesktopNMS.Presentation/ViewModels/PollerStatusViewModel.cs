using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Server → Poller Status (#49): whether each of LibreNMS's pollers is being heard from and keeping up.</summary>
public sealed class PollerStatusViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger<PollerStatusViewModel> _logger;

    private PollerListItemViewModel? _selected;
    private bool _isReplacing;
    private int? _deviceCount;
    private int? _overdueCount;

    public PollerStatusViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings, ILogger<PollerStatusViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _logger = logger;
        Csv = new CsvExport("pollers", ["Status", "Poller", "Primary", "Groups", "Last contact", "Devices", "Pending", "Load", "Time taken", "Version"],
            () => Pollers.Select(p => CsvExport.Row(p.StatusText, p.Name, p.IsPrimary ? "Yes" : "No", p.GroupsText,
                p.LastContact?.ToString("yyyy-MM-dd HH:mm:ss"), p.Devices, p.Pending, p.LoadText, p.TimeTakenText, p.VersionText)));
        ShowOverdueCommand = new RelayCommand(() =>
        {
            if (Selected is { ShowOverdue: true } poller)
            {
                ShowOverdueRequested?.Invoke(this, poller);
            }
        });
    }

    /// <summary>The pollers that aren't reporting first, then by name.</summary>
    public BatchObservableCollection<PollerListItemViewModel> Pollers { get; } = new();

    public CsvExport Csv { get; }

    public RelayCommand ShowOverdueCommand { get; }

    /// <summary>The detail pane's link: Poller Performance, on that poller's overdue devices.</summary>
    public event EventHandler<PollerListItemViewModel>? ShowOverdueRequested;

    /// <summary>The poller in the detail pane. A refresh keeps it on the same one, by id.</summary>
    public PollerListItemViewModel? Selected
    {
        get => _selected;
        set
        {
            // Replacing the rows makes the table clear its selection; that isn't the user's doing.
            if (!_isReplacing && SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>"3 pollers · 1 not reporting · 4 of 23 devices overdue a poll".</summary>
    public string SummaryText
    {
        get
        {
            if (Pollers.Count == 0)
            {
                return "Whether LibreNMS's pollers are keeping up";
            }

            var parts = new List<string> { Pollers.Count == 1 ? "1 poller" : $"{Pollers.Count} pollers" };
            var silent = Pollers.Count(p => !p.IsReporting);
            parts.Add(silent == 0 ? "all reporting" : $"{silent} not reporting");
            if (_overdueCount is { } overdue && _deviceCount is { } devices)
            {
                parts.Add(overdue == 0 ? "no devices overdue a poll" : $"{overdue} of {devices} devices overdue a poll");
            }

            return string.Join(" · ", parts);
        }
    }

    protected override bool HasRows => Pollers.Count > 0;

    /// <summary>LibreNMS has only listed this for other apps since 26.4.</summary>
    protected override PageProblem NotFoundProblem => PageProblem.ServerTooOld;

    protected override async Task<Action> FetchAsync()
    {
        var pollersTask = _client.Pollers.ListAsync();
        var groupsTask = OptionalAsync(() => _client.PollerGroups.ListAsync(), "poller groups");

        // Reading the log is a permission of its own (#206): without it the
        // pollers still show, and only the overdue counts are missing.
        var logTask = OptionalAsync(() => _client.Pollers.ListDevicePollsAsync(), "the poller log");
        var overdueTask = OptionalAsync(() => _client.Pollers.ListDevicePollsAsync(overdueOnly: true), "overdue devices");

        var pollers = await pollersTask.ConfigureAwait(true);
        var groups = await groupsTask.ConfigureAwait(true);
        var log = await logTask.ConfigureAwait(true);
        var overdue = await overdueTask.ConfigureAwait(true);

        var names = (groups ?? []).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().GroupName);
        var utc = Settings.Current.ServerTimestampsAreUtc;
        var items = pollers
            .Select(p => new PollerListItemViewModel(p, names, overdue?.Count(d => p.GroupIds.Contains(d.PollerGroupId)), utc))
            .OrderBy(p => p.IsReporting)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return () => Show(items, log?.Count, overdue?.Count);
    }

    protected override void Clear()
    {
        Pollers.Clear();
        _selected = null;
        _deviceCount = _overdueCount = null;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
    }

    private void Show(List<PollerListItemViewModel> items, int? deviceCount, int? overdueCount)
    {
        _deviceCount = deviceCount;
        _overdueCount = overdueCount;

        // The first load opens the pane on the first row, the likeliest to need looking at.
        var isFirstLoad = Pollers.Count == 0;
        var selectedId = _selected?.Id;
        _isReplacing = true;
        try
        {
            using (Pollers.BeginBatch())
            {
                Pollers.Clear();
                foreach (var item in items)
                {
                    Pollers.Add(item);
                }
            }
        }
        finally
        {
            _isReplacing = false;
        }

        _selected = items.FirstOrDefault(p => p.Id == selectedId) ?? (isFirstLoad || selectedId is not null ? items.FirstOrDefault() : null);
        OnPropertyChanged(nameof(HasSelection));
    }

    protected override void CompleteLoadState()
    {
        LoadState.CompleteLoad(Pollers.Count, Pollers.Count);

        // Last, once the table is showing the new rows and can select one of them.
        OnPropertyChanged(nameof(Selected));
    }

    protected override void RaiseCounts() => OnPropertyChanged(nameof(SummaryText));

    private async Task<IReadOnlyList<T>?> OptionalAsync<T>(Func<Task<IReadOnlyList<T>>> load, string what)
    {
        try
        {
            return await load().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load {What} for Poller Status", what);
            return null;
        }
    }
}
