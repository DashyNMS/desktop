using DesktopNMS.Core.Models;
using DesktopNMS.Core.Search;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// The Network Search page's view models (#57): the answer leads, uplinks are
/// context, MACs follow the chosen format, conflicts and blind spots are said
/// in plain words. Synthetic data only.
/// </summary>
public sealed class NetworkSearchPageTests
{
    private static readonly Device Switch = new() { DeviceId = 1, Hostname = "sw-access-01.example.net", Display = "sw-access-01" };
    private static readonly Device Core = new() { DeviceId = 2, Hostname = "sw-core-01.example.net" };
    private static readonly Device Router = new() { DeviceId = 3, Hostname = "fw-01.example.net" };

    private static EndpointLocation Location(Device device, int portId, string port, int? macs, bool uplink = false, int? vlan = 2069)
        => new("00005e005368", device.DeviceId, portId, device, new Port { PortId = portId, DeviceId = device.DeviceId, IfName = port }, vlan, null, macs, uplink, false, DateTime.UtcNow.AddMinutes(-5), false);

    private static EndpointRecord Record(IReadOnlyList<EndpointLocation>? locations = null, IReadOnlyList<EndpointConflict>? conflicts = null) => new()
    {
        Title = "192.0.2.117",
        Addresses = ["192.0.2.117"],
        Macs = [new EndpointMac("00005e005368", "ICANN, IANA Department", DateTime.UtcNow, false)],
        Names = [],
        Locations = locations ?? [Location(Switch, 19, "19", 1), Location(Core, 37, "Eth1/37", 5, uplink: true)],
        Neighbours = [new EndpointNeighbour("ARP", "192.0.2.117", "00005e005368", Router.DeviceId, 69, Router, new Port { PortId = 69, DeviceId = 3, IfName = "lagg1.2069" })],
        Conflicts = conflicts ?? [],
        IsDetailed = true,
    };

    private static EndpointViewModel Page(EndpointRecord record, MacAddressFormat format = MacAddressFormat.Colon)
        => new(record, format, new NullWindows(), serverTimestampsAreUtc: true, _ => Task.CompletedTask);

    [Fact]
    public void The_answer_is_the_access_port_not_the_uplink()
    {
        var page = Page(Record());

        Assert.True(page.HasBest);
        Assert.Equal("Connected to", page.ConnectionHeading);
        Assert.Equal("sw-access-01", page.Best!.DeviceName);
        Assert.Equal("19", page.Best.PortName);
        Assert.Equal("Direct", page.Best.KindText);
        Assert.StartsWith("VLAN 2069 · 1 MAC", page.Best.FactsText, StringComparison.Ordinal);
        Assert.Equal("Uplink", page.AllLocations[1].KindText);
        Assert.True(page.AllLocations[1].IsUplink);
    }

    [Fact]
    public void Only_uplinks_fall_back_to_the_closest_sighting_and_say_so()
    {
        var page = Page(Record([Location(Core, 37, "Eth1/37", 5, uplink: true)]));

        Assert.False(page.HasBest);
        Assert.Equal("Connected to", page.ConnectionHeading);
        Assert.Equal("Uplink", Assert.Single(page.MacLocations).KindText);
        Assert.Contains("links between switches", page.MacLocationsNote, StringComparison.Ordinal);
        Assert.False(page.ShowNoBestText);
    }

