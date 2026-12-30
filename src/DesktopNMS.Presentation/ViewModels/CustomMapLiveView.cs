using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The device list every live custom map draws from: the latest poll, kept
/// once for the whole app (#787) so a map widget added to a dashboard shows
/// status at once instead of waiting for the next poll, and several maps on
/// screen don't each keep their own copy.
/// </summary>
public sealed class CustomMapLiveSource : IDisposable
{
    private readonly DeviceMonitor _monitor;
    private readonly ISessionService _session;
    private readonly IUiDispatcher _dispatcher;
    private bool _hasPolled;

    public CustomMapLiveSource(DeviceMonitor monitor, ISessionService session)
    {
        _monitor = monitor;
        _session = session;
        _dispatcher = UiThread.Dispatcher;
        _monitor.Polled += OnPolled;
        _session.StateChanged += OnSessionStateChanged;
    }

    /// <summary>Raised on the UI thread when a poll lands or the session ends.</summary>
    public event EventHandler? Changed;

    public IReadOnlyDictionary<int, Device> Devices { get; private set; } = new Dictionary<int, Device>();

    public IReadOnlySet<int> Maintenance { get; private set; } = new HashSet<int>();

    public bool IsConnected => _session.IsConnected;

    /// <summary>
    /// Goes up whenever the session changes - sign-out, sign-in or another
    /// server - so data read under one connection is never shown under the
    /// next, even from a request that finished just as it changed.
    /// </summary>
    public int Connection { get; private set; }

    /// <summary>Starts polling if nothing has yet, and asks for a poll when there's no device list to show.</summary>
    public void EnsureRunning()
    {
        _monitor.Start();
        if (!_hasPolled)
        {
            _monitor.RequestRefresh();
        }
    }

    public void RequestRefresh() => _monitor.RequestRefresh();

    private void OnPolled(object? sender, DevicePollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        _dispatcher.InvokeAsync(() =>
        {
            _hasPolled = true;
            Devices = result.Devices.GroupBy(d => d.DeviceId).ToDictionary(g => g.Key, g => g.First());
            Maintenance = result.DeviceIdsUnderMaintenance;
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        // Another connection's devices are not this one's: start again either way.
        Connection++;
        _hasPolled = false;
        Devices = new Dictionary<int, Device>();
        Maintenance = new HashSet<int>();

        Changed?.Invoke(this, EventArgs.Empty);
    });

    public void Dispose()
    {
        _monitor.Polled -= OnPolled;
        _session.StateChanged -= OnSessionStateChanged;
    }
}

/// <summary>What a pointer resting on a node or link shows (#784).</summary>
public sealed record CustomMapHoverText(string Title, string Detail);

/// <summary>
/// One live custom map (#787): the map, its port traffic, and how every node
/// and link should look right now. Shared by the Custom maps tab, the
/// dashboard's Custom map widget and full-page map dashboards, so all three
/// colour, label and describe a map the same way. Port traffic is re-read at
/// most every <see cref="PortRefreshInterval"/> while the map is shown.
/// </summary>
public sealed class CustomMapLiveView : ObservableObject, IDisposable
{
    /// <summary>Port traffic is re-read at most this often while a map with port-linked links is showing.</summary>
    public static readonly TimeSpan PortRefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>Colour of a link with no port - just a line.</summary>
    private const string PlainLinkColour = "#7D8590";

    private readonly CustomMapLiveSource _source;
    private readonly ICustomMapStore _store;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly Dictionary<int, Port> _ports = new();
    private readonly Dictionary<int, IReadOnlyList<Port>> _portsByDevice = new();
    private readonly Dictionary<string, CustomMapNodeStatus> _statuses = new();

    /// <summary>The last change of each node's status, kept across redraws so one part-way through carries on.</summary>
    private readonly Dictionary<string, CustomMapStatusChange> _changes = new();

    /// <summary>The map whose statuses are from LibreNMS, so the next difference is a change rather than the first load.</summary>
    private CustomMapDocument? _statusesOf;
    private CustomMapDocument? _map;
    private CustomMapVisuals _visuals = CustomMapVisuals.Empty;
    private DateTimeOffset _portsFetchedAt;
    private bool _isFetchingPorts;
    private bool _isEditing;
    private bool _showLabels = true;
    private bool _maskLabels;
    private bool _isActive;
    private int _connection;

