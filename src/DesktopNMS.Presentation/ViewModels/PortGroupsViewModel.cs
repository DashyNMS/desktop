using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Ports → Port groups (#837): the groups of ports LibreNMS keeps, such as
/// every uplink, with what each one carries between them. The chosen group's
/// combined traffic and its ports show underneath, where ports are taken out;
/// adding them is on the group's row.
/// </summary>
public sealed class PortGroupsViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly IDeviceCache _devices;
    private readonly IWindowService _windows;
    private readonly ILogger _logger;

    /// <summary>Every port LibreNMS has, for adding to a group: this page reads them all anyway, for what the groups carry.</summary>
    private IReadOnlyList<FleetPortItemViewModel> _allPorts = [];

    private string _searchText = string.Empty;
    private string? _created;
    private bool _isChanging;

    public PortGroupsViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings, IDeviceCache devices, IWindowService windows, ILogger<PortGroupsViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _session = session;
        _devices = devices;
        _windows = windows;
        _logger = logger;

        GroupsView = new FilteredView(Groups)
        {
            Filter = item => item is PortGroupItemViewModel group && group.Matches(_searchText.Trim()),
            Sort = FilteredView.By<PortGroupItemViewModel, string>(g => g.Name, comparer: StringComparer.CurrentCultureIgnoreCase),
        };
        PortsView = new FilteredView(Ports)
        {
            Sort = FilteredView.ThenBy(
                FilteredView.By<FleetPortItemViewModel, int>(p => p.StatusOrder),
                FilteredView.By<FleetPortItemViewModel, double>(p => p.BusiestBps ?? -1, descending: true),
                FilteredView.By<FleetPortItemViewModel, string>(p => p.DeviceName, comparer: StringComparer.CurrentCultureIgnoreCase),
                FilteredView.By<FleetPortItemViewModel, string>(p => p.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };
        Selection = new KeptSelection<PortGroupItemViewModel>(GroupsView, g => g.Id, OnSelectedChanged);
        Traffic = new PortGroupTrafficViewModel(client, logger);

        ClearFiltersCommand = new RelayCommand(() => SearchText = string.Empty);
        NewGroupCommand = new RelayCommand(CreateGroup);
        SelectCommand = new RelayCommand(parameter => Selected = parameter as PortGroupItemViewModel ?? Selected);
        AddPortsCommand = new RelayCommand(parameter =>
        {
            if (parameter is PortGroupItemViewModel group)
            {
                AddPorts(group);
            }
        });
        RemovePortCommand = new AsyncRelayCommand(parameter => parameter is FleetPortItemViewModel port ? RemoveAsync(port) : Task.CompletedTask, _ => !_isChanging);
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is FleetPortItemViewModel port)
            {
                _windows.ShowDeviceDetail(port.DeviceId);
            }
        });
        OpenPortCommand = new RelayCommand(parameter =>
        {
            if (parameter is FleetPortItemViewModel port)
            {
                _windows.ShowDevicePort(port.DeviceId, port.PortId);
            }
        });
        OpenInLibreNmsCommand = new RelayCommand(() =>
        {
            if (_session.Connection?.WebRoot is { } root)
            {
                _windows.OpenUrl(new Uri(root, "port-groups"));
            }
        });
    }

    public BatchObservableCollection<PortGroupItemViewModel> Groups { get; } = new();

    public FilteredView GroupsView { get; }

    /// <summary>The chosen group's ports.</summary>
    public BatchObservableCollection<FleetPortItemViewModel> Ports { get; } = new();

    /// <summary>In All ports' order: those with errors first, then down ones, then the busiest.</summary>
    public FilteredView PortsView { get; }

    /// <summary>What the grid's selection binds to.</summary>
    public KeptSelection<PortGroupItemViewModel> Selection { get; }

    /// <summary>The chosen group's traffic over time.</summary>
    public PortGroupTrafficViewModel Traffic { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand NewGroupCommand { get; }

    /// <summary>A group's name: chooses it, as choosing its row does.</summary>
    public RelayCommand SelectCommand { get; }

    public RelayCommand AddPortsCommand { get; }

    public AsyncRelayCommand RemovePortCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenPortCommand { get; }

    /// <summary>LibreNMS's own page, as its API can't rename or delete a port group.</summary>
    public RelayCommand OpenInLibreNmsCommand { get; }

    /// <summary>The group whose ports show. A search that hides its row leaves them up until another is chosen.</summary>
    public PortGroupItemViewModel? Selected
    {
        get => Selection.Chosen;
        set => Selection.Chosen = value;
    }

    public bool HasSelection => Selected is not null;

    /// <summary>In place of the chosen group's graph and ports when there are none to show, saying why.</summary>
    public string? NoPortsText => Selected is not { } group ? null
        : !group.IsKnown ? "LibreNMS didn't say which ports are in this group"
        : group.Ports.Count == 0 ? "No ports you can see are in this group"
        : null;

    public bool HasPorts => Selected is { Ports.Count: > 0 };

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                Selection.Keep(GroupsView.Refresh, Groups);

                // Before the first load finishes the table is still loading, not empty.
                if (HasRows)
                {
                    LoadState.UpdateVisibleCount(GroupsView.Count);
                }

                RaiseCounts();
            }
        }
    }

    /// <summary>"5 groups · 23 ports · 2 down". A port in two groups counts once, and there's no count while a group's ports are unknown.</summary>
    public string SummaryText
    {
        get
        {
            if (Groups.Count == 0)
            {
                return "Ports you group together, such as every uplink";
            }

            var groups = Groups.Count == 1 ? "1 group" : $"{Groups.Count:N0} groups";
            if (Groups.Count(g => !g.IsKnown) is > 0 and var unknown)
            {
                return $"{groups} · ports unknown for {(unknown == Groups.Count ? "all" : unknown.ToString("N0"))}";
            }

            var ports = Groups.SelectMany(g => g.Ports).DistinctBy(p => p.PortId).ToList();
            return $"{groups} · {PortStateFilter.Ports(ports.Count)} · {ports.Count(p => p.Condition == PortCondition.Down):N0} down";
        }
    }

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => LoadState.IsLoading || Groups.Count == 0 ? string.Empty
        : GroupsView.Count == Groups.Count ? $"{Groups.Count:N0} shown"
        : $"{GroupsView.Count:N0} of {Groups.Count:N0} shown";

    protected override bool HasRows => Groups.Count > 0;

    protected override async Task<Action> FetchAsync()
    {
        var groups = await _client.PortGroups.ListAsync().ConfigureAwait(true);

        // One request for every port, rather than each group's in full: a port can be in several,
        // and adding to a group lists them all.
        var members = _client.PortGroups.GetPortIdsByGroupAsync(groups);
        var ports = _client.Ports.ListAllStatusAsync();
        var devices = _client.Devices.ListAsync();
        await Task.WhenAll(members, ports, devices).ConfigureAwait(true);

        var known = devices.Result.ToDictionary(d => d.DeviceId);
        var style = Settings.Current.DeviceNameStyle;
        var rows = ports.Result.Where(p => !p.Deleted)
            .Select(p => new FleetPortItemViewModel(p, known.GetValueOrDefault(p.DeviceId), style, []))
            .ToList();
        var byId = rows.ToDictionary(p => p.PortId);
        var items = groups.Select(g => new PortGroupItemViewModel(g, members.Result.TryGetValue(g.Id, out var ids)
            ? ids.Distinct().Select(byId.GetValueOrDefault).OfType<FleetPortItemViewModel>().ToList()
            : null)).ToList();

        return () =>
        {
            _devices.UpdateFrom(devices.Result);
            _allPorts = rows;
            Selection.Keep(() => Groups.ReplaceAll(items), Groups);

            // A refresh already under way when it was created won't have it yet.
            if (Groups.FirstOrDefault(g => g.Name == _created) is { } created)
            {
                _created = null;
                Selected = created;
            }
        };
    }

    protected override void Clear()
    {
        _allPorts = [];
        _created = null;
        Groups.Clear();
        Selected = null;
        SearchText = string.Empty;
    }

    protected override void CompleteLoadState() => LoadState.CompleteLoad(Groups.Count, GroupsView.Count);

    protected override void RaiseCounts()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusBarText));
    }

    private void OnSelectedChanged()
    {
        Ports.ReplaceAll(Selected?.Ports ?? []);
        Traffic.Show(Selected);
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasPorts));
        OnPropertyChanged(nameof(NoPortsText));
    }

    private void CreateGroup()
    {
        if (_windows.ShowNewPortGroupDialog() is { } name)
        {
            // Opened as soon as it's listed, and not hidden by a search it doesn't match.
            _created = name;
            SearchText = string.Empty;
            LoadAgain();
        }
    }

    private void AddPorts(PortGroupItemViewModel group)
    {
        var members = group.Ports.Select(p => p.PortId).ToHashSet();
        if (_windows.ShowAddPortsToGroupDialog(group.Group, _allPorts.Where(p => !members.Contains(p.PortId)).ToList()))
        {
            // A refresh while the dialog was open replaced the rows.
            Selected = Groups.FirstOrDefault(g => g.Id == group.Id);
            LoadAgain();
        }
    }

    private async Task RemoveAsync(FleetPortItemViewModel port)
    {
        if (Selected is not { } group
            || !_windows.Confirm("Remove port", $"Take {port.Name} on {port.DeviceName} out of \"{group.Name}\"? The port itself doesn't change, and you can add it again.", "Remove"))
        {
            return;
        }

        SetChanging(true);
        try
        {
            await _client.PortGroups.RemovePortsAsync(group.Id, [port.PortId]).ConfigureAwait(true);
            LoadAgain();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not remove port {PortId} from port group {GroupId}", port.PortId, group.Id);
            _windows.ShowError("Couldn't remove the port", ex.ToUserMessage());
        }
        finally
        {
            SetChanging(false);
        }
    }

    private void SetChanging(bool value)
    {
        _isChanging = value;
        RemovePortCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Reads everything again after a change. A refresh already under way may have missed it, so another follows that one.</summary>
    private void LoadAgain()
    {
        Invalidate();
        if (RefreshCommand.CanExecute(null))
        {
            RefreshCommand.Execute(null);
        }
    }
}

