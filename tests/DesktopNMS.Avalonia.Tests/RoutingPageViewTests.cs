using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for Routing → BGP, OSPF and VRFs (#132).</summary>
public sealed class RoutingPageViewTests
{
    private HttpStatusCode? _error;
    private bool _none;
    private IReadOnlyList<BgpSession>? _bgp;

    [AvaloniaTheory]
    [InlineData(MainTab.RoutingBgp, "State", "Device", "Peer", "Remote AS", "Up for")]
    [InlineData(MainTab.RoutingOspf, "State", "Device", "Neighbour", "Router ID", "Interface", "Version")]
    [InlineData(MainTab.RoutingVrfs, "Name", "Device", "Route distinguisher", "Local AS", "Interfaces")]
    public void Each_page_has_its_own_columns_and_they_fit_beside_the_sidebar(MainTab tab, params string[] headers)
    {
        var vm = Page(tab);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            var grid = view.FindControl<DataGrid>("RoutingGrid")!;
            Assert.Equal(headers, grid.Columns.Select(c => (string?)c.Header));
            Assert.Equal(tab.ToString(), GridLayoutMemory.GetKey(grid));
            Assert.True(grid.Columns.Sum(c => c.ActualWidth) <= grid.Bounds.Width, $"{grid.Columns.Sum(c => c.ActualWidth)} px in {grid.Bounds.Width}");
        });
    }

    [AvaloniaTheory]
    [InlineData(MainTab.RoutingBgp, "Dark", "192.0.2.10", "Idle", "AS64501", "Hold timer expired")]
    [InlineData(MainTab.RoutingOspf, "Light", "198.51.100.2", "Full", "203.0.113.1", "Vlan20")]
    [InlineData(MainTab.RoutingVrfs, "Dark", "guest", "64500:20", "Vlan20")]
    public void Choosing_a_row_shows_its_details_beside_the_table(MainTab tab, string theme, params string[] expected)
    {
        var vm = Page(tab);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            var open = view.FindControl<Button>("OpenDeviceButton")!;
            Assert.False(open.IsEffectivelyVisible);

            view.FindControl<DataGrid>("RoutingGrid")!.SelectedItem = vm.RowsView[0];
            Settle(window);

            Assert.True(open.IsEffectivelyVisible);
            var texts = view.FindControl<Border>("DetailPane")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.All(expected, text => Assert.Contains(text, texts));
        });
    }

    [AvaloniaFact]
    public void The_details_stay_inside_the_smallest_window_with_the_sidebar_open()
    {
        var vm = Page(MainTab.RoutingBgp);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            var pane = view.FindControl<Border>("DetailPane")!;
            var right = pane.TranslatePoint(new Point(pane.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= 692, $"ends at {right} px in 692");
        }, width: 692);
    }

    [AvaloniaFact]
    public void Only_a_page_with_states_has_chips()
    {
        foreach (var (tab, hasChips) in new[] { (MainTab.RoutingBgp, true), (MainTab.RoutingVrfs, false) })
        {
            var vm = Page(tab);
            var view = new RoutingPageView { DataContext = vm };
            Show(view, "Dark", window =>
            {
                vm.OnShown();
                Settle(window);
                Assert.Equal(hasChips, view.FindControl<ItemsControl>("StateChips")!.IsEffectivelyVisible);
            });
        }
    }

    [AvaloniaTheory]
    [InlineData(MainTab.RoutingBgp, "Dark", "Group by AS", "AS64501", "Idle", "192.0.2.10")]
    [InlineData(MainTab.RoutingOspf, "Light", "Group by neighbour", "203.0.113.1", "Full", "198.51.100.2")]
    [InlineData(MainTab.RoutingVrfs, "Dark", "Group by VRF", "guest", "64500:20", "1 interface")]
    public void Grouped_rows_open_from_their_heading_and_show_their_details(MainTab tab, string theme, string label, string title, params string[] texts)
    {
        var vm = Page(tab);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            var grouped = view.FindControl<RadioButton>("GroupedRadio")!;
            Assert.Equal(label, grouped.Content);
            grouped.IsChecked = true;
            Settle(window);
            Assert.False(view.FindControl<DataGrid>("RoutingGrid")!.IsEffectivelyVisible);
            Assert.Contains(title, Texts());
            Assert.DoesNotContain(texts[^1], Texts());

            var header = view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("groupHeader"));
            Click(window, header);
            Assert.All(texts, text => Assert.Contains(text, Texts()));

            // Anywhere but the device's link chooses the row: here its state, or the end of one that has none.
            var row = Row();
            Click(window, row, tab == MainTab.RoutingVrfs ? row.Bounds.Width - 30 : 60);
            Assert.Same(vm.Rows[0], vm.Selected);
            Assert.Contains("selected", row.FindAncestorOfType<Border>()!.Classes);
            Assert.True(view.FindControl<Button>("OpenDeviceButton")!.IsEffectivelyVisible);

            // The refreshed row is the same button, so the keyboard stays on it.
            Assert.True(row.IsFocused);
            vm.RefreshCommand.Execute(null);
            Settle(window);
            Assert.Same(row, Row());
            Assert.True(row.IsFocused);

            view.FindControl<RadioButton>("FlatRadio")!.IsChecked = true;
            Settle(window);
            Assert.Same(vm.Selected, view.FindControl<DataGrid>("RoutingGrid")!.SelectedItem);
        });

        List<string?> Texts() => view.FindControl<ScrollViewer>("GroupsScroller")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

        Button Row() => view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is RoutingGroupRowViewModel && b.Classes.Contains("bare"));
    }

    [AvaloniaTheory]
    [InlineData(692, true)]
    [InlineData(1072, false)]
    public void Grouped_rows_keep_their_peer_in_the_smallest_window_and_fill_a_wider_one(double width, bool scrolls)
    {
        var vm = Page(MainTab.RoutingBgp);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            vm.IsGrouped = true;
            vm.Groups[0].IsExpanded = true;
            Settle(window);
            var scroller = view.FindControl<ScrollViewer>("GroupsScroller")!;
            var peer = scroller.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "192.0.2.10");
            Assert.True(peer.FindAncestorOfType<Grid>()!.Bounds.Width >= 150, $"{peer.FindAncestorOfType<Grid>()!.Bounds.Width} px");
            Assert.Equal(scrolls, scroller.Extent.Width > scroller.Viewport.Width + 1);
        }, width: width);
    }

    [AvaloniaTheory]
    [InlineData("heading")]
    [InlineData("row")]
    [InlineData("link")]
    public void The_keyboard_stays_on_a_card_or_row_that_a_refresh_moves_up(string what)
    {
        _bgp = [Session(1, 64510), Session(2, 64520), Session(3, 64520)];
        var vm = Page(MainTab.RoutingBgp);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            vm.IsGrouped = true;
            var group = vm.Groups[1];
            group.IsExpanded = true;
            Settle(window);
            object item = what == "heading" ? group : group.Rows[1];
            var before = view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == item && b.Classes.Contains("link") == (what == "link"));
            before.Focus(NavigationMethod.Tab);
            Assert.True(before.IsFocused);

            // Both its card and its row go first.
            _bgp = [Session(1, 64510), Session(2, 64520), Session(3, 64520, "idle")];
            vm.RefreshCommand.Execute(null);
            Settle(window);

            Assert.Same(group, vm.Groups[0]);
            Assert.Equal(3, group.Rows[0].Item.Id);
            var focused = Assert.IsAssignableFrom<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Same(item, focused.DataContext);
            Assert.Equal(what == "link", focused.Classes.Contains("link"));
            Assert.Contains(":focus-visible", focused.Classes);
            if (what == "heading")
            {
                return;
            }

            // Its AS changes, so it's in the other card, which is open.
            vm.Groups[1].IsExpanded = true;
            _bgp = [Session(1, 64510), Session(2, 64520), Session(3, 64510, "idle")];
            vm.RefreshCommand.Execute(null);
            Settle(window);
            focused = Assert.IsAssignableFrom<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Equal(3, Assert.IsType<RoutingGroupRowViewModel>(focused.DataContext).Item.Id);
            Assert.Contains(focused.DataContext, vm.Groups.Single(g => g.Id == "64510").Rows);
            Assert.Equal(what == "link", focused.Classes.Contains("link"));
        });

        static BgpSession Session(int id, long remoteAs, string state = "established") =>
            new() { Id = id, DeviceId = 1, PeerIdentifier = $"192.0.2.{id}", RemoteAs = remoteAs, State = state, AdminStatus = "start", EstablishedSeconds = 864_000 };
    }

    [AvaloniaFact]
    public void Grouping_one_page_leaves_the_others_as_they_were()
    {
        var (bgp, vrfs) = (Page(MainTab.RoutingBgp), Page(MainTab.RoutingVrfs));
        var (first, second) = (new RoutingPageView { DataContext = bgp }, new RoutingPageView { DataContext = vrfs });
        Show(new Panel { Children = { first, second } }, "Dark", window =>
        {
            first.FindControl<RadioButton>("GroupedRadio")!.IsChecked = true;
            Settle(window);
            Assert.True(bgp.IsGrouped);
            Assert.True(vrfs.IsFlat);
            Assert.True(second.FindControl<RadioButton>("FlatRadio")!.IsChecked);
        });
    }

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.Forbidden, "Your API token can't read BGP sessions")]
    [InlineData(HttpStatusCode.NotFound, "Your LibreNMS server can't list these yet")]
    [InlineData(HttpStatusCode.InternalServerError, "Couldn't load BGP sessions")]
    [InlineData(null, "No BGP sessions found")]
    public void Exactly_one_message_says_why_there_is_nothing(HttpStatusCode? code, string title)
    {
        (_error, _none) = (code, code is null);
        var vm = Page(MainTab.RoutingBgp);
        var view = new RoutingPageView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            Assert.Equal(title, Assert.Single(view.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible).Title);
        });
    }

    private RoutingPageViewModel Page(MainTab tab)
    {
        var (client, session) = (Client(), Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null));
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.Hostname };
        var services = new RoutingPageServices(client, session, Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null),
            Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Fleet : null),
            Proxy<IDeviceGroupMembershipService>((method, _) => method.Name switch
            {
                "get_HasLoaded" => true,
                "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) => Array.Empty<string>(),
                _ => null,
            }),
            Proxy<IWindowService>((_, _) => null), new RoutingPresence(client, session, NullLogger<RoutingPresence>.Instance));
        return tab switch
        {
            MainTab.RoutingBgp => new BgpPageViewModel(services, NullLogger<BgpPageViewModel>.Instance),
            MainTab.RoutingOspf => new OspfPageViewModel(services, NullLogger<OspfPageViewModel>.Instance),
            _ => new VrfsPageViewModel(services, NullLogger<VrfsPageViewModel>.Instance),
        };
    }

    private static readonly IReadOnlyList<Device> Fleet = [new Device { DeviceId = 1, Hostname = "edge-a", Status = true, Location = "Leeds" }];

    private ILibreNmsClient Client()
    {
        var routing = Proxy<IRoutingApi>((method, _) => method.Name switch
        {
            nameof(IRoutingApi.ListAllBgpSessionsAsync) => _bgp is { } sessions ? Task.FromResult(sessions) : Read(new BgpSession { Id = 1, DeviceId = 1, PeerIdentifier = "192.0.2.10", RemoteAs = 64501, State = "idle", AdminStatus = "start", LastErrorText = "Hold timer expired" }),
            nameof(IRoutingApi.ListAllOspfNeighboursAsync) => Read(new OspfNeighbour { Id = 1, DeviceId = 1, PortId = 11, IpAddress = "198.51.100.2", RouterId = "203.0.113.1", State = "full" }),
            nameof(IRoutingApi.ListAllOspfv3NeighboursAsync) => Task.FromResult<IReadOnlyList<Ospfv3Neighbour>>([]),
            nameof(IRoutingApi.ListAllVrfsAsync) => Read(new Vrf { Id = 7, DeviceId = 1, Name = "guest", RouteDistinguisher = "64500:20" }),
            _ => null,
        });
        var ports = Proxy<IPortsApi>((_, _) => Task.FromResult<IReadOnlyList<Port>>([new Port { PortId = 11, DeviceId = 1, IfName = "Vlan20", IfVrf = 7 }]));
        var devices = Proxy<IDevicesApi>((_, _) => Task.FromResult(Fleet));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch { "get_Routing" => routing, "get_Ports" => ports, "get_Devices" => devices, _ => null });
    }

    private Task<IReadOnlyList<T>> Read<T>(T row) =>
        _error is { } status ? Task.FromException<IReadOnlyList<T>>(new LibreNmsApiException("no", status)) : Task.FromResult<IReadOnlyList<T>>(_none ? [] : [row]);

    private static void Show(Control view, string theme, Action<Window> test, double width = 1072)
    {
        // What's left beside the sidebar in a 1280 window.
        var window = new Window { Width = width, Height = 700, Content = view, RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
        window.Show();
        try
        {
            test(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Click(Window window, Control target, double x = 60)
    {
        var at = target.TranslatePoint(new Point(x, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FleetPagesViewTests.Stub>();
        ((FleetPagesViewTests.Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
