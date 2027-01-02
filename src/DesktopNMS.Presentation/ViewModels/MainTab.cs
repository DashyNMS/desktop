namespace DesktopNMS.ViewModels;

/// <summary>Which section of the main window is showing.</summary>
public enum MainTab
{
    Dashboard,
    Devices,
    /// <summary>Health → Sensors: readings against their limits.</summary>
    Health,

    /// <summary>Ports → All ports: every device's ports in one table (#129).</summary>
    Ports,

    /// <summary>Ports → Port groups: LibreNMS's groups of ports, and what each carries (#837).</summary>
    PortGroups,

    /// <summary>Routing → BGP: every BGP session on the network (#132).</summary>
    RoutingBgp,

    /// <summary>Routing → OSPF: every OSPF and OSPFv3 neighbour (#132).</summary>
    RoutingOspf,

    /// <summary>Routing → VRFs: every VRF and the interfaces in it (#132).</summary>
    RoutingVrfs,

    /// <summary>Health → Wireless: every wireless device's APs, clients and signal (#130).</summary>
    Wireless,

    Alerts,
    Groups,
    Locations,

    /// <summary>Devices → Dependencies: which devices each one relies on, and where that hasn't been set (#306).</summary>
    Dependencies,

    /// <summary>Devices → Backups: every device's configuration backups, and comparing them (#870).</summary>
    Backups,

    /// <summary>Devices → Vulnerabilities: opt-in firmware CVE matching (#748).</summary>
    Vulnerabilities,

    /// <summary>Ports → Neighbours: what the switches see over LLDP/CDP, and the user's neighbourhoods of it (#55).</summary>
    Neighbours,
    Rules,
    Templates,

    /// <summary>Maps → Network: the LLDP/CDP topology map (issue #56).</summary>
    MapsNetwork,

    /// <summary>Maps → Geographical: locations as pins on a real map.</summary>
    MapsGeographical,

    /// <summary>Maps → Dependencies: every device below the ones it depends on (#308).</summary>
    MapsDependencies,

    /// <summary>Maps → Custom Maps - empty for now.</summary>
    MapsCustom,

    /// <summary>Logs → Graylog: every device's Graylog messages (issue #114).</summary>
    LogsGraylog,

    /// <summary>Logs → Event log: every device's LibreNMS events (#287).</summary>
    LogsEvents,

    /// <summary>Logs → Alert log: every device's alert log (#287).</summary>
    LogsAlerts,

    /// <summary>Intelligence: questions about the network, answered with the user's ChatGPT plan.</summary>
    Intelligence,

    /// <summary>Network Search: find an endpoint by address, network, MAC or name and see where it's connected (#57).</summary>
    NetworkSearch,

    /// <summary>Server → Poller Status: whether LibreNMS's pollers are being heard from and keeping up (#49).</summary>
    ServerPollerStatus,

    /// <summary>Server → Poller Performance: when each device was last polled, and how long it took (#49).</summary>
    ServerPollerPerformance,

    /// <summary>Help: the user guide for this version, read inside the app (#604).</summary>
    Help,
}