/// <summary>One port group, and what its ports carry between them, as of the last refresh.</summary>
public sealed class PortGroupItemViewModel
{
    /// <param name="ports">The ports in it, or null when LibreNMS wouldn't say.</param>
    public PortGroupItemViewModel(PortGroup group, IReadOnlyList<FleetPortItemViewModel>? ports)
    {
        Group = group;
        IsKnown = ports is not null;
        Ports = ports ?? [];
    }

    public PortGroup Group { get; }

    public int Id => Group.Id;

    public string Name => Group.Name;

    public string Description => Group.Description?.Trim() ?? string.Empty;

    public IReadOnlyList<FleetPortItemViewModel> Ports { get; }

    /// <summary>Whether LibreNMS said which ports are in it. An unknown group is never shown as an empty one.</summary>
    public bool IsKnown { get; }

    /// <summary>For sorting; an unknown count goes below none.</summary>
    public int PortCount => IsKnown ? Ports.Count : -1;

    public string PortCountText => IsKnown ? Ports.Count.ToString("N0") : FleetPortItemViewModel.None;

    public string? PortCountToolTip => IsKnown ? null : "LibreNMS didn't say which ports are in this group";

    public int DownCount => IsKnown ? Ports.Count(p => p.Condition == PortCondition.Down) : -1;

