using System.Net;
using System.Net.Http;
using System.Reflection;
using Avalonia.Automation;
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
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for Ports → Port groups (#837).</summary>
public sealed class PortGroupsViewTests
{
    private LibreNmsApiException? _error;
    private bool _none;

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Choosing_a_group_opens_its_ports_and_a_refresh_keeps_it_chosen(string theme)
    {
        var vm = Page();
        var view = new PortGroupsView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            Assert.False(view.FindControl<ScrollViewer>("GroupArea")!.IsVisible);

            var grid = view.FindControl<DataGrid>("GroupsGrid")!;
            grid.SelectedItem = vm.GroupsView[1];
            Settle(window);
            var ports = view.FindControl<DataGrid>("PortsGrid")!;
            Assert.True(ports.IsEffectivelyVisible);
            Assert.Single(vm.Ports);

            vm.RefreshCommand.Execute(null);
            Settle(window);
            Assert.Same(vm.GroupsView[1], grid.SelectedItem);

            // An empty one says so in place of the graph and table.
            grid.SelectedItem = vm.GroupsView[0];
            Settle(window);
            Assert.False(ports.IsEffectivelyVisible);
            Assert.Equal("No ports you can see are in this group", view.FindControl<TextBlock>("NoPorts")!.Text);
        });
    }

    [AvaloniaFact]
    public void Both_tables_fit_beside_the_sidebar_in_a_1280_window_and_share_a_short_one()
    {
        var vm = Page();
        var view = new PortGroupsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            vm.Selected = vm.Groups.Single(g => g.Name == "Uplinks");
            Settle(window);
            foreach (var name in new[] { "GroupsGrid", "PortsGrid" })
            {
                var grid = view.FindControl<DataGrid>(name)!;
                var width = grid.Columns.Sum(c => c.ActualWidth);
                Assert.True(width <= grid.Bounds.Width, $"{name}: {width} px of columns in {grid.Bounds.Width}");
            }

            // In a smaller window the graph gives way first, as the last column takes a port out.
            window.Width = 892;
            Settle(window);
            var narrow = view.FindControl<DataGrid>("PortsGrid")!;
            Assert.True(narrow.Columns.Sum(c => c.ActualWidth) <= narrow.Bounds.Width);

            window.Height = 405;
            Settle(window);
            var area = view.FindControl<ScrollViewer>("GroupArea")!;
            Assert.True(area.Extent.Height > area.Viewport.Height);
            Assert.True(view.FindControl<DataGrid>("GroupsGrid")!.Bounds.Height >= 119);
        });
    }

    /// <summary>They were drawn over each other in a narrow window.</summary>
    [AvaloniaFact]
    public void The_time_range_goes_under_the_groups_name_when_both_dont_fit_and_back_when_they_do()
    {
        var vm = Page();
        var view = new PortGroupsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            vm.Selected = vm.Groups.Single(g => g.Name == "Uplinks");
            var heading = view.FindControl<StackPanel>("GroupHeading")!;
            var range = view.FindControl<WrapPanel>("GroupTimeRange")!;
            foreach (var (width, under) in new[] { (1600, false), (700, true), (1600, false) })
            {
                window.Width = width;
                Settle(window);
                Assert.Equal(under, range.Bounds.Top >= heading.Bounds.Bottom);
                Assert.Equal(!under, range.Bounds.Left >= heading.Bounds.Right);
                Assert.All(range.Children, c => Assert.InRange(c.Bounds.Right, 0, range.Bounds.Width + 1));
            }
        });
    }

    [AvaloniaFact]
    public void A_screen_reader_hears_what_each_control_is_for()
    {
        var vm = Page();
        var view = new PortGroupsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            vm.Selected = vm.Groups.Single(g => g.Name == "Uplinks");
            Settle(window);
            var page = view.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).Select(AutomationProperties.GetName);
            var cells = Buttons(view, "GroupsGrid", vm.Selected).Concat(Buttons(view, "PortsGrid", vm.Ports[0])).Select(AutomationProperties.GetName);
            var names = page.Concat(cells).ToList();
            foreach (var expected in new[] { "New port group", "Search port groups", "Port groups", "Ports in the group", "Show the ports in Uplinks", "Add ports to Uplinks",
                "Open sw-a", "Open port Gi1 on sw-a", "Remove Gi1 on sw-a from the group", "Combined traffic of Uplinks. In 8 kbps · out 80 bps now" })
            {
                Assert.Contains(expected, names);
            }

            // Anything that is only an icon has a name.
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Classes.Contains("icon") && string.IsNullOrEmpty(AutomationProperties.GetName(b)));
        });
    }

    [AvaloniaFact]
    public void What_the_token_may_not_change_is_off_and_says_why()
    {
        var permissions = new ApiPermissions();
        var before = PermissionGate.Source;
        PermissionGate.Source = permissions;
        try
        {
            var vm = Page();
            var view = new PortGroupsView { DataContext = vm };
            vm.OnShown();
            var create = view.FindControl<Button>("NewGroupButton")!;
            var add = Buttons(view, "GroupsGrid", vm.Groups[0]).Single(b => AutomationProperties.GetName(b) == "Add ports to Uplinks");
            var remove = Buttons(view, "PortsGrid", vm.Groups[0].Ports[0]).Single(b => AutomationProperties.GetName(b) == "Remove Gi1 on sw-a from the group");
            Assert.All([create, add, remove], b => Assert.True(b.IsEnabled));

            var refusal = new LibreNmsApiException("refused", HttpStatusCode.Forbidden, "This action is unauthorized.");
            Assert.True(permissions.Learn(HttpMethod.Post, "port_groups/1/remove", refusal));
            Dispatcher.UIThread.RunJobs();
            Assert.All([add, remove], b =>
            {
                Assert.False(b.IsEnabled);
                Assert.Equal(permissions.Reason(ApiPermission.EditPortGroups), ToolTip.GetTip(b));
            });
            Assert.True(create.IsEnabled);

            Assert.True(permissions.Learn(HttpMethod.Post, "port_groups", refusal));
            Dispatcher.UIThread.RunJobs();
            Assert.False(create.IsEnabled);
            Assert.Equal(permissions.Reason(ApiPermission.CreatePortGroups), ToolTip.GetTip(create));
        }
        finally
        {
            PermissionGate.Source = before;
        }
    }

    /// <summary>A row's buttons, built from the columns themselves: the test app has no table theme to draw rows with.</summary>
    private static List<Button> Buttons(PortGroupsView view, string grid, object row) =>
        view.FindControl<DataGrid>(grid)!.Columns.OfType<DataGridTemplateColumn>().Select(c =>
        {
            var cell = c.CellTemplate!.Build(row)!;
            cell.DataContext = row;
            return cell;
        }).OfType<Button>().ToList();

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.Forbidden, "Your API token can't read port groups")]
    [InlineData(HttpStatusCode.InternalServerError, "Couldn't load port groups")]
    [InlineData(null, "No port groups yet")]
    public void Exactly_one_message_says_why_there_is_nothing(HttpStatusCode? code, string title)
    {
        _error = code is { } status ? new LibreNmsApiException("no", status) : null;
        _none = code is null;
        var vm = Page();
        var view = new PortGroupsView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            Assert.Equal(title, Assert.Single(view.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible).Title);
        });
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

    private PortGroupsViewModel Page()
    {
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.Hostname };
        return new(Client(), Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null),
            Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null), Proxy<IDeviceCache>((_, _) => null),
            Proxy<IWindowService>((_, _) => null), NullLogger<PortGroupsViewModel>.Instance);
    }

    private ILibreNmsClient Client()
    {
        IReadOnlyList<PortGroup> all = _none ? [] : [new() { Id = 1, Name = "Uplinks" }, new() { Id = 2, Name = "Empty" }];
        IReadOnlyList<Port> ports = [new() { PortId = 1, DeviceId = 1, IfName = "Gi1", IfOperStatus = "up", IfInOctetsRate = 1000, IfOutOctetsRate = 10, IfInErrorsRate = 0, IfOutErrorsRate = 0 }];
        IReadOnlyList<Device> devices = [new() { DeviceId = 1, Hostname = "sw-a", Status = true }];
        var groupsApi = Proxy<IPortGroupsApi>((method, _) => method.Name == nameof(IPortGroupsApi.ListAsync)
            ? _error is { } error ? Task.FromException<IReadOnlyList<PortGroup>>(error) : Task.FromResult(all)
            : Task.FromResult<IReadOnlyDictionary<int, IReadOnlyList<int>>>(new Dictionary<int, IReadOnlyList<int>> { [1] = [1], [2] = [] }));
        var portsApi = Proxy<IPortsApi>((_, _) => Task.FromResult(ports));
        var devicesApi = Proxy<IDevicesApi>((_, _) => Task.FromResult(devices));
        var graphs = Proxy<IGraphsApi>((_, _) => throw new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_PortGroups" => groupsApi,
            "get_Ports" => portsApi,
            "get_Devices" => devicesApi,
            "get_Graphs" => graphs,
            _ => null,
        });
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
