using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DesktopNMS.Core.Demo;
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
internal sealed class ScreenshotTour(string folder, MainViewModel main, IWindowService windows, DemoResponder responder, ILogger logger)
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
        }
        await TabAsync(mainWindow, MainTab.Alerts, "alerts", 3).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.Rules, "alert-rules", 3).ConfigureAwait(true);
        main.Health.SelectedCategory = HealthCategory.Temperature;
        await TabAsync(mainWindow, MainTab.Health, "health", 3).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.Neighbours, "neighbours", 4).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.LogsEvents, "logs", 4).ConfigureAwait(true);
        await TabAsync(mainWindow, MainTab.MapsNetwork, "network-map", 8).ConfigureAwait(true);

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
            await SectionAsync(deviceWindow, () => device.ShowGraph("device_bits"), "device-graphs").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.ShowGraph("device_temperature"), "device-graphs-temperature").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => { device.Graphs.Toggle("PSU 1"); device.Graphs.Toggle("PSU 2"); }, "device-graphs-legend").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => _ = device.Graphs.ShowPortGraphAsync("Te1/1/1", "port_bits"), "review-port-traffic").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.Graphs.IsComparing = true, "review-compare").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.Graphs.TimeRange.ZoomTo(0.35, 0.7), "review-compare-zoomed").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.Graphs.Legend[2].ToggleCommand.Execute(null), "review-compare-hidden").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.Graphs.TimeRange.SetCustomCommand.Execute(null), "review-custom").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => { device.Graphs.TimeRange.SetWeekCommand.Execute(null); _ = device.Graphs.SelectGraphByNameAsync("device_temperature"); }, "review-sensor-no-compare").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => { device.SelectedSection = DeviceDetailSection.Ports; device.SelectedPort = device.Ports.FirstOrDefault(); }, "review-port-panel").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => device.PortGraphs.TimeRange.ZoomTo(0.5, 0.75), "review-port-panel-zoomed").ConfigureAwait(true);
            await SectionAsync(deviceWindow, () => { device.SelectedSection = DeviceDetailSection.Graphs; _ = device.Graphs.ShowPortGraphAsync("Te1/1/1", "port_bits"); }, "review-dark-again").ConfigureAwait(true);
            if (Application.Current is { } app)
            {
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                await SectionAsync(deviceWindow, () => device.Graphs.IsComparing = !device.Graphs.IsComparing, "review-light-a").ConfigureAwait(true);
                await SectionAsync(deviceWindow, () => device.Graphs.IsComparing = !device.Graphs.IsComparing, "review-light-compare").ConfigureAwait(true);
                await SectionAsync(deviceWindow, () => device.SelectedSection = DeviceDetailSection.Ports, "review-light-port-panel").ConfigureAwait(true);
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            }

            device.SelectedSection = DeviceDetailSection.Graphs;
            device.Graphs.IsFullScreen = true;
            await SettleAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(true);
            if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.GetType().Name == "GraphFullScreenWindow") is { } full)
            {
                Save(full, "review-full-screen");
                full.Close();
            }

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
