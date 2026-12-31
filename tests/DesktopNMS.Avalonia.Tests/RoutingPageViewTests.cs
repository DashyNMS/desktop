using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
            nameof(IRoutingApi.ListAllBgpSessionsAsync) => Read(new BgpSession { Id = 1, DeviceId = 1, PeerIdentifier = "192.0.2.10", RemoteAs = 64501, State = "idle", AdminStatus = "start", LastErrorText = "Hold timer expired" }),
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
