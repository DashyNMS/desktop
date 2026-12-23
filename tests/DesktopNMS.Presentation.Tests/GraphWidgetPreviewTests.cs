using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class GraphWidgetPreviewTests
{
    [Theory]
    [InlineData("missing", null, null)]
    [InlineData("device_uptime", "missing", null)]
    [InlineData("missing", "eth0", null)]
    [InlineData("device_uptime", null, "GetSvgAsync")]
    [InlineData("port_errors", "eth0", "GetPortSvgAsync")]
    public void Preview_only_fetches_the_requested_graph(string name, string? port, string? expectedRequest)
    {
        var requests = new List<string>();
        var graphs = Proxy<IGraphsApi>(method =>
        {
            if (method is "GetSvgAsync" or "GetPortSvgAsync")
            {
                requests.Add(method);
                return Task.FromResult("<svg/>");
            }
            return Task.FromResult<IReadOnlyList<GraphType>>(method == "ListAsync" ? [new() { Name = "device_uptime" }] : []);
        });
        var ports = Proxy<IPortsApi>(_ => Task.FromResult<IReadOnlyList<Port>>([new() { IfName = "eth0" }]));
        var client = Proxy<ILibreNmsClient>(method => method switch { "get_Graphs" => graphs, "get_Ports" => ports, _ => null });
        var settings = Proxy<ISettingsStore>(_ => new AppSettings());
        var session = Proxy<IConnectionState>();
        var cache = Proxy<IDeviceCache>();
        using var alerts = new AlertMonitor(client, session, settings, Proxy<INotificationStateStore>(), cache, NullLogger<AlertMonitor>.Instance);
        using var devices = new DeviceMonitor(client, session, settings, cache, alerts, Proxy<IAppActivity>(), NullLogger<DeviceMonitor>.Instance);
        var model = new DashboardWidget { WidgetType = "Graph", GraphDeviceId = 1, GraphName = name, GraphPortIfName = port };
        using var widget = new GraphWidgetViewModel(Proxy<IDashboardLayoutService>(), model, devices, client, NullLogger.Instance, (_, _) => { }, preview: true);

        Assert.False(widget.ShowSetupPrompt);
        Assert.False(widget.IsLoading);
        if (expectedRequest is null)
        {
            Assert.Empty(requests);
            Assert.Contains("missing", widget.ErrorMessage);
            Assert.Null(widget.SelectedGraph);
            Assert.Null(widget.Svg);
            Assert.Null(widget.IntelligenceSubject?.Attachment);
        }
        else
        {
            Assert.Equal(expectedRequest, Assert.Single(requests));
            Assert.Equal(name, widget.SelectedGraph?.Name);
            Assert.Equal(port, widget.SelectedSource?.IfName);
            Assert.NotNull(widget.Svg);
            Assert.Equal(name, widget.IntelligenceSubject?.Attachment?.Fields["graph_type"]);
        }
    }

    private static T Proxy<T>(Func<string, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<string, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler?.Invoke(method!.Name)
            ?? (method!.ReturnType == typeof(bool) ? false : null);
    }
}
