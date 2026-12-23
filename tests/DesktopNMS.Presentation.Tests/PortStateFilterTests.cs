using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// The Ports page's state filter and Cards/Table switch (#695), and the counts
/// beside the VLAN, FDB and ARP tables.
/// </summary>
public sealed class PortStateFilterTests
{
    [Fact]
    public void Every_port_is_in_one_segment_and_they_add_up_to_all()
    {
        var filter = new PortStateFilter(() => { });
        filter.Count(Device());

        Assert.Equal(["All 6", "Up 1", "Down 1", "Errors 2", "Other 2"], filter.Options.Select(o => o.Text));
        Assert.Equal(filter.Options[0].Count, filter.Options.Skip(1).Sum(o => o.Count));
    }

    [Fact]
    public void Errors_lists_only_ports_with_errors_up_or_down()
    {
        var changes = 0;
        var filter = new PortStateFilter(() => changes++);
        var ports = Device();
        filter.Count(ports);

        filter.Options.Single(o => o.Choice == PortStateChoice.Errors).IsSelected = true;

        Assert.Equal(["Up · errors", "Down · errors"], ports.Where(filter.Matches).Select(p => p.StatusLabel));
        Assert.Equal(1, changes);
        Assert.Single(filter.Options, o => o.IsSelected);
    }

    [Fact]
    public void A_radio_button_clearing_itself_leaves_the_filter_alone()
    {
        var changes = 0;
        var filter = new PortStateFilter(() => changes++);

        filter.Options[0].IsSelected = false;

        Assert.True(filter.Options[0].IsSelected);
        Assert.Equal(PortStateChoice.All, filter.Selected);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Other_is_offered_only_with_ports_to_list_or_while_in_use()
    {
        var filter = new PortStateFilter(() => { });
        var other = filter.Options.Single(o => o.Choice == PortStateChoice.Other);
        Assert.False(other.IsOffered);

        filter.Count(Device());
        Assert.True(other.IsOffered);

        other.IsSelected = true;
        filter.Count([Item(Port(1))]);
        Assert.True(other.IsOffered);

        filter.ShowAll();
        Assert.False(other.IsOffered);
    }

    [Fact]
    public void The_page_filters_with_search_and_shows_a_port_opened_from_elsewhere()
    {
        var page = DeviceEditAndDeleteTests.CreateDeviceDetail(new Device { DeviceId = 7, Hostname = "sw-01.example.net" }).ViewModel;
        var ports = Device();
        page.PortStates.Count(ports);
        page.Ports.ReplaceAll(ports);

        page.PortStates.Options.Single(o => o.Choice == PortStateChoice.Down).IsSelected = true;
        Assert.Equal([ports[1]], page.PortsView.Cast<PortItemViewModel>());
        Assert.Equal("Export the 1 row shown", page.PortsExportHint);

        page.PortSearchText = "nothing like this";
        Assert.False(page.HasVisiblePorts);
        Assert.Equal("Clear the search or choose All to see every port.", page.PortsNoMatchesHint);

        page.PortSearchText = string.Empty;
        page.ShowPort(1);
        Assert.Equal(PortStateChoice.All, page.PortStates.Selected);
        Assert.Same(ports[0], page.SelectedPort);
    }

    [Fact]
    public void Choosing_a_layout_on_the_page_is_remembered()
    {
        var store = new Store();
        using var layout = new PortsLayoutPreference(store);

        layout.Choose(cards: true);
        Assert.True(layout.ShowCards);
        Assert.Equal(AppSettings.PortsLayoutCards, store.Current.PortsLayout);
        Assert.Equal(1, store.Saves);

        layout.Choose(cards: true);
        Assert.Equal(1, store.Saves);

        layout.Choose(cards: false);
        Assert.True(layout.ShowTable);
        Assert.Equal(AppSettings.PortsLayoutTable, store.Current.PortsLayout);
    }

    [Fact]
    public void The_pages_switch_changes_layout_and_ignores_the_button_being_cleared()
    {
        var page = DeviceEditAndDeleteTests.CreateDeviceDetail(new Device { DeviceId = 7, Hostname = "sw-01.example.net" }).ViewModel;
        var raised = Record(page, nameof(page.IsPortCardLayout), nameof(page.IsPortTableLayout));

        page.IsPortTableLayout = false;
        Assert.True(page.IsPortTableLayout);
        Assert.Empty(raised);

        page.IsPortCardLayout = true;
        Assert.True(page.IsPortCardLayout);
        Assert.False(page.IsPortTableLayout);
        Assert.Contains(nameof(page.IsPortCardLayout), raised);
        Assert.Contains(nameof(page.IsPortTableLayout), raised);
    }

    [Fact]
    public void A_search_updates_the_count_and_what_export_saves()
    {
        var page = DeviceEditAndDeleteTests.CreateDeviceDetail(new Device { DeviceId = 7, Hostname = "sw-01.example.net" }).ViewModel;
        page.VlanEntries.ReplaceAll([
            new VlanItemViewModel(new Vlan { VlanNumber = 10, VlanName = "staff" }, page.Ports),
            new VlanItemViewModel(new Vlan { VlanNumber = 20, VlanName = "voice" }, page.Ports)]);
        var raised = Record(page, nameof(page.VlansCountText), nameof(page.VlansExportHint));
        Assert.Equal("2 VLANs", page.VlansCountText);

        page.VlanSearchText = "voice";

        Assert.Equal("1 of 2 VLANs", page.VlansCountText);
        Assert.Equal("Export the 1 row shown", page.VlansExportHint);
        Assert.Contains(nameof(page.VlansCountText), raised);
        Assert.Contains(nameof(page.VlansExportHint), raised);
    }

    [Fact]
    public void A_down_port_says_down_once_and_nothing_about_missing_speed()
    {
        var port = Port(2, "down");
        port.IfSpeed = null;
        port.IfVlan = 1;
        var card = Item(port);

        Assert.Equal("Down", card.StatusLabel);
        Assert.Equal("VLAN 1 (access/native VLAN)", card.CardFactsText);
        Assert.Equal("Gi0/2, Down, errors in 0, out 0, VLANs 1 (access/native VLAN)", card.CardAutomationName);
    }

    [Theory]
    [InlineData(0L, 0L, "0")]
    [InlineData(4L, 0L, "4 in")]
    [InlineData(0L, 3L, "3 out")]
    [InlineData(4L, 3L, "4 in\n3 out")]
    [InlineData(4L, null, "4 in")]
    [InlineData(0L, null, "Unavailable")]
    public void A_cards_errors_name_their_side_and_never_claim_zero_unread(long? into, long? outOf, string expected)
    {
        var port = Port(1);
        port.IfInErrorsDelta = into;
        port.IfOutErrorsDelta = outOf;

        Assert.Equal(expected, Item(port).CardErrorsText);
    }

    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(1, 1, "1 VLAN")]
    [InlineData(24, 24, "24 VLANs")]
    [InlineData(3, 24, "3 of 24 VLANs")]
    [InlineData(0, 1, "0 of 1 VLAN")]
    public void A_tables_count_says_how_many_a_search_leaves(int shown, int total, string expected)
        => Assert.Equal(expected, DeviceDetailViewModel.RowCountText(shown, total, "VLAN", "VLANs"));

