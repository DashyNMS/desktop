using System.Globalization;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

public static class CustomWidgetFields
{
    private static readonly Dictionary<string, Func<Device, object?>> Devices = new()
    {
        ["name"] = device => device.BestName,
        ["status"] = device => device.ReportedState,
        ["os"] = device => device.Os,
        ["location"] = device => device.Location,
        ["uptime"] = device => device.ReportedUptime,
        ["id"] = device => device.DeviceId,
    };

    private static readonly Dictionary<string, Func<Alert, object?>> Alerts = new()
    {
        ["name"] = alert => alert.DisplayRuleName,
        ["severity"] = alert => alert.Severity,
        ["state"] = alert => alert.State,
        ["id"] = alert => alert.Id,
    };

    private static readonly Dictionary<string, Func<Sensor, object?>> Sensors = new()
    {
        ["name"] = sensor => sensor.Description,
        ["class"] = sensor => sensor.SensorClass,
        ["current"] = sensor => sensor.HasReading ? sensor.Current : null,
        ["unit"] = sensor => sensor.Unit,
        ["id"] = sensor => sensor.SensorId,
    };

    private static readonly Dictionary<string, Func<Port, object?>> Ports = new()
    {
        ["name"] = port => port.DisplayName,
        ["status"] = port => port.IfOperStatus,
        ["alias"] = port => port.IfAlias,
        ["inbps"] = port => port.IfInOctetsRate * 8,
        ["outbps"] = port => port.IfOutOctetsRate * 8,
        ["errors"] = port => port.IfInErrorsRate == null && port.IfOutErrorsRate == null ? null : (port.IfInErrorsRate ?? 0) + (port.IfOutErrorsRate ?? 0),
        ["speed"] = port => port.IfSpeed,
        ["id"] = port => port.PortId,
    };

    public static string[] For(string source) => source switch
    {
        "devices" => [.. Devices.Keys],
        "alerts" => [.. Alerts.Keys],
        "sensors" => [.. Sensors.Keys],
        "ports" => [.. Ports.Keys],
        _ => [],
    };

    internal static bool IsNumeric(string field) => field is "id" or "current" or "uptime" or "inbps" or "outbps" or "speed" or "errors";

