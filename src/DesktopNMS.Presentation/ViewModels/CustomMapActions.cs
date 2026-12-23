using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One right-click menu entry on a custom map (#784). Plain data rather than
/// menu controls, so the Custom maps tab, a dashboard widget and a map
/// dashboard build the same themed menu, and #331 can add "Ask Intelligence…"
/// to the list in one place. A null <see cref="Run"/> is a separator.
/// </summary>
public sealed record CustomMapMenuItem(string Header, Action? Run)
{
    public static CustomMapMenuItem Separator { get; } = new(string.Empty, null);

    public bool IsSeparator => Run is null;
}

/// <summary>
/// What clicking, double-clicking and right-clicking a live custom map does
/// (#784, #787): open a node's device, ports or graphs, copy its name,
/// follow its link to another map, or open a link's port. Shared by every
/// place a map is shown; each host says what opening another map and
/// editing this one mean there.
/// </summary>
public sealed class CustomMapActions
{
    private readonly CustomMapLiveView _live;
    private readonly ICustomMapStore _store;
    private readonly IWindowService _windows;
    private readonly ISettingsStore _settings;
    private readonly Action<string> _openMap;
    private readonly Action? _editMap;

    /// <param name="openMap">Shows another map by id - in place on the Custom maps tab, or by switching to it from a dashboard.</param>
    /// <param name="editMap">Opens this map for editing; null where that's already where the map is.</param>
    public CustomMapActions(CustomMapLiveView live, ICustomMapStore store, IWindowService windows, ISettingsStore settings, Action<string> openMap, Action? editMap)
    {
        _live = live;
        _store = store;
        _windows = windows;
        _settings = settings;
        _openMap = openMap;
        _editMap = editMap;
    }

    private CustomMapNode? Node(string nodeId) => _live.Map?.Nodes.FirstOrDefault(n => n.Id == nodeId);

    private CustomMapEdge? Edge(string edgeId) => _live.Map?.Edges.FirstOrDefault(e => e.Id == edgeId);

    private bool MapExists(string? mapId) => mapId is not null && _store.List().Any(m => m.Id == mapId);

    /// <summary>Double-click on a node: follow its link to another map, else open its device.</summary>
    public void ActivateNode(string nodeId)
    {
        if (Node(nodeId) is not { } node)
        {
            return;
        }

        if (MapExists(node.LinkedMapId))
        {
            _openMap(node.LinkedMapId!);
        }
        else if (node.DeviceId is { } deviceId)
        {
            _windows.ShowDeviceDetail(deviceId);
        }
    }

    /// <summary>Double-click on a port-linked link: open that port (#784).</summary>
    public void ActivateEdge(string edgeId) => OpenPort(edgeId);

    public void OpenPort(string edgeId)
    {
        if (Edge(edgeId) is { PortId: { } portId } edge && _live.PortOf(edge) is { } port)
        {
            _windows.ShowDevicePort(port.DeviceId, portId);
        }
    }

    public void EditMap() => _editMap?.Invoke();

    /// <summary>A node's menu: its device's pages, its linked map, and copying its name.</summary>
    public IReadOnlyList<CustomMapMenuItem> NodeMenu(string nodeId)
    {
        if (Node(nodeId) is not { } node)
        {
            return [];
        }

        var items = new List<CustomMapMenuItem>();
        if (node.DeviceId is { } deviceId)
        {
            items.Add(new("Open device", () => _windows.ShowDeviceDetail(deviceId)));
            items.Add(new("Open ports", () => _windows.ShowDevicePorts(deviceId)));
            items.Add(new("Open graphs", () => _windows.ShowDeviceGraphs(deviceId)));
        }

        if (MapExists(node.LinkedMapId))
        {
            var linked = node.LinkedMapId!;
            items.Add(new("Open linked map", () => _openMap(linked)));
        }

        var name = _live.NameOf(node, _settings.Current.DeviceNameStyle);
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (items.Count > 0)
            {
                items.Add(CustomMapMenuItem.Separator);
            }

            items.Add(new("Copy name", () => UiPlatform.Clipboard.SetText(name)));
        }

        return items;
    }

    /// <summary>What a node or link is, for asking Intelligence about it (#331): its device, or its port. Null for one that's only drawn.</summary>
    public object? SubjectOf(string? nodeId, string? edgeId)
        => nodeId is not null ? Node(nodeId) is { DeviceId: { } id } node
                ? IntelligenceObjectTargets.Create(new("device", id), _live.NameOf(node, _settings.Current.DeviceNameStyle) ?? "Device") : null
            : edgeId is not null && Edge(edgeId) is { } edge ? _live.PortOf(edge) : null;

    /// <summary>A link's menu: its port, when it has one that has loaded.</summary>
    public IReadOnlyList<CustomMapMenuItem> EdgeMenu(string edgeId) =>
        Edge(edgeId) is { } edge && _live.PortOf(edge) is not null
            ? [new("Open port", () => OpenPort(edgeId))]
            : [];
}
