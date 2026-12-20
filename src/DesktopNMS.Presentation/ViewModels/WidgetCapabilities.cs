using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.ViewModels;

/// <summary>A widget's readable size in grid cells: the smallest it stays useful at, and the size it's best at.</summary>
public readonly record struct WidgetSizing(int MinColumns, int MinRows, int Columns, int Rows)
{
    /// <summary>Clamped so a minimum never exceeds what the grid accepts or the preferred size.</summary>
    public static WidgetSizing Of(int minColumns, int minRows, int columns, int rows)
    {
        minColumns = Math.Max(DashboardWidget.MinColumnSpan, minColumns);
        minRows = Math.Max(DashboardWidget.MinRowSpan, minRows);
        return new(minColumns, minRows, Math.Max(minColumns, columns), Math.Max(minRows, rows));
    }
}

/// <summary>
/// What one built-in widget can do (#763): the picker's name, description
/// and filing, and the detail Intelligence needs to choose it over a custom
/// widget - its monitoring purpose, whether it is live or historical, its
/// options and their valid values, whether it takes a Spotlight, the IDs it
/// needs, and its readable size. One table, so the picker, the widgets and
/// generation never disagree, and adding a widget never means rewriting the prompt.
/// </summary>
public sealed record WidgetCapability(
    string Kind,
    string Name,
    string Description,
    string Category,
    WidgetPreviewKind Preview,
    string Purpose,
    string Data,
    bool AllowsSeveral,
    bool Spotlight,
    IReadOnlyDictionary<string, string> Options,
    IReadOnlyList<string> Requires,
    WidgetSizing Sizing,
    string? Feature = null)
{
    /// <summary>Features a capability can depend on; one that's off or not set up leaves the widget out of generation.</summary>
    public const string GraylogFeature = "graylog";

    public const string PinnedDevicesFeature = "pinnedDevices";

    private static readonly Dictionary<string, string> None = new();

    /// <summary>Every built-in widget, in the picker's order.</summary>
    public static IReadOnlyList<WidgetCapability> All { get; } =
    [
        new(DashboardWidgetTypes.Alerts, "Active alerts", "A live feed of active alerts", "Alerts", WidgetPreviewKind.List,
            "Active incidents, worst first, one row per device and rule; a row opens the device", "live", true, true,
            new Dictionary<string, string> { ["critical"] = "boolean, show critical", ["warning"] = "boolean, show warning", ["acknowledged"] = "boolean, include acknowledged" },
            [], WidgetSizing.Of(10, 6, 12, 8)),
        new(DashboardWidgetTypes.AlertsGauge, "Alert totals", "Critical and warning counts at a glance", "Alerts", WidgetPreviewKind.Gauges,
            "Counts of unacknowledged critical, unacknowledged warning and acknowledged alerts as rings", "live", true, true,
            None, [], WidgetSizing.Of(8, 6, 10, 6)),
        new(DashboardWidgetTypes.DeviceStatus, "Device status", "Up, down, maintenance and disabled counts", "Devices", WidgetPreviewKind.Tiles,
            "Availability totals: up, down, maintenance and disabled device counts as rings", "live", true, true,
            None, [], WidgetSizing.Of(10, 6, 12, 6)),
        new(DashboardWidgetTypes.PinnedDevices, "Pinned devices", "Devices you've starred on the Devices tab", "Devices", WidgetPreviewKind.List,
            "The operator's own starred devices with their state", "live", false, false,
            None, [], WidgetSizing.Of(6, 6, 8, 7), PinnedDevicesFeature),
        new(DashboardWidgetTypes.RecentlyViewed, "Recently viewed", "A quick way back into devices you just looked at", "Devices", WidgetPreviewKind.List,
            "Devices this operator opened recently; personal navigation, not monitoring", "live", false, false,
            None, [], WidgetSizing.Of(6, 6, 8, 7)),
        new(DashboardWidgetTypes.Wireless, "Wireless", "APs and clients on each wireless controller", "Devices", WidgetPreviewKind.Ranked,
            "Each wireless controller's AP and client counts against its limits, with the client total", "live", true, true,
            None, [], WidgetSizing.Of(8, 6, 10, 7)),
        new(PoeBudgetsWidgetViewModel.Kind, "PoE budgets", "How much of its PoE budget each switch is using", "Devices", WidgetPreviewKind.Ranked,
            "Each switch's PoE power used against its budget, per stack unit or power supply, fullest first, from its power sensors", "live", true, true,
            None, [], WidgetSizing.Of(8, 6, 10, 7)),
        new(AtRiskOpticsWidgetViewModel.Kind, "At-risk optics", "Optical power readings closest to their limits", "Sensors and graphs", WidgetPreviewKind.RankedWarning,
            "Transceiver receive and transmit power across the fleet: critical, then warning, then least margin to a limit, from the shared sensor poll; a row opens the device on that module", "live", true, true,
            None, [], WidgetSizing.Of(8, 6, 10, 7)),
        new(VulnerabilitiesWidgetViewModel.Kind, "Vulnerabilities", "Severity totals, critical CVEs, new matches, affected devices and firmware coverage", "Devices", WidgetPreviewKind.Tiles,
            "Firmware CVE summary from the shared advisory snapshot with five selectable views: severity totals, critical CVEs, newly detected matches, affected devices and firmware coverage", "live", true, true,
            new Dictionary<string, string> { ["view"] = "SeverityTotals, CriticalCves, NewlyDetected, AffectedDevices or FirmwareCoverage" },
            [], WidgetSizing.Of(10, 6, 12, 8)),
        new(DashboardWidgetTypes.TopInterfaces, "Top interfaces", "The busiest ports in the fleet, in and out", "Traffic", WidgetPreviewKind.Ranked,
            "Live ranking of the busiest ports by traffic rate, with utilisation against port speed", "live", true, true,
            new Dictionary<string, string> { ["count"] = "3, 5 or 10 rows", ["rank"] = "Total, In or Out" },
            [], WidgetSizing.Of(8, 6, 12, 7)),
        new(DashboardWidgetTypes.TopErrors, "Top errors", "The ports with the most errors per second", "Traffic", WidgetPreviewKind.RankedWarning,
            "Live ranking of ports by interface errors per second", "live", true, true,
            new Dictionary<string, string> { ["count"] = "3, 5 or 10 rows", ["rank"] = "Total, In or Out", ["hideQuiet"] = "boolean, hide ports with no errors" },
            [], WidgetSizing.Of(8, 6, 12, 7)),
        new(DashboardWidgetTypes.TopDevices, "Top devices", "The devices moving the most traffic", "Traffic", WidgetPreviewKind.Ranked,
            "Live ranking of devices by summed port traffic rate", "live", true, true,
            new Dictionary<string, string> { ["count"] = "3, 5 or 10 rows", ["rank"] = "Total, In or Out" },
            [], WidgetSizing.Of(8, 6, 12, 7)),
        new(DashboardWidgetTypes.EventLog, "Event log", "The newest LibreNMS events across every device", "Logs", WidgetPreviewKind.List,
            "The newest LibreNMS event log entries, optionally searched", "live log", true, true,
            new Dictionary<string, string> { ["count"] = "10, 25 or 50 entries", ["search"] = "optional text" },
            [], WidgetSizing.Of(10, 6, 12, 9)),
        new(DashboardWidgetTypes.Graylog, "Graylog", "The newest Graylog messages, by stream or search", "Logs", WidgetPreviewKind.List,
            "The newest Graylog syslog messages, optionally searched; Spotlight matches device addresses", "live log", true, true,
            new Dictionary<string, string> { ["count"] = "10, 25 or 50 entries", ["search"] = "optional Graylog query" },
            [], WidgetSizing.Of(10, 6, 12, 9), GraylogFeature),
        new(DashboardWidgetTypes.Sensors, "Sensors", "Track dBm, signal, temperature or fan speed readings", "Sensors and graphs", WidgetPreviewKind.List,
            "Current readings coloured by threshold: chosen sensor IDs, and with a Spotlight every reading of sensorClass on its devices",
            "live", true, true,
            new Dictionary<string, string> { ["sensorIds"] = "integer array from the sensor sample", ["sensorClass"] = "with a Spotlight: dbm, signal, temperature or fanspeed, or blank for all four" },
            ["sensorIds or a Spotlight"], WidgetSizing.Of(8, 6, 10, 8)),
        new(DashboardWidgetTypes.Graph, "Graph", "Any device or port graph, over a time range you pick", "Sensors and graphs", WidgetPreviewKind.Graph,
            "A historical LibreNMS graph for one device or port", "historical", true, false,
            new Dictionary<string, string> { ["deviceId"] = "integer", ["graph"] = "LibreNMS graph name from the evidence", ["port"] = "optional ifName", ["range"] = "Hour, Day, Week, Month or Year" },
            ["deviceId", "graph"], WidgetSizing.Of(10, 5, 16, 7)),
        new(DashboardWidgetTypes.CustomMap, "Custom map", "A saved custom map, live: device status and link traffic", "Maps", WidgetPreviewKind.Map,
            "One of the operator's saved custom maps drawn live: nodes coloured by device or linked-map status, links by traffic; a small one with labels and legend off is a status tile",
            "live", true, false,
            new Dictionary<string, string> { ["mapId"] = "id from maps", ["legend"] = "boolean, show the traffic legend", ["labels"] = "boolean, show node and link labels" },
            ["mapId"], WidgetSizing.Of(8, 6, 14, 9)),
    ];

    private static readonly Dictionary<string, WidgetCapability> ByKind = All.ToDictionary(capability => capability.Kind, StringComparer.Ordinal);

    public static WidgetCapability? For(string? kind) => kind is not null && ByKind.TryGetValue(kind, out var capability) ? capability : null;

    /// <summary>Whether a dashboard can hold several of <paramref name="kind"/>. Custom widgets always can.</summary>
    public static bool AllowsSeveralOf(string kind) => kind == CustomWidgetDefinition.Kind || For(kind)?.AllowsSeveral == true;

    /// <summary>Whether <paramref name="kind"/> can be kept to a Spotlight.</summary>
    public static bool SupportsSpotlight(string kind) => For(kind)?.Spotlight == true;

    /// <summary>
    /// How big a widget should be to read well (#766): its kind's sizing,
    /// grown for the rows it was asked to show - a Top 10 is taller than a
    /// Top 3, and a honeycomb is sized for the cells it expects.
    /// </summary>
    public static WidgetSizing SizingOf(DashboardWidget widget)
    {
        if (widget.WidgetType == CustomWidgetDefinition.Kind)
        {
            return CustomWidgetDefinition.Read(widget) is { } custom ? CustomSizing(custom) : WidgetSizing.Of(8, 5, 10, 7);
        }

        var sizing = For(widget.WidgetType)?.Sizing ?? WidgetSizing.Of(DashboardWidget.MinColumnSpan, DashboardWidget.MinRowSpan, DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan);
        var rows = widget.WidgetType switch
        {
            // About one cell per ranked row, plus the heading and column titles.
            DashboardWidgetTypes.TopInterfaces or DashboardWidgetTypes.TopErrors or DashboardWidgetTypes.TopDevices => 3 + (int)Math.Ceiling(widget.TopCount * 1.1),
            DashboardWidgetTypes.EventLog or DashboardWidgetTypes.Graylog => widget.LogCount >= 25 ? 12 : sizing.Rows,
            DashboardWidgetTypes.Sensors when widget.Sensors.Count > 0 => 3 + Math.Min(12, widget.Sensors.Count),
            _ => sizing.Rows,
        };
        // A Spotlight adds its line under the title bar, so the content keeps its room.
        var spotlight = widget.Spotlight.Count > 0 && SupportsSpotlight(widget.WidgetType) ? 1 : 0;
        return WidgetSizing.Of(sizing.MinColumns, sizing.MinRows + spotlight, sizing.Columns, Math.Max(sizing.MinRows, rows) + spotlight);
    }

    private static WidgetSizing CustomSizing(CustomWidgetDefinition custom) => custom.Visual switch
    {
        "stat" => WidgetSizing.Of(6, 4, 6, 4),
        "tiles" => WidgetSizing.Of(8, 4, 10, 5),
        "bars" => WidgetSizing.Of(8, 5, 10, 3 + Math.Min(10, custom.Limit)),
        "honeycomb" => Honeycomb(custom.Limit),
        _ => WidgetSizing.Of(8, 5, 12, 3 + Math.Min(12, custom.Limit)),
    };

    /// <summary>A honeycomb roughly 1.6 times as wide as tall, each cell about one and a half grid cells across.</summary>
    private static WidgetSizing Honeycomb(int cells)
    {
        var perRow = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(cells * 1.6)));
        var rows = (int)Math.Ceiling(cells / (double)perRow);
        var columns = 2 + (int)Math.Ceiling(perRow * 1.5);
        var height = 3 + (int)Math.Ceiling(rows * 1.3);
        return WidgetSizing.Of(Math.Min(columns, 8), Math.Min(height, 5), columns, height);
    }

    /// <summary>The ones this app can offer now: a widget whose feature is off or not set up is left out (#763).</summary>
    public static IEnumerable<WidgetCapability> Available(bool graylogConfigured, bool pinnedDevicesEnabled)
        => All.Where(capability => capability.Feature switch
        {
            GraylogFeature => graylogConfigured,
            PinnedDevicesFeature => pinnedDevicesEnabled,
            _ => true,
        });
}