    /// <summary>The named properties' notifications only: the page's own background loads raise others, at any time and on any thread.</summary>
    private static List<string?> Record(DeviceDetailViewModel page, params string[] names)
    {
        var raised = new List<string?>();
        page.PropertyChanged += (_, e) =>
        {
            if (names.Contains(e.PropertyName))
            {
                raised.Add(e.PropertyName);
            }
        };
        return raised;
    }

    /// <summary>Up, down, up with errors, down with errors, disabled and not monitored.</summary>
    private static List<PortItemViewModel> Device()
    {
        var upErrors = Port(3);
        upErrors.IfInErrorsDelta = 4;
        var downErrors = Port(4, "down");
        downErrors.IfOutErrorsDelta = 2;
        var disabled = Port(5, "down");
        disabled.IfAdminStatus = "down";
        var ignored = Port(6);
        ignored.Ignore = true;
        return [Item(Port(1)), Item(Port(2, "down")), Item(upErrors), Item(downErrors), Item(disabled), Item(ignored)];
    }

    private static Port Port(int id, string state = "up") => new()
    {
        PortId = id,
        DeviceId = 7,
        IfName = "Gi0/" + id,
        IfDescr = "Gi0/" + id,
        IfOperStatus = state,
        IfAdminStatus = "up",
        IfSpeed = 1_000_000_000,
        IfInErrorsDelta = 0,
        IfOutErrorsDelta = 0,
    };

    private static PortItemViewModel Item(Port port) => new(port, null, [], _ => { });

    private sealed class Store : ISettingsStore
    {
        public int Saves { get; private set; }

        public AppSettings Current { get; private set; } = new();

        public event EventHandler<AppSettings>? Changed;

        public AppSettings Load() => Current;

        public void Save() => Changed?.Invoke(this, Current);

        public void SaveQuietly() => Saves++;

        public void Replace(AppSettings settings)
        {
            Current = settings;
            Save();
        }
    }
}
