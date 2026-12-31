using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for Ports → All ports (#129) and Health → Wireless (#130).</summary>
public sealed class FleetPagesViewTests
{
    private LibreNmsApiException? _error;
    private bool _none;

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Choosing_a_port_opens_its_graphs_and_a_refresh_keeps_it_chosen(string theme)
    {
        var vm = Ports();
        var view = new FleetPortsView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            var grid = view.FindControl<DataGrid>("PortsGrid")!;
            Assert.True(grid.IsEffectivelyVisible);

            grid.SelectedItem = vm.PortsView[0];
            Settle(window);
            Assert.True(vm.PortGraphs.HasPort);

            // A refresh replaces every row; the table must follow the selection to its new one.
            vm.RefreshCommand.Execute(null);
            Settle(window);
            Assert.Same(vm.PortsView[0], vm.Selected);
            Assert.Same(vm.Selected, grid.SelectedItem);

            // Hidden by a search and back again, it's still the chosen one.
            vm.SearchText = "sw-b";
            Settle(window);
            Assert.True(vm.PortGraphs.HasPort);
            vm.SearchText = string.Empty;
            Settle(window);
            Assert.Same(vm.PortsView[0], grid.SelectedItem);
        });
    }

    [AvaloniaFact]
    public void The_table_and_graphs_share_the_page_however_its_window_changes()
    {
        var vm = Ports();
        var view = new FleetPortsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            vm.Selected = (FleetPortItemViewModel)vm.PortsView[0];
            Settle(window);
            var graphs = view.FindControl<ScrollViewer>("GraphsArea")!;
            Assert.True(graphs.Bounds.Height > 200);
            Assert.Equal(graphs.Extent.Height, graphs.Viewport.Height, 1);

            // Only the view knows how big a tile is; LibreNMS draws to fit it.
            var tile = view.GetVisualDescendants().OfType<GraphGestureSurface>().First();
            Assert.Equal(Stretch.Fill, tile.Children.OfType<Image>().Single().Stretch);
            Assert.InRange(vm.PortGraphs.Canvas.Width, tile.Bounds.Width - 20, tile.Bounds.Width + 20);
            Assert.Equal(150, vm.PortGraphs.Canvas.Height);

            window.Height = 405;
            Settle(window);
            Assert.True(graphs.Extent.Height > graphs.Viewport.Height);
            Assert.True(view.FindControl<DataGrid>("PortsGrid")!.Bounds.Height >= 149);
        });
    }

    [AvaloniaFact]
    public void The_columns_fit_beside_the_sidebar_in_a_1280_window()
    {
        var vm = Ports();
        var view = new FleetPortsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            var shown = view.FindControl<DataGrid>("PortsGrid")!.Columns.Where(c => c.IsVisible).ToList();
            Assert.Contains(shown, c => (string?)c.Header == "Connected to");
            Assert.True(shown.Sum(c => c.ActualWidth) <= 1072, $"{shown.Sum(c => c.ActualWidth)} px");
        });
    }

    [AvaloniaFact]
    public void A_state_chip_filters_and_stays_checked_when_clicked_again()
    {
        var vm = Ports();
        var view = new FleetPortsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            var chips = view.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.DataContext is PortStateOption && t.IsVisible).ToList();
            Assert.Equal(["All, 2 ports", "Up, 1 port", "Down, 0 ports", "Errors, 1 port"], chips.Select(AutomationProperties.GetName));

            for (var click = 0; click < 2; click++)
            {
                chips[3].IsChecked = !chips[3].IsChecked;
                chips[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle(window);

                Assert.True(chips[3].IsChecked);
                Assert.False(chips[0].IsChecked);
                Assert.Equal(1, vm.PortsView.Count);
            }
        });
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Choosing_a_wireless_device_shows_what_it_reports(string theme)
    {
        var vm = Wireless();
        var view = new FleetWirelessView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            var grid = view.FindControl<DataGrid>("DevicesGrid")!;
            var open = view.FindControl<Button>("OpenWirelessButton")!;
            Assert.False(open.IsEffectivelyVisible);

            grid.SelectedItem = vm.DevicesView[0];
            Settle(window);

            Assert.True(open.IsEffectivelyVisible);
            var texts = view.FindControl<Border>("DetailPane")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("ap", texts);
            Assert.Contains("Below limit", texts);
            Assert.Contains("-79 dBm", texts);
            Assert.Contains("Alerts below -75 dBm", texts);
        });
    }

    [AvaloniaFact]
    public void Every_state_is_in_words()
    {
        Show(new Border(), "Dark", window =>
        {
            var (ports, wireless) = (new FleetPortsView(), new FleetWirelessView());
            var (portsVm, wirelessVm) = (Ports(), Wireless());
            portsVm.OnShown();
            wirelessVm.OnShown();

            // The table draws no cells here, so its templates are built by hand.
            Assert.Equal(["Up · errors", "Up"], portsVm.PortsView.Select(p => Cell(ports.FindControl<DataGrid>("PortsGrid")!, "Status", p)));
            Assert.Equal(["Below limit"], wirelessVm.DevicesView.Select(d => Cell(wireless.FindControl<DataGrid>("DevicesGrid")!, "State", d)));
        });

        static string? Cell(DataGrid grid, string header, object row)
        {
            var cell = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == header).CellTemplate!.Build(row)!;
            cell.DataContext = row;
            string? text = null;
            Show(cell, "Dark", window =>
            {
                Settle(window);
                text = cell.GetLogicalDescendants().OfType<TextBlock>().Single().Text;
            });
            return text;
        }
    }

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.Forbidden, "Your API token can't read ports", "Your API token can't read wireless readings")]
    [InlineData(HttpStatusCode.NotFound, "Couldn't load ports", "Couldn't load wireless readings")]
    [InlineData(HttpStatusCode.InternalServerError, "Couldn't load ports", "Couldn't load wireless readings")]
    [InlineData(null, "LibreNMS has no ports yet", "No wireless devices found")]
    public void Exactly_one_message_says_why_there_is_nothing(HttpStatusCode? code, string ports, string wireless)
    {
        _error = code is { } status ? new LibreNmsApiException("no", status) : null;
        _none = code is null;
        var pages = new (RefreshingPageViewModel ViewModel, Control View, string Title)[] { (Ports(), new FleetPortsView(), ports), (Wireless(), new FleetWirelessView(), wireless) };
        foreach (var (vm, view, title) in pages)
        {
            view.DataContext = vm;
            Show(view, "Dark", window =>
            {
                vm.OnShown();
                Settle(window);

                Assert.Equal(title, Assert.Single(view.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible).Title);
            });
        }
    }

    private static void Show(Control view, string theme, Action<Window> test)
    {
        var window = new Window { Width = 1072, Height = 700, Content = view, RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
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

    private FleetPortsViewModel Ports() => new(Client(), Session(), Settings(), Cache(), Membership(), Proxy<IWindowService>((_, _) => null), Proxy<IFleetLinks>((_, _) => Task.FromResult<IReadOnlyList<NetworkLink>>([])), NullLogger<FleetPortsViewModel>.Instance);

    private FleetWirelessViewModel Wireless() => new(Client(), Session(), Settings(), Cache(), Membership(), Proxy<IWindowService>((_, _) => null), NullLogger<FleetWirelessViewModel>.Instance);

    private ILibreNmsClient Client()
    {
        IReadOnlyList<Port> all = _none ? [] :
        [
            new Port { PortId = 1, DeviceId = 1, IfName = "Gi1", IfOperStatus = "up", IfSpeed = 1_000_000_000, IfInOctetsRate = 1000, IfOutOctetsRate = 10, IfInErrorsRate = 3, IfOutErrorsRate = 0 },
            new Port { PortId = 2, DeviceId = 2, IfName = "Gi1", IfOperStatus = "up", IfSpeed = 1_000_000_000, IfInOctetsRate = 10, IfOutOctetsRate = 10, IfInErrorsRate = 0, IfOutErrorsRate = 0 },
        ];
        IReadOnlyList<WirelessSensor> radio = _none ? [] :
        [
            new WirelessSensor { SensorClass = "clients", Description = "Clients", Current = 14 },
            new WirelessSensor { SensorClass = "power", Description = "5 GHz", Current = -79, LimitLow = -75 },
        ];
        var ports = Proxy<IPortsApi>((method, _) => method.Name != nameof(IPortsApi.ListAllStatusAsync)
            ? Task.FromException<Port?>(new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound))
            : _error is { } error ? Task.FromException<IReadOnlyList<Port>>(error) : Task.FromResult(all));
        var devices = Proxy<IDevicesApi>((method, args) => method.Name == nameof(IDevicesApi.ListAsync)
            ? _error is { } failure ? Task.FromException<IReadOnlyList<Device>>(failure) : Task.FromResult<IReadOnlyList<Device>>(Fleet)
            : _error is { } error ? Task.FromException<IReadOnlyList<WirelessSensor>>(error)
            : Task.FromResult((int)args![0]! == 3 ? radio : []));
        var graphs = Proxy<IGraphsApi>((_, _) => throw new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Ports" => ports,
            "get_Devices" => devices,
            "get_Graphs" => graphs,
            _ => null,
        });
    }

    private static readonly Device[] Fleet = [Device(1, "sw-a", "ios"), Device(2, "sw-b", "ios"), Device(3, "ap", "arubaos")];

    private static Device Device(int id, string name, string os) => new() { DeviceId = id, Hostname = name, Os = os, Status = true, Location = "Office, Leeds" };

    private static IDeviceCache Cache() => Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Fleet : null);

    private static IDeviceGroupMembershipService Membership() => Proxy<IDeviceGroupMembershipService>((method, _) => method.Name switch
    {
        "get_HasLoaded" => true,
        "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) => Array.Empty<string>(),
        _ => null,
    });

    private static ISessionService Session() => Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);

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