    internal static HashSet<string> KnownLocations(IDeviceCache devices) => devices.All
        .Select(device => device.Location?.Trim()).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ScopeNames(string text, bool literal) =>
        literal ? new(StringComparer.OrdinalIgnoreCase) { text }
            : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static CustomWidgetResult Query(CustomWidgetDefinition definition, IDeviceCache devices,
        IDeviceGroupMembershipService groups, IReadOnlyList<Alert> alerts, IReadOnlyList<Sensor> sensors, IReadOnlyList<Port> ports,
        AppSettings? settings = null, IReadOnlySet<int>? maintenance = null, int page = 0, IReadOnlySet<string>? knownLocations = null)
    {
        var location = definition.Location.Trim();
        var group = definition.Group.Trim();
        if (location.Length > 0) knownLocations ??= KnownLocations(devices);
        var literalLocation = knownLocations?.Contains(location) == true;
        var groupNames = group.Contains(',') || (!literalLocation && location.Contains(','))
            ? groups.GroupNames.Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var requestedGroups = ScopeNames(group, groupNames.Contains(group));
        var locations = ScopeNames(location, literalLocation || groupNames.Contains(location));
        var fallbackGroups = locations.Where(token => knownLocations?.Contains(token) != true).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = definition.Devices.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var numeric = double.TryParse(definition.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold)
            && double.IsFinite(threshold);
        var scoped = new Dictionary<int, bool>();

        bool InScope(int id, Device? device, string name)
        {
            if (scoped.TryGetValue(id, out var match)) return match;
            var membership = group.Length > 0 || fallbackGroups.Count > 0 ? groups.GroupsFor(id) : [];
            return scoped[id] = (names.Length == 0 || names.Any(token => int.TryParse(token, out var deviceId)
                    ? deviceId == id : name.Contains(token, StringComparison.OrdinalIgnoreCase)
                        || device?.Hostname?.Contains(token, StringComparison.OrdinalIgnoreCase) == true
                        || device?.SysName?.Contains(token, StringComparison.OrdinalIgnoreCase) == true))
                && (group.Length == 0 || membership.Any(name => requestedGroups.Contains(name.Trim())))
                && (location.Length == 0 || (device?.Location is { } site && locations.Contains(site.Trim()))
                    || membership.Any(name => fallbackGroups.Contains(name.Trim())));
        }

        bool Matches(string text, double? number) => definition.Operator switch
        {
            "any" => true,
            "contains" => text.Contains(definition.Value, StringComparison.OrdinalIgnoreCase),
            "equals" => number.HasValue ? numeric && number == threshold : text.Equals(definition.Value, StringComparison.OrdinalIgnoreCase),
            ">" => numeric && number > threshold,
            "<" => numeric && number < threshold,
            ">=" => numeric && number >= threshold,
            "<=" => numeric && number <= threshold,
            _ => false,
        };

        IEnumerable<CustomWidgetRow> SelectRows<T>(IEnumerable<T> items, Dictionary<string, Func<T, object?>> fields,
            Func<T, int> deviceId, Func<T, string?> label)
        {
            var read = fields[definition.Field];
            foreach (var item in items)
            {
                var id = deviceId(item);
                var device = item as Device ?? devices.Get(id);
                var name = device?.BestName ?? (item as Alert)?.DisplayHostname ?? $"Device {id}";
                if (!InScope(id, device, name)) continue;
                var deviceState = item is Device && maintenance?.Contains(id) == true ? DeviceState.Maintenance : device?.ReportedState;
                var value = item is Device && definition.Field == "status" ? deviceState : read(item);
                if (value is double amount && !double.IsFinite(amount)) value = null;
                double? number = value is double or long or int ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if (!Matches(text, number)) continue;
                var severity = item switch
                {
                    Device => deviceState switch { DeviceState.Up => AlertSeverity.Ok, DeviceState.Down => AlertSeverity.Critical, _ => AlertSeverity.Unknown },
                    Alert alert => alert.Severity,
                    Port port => port.IfOperStatus?.ToLowerInvariant() switch { "up" => AlertSeverity.Ok, "down" => AlertSeverity.Critical, _ => AlertSeverity.Unknown },
                    Sensor sensor when sensor.HasReading => sensor.StateDefinition?.Severity ??
                        (settings == null ? null : SensorCategoryRegistry.Resolve(sensor.SensorClass)?.Thresholds(settings, sensor).Evaluate(sensor.Current)) ?? AlertSeverity.Unknown,
                    _ => AlertSeverity.Unknown,
                };
                if (item is Sensor reading && definition.Field == "current" && number.HasValue)
                {
                    var unit = SensorCategoryRegistry.Resolve(reading.SensorClass)?.UnitSuffix?.Trim();
                    if (string.IsNullOrEmpty(unit)) unit = reading.Unit?.Trim();
                    text = number.Value.ToString("0.##", CultureInfo.CurrentCulture) + (string.IsNullOrEmpty(unit) ? "" : " " + unit);
                }
                var detail = definition.Field == "name" ? null : label(item);
                if (definition.Field == "name" && item is Device) name = $"Device {id}";
                yield return new CustomWidgetRow(name, text.Length == 0 ? "—" : text, number, DeviceId: id, Severity: severity,
                    Detail: detail, State: item is Device ? deviceState : null);
            }
        }

        IEnumerable<CustomWidgetRow> matches = definition.Source switch
        {
            "devices" => SelectRows(devices.All, Devices, device => device.DeviceId, _ => null),
            "alerts" => SelectRows(alerts.Where(alert => alert.State != AlertState.Recovered), Alerts, alert => alert.DeviceId, alert => alert.DisplayRuleName),
            "sensors" => SelectRows(sensors.Where(sensor => definition.SensorClass.Length == 0 || sensor.HasClass(definition.SensorClass)),
                Sensors, sensor => sensor.DeviceId, sensor => sensor.Description),
            "ports" => SelectRows(ports.Where(port => !port.Deleted), Ports, port => port.DeviceId, port => port.DisplayName),
            _ => [],
        };
        if (definition.Visual == "stat") return new(matches.Count(), []);
        if (definition.Visual != "bars")
        {
            if (definition.Visual is "honeycomb" or "tiles" || definition.Field is "status" or "current")
                matches = matches.OrderBy(row => row.Priority);
            if (definition.Visual == "honeycomb")
            {
                var all = matches.ToList();
                var pages = Math.Max(1, (all.Count + definition.Limit - 1) / definition.Limit);
                page = Math.Clamp(page, 0, pages - 1);
                var summary = string.Join(" · ", all.GroupBy(row => row.StateText).Select(group => $"{group.Count()} {group.Key}"));
                return new(all.Count, all.Skip(page * definition.Limit).Take(definition.Limit).ToArray(), summary, page, pages);
            }
            var visible = matches.Take(definition.Limit).ToArray();
            return new(visible.Length, visible);
        }

        var rows = matches.ToList();
        var bars = IsNumeric(definition.Field)
            ? rows.Where(row => row.Number.HasValue)
            : rows.GroupBy(row => row.Value, StringComparer.OrdinalIgnoreCase)
                .Select(group => new CustomWidgetRow(group.Key, group.Count().ToString(CultureInfo.CurrentCulture), group.Count()));
        var ranked = bars.OrderByDescending(row => row.Number).Take(definition.Limit).ToArray();
        var peak = ranked.Select(row => Math.Abs(row.Number!.Value)).DefaultIfEmpty().Max();
        return new(rows.Count, ranked.Select(row => row with { Percent = peak == 0 ? 0 : Math.Abs(row.Number!.Value) / peak * 100 }).ToArray());
    }
}

public sealed record CustomWidgetRow(string DeviceLabel, string Value, double? Number, double Percent = 0,
    int DeviceId = 0, AlertSeverity Severity = AlertSeverity.Unknown, string? Detail = null, DeviceState? State = null)
{
    public bool CanOpen => DeviceId > 0;
    public int Priority => Severity switch { AlertSeverity.Critical => 0, AlertSeverity.Warning => 1, AlertSeverity.Ok => 3, _ => 2 };
    public string Label => string.IsNullOrWhiteSpace(Detail) ? DeviceLabel : $"{DeviceLabel} · {Detail}";
    public string StateText => State?.ToString() ?? (Severity == AlertSeverity.Ok ? "OK" : Severity.ToString());
    public string CellValue => State?.ToString() == Value ? Value : Severity switch
    {
        AlertSeverity.Critical => "!! " + Value,
        AlertSeverity.Warning => "! " + Value,
        _ => Value,
    };
    public string Description => $"{Label}: {Value}" + (StateText == Value ? "" : $" · {StateText}");
}

internal sealed record CustomWidgetResult(int Count, IReadOnlyList<CustomWidgetRow> Rows, string Summary = "", int Page = 0, int Pages = 1);