    [Fact]
    public void A_device_with_no_neighbours_falls_back_to_where_its_mac_is_learned()
    {
        var record = new EndpointRecord
        {
            Title = "192.0.2.20", Addresses = ["192.0.2.20"], Macs = [], Names = ["sw-access-01"], MonitoredDevice = Switch,
            Locations = [Location(Core, 37, "Eth1/37", 1)], Neighbours = [], Conflicts = [],
        };
        var page = Page(record);
        Assert.Empty(page.MacLocations); // not until its neighbours are known to be missing

        page.AllConnections = [];

        Assert.Equal("Direct", Assert.Single(page.MacLocations).KindText);
        Assert.Equal("Connected to", page.ConnectionHeading);
        Assert.Null(page.NoConnectionsText);
        Assert.Contains("No discovered neighbours", page.MacLocationsNote, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_vlan_and_mac_count_are_said_not_guessed()
    {
        var page = Page(Record([Location(Switch, 19, "19", macs: null, vlan: null)]));

        var only = Assert.Single(page.AllLocations);
        Assert.Equal("Access", only.KindText);
        Assert.StartsWith("VLAN unknown", only.FactsText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MacAddressFormat.Colon, "00:00:5e:00:53:68")]
    [InlineData(MacAddressFormat.Dotted, "0000.5e00.5368")]
    [InlineData(MacAddressFormat.Hyphen, "00-00-5e-00-53-68")]
    public void Macs_follow_the_chosen_format(MacAddressFormat format, string expected)
    {
        var page = Page(Record(), format);

        Assert.Equal(expected, Assert.Single(page.Macs).Value.Value);
        Assert.Equal(expected, Assert.Single(page.Neighbours).MacsText);
    }

    [Fact]
    public void Five_ports_show_then_more()
    {
        var many = Enumerable.Range(1, 8).Select(i => Location(Core, 100 + i, $"Eth1/{i}", 10 + i, uplink: true)).ToList();
        var page = Page(Record(many));

        Assert.Equal(EndpointViewModel.LocationsShown, page.Locations.Count);
        Assert.Equal("+3 more", page.MoreLocationsText);
        page.ToggleLocationsCommand.Execute(null);
        Assert.Equal(8, page.Locations.Count);
        Assert.Equal("Show fewer", page.MoreLocationsText);
    }

    [Fact]
    public void A_conflict_names_the_macs_in_the_chosen_format()
    {
        var conflict = new EndpointConflict(EndpointConflictKind.AddressWithSeveralMacs, "192.0.2.200", ["00005e005301", "00005e005302"]);
        var page = Page(Record(conflicts: [conflict]), MacAddressFormat.Dotted);

        var text = Assert.Single(page.Conflicts);
        Assert.Contains("0000.5e00.5301", text, StringComparison.Ordinal);
        Assert.Contains("duplicate address", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SourceState.PermissionDenied, true, "no permission")]
    [InlineData(SourceState.Unavailable, true, "unavailable")]
    [InlineData(SourceState.Failed, true, "failed")]
    [InlineData(SourceState.NoEntry, false, "nothing")]
    [InlineData(SourceState.Found, false, "found")]
    public void Coverage_names_blind_spots(SourceState state, bool blind, string text)
    {
        var item = new CoverageItemViewModel(new SourceCoverage(SearchSource.ForwardingTable, state));

        Assert.Equal(blind, item.IsBlindSpot);
        Assert.Equal(text, item.StateText);
        Assert.Equal("Switch MAC tables", item.Label);
    }

    [Fact]
    public void A_truncated_source_is_a_blind_spot_with_its_counts()
    {
        var item = new CoverageItemViewModel(new SourceCoverage(SearchSource.ForwardingTable, SourceState.Found, Shown: 8, Total: 12));

        Assert.True(item.IsBlindSpot);
        Assert.Equal("found, 8 of 12 checked", item.StateText);
    }

    [Fact]
    public void A_list_row_opens_by_its_address_and_filters_on_any_text()
    {
        string? opened = null;
        var row = new EndpointRowViewModel(Record(), MacAddressFormat.Colon, new NullWindows(), q => { opened = q; return Task.CompletedTask; });

        row.OpenCommand.Execute(null);

        Assert.Equal("192.0.2.117", opened);
        Assert.True(row.Matches("fw-01"));
        Assert.True(row.Matches("53:68"));
        Assert.False(row.Matches("198.51.100"));
    }

    [Fact]
    public void Rows_carry_the_values_the_filters_test()
    {
        var record = Record();
        var row = new EndpointRowViewModel(record, MacAddressFormat.Colon, new NullWindows(), _ => Task.CompletedTask);

        Assert.Equal([EndpointRowViewModel.SourceNeighbourTables, EndpointRowViewModel.SourceForwardingTables], row.SourceKeys);
        Assert.Equal(["fw-01.example.net"], row.SeenByKeys);
        Assert.Equal("Not monitored", row.MonitoredKey);

        var facet = new FilterFacet(() => { });
        facet.Apply([(EndpointRowViewModel.SourceNeighbourTables, EndpointRowViewModel.SourceNeighbourTables, 1), (EndpointRowViewModel.SourceDevices, EndpointRowViewModel.SourceDevices, 1)]);
        facet.Options.Single(o => o.Key == EndpointRowViewModel.SourceNeighbourTables).IsChecked = false;
        Assert.True(facet.AllowsAny(row.SourceKeys)); // still found in a forwarding table, which isn't filtered out
    }

    [Fact]
    public void The_connected_card_reads_like_a_device_details_neighbour_card()
    {
        var switchDevice = new Device { DeviceId = 1, Hostname = "sw-access-01.example.net", Hardware = "C9300-48P", Type = "network", Ip = "192.0.2.20", Status = true };
        var port = new Port { PortId = 19, DeviceId = 1, IfName = "19", IfAlias = "Lobby display", IfOperStatus = "up", IfSpeed = 1_000_000_000 };
        var location = new EndpointLocation("00005e005368", 1, 19, switchDevice, port, 2069, "Displays", 1, false, false, DateTime.UtcNow, false);

        var page = Page(Record([location]));

        Assert.Equal("C9300-48P · Network · 192.0.2.20", page.Best!.Switch.Description);
        Assert.Equal("VLAN 2069 (Displays)", page.Best.VlanText);
        Assert.Equal("Only MAC on this port", page.Best.MacCountText);
        Assert.True(page.Best.HasPort);
        Assert.StartsWith("Up · ", page.Best.PortStateText, StringComparison.Ordinal);
        Assert.Equal("Lobby display", page.Best.PortDescription);
    }

    [Fact]
    public void An_unmonitored_endpoint_on_two_access_ports_shows_both_and_never_an_uplink()
    {
        var page = Page(Record([Location(Switch, 19, "19", 1), Location(Switch, 20, "20", 1), Location(Core, 37, "Eth1/37", 5, uplink: true)]));

        Assert.Equal(["19", "20"], page.AccessLocations.Select(l => l.PortName));
        Assert.All(page.AccessLocations, l => Assert.Equal("Direct", l.KindText));
        Assert.Equal("Connected to", page.ConnectionHeading);
        Assert.False(page.ShowNoBestText);
    }

    [Fact]
    public void A_monitored_device_waits_for_its_neighbours_then_shows_four_and_more()
    {
        var record = new EndpointRecord
        {
            Title = "192.0.2.20", Addresses = ["192.0.2.20"], Macs = [], Names = ["sw-access-01"], MonitoredDevice = Switch,
            Locations = [], Neighbours = [], Conflicts = [],
        };
        var page = Page(record);
        Assert.True(page.IsLoadingConnections);

        page.AllConnections = Enumerable.Range(1, 6)
            .Select(i => new DeviceNeighbourItemViewModel(
                new DesktopNMS.Core.Topology.DeviceNeighbour(DesktopNMS.Core.Topology.NeighbourSource.ThisDevice, i, $"Gi1/0/{i}", $"ap-{i}.example.net", null, "bond0", null, DesktopNMS.Core.Topology.NeighbourMatchKind.None, ["lldp"], null, true),
                null, null, null, "sw-access-01", _ => { }))
            .ToList();

        Assert.False(page.IsLoadingConnections);
        Assert.Equal(EndpointViewModel.ConnectionsShown, page.Connections.Count);
        Assert.Equal("+2 more connections", page.MoreConnectionsText);
        page.ToggleConnectionsCommand.Execute(null);
        Assert.Equal(6, page.Connections.Count);

        page.AllConnections = [];
        Assert.Equal("LibreNMS hasn't discovered any neighbours for this device.", page.NoConnectionsText);
    }

    [Fact]
    public void A_cancelled_or_failed_neighbour_lookup_says_so_over_the_mac_fallback()
    {
        EndpointRecord Device() => new()
        {
            Title = "192.0.2.20", Addresses = ["192.0.2.20"], Macs = [], Names = ["sw-access-01"], MonitoredDevice = Switch,
            Locations = [Location(Core, 37, "Eth1/37", 1)], Neighbours = [], Conflicts = [],
        };

        var cancelled = Page(Device());
        cancelled.ConnectionsCancelled = true;
        Assert.False(cancelled.IsLoadingConnections);
        Assert.StartsWith("The search was cancelled", cancelled.MacLocationsNote, StringComparison.Ordinal);
        Assert.Single(cancelled.MacLocations);

        var failed = Page(Device());
        failed.ConnectionsFailed = true;
        Assert.StartsWith("Its neighbours couldn't be read", failed.MacLocationsNote, StringComparison.Ordinal);
    }

    [Fact]
    public void The_subnet_expands_to_every_interface()
    {
        var interfaces = Enumerable.Range(1, 9).Select(i => new SubnetInterface($"192.0.2.{i}", 24, i, null, null)).ToList();
        var record = Record() is var r ? new EndpointRecord
        {
            Title = r.Title, Addresses = r.Addresses, Macs = r.Macs, Names = r.Names, Locations = r.Locations, Neighbours = r.Neighbours, Conflicts = r.Conflicts,
            Subnet = new EndpointSubnet("192.0.2.0/24", interfaces, 9),
        } : null!;
        var page = Page(record);

        Assert.Equal(EndpointViewModel.SubnetInterfacesShown, page.SubnetInterfaces.Count);
        Assert.Equal("+4 more monitored interfaces on this network", page.MoreSubnetText);
        page.ToggleSubnetCommand.Execute(null);
        Assert.Equal(9, page.SubnetInterfaces.Count);
        Assert.Null(page.NotLoadedSubnetText);
    }

    private static NetworkSearchResult Result(NetworkSearchOutcome outcome, int total, params EndpointRecord[] endpoints)
        => new() { Query = NetworkSearchQuery.Parse("192.0.2.117"), Outcome = outcome, Endpoints = endpoints, Total = total, Coverage = [] };

    private static NetworkLink Link(int device, int port, int remoteDevice, bool active = true)
        => new() { LocalDeviceId = device, LocalPortId = port, RemoteDeviceId = remoteDevice, Active = active };

    [Theory]
    [InlineData(SearchSource.Arp, "1 match", true)]
    [InlineData(SearchSource.ForwardingTable, "1 port, 1 uplink", true)]
    [InlineData(SearchSource.Links, "1 uplink", true)]
    [InlineData(SearchSource.Vendors, "1 match", true)]
    [InlineData(SearchSource.Devices, "no matches", false)]
    [InlineData(SearchSource.Networks, "no matches", false)]
    public void A_source_reports_what_it_gave_this_result(SearchSource source, string text, bool match)
    {
        // Core says Found whenever the source holds anything at all.
        var item = new CoverageItemViewModel(new SourceCoverage(source, SourceState.Found), SourceMatches.In(Result(NetworkSearchOutcome.Single, 1, Record()), source));

        Assert.Equal(text, item.StateText);
        Assert.Equal(match, item.IsMatch);
    }

    [Fact]
    public void No_source_claims_a_match_when_nothing_was_found()
    {
        var result = Result(NetworkSearchOutcome.NotFound, 0);
        foreach (var source in Enum.GetValues<SearchSource>())
        {
            var item = new CoverageItemViewModel(new SourceCoverage(source, SourceState.Found), SourceMatches.In(result, source));
            Assert.Equal("no matches", item.StateText);
            Assert.False(item.IsMatch);
        }
    }

    [Fact]
    public void A_source_that_failed_says_so_whatever_it_gave()
    {
        var matches = SourceMatches.In(Result(NetworkSearchOutcome.Single, 1, Record()), SearchSource.Arp);

        Assert.Equal("no permission", new CoverageItemViewModel(new SourceCoverage(SearchSource.Arp, SourceState.PermissionDenied), matches).StateText);
        var truncated = new CoverageItemViewModel(new SourceCoverage(SearchSource.Arp, SourceState.Found, Shown: 8, Total: 12), matches);
        Assert.Equal("1 match, 8 of 12 checked", truncated.StateText);
        Assert.True(truncated.IsPartial);
    }

    [Fact]
    public void A_list_counts_this_page_and_says_when_there_is_more()
    {
        Assert.Equal("2 matches", SourceMatches.In(Result(NetworkSearchOutcome.List, 2, Record(), Record()), SearchSource.Arp).Text);
        Assert.Equal("2 matches on this page", SourceMatches.In(Result(NetworkSearchOutcome.List, 90, Record(), Record()), SearchSource.Arp).Text);
        Assert.Equal("nothing further", SourceMatches.In(Result(NetworkSearchOutcome.List, 2, Record(), Record()), SearchSource.Networks).Text);
    }

    [Fact]
    public void The_path_runs_router_switch_port_endpoint()
    {
        var page = Page(Record());

        Assert.Equal(["fw-01.example.net", "sw-access-01", "192.0.2.117"], page.Path.Select(s => s.Name));
        Assert.Equal(["Knows the address (ARP)", "19 · access port", "Endpoint · ICANN, IANA Department"], page.Path.Select(s => s.Detail));
        Assert.Equal([false, true, false], page.Path.Select(s => s.IsGap));
        Assert.Equal([false, false, true], page.Path.Select(s => s.IsLinked));
        Assert.False(page.Path[2].OpenCommand.CanExecute(null));
        Assert.Equal("Found on 1 port", page.ResultText);
        Assert.Contains("fw-01.example.net [Knows the address (ARP)] … sw-access-01 [19 · access port] → 192.0.2.117", page.PathText, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_live_link_to_the_next_switch_puts_an_uplink_on_the_path()
    {
        var page = Page(Record());
        Assert.True(page.NeedsLinks);

        page.Links = [Link(Core.DeviceId, 37, 99), Link(Core.DeviceId, 38, Switch.DeviceId), Link(Core.DeviceId, 37, Switch.DeviceId, active: false)];
        Assert.Equal(3, page.Path.Count);

        page.Links = [Link(Core.DeviceId, 37, Switch.DeviceId)];
        Assert.Equal(["fw-01.example.net", "sw-core-01.example.net", "sw-access-01", "192.0.2.117"], page.Path.Select(s => s.Name));
        Assert.Equal("Eth1/37 · uplink", page.Path[1].Detail);
        Assert.Equal([false, true, false, false], page.Path.Select(s => s.IsGap));

        page.Links = [Link(Core.DeviceId, 37, Switch.DeviceId), Link(Router.DeviceId, 1, Core.DeviceId)];
        Assert.DoesNotContain(page.Path, s => s.IsGap);
        Assert.DoesNotContain("…", page.PathText, StringComparison.Ordinal);
    }

    [Fact]
    public void Links_that_loop_end_the_path_and_equal_uplinks_are_counted()
    {
        var other = new Device { DeviceId = 4, Hostname = "sw-core-02.example.net" };
        var page = Page(Record([Location(Switch, 19, "19", 1), Location(Core, 37, "Eth1/37", 5, uplink: true), Location(other, 47, "Eth1/47", 5, uplink: true)]));

        page.Links = [Link(Core.DeviceId, 37, Switch.DeviceId), Link(other.DeviceId, 47, Switch.DeviceId), Link(other.DeviceId, 47, Core.DeviceId), Link(Core.DeviceId, 37, other.DeviceId)];

        Assert.Equal(4, page.Path.Count);
        Assert.Equal("Eth1/37 · uplink (1 of 2)", page.Path[1].Detail);
        Assert.Contains("sw-core-02", page.Path[1].ToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_router_that_knows_another_mac_is_not_on_the_way_to_this_port()
    {
        var page = Page(Record([Location(Switch, 19, "19", 1) with { Mac = "00005e005302" }]));

        Assert.Equal(["sw-access-01", "192.0.2.117"], page.Path.Select(s => s.Name));
    }

    [Fact]
    public void An_uplink_is_not_drawn_as_joined_to_the_endpoint()
        => Assert.True(Page(Record([Location(Core, 37, "Eth1/37", 5, uplink: true)])).Path[^1].IsGap);

    [Fact]
    public void A_switch_that_routes_is_one_step()
    {
        var page = Page(Record([Location(Router, 5, "igb5", 1)]));

        Assert.Equal(["fw-01.example.net", "192.0.2.117"], page.Path.Select(s => s.Name));
        Assert.Equal("igb5 · access port · knows the address (ARP)", page.Path[0].Detail);
        Assert.True(page.Path[1].IsLinked);
    }

    [Fact]
    public void A_source_never_asked_is_not_said_to_have_no_entry()
    {
        var bare = new EndpointRecord { Title = "2001:db8::1", Addresses = ["2001:db8::1"], Macs = [], Names = [], Locations = [], Neighbours = [], Conflicts = [] };
        var page = new EndpointViewModel(bare, MacAddressFormat.Colon, new NullWindows(), true, _ => Task.CompletedTask, [new SourceCoverage(SearchSource.ForwardingTable, SourceState.NotQueried)]);

        Assert.Contains("weren't checked", page.NoLocationsText, StringComparison.Ordinal);
        Assert.Contains("weren't checked", page.NoNeighboursText, StringComparison.Ordinal);
        Assert.False(page.HasPath);
    }

    [Fact]
    public void A_mac_only_endpoint_keeps_the_chosen_format_to_the_end_of_its_path()
    {
        var record = new EndpointRecord
        {
            Title = "00:00:5e:00:53:68", Addresses = [], Macs = [new EndpointMac("00005e005368", null, null, false)], Names = [],
            Locations = [Location(Switch, 19, "19", 1)], Neighbours = [], Conflicts = [],
        };
        var page = Page(record, MacAddressFormat.Dotted);

        Assert.Equal("0000.5e00.5368", page.Path[^1].Name);
        Assert.DoesNotContain("00:00:5e", page.PathText, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_macs_behind_one_port_are_one_port()
    {
        var first = Location(Switch, 19, "19", 2);
        var record = Record([first, first with { Mac = "00005e005369" }]);

        Assert.Equal("Found on 1 port", Page(record).ResultText);
        Assert.StartsWith("1 port", Page(record).LocationsSummary, StringComparison.Ordinal);
        Assert.Equal("1 port", SourceMatches.In(Result(NetworkSearchOutcome.Single, 1, record), SearchSource.ForwardingTable).Text);
        Assert.Equal("19 · shared access port", Page(record).Path[1].Detail);
    }

    [Fact]
    public void A_host_on_two_access_ports_says_so_on_the_path_and_when_copied()
    {
        var page = Page(Record([Location(Switch, 19, "19", 1), Location(Core, 5, "Eth1/5", 1)]));

        Assert.Equal("Found on 2 ports", page.ResultText);
        Assert.Equal("19 · access port (1 of 2)", page.Path[1].Detail);
        Assert.Contains("Eth1/5", page.Path[1].ToolTip, StringComparison.Ordinal);
        Assert.Contains("Also found on sw-core-01.example.net Eth1/5", page.PathText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_monitored_switch_seen_on_its_neighbours_uplinks_is_no_warning()
    {
        var page = Page(new EndpointRecord
        {
            Title = "192.0.2.20", Addresses = ["192.0.2.20"], Macs = [], Names = [Switch.Hostname], MonitoredDevice = Switch,
            Locations = [Location(Core, 37, "Eth1/37", 5, uplink: true), Location(Switch, 1, "Vlan1", 1)], Neighbours = [], Conflicts = [],
        });

        Assert.Equal("Monitored device", page.ResultText);
        Assert.False(page.IsOnlyOnUplinks);
        Assert.Equal("sw-access-01", page.Path[^1].Name);
    }

    [Fact]
    public void A_list_row_only_one_source_can_have_given_counts_for_it()
    {
        static EndpointRecord Row(string[] addresses, string[] macs) => new()
        {
            Title = "row", Addresses = addresses, Macs = macs.Select(m => new EndpointMac(m, null, null, false)).ToList(),
            Names = [], Locations = [], Neighbours = [], Conflicts = [],
        };
        var result = Result(NetworkSearchOutcome.List, 2, Row(["2001:db8::1"], []), Row([], ["00005e005368"]));

        Assert.Equal("1 more", SourceMatches.In(result, SearchSource.Networks).Text);
        Assert.Equal("1 match", SourceMatches.In(result, SearchSource.ForwardingTable).Text);
    }

    /// <summary>The whole way through against the demo network: links are read after the result and survive a change of MAC format.</summary>
    [Fact]
    public async Task Links_read_after_a_result_complete_its_path_and_outlive_a_format_change()
    {
        using var server = new DesktopNMS.Demo.DemoServer(new DesktopNMS.Core.Demo.DemoResponder(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        server.Start();
        using var transport = new DesktopNMS.Core.Api.LibreNmsTransport(Microsoft.Extensions.Logging.Abstractions.NullLogger<DesktopNMS.Core.Api.LibreNmsTransport>.Instance);
        using var client = new DesktopNMS.Core.Api.LibreNmsClient(transport, Microsoft.Extensions.Logging.Abstractions.NullLogger<DesktopNMS.Core.Api.LibreNmsClient>.Instance);
        client.Connect(new DesktopNMS.Core.Api.LibreNmsConnection(server.Address, "demo-token"));
        var settings = new DesktopNMS.Core.Configuration.AppSettings();
        Delegate? changed = null;
        var store = Proxy<DesktopNMS.Core.Configuration.ISettingsStore>((m, args) => { if (m == "add_Changed") { changed = (Delegate?)args![0]; } return m == "get_Current" ? settings : null; });
        var page = SearchPage(client, store);

        await page.SearchForAsync("192.0.2.117");

        Assert.Equal(["edge-fw-01", "core-sw-02", "dist-sw-01", "192.0.2.117"], page.Endpoint!.Path.Select(s => s.Name));
        Assert.DoesNotContain(page.Endpoint.Path, s => s.IsGap);
        Assert.False(page.Endpoint.LinksFailed);
        Assert.Equal("no matches", Assert.Single(page.Coverage, c => c.Label == "Devices").StateText);

        settings.NetworkSearchMacFormat = nameof(MacAddressFormat.Dotted);
        changed!.DynamicInvoke(store, settings);
        Assert.Contains("0000.5e00.5368", page.Endpoint!.FactsText, StringComparison.Ordinal);
        Assert.Equal(4, page.Endpoint.Path.Count);
    }

    [Fact]
    public async Task Links_that_cannot_be_read_leave_the_result_and_say_so()
    {
        using var server = new DesktopNMS.Demo.DemoServer(new DesktopNMS.Core.Demo.DemoResponder(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        server.Start();
        using var transport = new DesktopNMS.Core.Api.LibreNmsTransport(Microsoft.Extensions.Logging.Abstractions.NullLogger<DesktopNMS.Core.Api.LibreNmsTransport>.Instance);
        using var real = new DesktopNMS.Core.Api.LibreNmsClient(transport, Microsoft.Extensions.Logging.Abstractions.NullLogger<DesktopNMS.Core.Api.LibreNmsClient>.Instance);
        real.Connect(new DesktopNMS.Core.Api.LibreNmsConnection(server.Address, "demo-token"));
        var links = Proxy<DesktopNMS.Core.Api.ILinksApi>((m, args) => m == "ListAllAsync"
            ? Task.FromException<IReadOnlyList<NetworkLink>>(new DesktopNMS.Core.Api.LibreNmsApiException("refused"))
            : typeof(DesktopNMS.Core.Api.ILinksApi).GetMethod(m)!.Invoke(real.Links, args));
        var client = Proxy<DesktopNMS.Core.Api.ILibreNmsClient>((m, args) => m == "get_Links" ? links : typeof(DesktopNMS.Core.Api.ILibreNmsClient).GetMethod(m)!.Invoke(real, args));
        var settings = new DesktopNMS.Core.Configuration.AppSettings();
        var page = SearchPage(client, Proxy<DesktopNMS.Core.Configuration.ISettingsStore>((m, _) => m == "get_Current" ? settings : null));

        await page.SearchForAsync("192.0.2.117");

        Assert.True(page.IsSingle);
        Assert.False(page.HasError);
        Assert.True(page.Endpoint!.LinksFailed);
        Assert.Contains(page.Endpoint.Path, s => s.IsGap);
    }

    private static NetworkSearchViewModel SearchPage(DesktopNMS.Core.Api.ILibreNmsClient client, DesktopNMS.Core.Configuration.ISettingsStore store)
        => new(client, store, new NullWindows(),
            Proxy<DesktopNMS.Services.ISessionService>((m, _) => m == "get_IsConnected" ? true : null),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NetworkSearchViewModel>.Instance);

    [Fact]
    public async Task Filters_and_export_say_what_they_wait_for_and_a_name_is_only_absent_from_the_device_list()
    {
        var devices = Proxy<DesktopNMS.Core.Api.IDevicesApi>((m, _) => m == "ListAsync" ? Task.FromResult<IReadOnlyList<Device>>([Switch]) : null);
        var client = Proxy<DesktopNMS.Core.Api.ILibreNmsClient>((m, _) => m == "get_Devices" ? devices : null);
        var settings = new DesktopNMS.Core.Configuration.AppSettings();
        var page = SearchPage(client, Proxy<DesktopNMS.Core.Configuration.ISettingsStore>((m, _) => m == "get_Current" ? settings : null));

        Assert.Equal("Search first", page.FiltersTip);
        Assert.Equal("Search first", page.ExportTip);

        page.UseExampleCommand.Execute(page.Examples[1]);
        Assert.Equal("192.0.2.0/24", page.Query);
        Assert.True(page.IsIdle);

        await page.SearchForAsync("nosuchname");
        Assert.True(page.IsNotFound);
        Assert.Equal("No monitored device matches", page.NotFoundTitle);
        Assert.Equal(["Devices: no matches"], page.Coverage.Where(c => c.WasAsked).Select(c => c.AccessibleText));
        Assert.NotEqual("Search first", page.ExportTip);
    }

    public class Stub : System.Reflection.DispatchProxy
    {
        public Func<string, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => Handler(method!.Name, args)
            ?? (method.ReturnType == typeof(bool) ? false : null);
    }

    private static T Proxy<T>(Func<string, object?[]?, object?> handler) where T : class
    {
        var proxy = System.Reflection.DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <summary>Records nothing: these tests don't open windows.</summary>
    private sealed class NullWindows : DesktopNMS.Services.IWindowService
    {
        private static T Never<T>() => throw new NotSupportedException();
#pragma warning disable CS0067
        public void ShowMain() { }
        public void HideMain() { }
        public void ShowDevicesTab() { }
        public void ShowAlertsForDevice(int deviceId, string deviceName) { }
        public void ShowDeviceDetail(int deviceId) { }
        public void ShowDeviceGraph(int deviceId, string graphName) { }
        public void ShowDevicePortGraph(int deviceId, string ifName, string graphType) { }
        public void ShowDeviceWireless(int deviceId) { }
        public void ShowDevicePort(int deviceId, int portId) { }
        public void ShowDeviceEventLog(int deviceId, int? eventId = null) { }
        public void ShowDeviceAlerts(int deviceId, int? alertLogId = null) { }
        public void ShowDeviceVulnerabilities(int deviceId, string? cveId = null) { }
        public void AddPortGraphToDashboard(int deviceId, string ifName, string graphType, string title) { }
        public void ShowDeviceGraylog(int deviceId, GraylogMessage? message = null) { }
        public void ShowGraylogMessage(GraylogMessage message) { }
        public bool ShowWhatsNew() => false;
        public void ShowLicences() { }
        public void ShowHelp(DesktopNMS.Services.Help.HelpTopic topic) { }
        public void ShowNeighbour(string viewId, string? name, string? mac = null) { }
        public void ShowNeighbour(DesktopNMS.Core.Topology.Neighbour neighbour) { }
        public DesktopNMS.Core.Configuration.NeighbourViewDefinition? ShowNeighbourViewEditor(DesktopNMS.Core.Configuration.NeighbourViewDefinition? existing) => null;
        public void CloseDeviceDetail(int deviceId) { }
        public void ShowDevicesFilteredByLocation(string location) { }
        public void ShowDevicesFilteredByLocations(IReadOnlyCollection<string> locations) { }
        public void ShowDevicesFilteredByGroup(string groupName) { }
        public void ShowDevicesWithState(DeviceState state) { }
        public void ShowAlertsWithSeverity(AlertSeverity? severity) { }
        public bool ShowSettingsDialog(SettingsSection? section = null) => false;
        public void ShowMainTab(MainTab tab) { }
        public void ShowSettingsSection(SettingsSection section) { }
        public void ShowDeviceFiltersDialog() { }
        public void ShowNetworkSearchFiltersDialog() { }
        public bool ShowSignInDialog() => false;
        public bool ShowAddDeviceDialog() => false;
        public bool ShowBulkAddDevicesDialog() => false;
        public bool ShowAddDeviceGroupDialog() => false;
        public bool ShowEditDeviceGroupDialog(DeviceGroup group) => false;
        public bool ShowAddDevicesToGroupDialog(IReadOnlyList<int> deviceIds) => false;
        public bool ShowAddLocationDialog() => false;
        public bool ShowEditLocationDialog(Location location) => false;
        public bool ShowAddRuleDialog() => false;
        public bool ShowEditRuleDialog(AlertRule rule) => false;
        public bool ShowDuplicateRuleDialog(AlertRule rule) => false;
        public string? ShowScheduleMaintenanceDialog(int deviceId, string deviceName) => null;
        public string? ShowScheduleMaintenanceDialog(IReadOnlyList<MaintenanceTarget> devices) => null;
        public string? ShowScheduleMaintenanceDialog(MaintenanceScope scope) => null;
        public bool ShowAddAlertTemplateDialog() => false;
        public bool ShowEditAlertTemplateDialog(AlertTemplate template) => false;
        public void OpenUrl(Uri url) { }
        public void OpenExternalTool(Uri uri) { }
        public void ShowError(string title, string message) { }
        public void ShowInformation(string title, string message) { }
        public bool Confirm(string title, string message, string confirmLabel, bool destructive = false) => false;
        public bool ConfirmTyped(string title, string message, string confirmLabel, string requiredText, string inputPrompt = "Type the name to confirm") => false;
        public bool ConfirmTrustCertificate(string service, DesktopNMS.Core.Security.CertificateDetails certificate) => false;
        public (bool Confirmed, bool DontAskAgain) ConfirmWithOptOut(string title, string message, string confirmLabel, string dontAskAgainLabel = "Don't ask me again") => (false, false);
        public void Exit() { }
#pragma warning restore CS0067
    }
}
