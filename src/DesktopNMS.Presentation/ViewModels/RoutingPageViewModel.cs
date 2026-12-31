using System.Collections.ObjectModel;
using System.Globalization;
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
/// What Routing's pages (#132) share: one kind of routing across the network
/// in a table, those that need attention first, and the chosen one's details
/// beside it. Core's <see cref="RoutingFleet"/> decides what needs attention,
/// so every app counts the same ones.
/// </summary>
public abstract class RoutingPageViewModel : RefreshingPageViewModel
{
    /// <summary>"192.0.2.9" before "192.0.2.10".</summary>
    protected static readonly StringComparer NaturalOrder =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly IDeviceCache _devices;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly RoutingPresence _presence;
    private readonly ILogger _logger;

    private string _searchText = string.Empty;
    private string? _partialProblem;
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);
    private bool _isGrouped;

    private protected RoutingPageViewModel(MainTab page, RoutingPageServices services, ILogger logger,
        params (string Label, string ToolTip, RoutingCondition[] Conditions)[] states)
        : base(services.Session, services.Settings, logger)
    {
        Page = page;
        Client = services.Client;
        _devices = services.Devices;
        _membership = services.Membership;
        _presence = services.Presence;
        _logger = logger;
        Scope = new DeviceScope(_membership, ApplyFilter);
        States = new RoutingStateFilter(ApplyFilter, states);
        RowsView = new FilteredView(Rows)
        {
            Filter = item => item is RoutingItemViewModel row && Matches(row),
        };
        Selection = new KeptSelection<RoutingItemViewModel>(RowsView, r => r.Id, OnSelectedChanged);

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if ((parameter as RoutingItemViewModel ?? Selected) is { } row)
            {
                services.Windows.ShowDeviceDetail(row.DeviceId);
            }
        });
        Csv = new CsvExport(Title.ToLowerInvariant(), CsvHeaders, () => RowsView.OfItems<RoutingItemViewModel>().Select(CsvRow));

        _membership.Changed += OnMembershipChanged;
    }

    protected ILibreNmsClient Client { get; }

    /// <summary>Which of the three it is: the table shows that page's columns.</summary>
    public MainTab Page { get; }

    public abstract string Title { get; }

    public abstract string SearchPlaceholder { get; }

    public abstract string LoadingText { get; }

    public abstract string SelectHint { get; }

    public abstract string NotAllowedTitle { get; }

    public abstract string FailedTitle { get; }

    public abstract string EmptyTitle { get; }

    public abstract string EmptyHint { get; }

    public abstract string NoMatchesTitle { get; }

    /// <summary>Heads the table for a screen reader.</summary>
    public string TableName => $"{Title} on every device";

    public BatchObservableCollection<RoutingItemViewModel> Rows { get; } = new();

    /// <summary>In the order the page loads them, worst first, until a column is sorted by.</summary>
    public FilteredView RowsView { get; }

    /// <summary>The rows shown, under what each belongs to (#876), those that need attention first. Kept up only while grouped.</summary>
    public ObservableCollection<RoutingGroupViewModel> Groups { get; } = [];

    /// <summary>The cards or their rows may be about to move, and have: a view builds a moved one afresh, which loses the keyboard focus.</summary>
    public event Action? GroupsChanging;

    /// <inheritdoc cref="GroupsChanging"/>
    public event Action? GroupsChanged;

    /// <summary>"Group by AS": the other choice beside Flat list.</summary>
    public abstract string GroupByLabel { get; }

    public string GroupByAccessibleName => $"{GroupByLabel} view";

    /// <summary>Cards instead of the table, until the app closes: as in Alerts, each page starts as a flat list.</summary>
    public bool IsGrouped
    {
        get => _isGrouped;
        set
        {
            if (SetProperty(ref _isGrouped, value))
            {
                OnPropertyChanged(nameof(IsFlat));
                RebuildGroups();
            }
        }
    }

    public bool IsFlat
    {
        get => !_isGrouped;
        set => IsGrouped = !value;
    }

    public DeviceScope Scope { get; }

    public RoutingStateFilter States { get; }

    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>Opens a row's device: the row it's given, or else the chosen one.</summary>
    public RelayCommand OpenDeviceCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public bool HasAnyFilterApplied => States.IsFiltering || Scope.IsActive || !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>The row whose details the side pane shows.</summary>
    public RoutingItemViewModel? Selected
    {
        get => Selection.Chosen;
        set => Selection.Chosen = value;
    }

    /// <summary>What the grid's selection binds to.</summary>
    public KeptSelection<RoutingItemViewModel> Selection { get; }

    public bool HasSelection => Selected is not null;

    /// <summary>What's missing from rows that otherwise loaded.</summary>
    public string? PartialProblem
    {
        get => _partialProblem;
        private set
        {
            if (SetProperty(ref _partialProblem, value))
            {
                OnPropertyChanged(nameof(HasPartialProblem));
            }
        }
    }

    public bool HasPartialProblem => _partialProblem is not null;

    /// <summary>"10 sessions on 4 devices · 2 down": the whole network, whatever the filters.</summary>
    public string SummaryText => Rows.Count == 0 ? EmptySummary
        : string.Join(" · ", new[] { $"{Count(Rows.Count, Noun, Nouns)} on {DeviceCount(Rows)}" }.Concat(SummaryParts(Rows)));

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => LoadState.IsLoading || Rows.Count == 0 ? string.Empty
        : RowsView.Count == Rows.Count ? $"{Rows.Count:N0} shown"
        : $"{RowsView.Count:N0} of {Rows.Count:N0} shown";

    protected override bool HasRows => Rows.Count > 0;

    protected override PageProblem NotFoundProblem => PageProblem.ServerTooOld;

    protected abstract string EmptySummary { get; }

    protected abstract string Noun { get; }

    protected abstract string Nouns { get; }

    protected abstract string[] CsvHeaders { get; }

    protected abstract IEnumerable<string?> CsvCells(RoutingItemViewModel row);

    /// <summary>How many of <paramref name="rows"/> need attention, such as "2 down".</summary>
    protected abstract IEnumerable<string> SummaryParts(IReadOnlyCollection<RoutingItemViewModel> rows);

    /// <summary>What a row goes under when grouped.</summary>
    protected abstract RoutingGroupKey GroupOf(RoutingItemViewModel row);

    /// <summary>What a row in a group says besides its state and device.</summary>
    protected abstract RoutingGroupedText GroupedText(RoutingItemViewModel row);

    /// <summary>"2 sessions on 1 device".</summary>
    protected virtual string GroupSummary(IReadOnlyCollection<RoutingItemViewModel> rows) => $"{Count(rows.Count, Noun, Nouns)} on {DeviceCount(rows)}";

    /// <summary>What a row with nothing wrong is: "established". Null when the page's rows have no state.</summary>
    protected abstract string? HealthyWord { get; }

    /// <summary>Reads the page's rows, worst first, and says what's missing from them. Throws what the API throws.</summary>
    protected abstract Task<(IReadOnlyList<RoutingItemViewModel> Rows, string? Problem)> ReadAsync(Func<int, Device?> device);

    /// <summary>Those that need attention first, then by device.</summary>
    protected static IReadOnlyList<RoutingItemViewModel> WorstFirst(IEnumerable<RoutingItemViewModel> rows) => rows
        .OrderBy(r => r.Condition)
        .ThenBy(r => r.DeviceName, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(r => r.Name, NaturalOrder)
        .ToList();

    protected static string AsNumber(long number) => "AS" + number.ToString(CultureInfo.InvariantCulture);

    protected static string Count(int count, string one, string many) => $"{count.ToString("N0", CultureInfo.CurrentCulture)} {(count == 1 ? one : many)}";

    protected static string DeviceCount(IEnumerable<RoutingItemViewModel> rows) => Count(rows.Select(r => r.DeviceId).Distinct().Count(), "device", "devices");

    protected static int CountOf(IEnumerable<RoutingItemViewModel> rows, params RoutingCondition[] conditions) => rows.Count(r => conditions.Contains(r.Condition));

    /// <summary>How the page names a device: as the rest of the app does, or by number if LibreNMS didn't list it.</summary>
    protected string NameOf(int deviceId, Device? device) =>
        device is null ? $"Device {deviceId.ToString(CultureInfo.InvariantCulture)}" : Settings.Current.DeviceNameStyle.Resolve(device, device.Hostname);

    /// <summary>The words for a state that is about the device or its setup, or null to give the state itself.</summary>
    protected static string? DeviceStateOf(RoutingCondition condition) => condition switch
    {
        RoutingCondition.DeviceDown => "Device down",
        RoutingCondition.ShutDown => "Shut down",
        RoutingCondition.NotMonitored => "Not monitored",
        _ => null,
    };

    /// <summary>Something the page can do without: null when it can't be read.</summary>
    protected async Task<IReadOnlyList<T>?> OptionalAsync<T>(Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return await read().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not read {What} for {Page}", typeof(T).Name, GetType().Name);
            return null;
        }
    }

    public override void Dispose()
    {
        _membership.Changed -= OnMembershipChanged;
        base.Dispose();
    }

    protected override async Task<Action> FetchAsync()
    {
        // Read afresh: the app's own copy can be minutes old, and wouldn't say a device has just gone down.
        var fleet = await Client.Devices.ListAsync().ConfigureAwait(true);
        var byId = fleet.DistinctBy(d => d.DeviceId).ToDictionary(d => d.DeviceId);
        var (rows, problem) = await ReadAsync(id => byId.GetValueOrDefault(id)).ConfigureAwait(true);
        return () =>
        {
            _devices.UpdateFrom(fleet);
            if (rows.Count > 0)
            {
                _presence.Found(Page);
            }

            PartialProblem = problem;
            Scope.Sync(fleet);
            Selection.Keep(() => Rows.ReplaceAll(rows), Rows);
        };
    }

    protected override void Clear()
    {
        Rows.Clear();
        PartialProblem = null;
        Selected = null;
        _expandedGroups.Clear();
        ClearFilters();
    }

    protected override void CompleteLoadState() => LoadState.CompleteLoad(Rows.Count, RowsView.Count);

    protected override void RaiseCounts()
    {
        RebuildGroups();

        // Counted within the group and location, so each chip says how many rows it would show.
        States.Count(Rows.Where(r => Scope.Includes(r.DeviceId, r.Location)).Select(r => r.Condition).ToList());
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(HasAnyFilterApplied));
    }

    private IReadOnlyList<string> CsvRow(RoutingItemViewModel row) => CsvExport.Row(CsvCells(row).ToArray<object?>());

    private void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
        States.ShowAll();
    }

    private void OnMembershipChanged(object? sender, EventArgs e)
    {
        Scope.Sync(_devices.All);
        ApplyFilter();
    }

    private void OnSelectedChanged()
    {
        MarkSelected();
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
    }

    private void RebuildGroups()
    {
        if (!_isGrouped)
        {
            Groups.Clear();
            return;
        }

        GroupsChanging?.Invoke();
        var known = Groups.ToDictionary(g => g.Id, StringComparer.Ordinal);
        var groups = RowsView.OfItems<RoutingItemViewModel>().Select(row => (Row: row, Key: GroupOf(row))).GroupBy(r => r.Key.Id, StringComparer.Ordinal).Select(g =>
        {
            var rows = g.Select(r => r.Row).ToList();
            var group = known.GetValueOrDefault(g.Key) ?? new RoutingGroupViewModel(g.Key, _expandedGroups.Contains(g.Key), OnGroupExpandedChanged);

            // Not every device names the AS, so the fullest title heads them all.
            group.Update(g.Select(r => r.Key.Title).MaxBy(t => t.Length)!, GroupSummary(rows), GroupState(rows), rows, GroupedText);
            return group;
        });
        Groups.SyncTo(groups.OrderBy(g => g.Condition).ThenBy(g => g.Title, NaturalOrder).ToList());
        MarkSelected();
        GroupsChanged?.Invoke();
    }

    /// <summary>"1 down", as the page's summary would say it, or that all is well with them.</summary>
    private string GroupState(IReadOnlyCollection<RoutingItemViewModel> rows)
    {
        if (HealthyWord is not { } healthy)
        {
            return string.Empty;
        }

        var worst = rows.Min(r => r.Condition);
        return worst == RoutingCondition.Healthy
            ? CountOf(rows, RoutingCondition.Healthy) is var up && up == rows.Count ? $"All {healthy}" : $"{up:N0} {healthy}"
            : DeviceStateOf(worst) ?? string.Join(" · ", SummaryParts(rows));
    }

    private void OnGroupExpandedChanged(RoutingGroupViewModel group)
    {
        if (group.IsExpanded)
        {
            _expandedGroups.Add(group.Id);
        }
        else
        {
            _expandedGroups.Remove(group.Id);
        }
    }

    private void MarkSelected()
    {
        foreach (var row in Groups.SelectMany(g => g.Rows))
        {
            row.IsSelected = row.Item.Id == Selected?.Id;
        }
    }

    private void ApplyFilter()
    {
        Selection.Keep(RowsView.Refresh, Rows);

        // Before the first load finishes the table is still loading, not empty.
        if (HasRows)
        {
            LoadState.UpdateVisibleCount(RowsView.Count);
        }

        RaiseCounts();
    }

    private bool Matches(RoutingItemViewModel row) =>
        States.Selected.Includes(row.Condition)
        && Scope.Includes(row.DeviceId, row.Location)
        && (string.IsNullOrWhiteSpace(_searchText) || row.Matches(_searchText.Trim()));
}

/// <summary>What every Routing page (#132) is built from.</summary>
public sealed record RoutingPageServices(ILibreNmsClient Client, ISessionService Session, ISettingsStore Settings, IDeviceCache Devices,
    IDeviceGroupMembershipService Membership, IWindowService Windows, RoutingPresence Presence);
