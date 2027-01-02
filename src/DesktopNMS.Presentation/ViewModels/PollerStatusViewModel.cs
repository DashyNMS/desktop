using System.Collections.ObjectModel;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Server → Poller Status (#49): whether each of LibreNMS's pollers is being
/// heard from and keeping up, as one list or by the poller groups they serve (#882).
/// </summary>
public sealed class PollerStatusViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _devices;
    private readonly IWindowService _windows;
    private readonly PollerGroupMaintenance _maintenance;
    private readonly DeviceMonitor? _deviceMonitor;
    private readonly AlertMonitor? _alertMonitor;
    private readonly Action<bool> _saveGrouped;
    private readonly ILogger<PollerStatusViewModel> _logger;

    /// <summary>The card for pollers that don't say which groups they serve. LibreNMS's own ids start at 0.</summary>
    private const int NoGroupId = -1;

    private PollerListItemViewModel? _selected;
    private bool _isReplacing;
    private int? _deviceCount;
    private int? _overdueCount;
    private bool _isGrouped;
    private Action _showGroups = () => { };

    /// <param name="loadGrouped">Reads whether the page was left grouped; its own file unless a test says otherwise, as is <paramref name="saveGrouped"/>.</param>
    public PollerStatusViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings, IDeviceCache devices, IWindowService windows,
        PollerGroupMaintenance maintenance, ILogger<PollerStatusViewModel> logger, DeviceMonitor? deviceMonitor = null, AlertMonitor? alertMonitor = null,
        Func<bool>? loadGrouped = null, Action<bool>? saveGrouped = null)
        : base(session, settings, logger)
    {
        _client = client;
        _devices = devices;
        _windows = windows;
        _maintenance = maintenance;
        _deviceMonitor = deviceMonitor;
        _alertMonitor = alertMonitor;
        _saveGrouped = saveGrouped ?? (grouped => PollerGroupingPreference.Save(grouped));
        _isGrouped = (loadGrouped ?? (() => PollerGroupingPreference.Load()))();
        _maintenance.Changed += OnMaintenanceChanged;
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

    /// <summary>A card for each poller group, those with problems first (#882). Kept up only while grouped.</summary>
    public ObservableCollection<PollerGroupViewModel> Groups { get; } = [];

    /// <summary>The cards or their rows may be about to move, and have: a view builds a moved one afresh, which loses the keyboard focus.</summary>
    public event Action? GroupsChanging;

    /// <inheritdoc cref="GroupsChanging"/>
    public event Action? GroupsChanged;

    /// <summary>Cards instead of the table. Remembered, unlike Alerts' choice: how a cluster is laid out doesn't change from day to day.</summary>
    public bool IsGrouped
    {
        get => _isGrouped;
        set
        {
            if (SetProperty(ref _isGrouped, value))
            {
                OnPropertyChanged(nameof(IsFlat));
                _saveGrouped(value);
                _showGroups();
            }
        }
    }

    public bool IsFlat
    {
        get => !_isGrouped;
        set => IsGrouped = !value;
    }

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
                MarkSelected();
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

        // The log names devices by hostname alone; the device list gives them a name and a page to open.
        var devicesTask = _devices.EnsureCurrentAsync([]);

        var pollers = await pollersTask.ConfigureAwait(true);
        var groups = await groupsTask.ConfigureAwait(true);
        var log = await logTask.ConfigureAwait(true);
        var overdue = await overdueTask.ConfigureAwait(true);
        await devicesTask.ConfigureAwait(true);

        var names = (groups ?? []).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().GroupName);
        var utc = Settings.Current.ServerTimestampsAreUtc;
        var items = pollers
            .Select(p => new PollerListItemViewModel(p, names, overdue?.Count(d => p.GroupIds.Contains(d.PollerGroupId)), utc))
            .OrderBy(p => p.IsReporting)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var statuses = PollerGroupStatus.Evaluate(pollers, groups, utc);
        return () =>
        {
            Show(items, log?.Count, overdue?.Count);
            _showGroups = () => ShowGroups(items, statuses, names, overdue);
            _showGroups();
        };
    }

    /// <summary>
    /// Acknowledges alerts raised since in a group that's in maintenance, and
    /// returns them to active once it ends (#881). For after each alert poll,
    /// whether or not the page is open.
    /// </summary>
    public async Task CheckMaintenanceAsync()
    {
        if (await _maintenance.CheckAsync().ConfigureAwait(true))
        {
            _alertMonitor?.RequestRefresh();
        }
    }

    public override void Dispose()
    {
        _maintenance.Changed -= OnMaintenanceChanged;
        base.Dispose();
    }

    protected override void Clear()
    {
        Pollers.Clear();
        Groups.Clear();
        _showGroups = () => { };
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

    private void ShowGroups(List<PollerListItemViewModel> pollers, IReadOnlyList<PollerGroupStatus> statuses, IReadOnlyDictionary<int, string> names, IReadOnlyList<DevicePoll>? overdue)
    {
        if (!_isGrouped)
        {
            Groups.Clear();
            return;
        }

        GroupsChanging?.Invoke();
        var utc = Settings.Current.ServerTimestampsAreUtc;
        var known = _devices.All
            .Where(d => !string.IsNullOrEmpty(d.Hostname))
            .GroupBy(d => d.Hostname!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var late = overdue?
            .Select(d => new DevicePollItemViewModel(d, known.GetValueOrDefault(d.Hostname), Settings.Current.DeviceNameStyle, isOverdue: true, utc, id => _windows.ShowDeviceDetail(id)))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToLookup(d => d.PollerGroupId);

        var cards = Groups.ToDictionary(g => g.Id);
        PollerGroupViewModel Card(int id, string title, IReadOnlyList<PollerListItemViewModel> rows, IReadOnlyList<DevicePollItemViewModel>? devices, bool isOff)
        {
            var card = cards.GetValueOrDefault(id) ?? new PollerGroupViewModel(id, _maintenance, StartMaintenance, RefreshMonitors);
            card.Update(title, rows, devices, isOff);
            return card;
        }

        // General is always there, so it's left out when nothing is in it.
        var groups = statuses
            .Where(s => s.GroupId != PollerGroupStatus.GeneralGroupId || s.Pollers.Count > 0 || late?.Contains(s.GroupId) == true || _maintenance.Find(s.GroupId) is not null)
            .Select(s => Card(s.GroupId, PollerListItemViewModel.GroupName(s.GroupId, names),
                pollers.Where(p => p.GroupIds.Contains(s.GroupId)).ToList(), late?[s.GroupId].ToList(), s.IsOff))
            .ToList();

        // A plain poller and a queue worker don't say what they serve, but mustn't go missing.
        var others = pollers.Where(p => p.GroupIds.Count == 0).ToList();
        if (others.Count > 0)
        {
            groups.Add(Card(NoGroupId, "Poller group not reported", others, null, isOff: false));
        }

        Groups.SyncTo(groups.OrderBy(g => g.State).ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList());
        MarkSelected();
        GroupsChanged?.Invoke();
    }

    /// <summary>Asks first, in the dialog every other maintenance uses (#881). Nothing ever starts this by itself.</summary>
    private void StartMaintenance(PollerGroupViewModel group)
    {
        if (_windows.ShowScheduleMaintenanceDialog(new MaintenanceScope(MaintenanceScopeKind.PollerGroup, group.Id, group.Title)) is not null)
        {
            group.IsExpanded = true;
            RefreshMonitors();
        }
    }

    private void RefreshMonitors()
    {
        _deviceMonitor?.RequestMaintenanceRefresh();
        _alertMonitor?.RequestRefresh();
    }

    private void OnMaintenanceChanged(object? sender, EventArgs e) => UiThread.Dispatcher.Post(() =>
    {
        foreach (var group in Groups)
        {
            group.UpdateMaintenance();
        }
    });

    private void MarkSelected()
    {
        foreach (var row in Groups.SelectMany(g => g.Rows))
        {
            row.IsSelected = row.Item.Id == _selected?.Id;
        }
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
