using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>One line of the pane beside a Routing page's table.</summary>
public sealed record RoutingFact(string Label, string Value);

/// <summary>
/// One row on a Routing page (#132), as it was at the last refresh: a BGP
/// session, an OSPF neighbour or a VRF. The pages share one table, so what
/// only some of them have is empty on the others, whose columns leave it out.
/// </summary>
public sealed class RoutingItemViewModel
{
    /// <summary>What tells it's the same row after a refresh.</summary>
    public required int Id { get; init; }

    public required int DeviceId { get; init; }

    public required string DeviceName { get; init; }

    public string? Hostname { get; init; }

    public string? Location { get; init; }

    /// <summary>The peer or neighbour's address, or the VRF's name.</summary>
    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public RoutingCondition Condition { get; init; } = RoutingCondition.Healthy;

    /// <summary>"Established", "Reset recently", "Exchange start". Empty for a VRF, which has no state.</summary>
    public string StateText { get; init; } = string.Empty;

    public bool HasState => StateText.Length > 0;

    public bool IsUp => Condition == RoutingCondition.Healthy;

    public bool IsCritical => Condition == RoutingCondition.Down;

    public bool IsWarning => Condition is RoutingCondition.Attention or RoutingCondition.DeviceDown;

    /// <summary>LibreNMS can't reach the device, or doesn't poll it: the state is the last one it read.</summary>
    public bool IsLastKnown => Condition is RoutingCondition.DeviceDown or RoutingCondition.NotMonitored;

    public string LastKnownText => Condition == RoutingCondition.DeviceDown
        ? "LibreNMS can't reach the device, so these are its last details."
        : "LibreNMS doesn't monitor the device, so these may be out of date.";

    /// <summary>How soon it needs looking at, to sort by.</summary>
    public int StateOrder => (int)Condition;

    /// <summary>What the pane says under the name.</summary>
    public string DetailText => Description.Length > 0 ? $"{Description} · {DeviceName}" : DeviceName;

    public string PeerToolTip => Description.Length > 0 ? $"{Name}\n{Description}" : Name;

    public long RemoteAs { get; init; }

    public string RemoteAsText { get; init; } = string.Empty;

    /// <summary>Seconds, to sort by; 0 when it isn't up.</summary>
    public long UpFor { get; init; }

    public string UpForText { get; init; } = string.Empty;

    public string AsName { get; init; } = string.Empty;

    public string LocalAddress { get; init; } = string.Empty;

    public string VrfName { get; init; } = string.Empty;

    public string LastError { get; init; } = string.Empty;

    public string RouterId { get; init; } = string.Empty;

    public string InterfaceName { get; init; } = string.Empty;

    /// <summary>"OSPF" or "OSPFv3".</summary>
    public string Version { get; init; } = string.Empty;

    public string RouteDistinguisher { get; init; } = string.Empty;

    public long LocalAs { get; init; }

    public string LocalAsText { get; init; } = string.Empty;

    /// <summary>The interfaces in a VRF, or null when they couldn't be read.</summary>
    public IReadOnlyList<string>? Interfaces { get; init; }

    public int InterfaceCount => Interfaces?.Count ?? -1;

    public string InterfaceCountText => Interfaces is null ? "–" : InterfaceCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>A VRF's interfaces could be read, even if it has none.</summary>
    public bool ShowInterfaces => Interfaces is not null;

    public bool HasInterfaces => Interfaces is { Count: > 0 };

    /// <summary>What the pane beside the table says about it. Whatever LibreNMS has no value for is left out.</summary>
    public IReadOnlyList<RoutingFact> Facts { get; init; } = [];

    public string OpenName => $"Open {DeviceName}";

    public bool Matches(string search) =>
        new[] { Name, Description, DeviceName, Hostname, StateText, RemoteAsText, RouterId, InterfaceName, VrfName, RouteDistinguisher, LocalAsText }
            .Concat(Interfaces ?? [])
            .Any(text => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

    internal static IReadOnlyList<RoutingFact> FactsOf(params (string Label, string? Value)[] facts) =>
        facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new RoutingFact(f.Label, f.Value!.Trim())).ToList();
}
