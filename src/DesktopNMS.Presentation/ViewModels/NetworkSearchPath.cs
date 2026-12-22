using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Search;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>One step on the way to an endpoint: the router that knows it, a switch it passes through or plugs into, or the endpoint.</summary>
public sealed class PathStepViewModel(string name, string detail, bool isFirst, Action? open, string? toolTip = null)
{
    public string Name { get; } = name;

    /// <summary>"Gi1/0/19 · access port", "Knows the address (ARP)".</summary>
    public string Detail { get; } = detail;

    /// <summary>The first step has no arrow before it.</summary>
    public bool IsFirst { get; } = isFirst;

    public string? ToolTip { get; } = toolTip;

    /// <summary>Opens the device or port; disabled for an endpoint LibreNMS doesn't monitor, which has nothing to open.</summary>
    public RelayCommand OpenCommand { get; } = new(() => open?.Invoke(), () => open is not null);

    public string AccessibleName => $"{Name}, {Detail}";
}

/// <summary>
/// The way to an endpoint as steps, router to switch to port (#694). Every
/// step is something a source reported: a switch in between appears only when
/// a discovered link ties the port that learned the MAC to the next switch
/// down. A MAC is learned on many uplinks that lead nowhere near it, so the
/// rest stay in Seen on rather than being drawn as part of the way.
/// </summary>
public static class NetworkSearchPath
{
    /// <summary>Whether discovered links could add a switch between the router and the port.</summary>
    public static bool NeedsLinks(EndpointRecord record)
    {
        var current = Current(record);
        return End(current) is { } end && current.Any(l => l.Kind == LocationKind.Uplink && l.DeviceId != end.DeviceId);
    }

    public static IReadOnlyList<PathStepViewModel> Build(EndpointRecord record, string title, IReadOnlyList<NetworkLink>? links, IWindowService windows)
    {
        var own = record.MonitoredDevice?.DeviceId;
        var routers = record.Neighbours.Where(n => n.DeviceId != own).DistinctBy(n => n.DeviceId).ToList();
        var hops = Hops(Current(record), links ?? [], routers.Select(r => r.DeviceId).ToHashSet());
        var steps = new List<PathStepViewModel>();

        // A switch on the way that also routes is one step, not two.
        if (routers.Count > 0 && !routers.Any(r => hops.Any(h => h.Location.DeviceId == r.DeviceId)))
        {
            var router = routers[0];
            steps.Add(new PathStepViewModel(
                EndpointViewModel.DeviceName(router.Device, router.DeviceId),
                "Knows the address (ARP)" + OneOf(routers.Count),
                isFirst: true,
                () => windows.ShowDeviceDetail(router.DeviceId),
                routers.Count > 1 ? "Also known to " + string.Join(", ", routers.Skip(1).Select(r => EndpointViewModel.DeviceName(r.Device, r.DeviceId))) : "Open this router"));
        }

        foreach (var (location, others) in hops)
        {
            var kind = location.Kind switch
            {
                LocationKind.Uplink => "uplink" + OneOf(others.Count + 1),
                LocationKind.Shared => "shared access port" + OneOf(others.Count + 1),
                _ => "access port" + OneOf(others.Count + 1),
            };
            var routes = routers.Any(r => r.DeviceId == location.DeviceId) ? " · knows the address (ARP)" : string.Empty;
            steps.Add(new PathStepViewModel(
                EndpointViewModel.DeviceName(location.Device, location.DeviceId),
                $"{PortName(location)} · {kind}{routes}",
                steps.Count == 0,
                () => windows.ShowDevicePort(location.DeviceId, location.PortId),
                others.Count > 0 ? (location.Kind == LocationKind.Uplink ? "Also linked through " : "Also found on ") + string.Join(", ", others.Select(o => $"{EndpointViewModel.DeviceName(o.Device, o.DeviceId)} {PortName(o)}")) : "Open this port and its graphs"));
        }

        var vendor = record.Macs.FirstOrDefault(m => !m.IsStale)?.Vendor;
        steps.Add(new PathStepViewModel(
            record.MonitoredDevice is { } device ? EndpointViewModel.DeviceName(device, device.DeviceId) : record.Names.Count > 0 ? record.Names[0] : title,
            (own is null ? "Endpoint" : "Monitored device") + (string.IsNullOrWhiteSpace(vendor) ? string.Empty : " · " + vendor),
            steps.Count == 0,
            own is { } id ? () => windows.ShowDeviceDetail(id) : null,
            own is null ? null : "Open this device"));
        return steps;
    }

    /// <summary>Where it's seen now, leaving out its own ports when it's a monitored switch.</summary>
    private static List<EndpointLocation> Current(EndpointRecord record)
        => record.Locations.Where(l => !l.IsStale && l.DeviceId != record.MonitoredDevice?.DeviceId).ToList();

    /// <summary>The port it plugs into, or failing that the closest one that saw it pass.</summary>
    private static EndpointLocation? End(List<EndpointLocation> current)
        => current.FirstOrDefault(l => l.Kind != LocationKind.Uplink) ?? current.FirstOrDefault();

    /// <summary>The port at the end and the linked switches above it, furthest first, each with any others just as close.</summary>
    private static List<(EndpointLocation Location, IReadOnlyList<EndpointLocation> Others)> Hops(
        List<EndpointLocation> current, IReadOnlyList<NetworkLink> links, HashSet<int> routers)
    {
        var hops = new List<(EndpointLocation Location, IReadOnlyList<EndpointLocation> Others)>();
        if (End(current) is not { } end)
        {
            return hops;
        }

        // A host on several access ports ends at the first, which says how many there are.
        hops.Add((end, end.Kind == LocationKind.Uplink ? []
            : current.Where(l => l.Kind != LocationKind.Uplink).DistinctBy(l => (l.DeviceId, l.PortId)).Skip(1).ToList()));
        var visited = new HashSet<int> { end.DeviceId };
        while (!routers.Contains(hops[0].Location.DeviceId))
        {
            var below = hops[0].Location.DeviceId;
            var above = current
                .Where(l => l.Kind == LocationKind.Uplink && l.Mac == end.Mac && !visited.Contains(l.DeviceId)
                            && links.Any(k => k.Active
                                              && ((k.LocalPortId == l.PortId && k.RemoteDeviceId == below)
                                                  || (k.LocalDeviceId == below && k.RemotePortId == l.PortId))))
                .DistinctBy(l => l.DeviceId)
                .OrderByDescending(l => routers.Contains(l.DeviceId))
                .ToList();
            if (above.Count == 0)
            {
                break;
            }

            hops.Insert(0, (above[0], above.Skip(1).ToList()));
            visited.UnionWith(above.Select(l => l.DeviceId));
        }

        return hops;
    }

    private static string PortName(EndpointLocation location)
        => location.Port?.DisplayName ?? $"Port {location.PortId.ToString(CultureInfo.InvariantCulture)}";

    private static string OneOf(int count) => count > 1 ? $" (1 of {count.ToString(CultureInfo.CurrentCulture)})" : string.Empty;
}