    public bool HasDown => DownCount > 0;

    /// <summary>"2 down" in the tag, or a plain 0.</summary>
    public string DownText => !IsKnown ? FleetPortItemViewModel.None : HasDown ? $"{DownCount:N0} down" : "0";

    public double? InBps => Sum(p => p.InBps);

    public double? OutBps => Sum(p => p.OutBps);

    public double? ErrorsPerSecond => Sum(p => p.ErrorsPerSecond);

    public string InText => FleetPortItemViewModel.Rate(InBps);

    public string OutText => FleetPortItemViewModel.Rate(OutBps);

    public string ErrorsText => FleetPortItemViewModel.PerSecond(ErrorsPerSecond);

    /// <summary>Which ports the totals leave out, so a total is never taken for more than it is.</summary>
    public string? InToolTip => AddedUp(p => p.InBps is not null);

    public string? OutToolTip => AddedUp(p => p.OutBps is not null);

    /// <summary>For the two together: said once, unless they leave out different ports.</summary>
    public string? TrafficToolTip => InToolTip == OutToolTip ? InToolTip : $"In: {InToolTip}\nOut: {OutToolTip}";

    public string? ErrorsToolTip => AddedUp(p => p.ErrorsPerSecond is not null);

    /// <summary>"8 ports on 5 devices · 1 down", beside the name over its ports.</summary>
    public string PortsText => !IsKnown || Ports.Count == 0 ? string.Empty
        : $"{PortStateFilter.Ports(Ports.Count)} on {DependencyText.Devices(Ports.Select(p => p.DeviceId).Distinct().Count())}" + (HasDown ? $" · {DownCount:N0} down" : string.Empty);

    public string OpenName => $"Show the ports in {Name}";

    public string AddPortsName => $"Add ports to {Name}";

    public bool Matches(string search) =>
        search.Length == 0
        || Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(search, StringComparison.OrdinalIgnoreCase);

    private string? AddedUp(Func<FleetPortItemViewModel, bool> hasReading)
    {
        var read = Ports.Count(hasReading);
        return Ports.Count == 0 ? null
            : read == Ports.Count ? $"Added up across {PortStateFilter.Ports(read)}"
            : $"Added up across {read:N0} of {PortStateFilter.Ports(Ports.Count)}. The rest are down or have no readings.";
    }

    /// <summary>Null rather than zero when no port has a reading.</summary>
    private double? Sum(Func<FleetPortItemViewModel, double?> reading)
    {
        var known = Ports.Select(reading).OfType<double>().ToList();
        return known.Count == 0 ? null : known.Sum();
    }
}