    public CustomMapLiveView(CustomMapLiveSource source, ICustomMapStore store, ILibreNmsClient client, ILogger logger)
    {
        _source = source;
        _store = store;
        _client = client;
        _logger = logger;
        _source.Changed += OnSourceChanged;
    }

    /// <summary>The map shown. Setting it redraws at once and fetches its ports.</summary>
    public CustomMapDocument? Map
    {
        get => _map;
        set
        {
            if (!ReferenceEquals(_map, value))
            {
                _map = value;
                _portsFetchedAt = default;
                OnPropertyChanged();
                Rebuild();
                _ = RefreshPortsAsync(force: true);
            }
        }
    }

    public CustomMapVisuals Visuals
    {
        get => _visuals;
        private set => SetProperty(ref _visuals, value);
    }

    /// <summary>While editing, nodes keep their own colours so their styling can be seen and set.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (SetProperty(ref _isEditing, value))
            {
                Rebuild();
            }
        }
    }

    /// <summary>Off leaves just the shapes and colours - a compact dashboard tile (#787).</summary>
    public bool ShowLabels
    {
        get => _showLabels;
        set
        {
            if (SetProperty(ref _showLabels, value))
            {
                Rebuild();
            }
        }
    }

    /// <summary>
    /// Screenshot mode (#784): node names become "Node 1", "Node 2" … and
    /// link labels are dropped, so a map can be shared without naming
    /// devices. Traffic figures stay.
    /// </summary>
    public bool MaskLabels
    {
        get => _maskLabels;
        set
        {
            if (SetProperty(ref _maskLabels, value))
            {
                Rebuild();
            }
        }
    }

    /// <summary>Port traffic is only fetched while the map is on screen - a map on a dashboard that isn't shown costs nothing.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetProperty(ref _isActive, value) && value)
            {
                _source.EnsureRunning();
                _ = RefreshPortsAsync(force: false);
            }
        }
    }

    public Device? DeviceOf(CustomMapNode node) => node.DeviceId is { } id ? _source.Devices.GetValueOrDefault(id) : null;

    public Port? PortOf(CustomMapEdge edge) => edge.PortId is { } id ? _ports.GetValueOrDefault(id) : null;

    public IReadOnlyDictionary<int, Device> Devices => _source.Devices;

    public IReadOnlySet<int> Maintenance => _source.Maintenance;

    /// <summary>Ports already read for <paramref name="deviceId"/> - for the link editor's Port picker.</summary>
    public IReadOnlyList<Port>? PortsOf(int deviceId) => _portsByDevice.GetValueOrDefault(deviceId);

    public CustomMapNodeStatus StatusOf(string nodeId) => _statuses.GetValueOrDefault(nodeId);

    /// <summary>The name a node shows: its device's name in the user's style, or its own label.</summary>
    public string NameOf(CustomMapNode node, Core.Configuration.DeviceNameStyle style)
    {
        if (_maskLabels)
        {
            return MaskedName(node);
        }

        return DeviceOf(node) is { } device ? style.Resolve(device, device.Hostname) : node.Label;
    }

    /// <summary>The tooltip for a node: its name and live state (#784).</summary>
    public CustomMapHoverText? DescribeNode(string nodeId, Core.Configuration.DeviceNameStyle style)
    {
        if (_map?.Nodes.FirstOrDefault(n => n.Id == nodeId) is not { } node)
        {
            return null;
        }

        var device = DeviceOf(node);
        var status = CustomMapStatus.Live(_map.Id, node, _source.Devices, _source.Maintenance, _store.Load);
        // The device's own wording only when the state is its own, not a linked map's.
        var own = device is not null && CustomMapStatus.OfDevice(device, _source.Maintenance) == status ? device : null;
        var detail = status != CustomMapNodeStatus.None
            ? CustomMapStatus.Describe(status, own)
            : string.Empty;

        if (node.LinkedMapId is { } linked)
        {
            var mapName = _store.List().FirstOrDefault(m => m.Id == linked)?.Name;
            var opens = mapName is null ? "Links to a map that no longer exists"
                : _maskLabels ? "Opens another map"
                : $"Opens {mapName}";
            detail = string.IsNullOrEmpty(detail) ? opens : $"{detail} · {opens}";
        }

        return new CustomMapHoverText(NameOf(node, style), string.IsNullOrEmpty(detail) ? "No device" : detail);
    }

    /// <summary>The tooltip for a port-linked link: the port, its speed and live traffic each way (#784). Null for a plain line.</summary>
    public CustomMapHoverText? DescribeEdge(string edgeId)
    {
        if (_map?.Edges.FirstOrDefault(e => e.Id == edgeId) is not { PortId: not null } edge)
        {
            return null;
        }

        if (PortOf(edge) is not { } port)
        {
            return new CustomMapHoverText("Port not loaded yet", "Traffic shows once the port has been read");
        }

        var name = _maskLabels ? "Port" : port.DisplayName;
        var speed = port.IfSpeed is > 0 ? LinkUtilisation.Rate(port.IfSpeed) : "speed unknown";
        if (!port.IsUp)
        {
            return new CustomMapHoverText(name, $"{speed} · Down");
        }

        var inBps = port.IfInOctetsRate * 8;
        var outBps = port.IfOutOctetsRate * 8;
        return new CustomMapHoverText(name, $"{speed} · In {RateAndPercent(inBps, port.IfSpeed)} · Out {RateAndPercent(outBps, port.IfSpeed)}");
    }

    private static string RateAndPercent(double? bps, long? speed)
    {
        var percent = LinkUtilisation.Percent(bps, speed);
        return percent >= 0 ? $"{LinkUtilisation.Rate(bps)} ({percent:0}%)" : LinkUtilisation.Rate(bps);
    }

    /// <summary>Re-reads devices and ports now - the Refresh command.</summary>
    public Task RefreshAsync()
    {
        _source.RequestRefresh();
        return RefreshPortsAsync(force: true);
    }

    /// <summary>Reads ports for these devices now, whatever the map shows - for the link editor's Port picker.</summary>
    public Task LoadPortsAsync(IReadOnlyList<int> deviceIds) => FetchPortsAsync(deviceIds);

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (_connection != _source.Connection)
        {
            _connection = _source.Connection;
            _ports.Clear();
            _portsByDevice.Clear();
            _portsFetchedAt = default;
        }

        Rebuild();
        if (_isActive)
        {
            _ = RefreshPortsAsync(force: false);
        }
    }

    /// <summary>Re-reads traffic for every device with a port-linked link on the map - at most every <see cref="PortRefreshInterval"/> unless forced.</summary>
    public async Task RefreshPortsAsync(bool force = true)
    {
        // Off screen nothing is read, even when forced: being shown reads what's needed then.
        if (_map is null || _isFetchingPorts || !_source.IsConnected || !_isActive)
        {
            return;
        }

        if (!force && DateTimeOffset.Now - _portsFetchedAt < PortRefreshInterval)
        {
            return;
        }

        var nodes = _map.Nodes.ToDictionary(n => n.Id);
        var deviceIds = _map.Edges
            .Where(e => e.PortId is not null)
            .SelectMany(e => new[] { nodes.GetValueOrDefault(e.Node1Id)?.DeviceId, nodes.GetValueOrDefault(e.Node2Id)?.DeviceId })
            .OfType<int>()
            .Distinct()
            .ToList();

        if (_map.Edges.All(e => e.PortId is null))
        {
            return;
        }

        var fetched = _map;
        var current = await FetchPortsAsync(deviceIds).ConfigureAwait(true) && await FetchOtherPortsAsync(fetched).ConfigureAwait(true);

        // The map or the connection may have changed while these were read;
        // its own refresh was turned away meanwhile, so read again now
        // rather than wait 30 s.
        if (!current || !ReferenceEquals(fetched, _map))
        {
            _ = RefreshPortsAsync(force: true);
            return;
        }

        _portsFetchedAt = DateTimeOffset.Now;
        Rebuild();
    }

    /// <summary>False when the connection changed while reading, and the results were thrown away.</summary>
    private async Task<bool> FetchPortsAsync(IReadOnlyList<int> deviceIds)
    {
        _isFetchingPorts = true;
        var connection = _source.Connection;
        try
        {
            // A few at a time - one call per device, like the Ports tab.
            foreach (var batch in deviceIds.Chunk(4))
            {
                var results = await Task.WhenAll(batch.Select(FetchOneAsync)).ConfigureAwait(true);
                if (connection != _source.Connection)
                {
                    // Read under a connection that has since gone: not this server's ports.
                    return false;
                }

                foreach (var (id, ports) in results)
                {
                    if (ports is null)
                    {
                        continue;
                    }

                    _portsByDevice[id] = ports;
                    foreach (var port in ports)
                    {
                        _ports[port.PortId] = port;
                    }
                }
            }

            return true;
        }
        finally
        {
            _isFetchingPorts = false;
        }
    }

    /// <summary>
    /// Reads the links' ports that aren't on either end's device (#786), one
    /// by one: the map holds only a port's id, so there's no device to ask.
    /// False when the connection changed while reading.
    /// </summary>
    private async Task<bool> FetchOtherPortsAsync(CustomMapDocument map)
    {
        var devices = map.Nodes.ToDictionary(n => n.Id, n => n.DeviceId);
        var portIds = map.Edges
            .Where(e => e.PortId is { } id
                && (!_ports.TryGetValue(id, out var known)
                    || (known.DeviceId != devices.GetValueOrDefault(e.Node1Id) && known.DeviceId != devices.GetValueOrDefault(e.Node2Id))))
            .Select(e => e.PortId!.Value)
            .Distinct()
            .ToList();
        if (portIds.Count == 0)
        {
            return true;
        }

        _isFetchingPorts = true;
        var connection = _source.Connection;
        try
        {
            foreach (var batch in portIds.Chunk(4))
            {
                var ports = await Task.WhenAll(batch.Select(FetchPortAsync)).ConfigureAwait(true);
                if (connection != _source.Connection)
                {
                    return false;
                }

                foreach (var (id, read, port) in ports)
                {
                    if (port is not null)
                    {
                        _ports[id] = port;
                    }
                    else if (read)
                    {
                        // Gone from LibreNMS: its last traffic isn't live any more. A failed read keeps it, as for a device's ports.
                        _ports.Remove(id);
                    }
                }
            }

            return true;
        }
        finally
        {
            _isFetchingPorts = false;
        }
    }

    private async Task<(int Id, bool Read, Port? Port)> FetchPortAsync(int portId)
    {
        try
        {
            return (portId, true, await _client.Ports.GetAsync(portId).ConfigureAwait(false));
        }
        catch (LibreNmsApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return (portId, true, null);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load port {PortId} on a custom map", portId);
            return (portId, false, null);
        }
    }

    private async Task<(int Id, IReadOnlyList<Port>? Ports)> FetchOneAsync(int deviceId)
    {
        try
        {
            return (deviceId, await _client.Ports.ListForDeviceAsync(deviceId).ConfigureAwait(false));
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load ports for device {DeviceId} on a custom map", deviceId);
            return (deviceId, null);
        }
    }

    /// <summary>
    /// Works out how every node and link should look now (#783): a node
    /// linked to a device or another map takes its status colours unless the
    /// map or the node keeps its own; a port-linked link colours each half by
    /// that direction's utilisation, or dark red if its device or port is
    /// down. Call after changing the map in place (an edit).
    /// </summary>
    public void Rebuild()
    {
        var before = new Dictionary<string, CustomMapNodeStatus>(_statuses);
        _statuses.Clear();
        if (_map is null)
        {
            _statusesOf = null;
            Visuals = CustomMapVisuals.Empty;
            return;
        }

        var devices = _source.Devices;
        var isNews = ReferenceEquals(_statusesOf, _map) && !_isEditing && devices.Count > 0;
        _statusesOf = !_isEditing && devices.Count > 0 ? _map : null;
        if (!isNews)
        {
            _changes.Clear();
        }

        var nodeVisuals = new Dictionary<string, CustomMapNodeVisual>();

        for (var i = 0; i < _map.Nodes.Count; i++)
        {
            var node = _map.Nodes[i];
            var label = !_showLabels ? string.Empty : _maskLabels ? MaskedName(node) : node.Label;
            var status = _isEditing ? CustomMapNodeStatus.None : CustomMapStatus.OfNode(_map, node, devices, _source.Maintenance, _store.Load);
            _statuses[node.Id] = status;
            if (isNews && before.GetValueOrDefault(node.Id) is var was && was != status)
            {
                // A node changed by hand to stop or start following a device hasn't changed status.
                if (was == CustomMapNodeStatus.None || status == CustomMapNodeStatus.None)
                {
                    _changes.Remove(node.Id);
                }
                else
                {
                    _changes[node.Id] = new CustomMapStatusChange(was, status);
                }
            }

            nodeVisuals[node.Id] = status == CustomMapNodeStatus.None
                ? new CustomMapNodeVisual(node.BackgroundColour, node.BorderColour, node.TextColour, Label: label)
                : CustomMapStatus.Style(status) with { Label = label, Change = _changes.GetValueOrDefault(node.Id) };
        }

        var edgeVisuals = new Dictionary<string, CustomMapEdgeVisual>();
        foreach (var edge in _map.Edges)
        {
            edgeVisuals[edge.Id] = EdgeVisual(edge, devices);
        }

        Visuals = new CustomMapVisuals(nodeVisuals, edgeVisuals);
    }

    private string MaskedName(CustomMapNode node) => "Node " + ((_map?.Nodes.IndexOf(node) ?? 0) + 1);

    private CustomMapEdgeVisual EdgeVisual(CustomMapEdge edge, IReadOnlyDictionary<int, Device> devices)
    {
        var label = !_showLabels || _maskLabels ? string.Empty : edge.Label;
        if (edge.PortId is not { } portId || !_ports.TryGetValue(portId, out var port))
        {
            var width = edge.FixedWidth ?? 1.5;
            var colour = edge.PortId is null ? PlainLinkColour : LinkUtilisation.UnknownColour;
            return new CustomMapEdgeVisual(colour, colour, width, width, label, string.Empty);
        }

        var legend = _map!.Legend.Colours;
        var speedWidth = edge.FixedWidth ?? LinkUtilisation.Width(port.IfSpeed);

        var deviceDown = devices.TryGetValue(port.DeviceId, out var device) && device.State == DeviceState.Down;
        if (deviceDown || !port.IsUp)
        {
            var down = legend?.GetValueOrDefault("-2") ?? LinkUtilisation.DownColour;
            return new CustomMapEdgeVisual(down, down, speedWidth, speedWidth, label, string.Empty);
        }

        // LibreNMS: "from" (node 1's half) is the port's outbound traffic,
        // "to" its inbound - swapped when the link is reversed.
        var outBps = port.IfOutOctetsRate * 8;
        var inBps = port.IfInOctetsRate * 8;
        var (fromBps, toBps) = edge.Reverse ? (inBps, outBps) : (outBps, inBps);

        var fromPct = LinkUtilisation.Percent(fromBps, port.IfSpeed);
        var toPct = LinkUtilisation.Percent(toBps, port.IfSpeed);

        return new CustomMapEdgeVisual(
            LinkUtilisation.Colour(fromPct, legend),
            LinkUtilisation.Colour(toPct, legend),
            speedWidth,
            speedWidth,
            _showLabels ? HalfLabel(edge, fromPct, fromBps, label) : string.Empty,
            _showLabels ? HalfLabel(edge, toPct, toBps, string.Empty) : string.Empty);
    }

    private static string HalfLabel(CustomMapEdge edge, double percent, double? bps, string extra)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(extra))
        {
            parts.Add(extra);
        }

        if (edge.ShowPercent && percent >= 0)
        {
            parts.Add($"{percent:0}%");
        }

        if (edge.ShowBps && bps is not null)
        {
            parts.Add(LinkUtilisation.Rate(bps));
        }

        return string.Join("  ", parts);
    }

    public void Dispose() => _source.Changed -= OnSourceChanged;
}
