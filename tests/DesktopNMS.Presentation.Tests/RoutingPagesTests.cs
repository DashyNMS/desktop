using System.Net;
using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Routing → BGP, OSPF and VRFs (#132), and which of them the sidebar lists.</summary>
public sealed class RoutingPagesTests
{
    private readonly List<string> _opened = [];
    private readonly Dictionary<string, HttpStatusCode> _fails = [];
    private readonly Dictionary<string, int> _reads = [];
    private readonly Clock _time = new();
    private TaskCompletionSource? _held;
    private readonly RoutingPresence _presence;
    private readonly RoutingPageServices _services;
    private IReadOnlyList<Device> _devices = [Device(1, "edge-a"), Device(2, "edge-b"), Device(3, "edge-down", up: false)];
    private IReadOnlyList<BgpSession> _bgp = [];
    private IReadOnlyList<OspfNeighbour> _ospf = [];
    private IReadOnlyList<Ospfv3Neighbour> _ospfv3 = [];
    private IReadOnlyList<Vrf> _vrfs = [];
    private IReadOnlyList<Port> _ports = [];
    private LibreNmsConnection _connection = new(new Uri("https://librenms.example.net/"), "token");

    public RoutingPagesTests()
    {
        var client = Client();
        var session = Proxy<ISessionService>((method, _) => method.Name switch { "get_IsConnected" => true, "get_Connection" => _connection, _ => null });
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.SysName };
        _presence = new RoutingPresence(client, session, NullLogger<RoutingPresence>.Instance, _time);
        _services = new RoutingPageServices(client, session, Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null),
            Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? _devices : null),
            Proxy<IDeviceGroupMembershipService>((method, _) => method.Name switch
            {
                "get_HasLoaded" => true,
                "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) => Array.Empty<string>(),
                _ => null,
            }),
            Proxy<IWindowService>((method, args) =>
            {
                _opened.Add(string.Join(' ', [method.Name, .. args!]));
                return null;
            }),
            _presence);
    }

    // ------------------------------------------------------------ BGP

    private void LoadBgp() => _bgp =
    [
        Session(1, 1, "192.0.2.10", description: "Transit"),
        Session(2, 1, "192.0.2.9", state: "idle", error: "Hold timer expired"),
        Session(3, 2, "192.0.2.1", upFor: 720),
        Session(4, 2, "192.0.2.2", state: "idle", admin: "stop"),
        Session(5, 3, "192.0.2.3"),
        Session(6, 1, "192.0.2.2"),
    ];

    [Fact]
    public void Sessions_that_need_attention_come_first_and_shut_down_ones_last()
    {
        LoadBgp();
        var vm = Bgp();

        vm.OnShown();

        Assert.Equal(["edge-a 192.0.2.9", "edge-b 192.0.2.1", "edge-down 192.0.2.3", "edge-a 192.0.2.2", "edge-a 192.0.2.10", "edge-b 192.0.2.2"], Shown(vm));
        Assert.Equal(["Idle", "Reset recently", "Device down", "Established", "Established", "Shut down"], vm.Rows.Select(r => r.StateText));
        Assert.Equal("6 sessions on 3 devices · 2 down · 1 reset recently", vm.SummaryText);
        Assert.Equal([("All", 6), ("Down", 2), ("Reset recently", 1), ("Established", 2), ("Shut down", 1)], vm.States.Options.Select(o => (o.Label, o.Count)));
    }

    [Fact]
    public void A_session_says_how_long_it_has_been_up_only_while_that_is_known()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();

        Assert.Equal("10d 0h", Row(vm, 1).UpForText);
        Assert.Equal("12m", Row(vm, 3).UpForText);

        // LibreNMS keeps the last time of a session on a device it can't reach.
        Assert.Equal((string.Empty, true), (Row(vm, 5).UpForText, Row(vm, 5).IsLastKnown));
        Assert.Equal("AS64501 EXAMPLE-NET", Row(vm, 1).RemoteAsText);
        Assert.Equal("Hold timer expired", Row(vm, 2).Facts.Single(f => f.Label == "Last error").Value);
        Assert.DoesNotContain(Row(vm, 1).Facts, f => f.Label is "Last error" or "VRF");
    }

    [Fact]
    public void A_sessions_vrf_is_named_and_does_without_when_it_cannot_be()
    {
        _bgp = [Session(1, 1, "192.0.2.10", vrf: 7)];
        _vrfs = [new Vrf { Id = 7, DeviceId = 1, Name = "guest" }];
        var vm = Bgp();
        vm.OnShown();
        Assert.Contains(new RoutingFact("VRF", "guest"), vm.Rows[0].Facts);

        _fails["vrf"] = HttpStatusCode.InternalServerError;
        vm.RefreshCommand.Execute(null);
        Assert.DoesNotContain(vm.Rows[0].Facts, f => f.Label == "VRF");
        Assert.Equal(PageProblem.None, vm.Problem);
    }

    [Fact]
    public void Chips_and_search_narrow_the_rows_and_clear_together()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();

        vm.States.Options[1].IsSelected = true;
        Assert.Equal(["edge-a 192.0.2.9", "edge-down 192.0.2.3"], Shown(vm));
        Assert.Equal("2 of 6 shown", vm.StatusBarText);
        vm.SearchText = "transit";
        Assert.True(vm.LoadState.IsNoMatches);

        // What the network has is said whatever the filters hide.
        Assert.StartsWith("6 sessions on 3 devices", vm.SummaryText);

        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasAnyFilterApplied);
        Assert.Equal(6, vm.RowsView.Count);
        vm.SearchText = "EXAMPLE-NET";
        Assert.Equal(6, vm.RowsView.Count);
    }

    [Fact]
    public void The_chosen_session_stays_chosen_through_a_refresh_and_opens_its_device()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();
        vm.Selected = Row(vm, 3);

        LoadBgp();
        vm.RefreshCommand.Execute(null);
        Assert.Same(Row(vm, 3), vm.Selected);

        vm.OpenDeviceCommand.Execute(null);
        Assert.Equal(["ShowDeviceDetail 2"], _opened);
    }

    [Fact]
    public void A_failed_refresh_keeps_the_rows_and_says_they_are_old()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();

        _fails["bgp"] = HttpStatusCode.InternalServerError;
        vm.RefreshCommand.Execute(null);

        Assert.True(vm.ShowStaleBanner);
        Assert.Equal(6, vm.Rows.Count);
    }

    [Fact]
    public void The_csv_has_the_rows_shown_with_figures_to_sort_by()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();
        vm.SearchText = "transit";

        Assert.Equal(
            "State,Device,Peer,Description,Remote AS,AS name,Up for (s),Local address,VRF,Last error,Location\nEstablished,edge-a,192.0.2.10,Transit,64501,EXAMPLE-NET,864000,198.51.100.1,,,Leeds",
            vm.Csv.ToCsv().Replace("\r\n", "\n").TrimEnd());
    }

    // ------------------------------------------------------------ OSPF

    private void LoadOspf()
    {
        _ospf = [Neighbour(1, 1, "198.51.100.2", "full"), Neighbour(2, 1, "198.51.100.3", "exchangeStart"), Neighbour(3, 2, "198.51.100.4", "twoWay")];
        _ospfv3 = [new Ospfv3Neighbour { Id = 1, DeviceId = 2, PortId = 11, Address = "2001:db8::1", RouterId = "203.0.113.9", State = "down" }];
        _ports = [new Port { PortId = 11, DeviceId = 1, IfName = "Vlan20" }];
    }

    [Fact]
    public void Both_versions_are_listed_with_those_not_full_first()
    {
        LoadOspf();
        var vm = Ospf();

        vm.OnShown();

        Assert.Equal([("Down", "OSPFv3"), ("Exchange start", "OSPF"), ("Full", "OSPF"), ("Two way", "OSPF")], vm.Rows.Select(r => (r.StateText, r.Version)));
        Assert.Equal("4 neighbours on 2 devices · 2 not full", vm.SummaryText);
        Assert.Equal([4, 2, 2], vm.States.Options.Select(o => o.Count));
        Assert.All(vm.Rows, r => Assert.Equal("Vlan20", r.InterfaceName));

        // Each version numbers its own from 1, so choosing one mustn't choose the other.
        Assert.Equal(4, vm.Rows.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void One_version_that_cannot_be_read_does_not_hide_the_other()
    {
        LoadOspf();
        _fails["ospfv3"] = HttpStatusCode.InternalServerError;
        var vm = Ospf();
        vm.OnShown();
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("OSPFv3 neighbours couldn't be read, so only OSPF is listed.", vm.PartialProblem);

        _fails["ospf"] = HttpStatusCode.Forbidden;
        var neither = Ospf();
        neither.OnShown();
        Assert.True(neither.ShowNotAllowed);
    }

    [Theory]
    [InlineData("ospf")]
    [InlineData("ospfv3")]
    public void A_version_that_fails_beside_an_empty_one_is_a_failure_not_no_neighbours(string version)
    {
        LoadOspf();
        var vm = Ospf();
        vm.OnShown();

        (_ospf, _ospfv3) = ([], []);
        _fails[version] = HttpStatusCode.InternalServerError;
        vm.RefreshCommand.Execute(null);

        Assert.True(vm.ShowStaleBanner);
        Assert.Equal(4, vm.Rows.Count);
    }

    [Fact]
    public void Missing_interface_names_are_said_to_be_missing()
    {
        LoadOspf();
        _fails["ports"] = _fails["ospfv3"] = HttpStatusCode.InternalServerError;
        var vm = Ospf();
        vm.OnShown();
        Assert.Equal("OSPFv3 neighbours couldn't be read, so only OSPF is listed. Interface names couldn't be read.", vm.PartialProblem);
    }

    // ------------------------------------------------------------ VRFs

    [Fact]
    public void Vrfs_list_the_interfaces_in_them()
    {
        _vrfs = [new Vrf { Id = 7, DeviceId = 1, Name = "guest", RouteDistinguisher = "64500:20", LocalAs = 64500 }, new Vrf { Id = 8, DeviceId = 2, Name = "dmz" }];
        _ports = [Member(1, "Vlan20"), Member(2, "Vlan3"), new Port { PortId = 3, DeviceId = 1, IfName = "Vlan1" }];
        var vm = Vrfs();
        vm.OnShown();

        Assert.Equal(["dmz", "guest"], vm.Rows.Select(r => r.Name));
        Assert.Equal(["0", "2"], vm.Rows.Select(r => r.InterfaceCountText));
        Assert.Equal(["Vlan3", "Vlan20"], vm.Rows[1].Interfaces);
        Assert.Equal(("64500:20", "AS64500"), (vm.Rows[1].RouteDistinguisher, vm.Rows[1].LocalAsText));
        Assert.Equal("2 VRFs on 2 devices", vm.SummaryText);
        Assert.False(vm.States.HasChoice);
        vm.SearchText = "vlan20";
        Assert.Equal(["edge-a guest"], Shown(vm));

        _fails["ports"] = HttpStatusCode.InternalServerError;
        vm.RefreshCommand.Execute(null);
        Assert.Equal("The interfaces in each VRF couldn't be read.", vm.PartialProblem);
        Assert.All(vm.Rows, r => Assert.Equal(("–", false), (r.InterfaceCountText, r.ShowInterfaces)));

        static Port Member(int id, string name) => new() { PortId = id, DeviceId = 1, IfName = name, IfVrf = 7 };
    }

    // ------------------------------------------------------------ grouped (#876)

    [Fact]
    public void Sessions_group_by_remote_as_with_the_worst_first()
    {
        _bgp =
        [
            Session(1, 1, "192.0.2.10", remoteAs: 64510, asName: ""), Session(2, 2, "192.0.2.10", remoteAs: 64510, asName: "EXAMPLE-TRANSIT"),
            Session(3, 1, "192.0.2.20", remoteAs: 64520, state: "idle", asName: ""), Session(4, 1, "192.0.2.21", remoteAs: 64520, upFor: 720, asName: ""),
            Session(5, 3, "192.0.2.30", remoteAs: 64530, asName: ""),
            Session(6, 1, "192.0.2.40", remoteAs: 64540, state: "idle", admin: "stop", asName: ""),
            Session(7, 1, "192.0.2.9", remoteAs: 64509, asName: ""), Session(8, 1, "192.0.2.8", remoteAs: 64509, state: "idle", admin: "stop", asName: ""),
        ];
        var vm = Bgp();
        vm.OnShown();
        Assert.True(vm.IsFlat);
        Assert.Empty(vm.Groups);

        vm.IsGrouped = true;

        Assert.Equal(
        [
            ("AS64520", "1 down · 1 reset recently", "2 sessions on 1 device"),
            ("AS64530", "Device down", "1 session on 1 device"),
            ("AS64509", "1 established", "2 sessions on 1 device"),
            ("AS64510 EXAMPLE-TRANSIT", "All established", "2 sessions on 2 devices"),
            ("AS64540", "Shut down", "1 session on 1 device"),
        ], vm.Groups.Select(g => (g.Title, g.StateText, g.SummaryText)));
        Assert.Equal([(true, false, false), (false, true, false), (false, false, true), (false, false, true), (false, false, false)], vm.Groups.Select(g => (g.IsCritical, g.IsWarning, g.IsUp)));
        Assert.All(vm.Groups, g => Assert.False(g.IsExpanded));
        Assert.Equal("Idle, edge-a, 192.0.2.20", vm.Groups[0].Rows[0].AccessibleName);

        vm.IsFlat = true;
        Assert.Empty(vm.Groups);
    }

    [Fact]
    public void A_session_with_no_remote_as_is_not_under_a_made_up_one()
    {
        _bgp = [Session(1, 1, "192.0.2.10", remoteAs: 0, asName: "")];
        var vm = Bgp();
        vm.OnShown();
        vm.IsGrouped = true;
        Assert.Equal("AS not reported", Assert.Single(vm.Groups).Title);
    }

    [Fact]
    public void Neighbours_group_by_router_over_both_versions()
    {
        LoadOspf();
        _ospfv3 = [new Ospfv3Neighbour { Id = 1, DeviceId = 2, PortId = 11, Address = "2001:db8::1", RouterId = "203.0.113.1", State = "full" }];
        _ospf = [.. _ospf, new OspfNeighbour { Id = 9, DeviceId = 1, PortId = 11, IpAddress = "198.51.100.9", State = "full" }];
        var vm = Ospf();
        vm.IsGrouped = true;
        vm.OnShown();

        Assert.Equal([("203.0.113.1", "1 not full", "4 adjacencies on 2 devices"), ("Router not reported", "All healthy", "1 adjacency on 1 device")],
            vm.Groups.Select(g => (g.Title, g.StateText, g.SummaryText)));
        Assert.Equal(new RoutingGroupedText("Vlan20", "198.51.100.3", "OSPF"), vm.Groups[0].Rows[0].Text);
    }

    [Fact]
    public void Vrfs_group_by_name_with_every_device_each_is_on()
    {
        _vrfs =
        [
            new Vrf { Id = 7, DeviceId = 1, Name = "guest", RouteDistinguisher = "64500:20", LocalAs = 64500 },
            new Vrf { Id = 8, DeviceId = 2, Name = "guest", RouteDistinguisher = "64501:20" }, new Vrf { Id = 9, DeviceId = 2, Name = "dmz" },
        ];
        _ports = [new Port { PortId = 1, DeviceId = 1, IfName = "Vlan20", IfVrf = 7 }];
        var vm = Vrfs();
        vm.OnShown();
        vm.IsGrouped = true;

        Assert.Equal([("dmz", "1 device · 0 interfaces"), ("guest", "2 devices · 1 interface")], vm.Groups.Select(g => (g.Title, g.SummaryText)));
        Assert.All(vm.Groups, g => Assert.False(g.HasState));
        Assert.Equal([("edge-a", new RoutingGroupedText("64500:20", "AS64500", "1 interface")), ("edge-b", new RoutingGroupedText("64501:20", "", "0 interfaces"))],
            vm.Groups[1].Rows.Select(r => (r.Item.DeviceName, r.Text)));

        _fails["ports"] = HttpStatusCode.InternalServerError;
        vm.RefreshCommand.Execute(null);
        Assert.Equal(["1 device", "2 devices"], vm.Groups.Select(g => g.SummaryText));
    }

    [Fact]
    public void Filters_narrow_the_groups_and_an_open_one_is_still_open_after()
    {
        LoadBgp();
        _bgp = [.. _bgp, Session(7, 1, "192.0.2.50", remoteAs: 64599)];
        var vm = Bgp();
        vm.OnShown();
        vm.IsGrouped = true;
        vm.Groups[0].ToggleExpandedCommand.Execute(null);

        vm.States.Options[1].IsSelected = true;
        Assert.Equal("2 sessions on 2 devices", Assert.Single(vm.Groups).SummaryText);
        vm.SearchText = "nothing like it";
        Assert.Empty(vm.Groups);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal([true, false], vm.Groups.Select(g => g.IsExpanded));
    }

    [Fact]
    public void A_refresh_keeps_the_cards_their_rows_and_the_one_chosen()
    {
        LoadBgp();
        var vm = Bgp();
        vm.OnShown();
        vm.IsGrouped = true;
        var group = vm.Groups[0];
        group.IsExpanded = true;
        var row = group.Rows.Single(r => r.Item.Id == 3);
        vm.Selected = row.Item;
        Assert.Same(row, Assert.Single(group.Rows, r => r.IsSelected));

        _bgp = [Session(3, 2, "192.0.2.1", state: "idle"), Session(1, 1, "192.0.2.10")];
        vm.RefreshCommand.Execute(null);

        Assert.Same(group, Assert.Single(vm.Groups));
        Assert.True(group.IsExpanded);
        Assert.Same(row, group.Rows[0]);
        Assert.Same(vm.Selected, row.Item);
        Assert.True(row.IsSelected);
        Assert.Equal("Idle, edge-b, 192.0.2.1, selected", row.AccessibleName);
        Assert.Equal("1 down", group.StateText);
    }

    // ------------------------------------------------------------ which pages there are

    [Fact]
    public async Task Only_the_routing_a_network_has_is_there()
    {
        await _presence.RefreshAsync();
        Assert.DoesNotContain(RoutingPages.Tabs, _presence.Has);

        _time.Advance(RoutingPresence.CheckEvery);
        _ospfv3 = [new Ospfv3Neighbour { Id = 1, DeviceId = 1, State = "full" }];
        _vrfs = [new Vrf { Id = 1, DeviceId = 1 }];
        await _presence.RefreshAsync();
        Assert.Equal([MainTab.RoutingOspf, MainTab.RoutingVrfs], RoutingPages.Tabs.Where(_presence.Has));

        _time.Advance(RoutingPresence.CheckEvery);
        _vrfs = [];
        await _presence.RefreshAsync();
        Assert.Equal([MainTab.RoutingOspf], RoutingPages.Tabs.Where(_presence.Has));
    }

    [Fact]
    public async Task It_is_asked_about_only_every_so_often_but_again_soon_after_no_answer()
    {
        await _presence.RefreshAsync();
        await _presence.RefreshAsync();
        Assert.Equal(1, _reads["bgp"]);

        _time.Advance(RoutingPresence.CheckEvery);
        _fails["bgp"] = HttpStatusCode.InternalServerError;
        await _presence.RefreshAsync();
        await _presence.RefreshAsync();
        Assert.Equal(3, _reads["bgp"]);
        Assert.Equal(2, _reads["vrf"]);
    }

    [Fact]
    public async Task Routing_that_may_not_be_read_is_there_to_say_so_and_a_failure_changes_nothing()
    {
        _fails["bgp"] = HttpStatusCode.Forbidden;
        await _presence.RefreshAsync();
        Assert.True(_presence.Has(MainTab.RoutingBgp));

        _time.Advance(RoutingPresence.CheckEvery);
        _fails["bgp"] = HttpStatusCode.InternalServerError;
        await _presence.RefreshAsync();
        Assert.True(_presence.Has(MainTab.RoutingBgp));
    }

    [Fact]
    public async Task Another_server_starts_with_none()
    {
        _bgp = [Session(1, 1, "192.0.2.1")];
        await _presence.RefreshAsync();
        Assert.True(_presence.Has(MainTab.RoutingBgp));

        _connection = new(new Uri("https://other.example.net/"), "token");
        _bgp = [];
        await _presence.RefreshAsync();
        Assert.False(_presence.Has(MainTab.RoutingBgp));
    }

    [Fact]
    public async Task A_server_changed_to_during_a_check_is_checked_as_soon_as_that_ends()
    {
        _bgp = [Session(1, 1, "192.0.2.1")];
        _held = new TaskCompletionSource();
        var first = _presence.RefreshAsync();

        _connection = new(new Uri("https://other.example.net/"), "token");
        (_bgp, _vrfs) = ([], [new Vrf { Id = 1, DeviceId = 1 }]);
        await _presence.RefreshAsync();
        Assert.DoesNotContain(RoutingPages.Tabs, _presence.Has);

        _held.SetResult();
        await first;
        Assert.Equal([MainTab.RoutingVrfs], RoutingPages.Tabs.Where(_presence.Has));
    }

    [Fact]
    public async Task A_page_that_finds_rows_during_a_check_is_not_taken_away_by_its_older_answer()
    {
        _held = new TaskCompletionSource();
        var check = _presence.RefreshAsync();
        _presence.Found(MainTab.RoutingBgp);
        _held.SetResult();
        await check;
        Assert.True(_presence.Has(MainTab.RoutingBgp));

        // Nor by a later check of only the others.
        _fails["vrf"] = HttpStatusCode.InternalServerError;
        await _presence.RefreshAsync();
        Assert.True(_presence.Has(MainTab.RoutingBgp));

        // It goes once it's asked about again and there are none.
        _time.Advance(RoutingPresence.CheckEvery);
        await _presence.RefreshAsync();
        Assert.False(_presence.Has(MainTab.RoutingBgp));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Routing_is_checked_when_alerts_fail_unless_the_token_was_rejected(bool rejected, bool isChecked)
    {
        _bgp = [Session(1, 1, "192.0.2.1")];
        using var host = new AlertListTestHost(routing: new RoutingPages(Bgp(), Ospf(), Vrfs(), _presence));
        typeof(MainViewModel).GetMethod("ApplyPollResult", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host.Main, [new AlertPollResult { Succeeded = false, IsAuthenticationFailure = rejected, ErrorMessage = "no", Alerts = [], Changes = [], CompletedAt = DateTimeOffset.UnixEpoch, IsFirstPoll = false }]);
        Assert.Equal(isChecked, host.Main.ShowBgp);
    }

    [Fact]
    public async Task The_sidebar_lists_the_pages_and_leaves_one_that_goes()
    {
        var pages = new RoutingPages(Bgp(), Ospf(), Vrfs(), _presence);
        using var host = new AlertListTestHost(routing: pages);

        // Set underneath: the page it opens on is a stand-in, which can't be left.
        typeof(MainViewModel).GetField("_selectedTab", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(host.Main, MainTab.Alerts);
        Assert.False(host.Main.ShowRouting);
        Assert.False(host.Main.SelectRoutingTabCommand.CanExecute(null));

        _vrfs = [new Vrf { Id = 1, DeviceId = 1, Name = "guest" }];
        await _presence.RefreshAsync();
        Assert.Equal((true, false, false, true), (host.Main.ShowRouting, host.Main.ShowBgp, host.Main.ShowOspf, host.Main.ShowVrfs));

        // The section opens on the first page there is.
        host.Main.SelectRoutingTabCommand.Execute(null);
        Assert.Equal(MainTab.RoutingVrfs, host.Main.SelectedTab);
        Assert.Single(pages.Vrfs.Rows);
        Assert.Equal("1 shown", MainViewModel.FormatStatusBarSummary(MainTab.RoutingVrfs, "Dash", "Devices", 12, "OK", 10, 10, pages.Vrfs.StatusBarText));
        Assert.True(host.Main.ShowStatusBarFreshness);
        host.Main.RefreshCurrentTabCommand.Execute(null);
        pages.Vrfs.SearchText = "x";
        host.Main.ClearCurrentTabFiltersCommand.Execute(null);
        Assert.Empty(pages.Vrfs.SearchText);

        _time.Advance(RoutingPresence.CheckEvery);
        _vrfs = [];
        await _presence.RefreshAsync();
        Assert.False(host.Main.ShowRouting);
        Assert.Equal(MainTab.Ports, host.Main.SelectedTab);
    }

    // ------------------------------------------------------------ helpers

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private BgpPageViewModel Bgp() => new(_services, NullLogger<BgpPageViewModel>.Instance);

    private OspfPageViewModel Ospf() => new(_services, NullLogger<OspfPageViewModel>.Instance);

    private VrfsPageViewModel Vrfs() => new(_services, NullLogger<VrfsPageViewModel>.Instance);

    private static IEnumerable<string> Shown(RoutingPageViewModel vm) => vm.RowsView.OfItems<RoutingItemViewModel>().Select(r => $"{r.DeviceName} {r.Name}");

    private static RoutingItemViewModel Row(RoutingPageViewModel vm, int id) => vm.Rows.Single(r => r.Id == id);

    private static Device Device(int id, string name, bool up = true) => new() { DeviceId = id, Hostname = $"{name}.example.net", SysName = name, Status = up, Location = "Leeds" };

    private static BgpSession Session(int id, int device, string peer, string state = "established", string admin = "start", long upFor = 864_000,
        string? description = null, string? error = null, int? vrf = null, long remoteAs = 64501, string asName = "EXAMPLE-NET") => new()
    {
        Id = id, DeviceId = device, PeerIdentifier = peer, RemoteAs = remoteAs, AsText = asName, State = state, AdminStatus = admin,
        EstablishedSeconds = upFor, Description = description, LastErrorText = error, LocalAddress = "198.51.100.1", VrfId = vrf,
    };

    private static OspfNeighbour Neighbour(int id, int device, string address, string state) =>
        new() { Id = id, DeviceId = device, PortId = 11, IpAddress = address, RouterId = "203.0.113.1", State = state };

    private ILibreNmsClient Client()
    {
        var routing = Proxy<IRoutingApi>((method, _) => method.Name switch
        {
            nameof(IRoutingApi.ListAllBgpSessionsAsync) => Read("bgp", _bgp),
            nameof(IRoutingApi.ListAllOspfNeighboursAsync) => Read("ospf", _ospf),
            nameof(IRoutingApi.ListAllOspfv3NeighboursAsync) => Read("ospfv3", _ospfv3),
            nameof(IRoutingApi.ListAllVrfsAsync) => Read("vrf", _vrfs),
            _ => null,
        });
        var ports = Proxy<IPortsApi>((method, _) => method.Name == nameof(IPortsApi.ListAllNamesAsync) ? Read("ports", _ports) : null);
        var devices = Proxy<IDevicesApi>((_, _) => Task.FromResult(_devices));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch { "get_Routing" => routing, "get_Ports" => ports, "get_Devices" => devices, _ => null });
    }

    private Task<IReadOnlyList<T>> Read<T>(string what, IReadOnlyList<T> rows)
    {
        _reads[what] = _reads.GetValueOrDefault(what) + 1;
        return _fails.TryGetValue(what, out var status) ? Task.FromException<IReadOnlyList<T>>(new LibreNmsApiException("no", status))
            : _held is { Task.IsCompleted: false } held ? AfterAsync(held.Task, rows)
            : Task.FromResult(rows);
    }

    private static async Task<IReadOnlyList<T>> AfterAsync<T>(Task held, IReadOnlyList<T> rows)
    {
        await held;
        return rows;
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FleetPagesTests.Stub>();
        ((FleetPagesTests.Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
