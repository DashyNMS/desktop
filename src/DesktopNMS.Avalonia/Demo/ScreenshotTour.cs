using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Demo;

/// <summary>
/// Walks the demo through the main screens and saves each window as a PNG
/// (<c>--demo --screenshots &lt;folder&gt;</c>, via scripts/Render-Screenshots.ps1)
/// - the real views, rendered from the example network, so the README and
/// release screenshots never show anyone's real devices (#243, #250, from the
/// WPF app's ScreenshotTour).
/// </summary>
internal sealed class ScreenshotTour(string folder, MainViewModel main, IWindowService windows, DemoResponder responder, ILogger logger,
    ICustomMapStore maps, IDashboardLayoutService dashboards)
{
    /// <summary>Every screenshot's size, in device-independent pixels: a full 1080p screen.</summary>
    private const double Width = 1920;
    private const double Height = 1080;

    public async Task RunAsync(Window mainWindow)
    {
        Directory.CreateDirectory(folder);
        Size(mainWindow);

        // The first poll, and the fleet-wide lists behind the maps and neighbours.
        await SettleAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(true);

        await TabAsync(mainWindow, MainTab.Dashboard, "dashboard", 3).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.Devices, "devices", 3).ConfigureAwait(true);
        if (main.Vulnerabilities is { } vulns)
        {
            await TabAsync(mainWindow, MainTab.Vulnerabilities, "vulnerabilities-consent", 2).ConfigureAwait(true);
            vulns.EnableCommand.Execute(null);
            await SettleAsync(TimeSpan.FromSeconds(1.5)).ConfigureAwait(true);
            await SectionAsync(mainWindow, () => main.SelectedTab = MainTab.Vulnerabilities, "vulnerabilities").ConfigureAwait(true);
            await DefinitionsAsync().ConfigureAwait(true);
        }

        // All ports (#129) and Wireless (#130), each with its first row picked out.
        if (main is { Ports: { } ports, Wireless: { } wireless })
        {
            main.SelectedTab = MainTab.Ports;
            await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);

            // The ones that are up: what they're connected to shows too.
            ports.States.Options.Single(o => o.Choice == PortStateChoice.Up).IsSelected = true;
            await SectionAsync(mainWindow, () => ports.Selected = ports.PortsView.OfItems<FleetPortItemViewModel>().FirstOrDefault(), "ports").ConfigureAwait(true);
            await DialogAsync<EditPortDescriptionWindow>(() => ports.PortGraphs.EditDescriptionCommand.Execute(null), "edit-port-description").ConfigureAwait(true);
            ports.ClearFiltersCommand.Execute(null);
            main.SelectedTab = MainTab.Wireless;
            await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
            await SectionAsync(mainWindow, () => wireless.Selected = wireless.DevicesView.OfItems<WirelessDeviceItemViewModel>().FirstOrDefault(), "wireless").ConfigureAwait(true);
        }

        // Port groups (#837), with the uplinks picked out, and its two dialogs.
        if (main.PortGroups is { } portGroups)
        {
            main.SelectedTab = MainTab.PortGroups;
            await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
            await SectionAsync(mainWindow, () => portGroups.Selected = portGroups.Groups.FirstOrDefault(g => g.HasDown && g.Name == "Uplinks"), "port-groups").ConfigureAwait(true);
            await DialogAsync<NewPortGroupWindow>(() => portGroups.NewGroupCommand.Execute(null), "new-port-group").ConfigureAwait(true);
            await DialogAsync<AddPortsToGroupWindow>(() => portGroups.AddPortsCommand.Execute(portGroups.Selected), "add-ports").ConfigureAwait(true);
        }

        // Routing (#132), each page with its first row picked out.
        foreach (var (tab, name) in new[] { (MainTab.RoutingBgp, "bgp"), (MainTab.RoutingOspf, "ospf"), (MainTab.RoutingVrfs, "vrfs") })
        {
            if (main.Routing?.For(tab) is { } page)
            {
                main.SelectedTab = tab;
                await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
                await SectionAsync(mainWindow, () => page.Selected = page.RowsView.OfItems<RoutingItemViewModel>().FirstOrDefault(), name).ConfigureAwait(true);

                // Grouped (#876), with the first two open.
                await SectionAsync(mainWindow, () =>
                {
                    page.IsGrouped = true;
                    foreach (var group in page.Groups.Take(2))
                    {
                        group.IsExpanded = true;
                    }
                }, name + "-grouped").ConfigureAwait(true);
                page.IsGrouped = false;
            }
        }

        await TabAsync(mainWindow, MainTab.Alerts, "alerts", 3).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.Rules, "alert-rules", 3).ConfigureAwait(true);
        main.Health.SelectedCategory = HealthCategory.Temperature;
        await TabAsync(mainWindow, MainTab.Health, "health", 3).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.Neighbours, "neighbours", 4).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.LogsEvents, "logs", 4).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.MapsNetwork, "network-map", 8).ConfigureAwait(true);

        // Dependencies (#306-#308): the page with a device picked out, its two dialogs, and the map in both styles.
        if (main is { Dependencies: { } dependencies, DependencyMap: { } dependencyMap })
        {
            var picked = dependencies.Devices.FirstOrDefault(d => d.Name == "dist-sw-01")?.DeviceId ?? responder.FeaturedDeviceId;
            await SectionAsync(mainWindow, () =>
            {
                main.SelectedTab = MainTab.Dependencies;
                dependencies.Show(picked);
            }, "dependencies").ConfigureAwait(true);
            await DialogAsync<EditParentsWindow>(() => dependencies.EditSelectedCommand.Execute(null), "edit-parents").ConfigureAwait(true);
            await DialogAsync<SuggestParentsWindow>(() => windows.ShowSuggestParentsDialog(), "suggest-parents").ConfigureAwait(true);
            await SectionAsync(mainWindow, () =>
            {
                main.SelectedTab = MainTab.MapsDependencies;
                dependencyMap.Show(picked);
            }, "dependency-map").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => dependencyMap.ShowsCards = true, "dependency-map-cards").ConfigureAwait(true);
            dependencyMap.ShowsDots = true;
        }

        // Backups (#870): the list with a device picked out, what changed lately, and three devices against a reference.
        if (main.Backups is { } backups)
        {
            main.SelectedTab = MainTab.Backups;
            await SettleAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            BackupItemViewModel? Backup(string name) => backups.Devices.FirstOrDefault(d => d.Name == name);
            await SectionAsync(mainWindow, () => backups.Selected = Backup("dist-sw-01"), "backups").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => backups.ShowsChanges = true, "backup-changes").ConfigureAwait(true);
            backups.ShowsDevices = true;
            var compared = new[] { "dist-sw-01", "dist-sw-02", "core-sw-01", "nas-01" }.Select(Backup).OfType<BackupItemViewModel>().ToList();
            await SectionAsync(mainWindow, () => backups.Compare.Open(compared), "backup-compare").ConfigureAwait(true);
            backups.Compare.Close();
        }

        await TabAsync(mainWindow, MainTab.ServerPollerStatus, "poller-status", 3).ConfigureAwait(true);
        if (main.PollerStatus is { } pollers)
        {
            // By poller group (#882), with the one whose pollers are all off open.
            await SectionAsync(mainWindow, () => pollers.IsGrouped = true, "poller-status-grouped").ConfigureAwait(true);
            pollers.IsGrouped = false;
        }

        await TabAsync(mainWindow, MainTab.ServerPollerPerformance, "poller-performance", 3).ConfigureAwait(true);

        await CustomMapsAsync(mainWindow).ConfigureAwait(true);

        // Network Search (#57): one endpoint in full, a conflict, and a network's list.
        if (main.NetworkSearch is { } search)
        {
            await SectionAsync(mainWindow, () => { main.SelectedTab = MainTab.NetworkSearch; _ = search.SearchForAsync("192.0.2.117"); }, "network-search").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => _ = search.SearchForAsync("00-00-5E-00-53-69"), "network-search-shared").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => _ = search.SearchForAsync("192.0.2.200"), "network-search-conflict").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => _ = search.SearchForAsync("dist-sw-01"), "network-search-device").ConfigureAwait(true);
            await SectionAsync(mainWindow, () => _ = search.SearchForAsync("192.0.2.0/24"), "network-search-list").ConfigureAwait(true);
        }

        // Help (#604), on a page with steps, a table and a picture.
        await SectionAsync(mainWindow, () => main.OpenHelp(new DesktopNMS.Services.Help.HelpTopic("Use-maps-and-health-readings")), "help").ConfigureAwait(true);

        windows.ShowDeviceDetail(responder.FeaturedDeviceId);
        await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        var deviceWindow = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<DeviceView>().FirstOrDefault();
        if (deviceWindow is { DataContext: DeviceDetailViewModel device })
        {
            Size(deviceWindow);
            await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Overview, "device-overview").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Ports, "device-ports").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Sensors, "device-sensors").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.ShowGraph("device_bits"), "device-graphs").ConfigureAwait(true);
            if (device.Graphs.Events is { } events)
            {
                // Events along the graph (#753): every kind, one marker's details open, and the list.
                await SectionAsync(deviceWindow, () =>
                {
                    foreach (var kind in events.Categories)
                    {
                        kind.IsShown = true;
                    }

                    events.IsListShown = true;
                    events.SelectedMarker = events.Markers.LastOrDefault();
                }, "device-graphs-events").ConfigureAwait(true);
                events.IsListShown = false;
                events.SelectedMarker = null;
            }

            await SectionAsync(deviceWindow, () => device.ShowGraph("device_temperature"), "device-graphs-temperature").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => { device.Graphs.Toggle("PSU 1"); device.Graphs.Toggle("PSU 2"); }, "device-graphs-legend").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Neighbours, "device-neighbours").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Vulnerabilities, "device-vulnerabilities").ConfigureAwait(true);
            deviceWindow.Close();
        }
        else
        {
            logger.LogWarning("Screenshots: Device Details didn't open");
        }

        logger.LogInformation("Screenshots written to {Folder}", folder);
    }

    /// <summary>
    /// A custom map of demo devices (#783-#788): on the Custom maps tab, as a
    /// dashboard widget with its set-up panel, and as a whole dashboard. Drawn
    /// in demo mode's own data folder, so nothing of anyone's own is touched.
    /// </summary>
    private async Task CustomMapsAsync(Window window)
    {
        // A down device first, so the map shows a status other than up.
        var devices = main.CustomMaps.Live.Devices.Values
            .OrderBy(d => d.State == DesktopNMS.Core.Models.DeviceState.Up)
            .ThenBy(d => d.DeviceId)
            .Take(6)
            .ToList();
        if (devices.Count < 3)
        {
            logger.LogWarning("Screenshots: too few demo devices for a custom map");
            return;
        }

        var map = new CustomMapDocument { Name = "Core network", Width = 1000, Height = 560 };
        map.Legend.X = 20;
        map.Legend.Y = 20;
        var positions = new (double X, double Y)[] { (500, 110), (260, 280), (740, 280), (160, 450), (500, 450), (840, 450) };
        for (var i = 0; i < devices.Count; i++)
        {
            var node = map.NodeDefaults.CopyStyle();
            node.Label = devices[i].Hostname ?? $"Device {devices[i].DeviceId}";
            node.DeviceId = devices[i].DeviceId;
            (node.X, node.Y) = positions[i];
            map.Nodes.Add(node);
        }

        // Each link coloured by a port on its first device, so traffic and the key show.
        await main.CustomMaps.Live.LoadPortsAsync(devices.Select(d => d.DeviceId).ToList()).ConfigureAwait(true);
        var used = new HashSet<int>();
        foreach (var (a, b) in new[] { (0, 1), (0, 2), (1, 3), (1, 4), (2, 4), (2, 5) }.Where(pair => pair.Item2 < map.Nodes.Count))
        {
            var edge = map.EdgeDefaults.CopyStyle();
            edge.Node1Id = map.Nodes[a].Id;
            edge.Node2Id = map.Nodes[b].Id;
            edge.MidX = (map.Nodes[a].X + map.Nodes[b].X) / 2;
            edge.MidY = (map.Nodes[a].Y + map.Nodes[b].Y) / 2;
            edge.Label = a == 0 ? "uplink" : string.Empty;
            edge.PortId = main.CustomMaps.Live.PortsOf(map.Nodes[a].DeviceId!.Value)?
                .Where(p => p.IfSpeed > 0 && used.Add(p.PortId))
                .Select(p => (int?)p.PortId)
                .FirstOrDefault();
            edge.TextAlign = CustomMapTextAlign.Top;
            map.Edges.Add(edge);
        }

        maps.Save(map);
        await SettleAsync(TimeSpan.FromSeconds(0.5)).ConfigureAwait(true);
        await SectionAsync(window, () => { main.SelectedTab = MainTab.MapsCustom; main.CustomMaps.OpenMap(map.Id); }, "custom-map").ConfigureAwait(true);

        var grid = dashboards.CreateDashboard("Map tiles");
        dashboards.Show(grid.Id);
        var widget = dashboards.AddWidget(DashboardWidgetTypes.CustomMap, "Core network");
        dashboards.SetCustomMap(widget.Id, map.Id, autoFit: true, showLegend: false, showLabels: true);
        dashboards.CommitLayout([(widget.Id, 0, 0, 16, 10)]);
        var tile = dashboards.AddWidget(DashboardWidgetTypes.CustomMap, "Core status");
        dashboards.SetCustomMap(tile.Id, map.Id, autoFit: true, showLegend: false, showLabels: false);
        dashboards.CommitLayout([(tile.Id, 16, 0, 8, 6)]);
        await TabAsync(window, MainTab.Dashboard, "dashboard-custom-map-widget", 4).ConfigureAwait(true);

        if (main.Dashboard.Widgets.FirstOrDefault(w => w.Id == widget.Id) is { } shown)
        {
            await SectionAsync(window, () => shown.SetUpCommand.Execute(null), "dashboard-custom-map-setup").ConfigureAwait(true);
            main.Dashboard.CloseSetUpCommand.Execute(null);
        }

        var whole = dashboards.CreateCustomMapDashboard(map.Name, map.Id);
        await SectionAsync(window, () => main.Dashboard.ShowDashboard(whole.Id), "dashboard-custom-map").ConfigureAwait(true);
    }

    /// <summary>The vulnerability definitions viewer (#823), in Settings at the size it opens.</summary>
    private async Task DefinitionsAsync()
    {
        // Posted, as opening Settings waits for it to close.
        Dispatcher.UIThread.Post(() => windows.ShowVulnerabilityDefinitions());
        await SettleAsync(TimeSpan.FromSeconds(1.5)).ConfigureAwait(true);
        var settings = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<SettingsWindow>().FirstOrDefault();
        if (settings is not { DataContext: SettingsViewModel { VulnerabilityBrowser: { } browser } })
        {
            logger.LogWarning("Screenshots: the vulnerability definitions didn't open");
            return;
        }

        browser.ShowSystemCommand.Execute(browser.Systems.FirstOrDefault(system => system.OsKey == "scalance"));
        await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        if (browser.Products.FirstOrDefault(product => product.HasCaveats) is { } product)
        {
            product.IsExpanded = true;
        }

        await SettleAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        Save(settings, "vulnerability-definitions");
        settings.Close();
    }

    /// <summary>A dialog at the size it opens at.</summary>
    private async Task DialogAsync<TWindow>(Action open, string name) where TWindow : Window
    {
        // Posted, as opening one waits for it to close.
        Dispatcher.UIThread.Post(open);
        await SettleAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(true);
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<TWindow>().FirstOrDefault() is not { } dialog)
        {
            logger.LogWarning("Screenshots: {Name} didn't open", name);
            return;
        }

        Save(dialog, name);
        dialog.Close();
        await SettleAsync(TimeSpan.FromSeconds(0.5)).ConfigureAwait(true);
    }

    private async Task TabAsync(Window window, MainTab tab, string name, double seconds)
    {
        main.SelectedTab = tab;
        Size(window);
        await SettleAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(true);
        Save(window, name);
    }

    private async Task SectionAsync(Window window, Action open, string name)
    {
        open();
        Size(window);
        await SettleAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(true);
        Save(window, name);
    }

    private static void Size(Window window)
    {
        window.WindowState = WindowState.Normal;
        window.Width = Width;
        window.Height = Height;
        window.Position = new PixelPoint(0, 0);
        window.Activate();
    }

    private static async Task SettleAsync(TimeSpan wait)
    {
        await Task.Delay(wait).ConfigureAwait(true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    /// <summary>One image pixel per device-independent pixel: sharp enough for the README and release notes, small enough to keep in the repo.</summary>
    private void Save(Window window, string name)
    {
        window.UpdateLayout();
        var size = window.Bounds.Size;
        if (size.Width < 1 || size.Height < 1)
        {
            logger.LogWarning("Screenshots: nothing to render for {Name}", name);
            return;
        }

        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(size.Width), (int)Math.Round(size.Height)), new Vector(96, 96));
        bitmap.Render(window);
        var path = Path.Combine(folder, name + ".png");
        bitmap.Save(path);
        logger.LogInformation("Screenshots: {Path} ({Width}x{Height})", path, size.Width, size.Height);
    }
}
