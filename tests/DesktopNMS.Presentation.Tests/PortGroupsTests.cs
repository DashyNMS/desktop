using System.Net;
using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Ports → Port groups (#837).</summary>
public sealed class PortGroupsTests
{
    private readonly List<string> _sent = [];
    private readonly List<string> _opened = [];
    private readonly List<GraphImageRequest> _graphs = [];
    private readonly Dictionary<int, int[]> _members = new() { [1] = [1, 2, 3], [2] = [3, 4], [3] = [], [4] = [99] };
    private List<PortGroup> _groups =
    [
        new() { Id = 1, Name = "Uplinks", Description = "Every way out" },
        new() { Id = 2, Name = "edge" },
        new() { Id = 3, Name = "Empty" },
    ];

    private LibreNmsApiException? _error;
    private LibreNmsApiException? _changeError;
    private LibreNmsApiException? _graphError;
    private Task<IReadOnlyList<PortGroup>>? _listing;
    private TaskCompletionSource<GraphImage>? _graph;
    private bool _confirm = true;
    private string? _newName;
    private Func<IReadOnlyList<FleetPortItemViewModel>, bool>? _add;
    private LibreNmsConnection _connection = new(new Uri("https://librenms.example.net/nms/"), "token");
    private EventHandler? _stateChanged;

    [Fact]
    public void Groups_add_up_what_their_ports_carry()
    {
        var vm = Page();
        vm.OnShown();

        // By name, whatever its case.
        Assert.Equal(["edge", "Empty", "Uplinks"], Shown(vm));
        var uplinks = Group(vm, "Uplinks");
        Assert.Equal(("3", "1 down", "300 Mbps", "30 Mbps", "2/s"), (uplinks.PortCountText, uplinks.DownText, uplinks.InText, uplinks.OutText, uplinks.ErrorsText));
        Assert.Equal("Added up across 2 of 3 ports. The rest are down or have no readings.", uplinks.TrafficToolTip);
        Assert.StartsWith("Added up across ", uplinks.ErrorsToolTip, StringComparison.Ordinal);
        Assert.Equal("3 ports on 2 devices · 1 down", uplinks.PortsText);

        // None isn't zero traffic.
        var empty = Group(vm, "Empty");
        Assert.Equal(("0", "0", "–", "–", "–"), (empty.PortCountText, empty.DownText, empty.InText, empty.OutText, empty.ErrorsText));

        // Port 3 is in two groups, and counts once. Port 4's device is down, so it is too.
        Assert.Equal("3 groups · 4 ports · 2 down", vm.SummaryText);
        Assert.Equal("3 shown", vm.StatusBarText);
    }

    [Fact]
    public void Each_direction_says_which_ports_its_own_total_leaves_out()
    {
        var oneWay = new Port { PortId = 9, DeviceId = 1, IfName = "Gi9", IfOperStatus = "up", IfAdminStatus = "up", IfOutOctetsRate = 1e6 };
        var group = new PortGroupItemViewModel(new PortGroup { Id = 1, Name = "Uplinks" },
            [.. new[] { Ports[0], oneWay }.Select(p => new FleetPortItemViewModel(p, Devices[0], DeviceNameStyle.Hostname, []))]);

        Assert.Equal("Added up across 1 of 2 ports. The rest are down or have no readings.", group.InToolTip);
        Assert.Equal("Added up across 2 ports", group.OutToolTip);
        Assert.Equal($"In: {group.InToolTip}\nOut: {group.OutToolTip}", group.TrafficToolTip);
    }

    [Fact]
    public void A_group_LibreNMS_wont_open_is_unknown_rather_than_empty()
    {
        _members.Remove(2);
        var vm = Page();
        vm.OnShown();

        var unknown = Group(vm, "edge");
        Assert.Equal(("–", "–", "–"), (unknown.PortCountText, unknown.DownText, unknown.InText));
        vm.Selected = unknown;
        Assert.False(vm.HasPorts);
        Assert.Equal("LibreNMS didn't say which ports are in this group", vm.NoPortsText);
        Assert.Empty(_graphs);

        // Nor does the header count what it doesn't know as none.
        Assert.Equal("3 groups · ports unknown for 1", vm.SummaryText);

        vm.Selected = Group(vm, "Empty");
        Assert.Equal("No ports you can see are in this group", vm.NoPortsText);
    }

    [Fact]
    public void Choosing_a_group_shows_its_ports_and_combined_traffic_and_a_refresh_keeps_it()
    {
        var vm = Page();
        vm.OnShown();
        Assert.False(vm.HasSelection);

        vm.SelectCommand.Execute(Group(vm, "Uplinks"));

        Assert.True(vm.HasPorts);
        // Errors first, then down ones, then the busiest, as in All ports.
        Assert.Equal(["sw-b Gi1", "sw-a Gi2", "sw-a Gi1"], vm.PortsView.OfItems<FleetPortItemViewModel>().Select(p => $"{p.DeviceName} {p.Name}"));
        Assert.Equal("1,2,3", Assert.Single(_graphs).Target.PortIds);
        Assert.NotNull(vm.Traffic.Svg);
        Assert.Equal("In 300 Mbps · out 30 Mbps now", vm.Traffic.TotalsText);
        Assert.Equal("Combined traffic of Uplinks. In 300 Mbps · out 30 Mbps now", vm.Traffic.AccessibleName);

        vm.RefreshCommand.Execute(null);
        Assert.Same(Group(vm, "Uplinks"), vm.Selected);

        // A search that hides its row leaves it open.
        vm.SearchText = "edge";
        Assert.Equal("1 of 3 shown", vm.StatusBarText);
        Assert.True(vm.HasPorts);

        // Gone from LibreNMS, it closes.
        _groups.RemoveAll(g => g.Id == 1);
        vm.RefreshCommand.Execute(null);
        Assert.False(vm.HasSelection);
        Assert.Empty(vm.Ports);
    }

    [Fact]
    public void A_slower_graph_never_replaces_the_one_for_the_group_chosen_since()
    {
        var vm = Page();
        vm.OnShown();
        var slow = _graph = new TaskCompletionSource<GraphImage>();
        vm.Selected = Group(vm, "Uplinks");
        Assert.True(vm.Traffic.IsLoading);

        _graph = null;
        vm.Selected = Group(vm, "edge");
        var shown = vm.Traffic.Svg;
        slow.SetException(new LibreNmsApiException("late", HttpStatusCode.InternalServerError));

        Assert.Equal(shown, vm.Traffic.Svg);
        Assert.False(vm.Traffic.HasError);
        Assert.False(vm.Traffic.IsLoading);
    }

    [Fact]
    public void A_graph_LibreNMS_wont_draw_says_why_and_leaves_the_ports()
    {
        _graphError = new LibreNmsApiException("No Authorization", HttpStatusCode.Forbidden, "No Authorization");
        var vm = Page();
        vm.OnShown();
        vm.Selected = Group(vm, "Uplinks");

        Assert.True(vm.Traffic.HasError);
        Assert.False(vm.Traffic.IsLoading);
        Assert.Equal(3, vm.Ports.Count);
    }

    [Fact]
    public void Search_matches_names_and_descriptions()
    {
        var vm = Page();
        vm.OnShown();
        vm.SearchText = "WAY OUT";
        Assert.Equal(["Uplinks"], Shown(vm));
        vm.SearchText = "nothing like it";
        Assert.True(vm.LoadState.IsNoMatches);
        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, vm.GroupsView.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public void A_refused_or_failed_load_says_so_and_keeps_the_last_rows(HttpStatusCode code, bool refused)
    {
        _error = new LibreNmsApiException("no", code);
        var vm = Page();
        vm.OnShown();
        Assert.Equal((refused, !refused, false), (vm.ShowNotAllowed, vm.ShowFailed, vm.ShowEmpty));

        _error = null;
        vm.RefreshCommand.Execute(null);
        Assert.Equal((false, false, 3), (vm.ShowNotAllowed, vm.ShowFailed, vm.Groups.Count));

        _error = new LibreNmsApiException("no", code);
        vm.RefreshCommand.Execute(null);
        Assert.True(vm.ShowStaleBanner);
        Assert.Equal(3, vm.Groups.Count);
    }

    [Fact]
    public void It_is_loading_until_LibreNMS_answers_then_empty_if_there_are_none()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<PortGroup>>();
        _listing = pending.Task;
        var vm = Page();
        vm.OnShown();
        Assert.True(vm.LoadState.IsLoading);
        Assert.Equal(string.Empty, vm.StatusBarText);

        pending.SetResult([]);
        Assert.False(vm.LoadState.IsLoading);
        Assert.True(vm.ShowEmpty);
        Assert.Equal("Ports you group together, such as every uplink", vm.SummaryText);
    }

    [Fact]
    public void Another_servers_groups_never_linger()
    {
        var vm = Page();
        vm.OnShown();
        vm.Selected = Group(vm, "Uplinks");
        vm.SearchText = "up";

        _connection = new LibreNmsConnection(new Uri("https://other.example.net/"), "token");
        _stateChanged!(null, EventArgs.Empty);

        Assert.Empty(vm.Groups);
        Assert.Empty(vm.Ports);
        Assert.False(vm.HasSelection);
        Assert.Equal(string.Empty, vm.SearchText);
    }

    [Fact]
    public void A_new_group_opens_once_it_is_listed()
    {
        var vm = Page();
        vm.OnShown();
        vm.SearchText = "edge";
        _newName = "Storage";
        _groups = [.. _groups, new PortGroup { Id = 9, Name = "Storage" }];
        _members[9] = [];

        vm.NewGroupCommand.Execute(null);

        Assert.Equal("Storage", vm.Selected?.Name);
        Assert.Equal(string.Empty, vm.SearchText);

        // Cancelled, nothing is read again.
        _newName = null;
        var before = vm.Selected;
        vm.NewGroupCommand.Execute(null);
        Assert.Same(before, vm.Selected);
    }

    [Fact]
    public void Adding_offers_only_the_ports_not_in_the_group_and_then_shows_them()
    {
        var vm = Page();
        vm.OnShown();
        IReadOnlyList<FleetPortItemViewModel>? offered = null;
        _add = ports =>
        {
            // The rows are replaced under the open dialog.
            vm.RefreshCommand.Execute(null);
            offered = ports;
            _members[2] = [3, 4, 1];
            return true;
        };

        vm.AddPortsCommand.Execute(Group(vm, "edge"));

        Assert.Equal([1, 2], offered!.Select(p => p.PortId).Order());
        Assert.Same(Group(vm, "edge"), vm.Selected);
        Assert.Equal(3, vm.Ports.Count);
    }

    [Fact]
    public void Removing_a_port_asks_first_then_takes_only_it_out()
    {
        var vm = Page();
        vm.OnShown();
        vm.Selected = Group(vm, "Uplinks");
        var port = vm.Ports.Single(p => p.PortId == 2);

        _confirm = false;
        vm.RemovePortCommand.Execute(port);
        Assert.Empty(_sent);

        _confirm = true;
        vm.RemovePortCommand.Execute(port);
        Assert.Equal(["remove 1: 2"], _sent);
        Assert.Equal([1, 3], vm.Ports.Select(p => p.PortId).Order());
        Assert.True(vm.RemovePortCommand.CanExecute(port));
    }

    [Fact]
    public void A_refused_removal_says_why_and_keeps_the_port()
    {
        _changeError = new LibreNmsApiException("This action is unauthorized.", HttpStatusCode.Forbidden);
        var vm = Page();
        vm.OnShown();
        vm.Selected = Group(vm, "Uplinks");

        vm.RemovePortCommand.Execute(vm.Ports[0]);

        Assert.Contains(_opened, o => o.StartsWith("ShowError Couldn't remove the port", StringComparison.Ordinal));
        Assert.Equal(3, vm.Ports.Count);
        Assert.True(vm.RemovePortCommand.CanExecute(null));
    }

    [Fact]
    public void Renaming_and_deleting_open_LibreNMS_wherever_it_is_installed()
    {
        var vm = Page();
        vm.OpenInLibreNmsCommand.Execute(null);
        Assert.Equal(["OpenUrl https://librenms.example.net/nms/port-groups"], _opened);
    }

    [Fact]
    public void A_new_group_needs_a_name_and_says_why_it_was_turned_down()
    {
        var vm = new NewPortGroupViewModel(Client(), NullLogger<NewPortGroupViewModel>.Instance);
        var (created, invalid) = ((string?)null, 0);
        vm.Created += (_, name) => created = name;
        vm.Invalid += (_, _) => invalid++;

        vm.Name = "  ";
        vm.SaveCommand.Execute(null);
        Assert.Equal(1, invalid);
        Assert.Equal(["Enter a name."], vm.Errors.Get(nameof(vm.Name)).Cast<string>());
        Assert.Empty(_sent);

        vm.Name = " Storage ";
        _changeError = new LibreNmsApiException("The name has already been taken.", HttpStatusCode.UnprocessableEntity, "The name has already been taken.");
        vm.SaveCommand.Execute(null);
        Assert.Contains("already been taken", vm.ErrorMessage);
        Assert.Null(created);
        Assert.True(vm.HasUnsavedChanges);

        _changeError = null;
        vm.SaveCommand.Execute(null);
        Assert.Equal("Storage", created);
        Assert.Equal("create Storage ()", _sent[^1]);
    }

    [Fact]
    public void Ports_are_found_by_any_words_and_stay_ticked_while_hidden()
    {
        var page = Page();
        page.OnShown();
        IReadOnlyList<FleetPortItemViewModel> all = [];
        _add = ports =>
        {
            all = ports;
            return false;
        };
        page.AddPortsCommand.Execute(Group(page, "Empty"));
        var vm = new AddPortsToGroupViewModel(Client(), NullLogger<AddPortsToGroupViewModel>.Instance);
        vm.Initialize(_groups[2], all);
        bool? saved = null;
        vm.RequestClose += (_, s) => saved = s;

        Assert.Equal(["sw-a · Gi1", "sw-a · Gi2", "sw-b · Gi1", "sw-down · Gi1"], vm.OptionsView.OfItems<PortOptionViewModel>().Select(o => o.Title));
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.SearchText = "core sw-a";
        var found = Assert.Single(vm.OptionsView.OfItems<PortOptionViewModel>());
        Assert.Equal("Gi1 on sw-a, to the core · Up", found.AccessibleName);
        found.IsChecked = true;
        vm.SearchText = "sw-b";
        vm.OptionsView.OfItems<PortOptionViewModel>().Single().IsChecked = true;
        Assert.Equal(("sw-a · Gi1, sw-b · Gi1", "Add 2 ports"), (vm.ChosenText, vm.SaveText));

        _changeError = new LibreNmsApiException("no", HttpStatusCode.Forbidden);
        vm.SaveCommand.Execute(null);
        Assert.True(vm.HasError);
        Assert.Null(saved);

        _changeError = null;
        vm.SaveCommand.Execute(null);
        Assert.True(saved);
        Assert.Equal("add 3: 1,3", _sent[^1]);

        vm.SearchText = "zzz";
        Assert.True(vm.ShowNoMatches);
    }

    private static IEnumerable<string> Shown(PortGroupsViewModel vm) => vm.GroupsView.OfItems<PortGroupItemViewModel>().Select(g => g.Name);

    private static PortGroupItemViewModel Group(PortGroupsViewModel vm, string name) => vm.Groups.Single(g => g.Name == name);

    private static readonly Device[] Devices =
    [
        new() { DeviceId = 1, Hostname = "sw-a", Status = true },
        new() { DeviceId = 2, Hostname = "sw-b", Status = true },
        new() { DeviceId = 3, Hostname = "sw-down", Status = false },
    ];

    private static readonly Port[] Ports =
    [
        Port(1, 1, "Gi1", "up", 100e6, "to the core"),
        Port(2, 1, "Gi2", "down", 50e6),
        Port(3, 2, "Gi1", "up", 200e6, errors: 2),
        Port(4, 3, "Gi1", "up", 400e6),
    ];

    private static Port Port(int id, int device, string name, string oper, double bpsIn, string? alias = null, double errors = 0) => new()
    {
        PortId = id,
        DeviceId = device,
        IfName = name,
        IfAlias = alias,
        IfSpeed = 1_000_000_000,
        IfOperStatus = oper,
        IfAdminStatus = "up",
        IfInOctetsRate = bpsIn / 8,
        IfOutOctetsRate = bpsIn / 80,
        IfInErrorsRate = errors,
        IfOutErrorsRate = 0,
    };

    private PortGroupsViewModel Page() => new(Client(), Session(), Settings(), Proxy<IDeviceCache>((_, _) => null), Windows(), NullLogger<PortGroupsViewModel>.Instance);

    private ILibreNmsClient Client()
    {
        var groups = Proxy<IPortGroupsApi>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IPortGroupsApi.ListAsync):
                    return _listing ?? Answer<IReadOnlyList<PortGroup>>(_error, _groups.ToList());
                case nameof(IPortGroupsApi.GetPortIdsByGroupAsync):
                    return Task.FromResult<IReadOnlyDictionary<int, IReadOnlyList<int>>>(_members.ToDictionary(m => m.Key, m => (IReadOnlyList<int>)m.Value));
                case nameof(IPortGroupsApi.CreateAsync):
                    _sent.Add($"create {args![0]} ({args[1]})");
                    return Answer<int?>(_changeError, 9);
                case nameof(IPortGroupsApi.AddPortsAsync):
                    _sent.Add($"add {args![0]}: {string.Join(',', (IReadOnlyCollection<int>)args[1]!)}");
                    return Answer<IReadOnlyList<int>>(_changeError, []);
                case nameof(IPortGroupsApi.RemovePortsAsync):
                    if (_changeError is { } refused)
                    {
                        return Task.FromException(refused);
                    }

                    var (id, gone) = ((int)args![0]!, (IReadOnlyCollection<int>)args[1]!);
                    _sent.Add($"remove {id}: {string.Join(',', gone)}");
                    _members[id] = _members[id].Except(gone).ToArray();
                    return Task.CompletedTask;
                default:
                    return null;
            }
        });
        var ports = Proxy<IPortsApi>((_, _) => Answer<IReadOnlyList<Port>>(_error, Ports));
        var devices = Proxy<IDevicesApi>((_, _) => Answer<IReadOnlyList<Device>>(_error, Devices));
        var graphs = Proxy<IGraphsApi>((_, args) =>
        {
            var request = (GraphImageRequest)args![0]!;
            _graphs.Add(request);
            return _graph?.Task ?? Answer(_graphError, new GraphImage(request, $"<svg xmlns=\"http://www.w3.org/2000/svg\"><!--{request.Target.PortIds}--></svg>", request.Range, null));
        });
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_PortGroups" => groups,
            "get_Ports" => ports,
            "get_Devices" => devices,
            "get_Graphs" => graphs,
            _ => null,
        });
    }

    private static Task<T> Answer<T>(LibreNmsApiException? error, T value) => error is null ? Task.FromResult(value) : Task.FromException<T>(error);

    private IWindowService Windows() => Proxy<IWindowService>((method, args) =>
    {
        switch (method.Name)
        {
            case nameof(IWindowService.ShowNewPortGroupDialog): return _newName;
            case nameof(IWindowService.ShowAddPortsToGroupDialog): return _add!((IReadOnlyList<FleetPortItemViewModel>)args![1]!);
            case nameof(IWindowService.Confirm): return _confirm;
            default:
                _opened.Add(string.Join(' ', [method.Name, .. args!]));
                return null;
        }
    });

    private ISessionService Session() => Proxy<ISessionService>((method, args) =>
    {
        switch (method.Name)
        {
            case "get_IsConnected": return true;
            case "get_Connection": return _connection;
            case "add_StateChanged": _stateChanged += (EventHandler)args![0]!; return null;
            default: return null;
        }
    });

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.Hostname };
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
