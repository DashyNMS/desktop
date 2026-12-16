using System;
using System.Collections.Generic;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>
/// A custom map node's live state (#783), worst last so the worst of several
/// can be taken with <see cref="Math.Max(int, int)"/>. <see cref="None"/> is
/// a node with nothing to report - unlinked, or kept in its own colours.
/// </summary>
public enum CustomMapNodeStatus
{
    None,

    /// <summary>Disabled, ignored, or not (yet) in the device list - grey, with a dashed outline.</summary>
    Unknown,

    Up,

    /// <summary>Under a maintenance window: down doesn't count as down.</summary>
    Maintenance,

    /// <summary>Up, but rebooted within <see cref="CustomMapStatus.RecentRebootSeconds"/>.</summary>
    Warning,

    Down,
}

/// <summary>
/// Works out a node's status from the device list (#783): its device's state,
/// and for a node that links to another map, the worst state on that map and
/// any map it links to in turn. Kept apart from the view model so the
/// Custom maps tab, the dashboard widget and map dashboards all agree.
/// </summary>
public static class CustomMapStatus
{
    /// <summary>LibreNMS's own uptime_warning default: a device up for less than a day shows amber.</summary>
    public const long RecentRebootSeconds = 86_400;

    /// <summary>
    /// The fill, border and text colours for each status. Fixed rather than
    /// themed, as node colours are: nodes sit on the map's own background,
    /// which doesn't follow the app's theme, so light fills with dark text
    /// read on both.
    /// </summary>
    public static CustomMapNodeVisual Style(CustomMapNodeStatus status) => status switch
    {
        CustomMapNodeStatus.Up => new("#DFF3E4", "#2E9E4F", "#14532D", status),
        CustomMapNodeStatus.Down => new("#FFDDDD", "#D93636", "#7F1D1D", status),
        CustomMapNodeStatus.Maintenance => new("#DCE8FF", "#2F6FDB", "#1E3A8A", status),
        CustomMapNodeStatus.Warning => new("#FFF1CC", "#A36F00", "#6B4200", status),
        _ => new("#EEEEEE", "#8A9096", "#3C4043", status),
    };

    /// <summary>The status of one device, or <see cref="CustomMapNodeStatus.Unknown"/> when it isn't in the list.</summary>
    public static CustomMapNodeStatus OfDevice(Device? device, IReadOnlySet<int> maintenance)
    {
        if (device is null)
        {
            return CustomMapNodeStatus.Unknown;
        }

        return device.State switch
        {
            DeviceState.Disabled or DeviceState.Ignored => CustomMapNodeStatus.Unknown,
            _ when maintenance.Contains(device.DeviceId) => CustomMapNodeStatus.Maintenance,
            DeviceState.Down => CustomMapNodeStatus.Down,
            DeviceState.Up when device.ReportedUptime is > 0 and < RecentRebootSeconds => CustomMapNodeStatus.Warning,
            DeviceState.Up => CustomMapNodeStatus.Up,
            _ => CustomMapNodeStatus.Unknown,
        };
    }

    /// <summary>
    /// The status <paramref name="node"/> shows on <paramref name="map"/>:
    /// <see cref="CustomMapNodeStatus.None"/> unless the map and the node use
    /// status colours, otherwise the worse of its device and its linked map.
    /// <paramref name="loadMap"/> reads another map by id (null when it's gone).
    /// </summary>
    public static CustomMapNodeStatus OfNode(
        CustomMapDocument map,
        CustomMapNode node,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlySet<int> maintenance,
        Func<string, CustomMapDocument?> loadMap)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(node);
        return map.UsesStatusColours(node) ? Live(map.Id, node, devices, maintenance, loadMap) : CustomMapNodeStatus.None;
    }

    /// <summary>
    /// The state <paramref name="node"/> stands for, whether or not it's drawn
    /// in status colours - what its tooltip says. <paramref name="mapId"/> is
    /// the map it's on, so a link back to that map isn't followed.
    /// </summary>
    public static CustomMapNodeStatus Live(
        string mapId,
        CustomMapNode node,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlySet<int> maintenance,
        Func<string, CustomMapDocument?> loadMap)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Of(node, devices, maintenance, loadMap, new HashSet<string>(StringComparer.Ordinal) { mapId });
    }

    /// <summary>
    /// The worst status of anything on <paramref name="mapId"/>, following
    /// links into nested maps. <paramref name="visited"/> stops a map that
    /// links back to itself, directly or round a loop, from recursing forever.
    /// </summary>
    private static CustomMapNodeStatus OfMap(
        string mapId,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlySet<int> maintenance,
        Func<string, CustomMapDocument?> loadMap,
        HashSet<string> visited)
    {
        if (!visited.Add(mapId) || loadMap(mapId) is not { } linked)
        {
            return CustomMapNodeStatus.None;
        }

        var worst = CustomMapNodeStatus.None;
        foreach (var node in linked.Nodes)
        {
            worst = Worse(worst, Of(node, devices, maintenance, loadMap, visited));
        }

        return worst;
    }

    private static CustomMapNodeStatus Of(
        CustomMapNode node,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlySet<int> maintenance,
        Func<string, CustomMapDocument?> loadMap,
        HashSet<string> visited)
    {
        var status = node.DeviceId is { } id ? OfDevice(devices.GetValueOrDefault(id), maintenance) : CustomMapNodeStatus.None;
        if (node.LinkedMapId is { } linked)
        {
            var nested = OfMap(linked, devices, maintenance, loadMap, visited);

            // A linked map with nothing on it to report is unknown, not up.
            status = Worse(status, nested == CustomMapNodeStatus.None && node.DeviceId is null ? CustomMapNodeStatus.Unknown : nested);
        }

        return status;
    }

    private static CustomMapNodeStatus Worse(CustomMapNodeStatus a, CustomMapNodeStatus b) => (CustomMapNodeStatus)Math.Max((int)a, (int)b);

    /// <summary>What a tooltip or the details panel says for <paramref name="status"/>.</summary>
    public static string Describe(CustomMapNodeStatus status, Device? device) => status switch
    {
        CustomMapNodeStatus.Up => "Up",
        CustomMapNodeStatus.Down => "Down",
        CustomMapNodeStatus.Maintenance => "In maintenance",
        CustomMapNodeStatus.Warning => device is null ? "A device on the linked map rebooted in the last day" : "Up, rebooted in the last day",
        CustomMapNodeStatus.Unknown => device?.State switch
        {
            DeviceState.Disabled => "Disabled",
            DeviceState.Ignored => "Ignored",
            _ => "Unknown",
        },
        _ => string.Empty,
    };
}
