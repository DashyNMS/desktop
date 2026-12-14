using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Services.Intelligence;

/// <summary>A sampled device's graphs and ports, as offered to Intelligence - what a proposed Graph widget is checked against (#768).</summary>
public sealed record DeviceGraphEvidence(IReadOnlyList<string>? Graphs, IReadOnlyList<string>? PortIfNames);

/// <summary>
/// The network sample sent with a dashboard request, as JSON, with the lists
/// behind it (#768): a proposal is checked against what was actually
/// available, and a name it uses is matched to an ID only when exactly one
/// device, group or location has it. A null list couldn't be read, which is
/// "unknown", not "empty".
/// </summary>
public sealed record DashboardEvidence(
    string Json,
    IReadOnlyList<Device>? Devices,
    IReadOnlyList<DeviceGroup>? Groups,
    IReadOnlyList<Location>? Locations,
    IReadOnlyDictionary<int, DeviceGraphEvidence> Graphs);

internal static class DashboardNetworkEvidence
{
    private static string? Label(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Length <= 64 ? value : value[..64];
    }

    public static async Task<DashboardEvidence> ReadAsync(ILibreNmsClient client, AppSettings settings, string request,
        bool graylog, bool unimus, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(12));

        async Task<IReadOnlyList<T>?> Read<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> fetch)
        {
            try
            {
                budget.Token.ThrowIfCancellationRequested();
                return await fetch(budget.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is
                LibreNmsApiException or HttpRequestException or JsonException or TimeoutException or OperationCanceledException)
            {
                return null;
            }
        }

        bool Mentioned(string? name)
        {
            if (name is not { Length: >= 2 and <= 64 }) return false;
            for (var start = 0; start < request.Length;)
            {
                var index = request.IndexOf(name, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;
                start = index + name.Length;
                if ((index == 0 || !char.IsLetterOrDigit(request[index - 1])) &&
                    (start == request.Length || !char.IsLetterOrDigit(request[start]))) return true;
            }
            return false;
        }

        var devices = Read(client.Devices.ListAsync);
        var groups = Read(client.DeviceGroups.ListAsync);
        var locations = Read(client.Locations.ListAsync);
        var rules = Read(client.Rules.ListAsync);
        var sensors = Read(client.Sensors.ListAsync);
        var history = Read(token => client.Logs.ListAlertLogAsync(null, 50, token));
        await Task.WhenAll(devices, groups, locations, rules, sensors, history).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = sensors.Result?.Select(sensor => new
        {
            sensor.DeviceId,
            sensor.SensorId,
            sensorClass = Label(sensor.SensorClass),
            severity = sensor.StateDefinition?.Severity ?? SensorCategoryRegistry.Resolve(sensor.SensorClass)?.Thresholds(settings, sensor).Evaluate(sensor.Current),
        }).Where(sensor => sensor.severity is AlertSeverity.Warning or AlertSeverity.Critical)
            .OrderByDescending(sensor => sensor.severity == AlertSeverity.Critical).ToList();
        var affected = warnings?.Select(sensor => sensor.DeviceId).ToHashSet();
        var targets = devices.Result?.Select(device => new
        {
            device.DeviceId,
            name = Label(settings.DeviceNameStyle.Resolve(device, device.Hostname)),
            device.LocationId,
            location = Label(device.Location),
            state = device.ReportedState.ToString(),
        }).OrderByDescending(device => Mentioned(device.name))
            .ThenByDescending(device => Mentioned(device.location))
            .ThenByDescending(device => affected?.Contains(device.DeviceId) == true)
            .ThenBy(device => device.DeviceId).Take(24).ToArray();

        var graphs = await Task.WhenAll((targets ?? []).Take(2).Select(async device =>
        {
            var types = Read(token => client.Graphs.ListAsync(device.DeviceId, token));
            var health = Read(token => client.Graphs.ListHealthAsync(device.DeviceId, token));
            var ports = Read(token => client.Ports.ListForDeviceAsync(device.DeviceId, token));
            await Task.WhenAll(types, health, ports).ConfigureAwait(false);
            string[]? Names(IReadOnlyList<GraphType>? list) => list?.Select(type => type.Name)
                .Where(name => name is { Length: > 0 and <= 64 } && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
                .OrderByDescending(Mentioned).Take(8).ToArray();
            return new
            {
                graphDeviceId = device.DeviceId,
                graphNames = Names(types.Result),
                healthGraphNames = Names(health.Result),
                portIfNames = ports.Result?.Where(port => !port.Deleted && port.IfName is { Length: > 0 and <= 64 })
                    .Select(port => port.IfName!).OrderByDescending(Mentioned).Take(8).ToArray(),
            };
        })).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var json = JsonSerializer.Serialize(new
        {
            graylogConfigured = graylog,
            unimusConfigured = unimus,
            deviceCount = devices.Result?.Count,
            devices = targets,
            graphs,
            portGraphNames = PortGraphsPanelViewModel.Types.Select(type => type.Name),
            groupCount = groups.Result?.Count,
            locationCount = locations.Result?.Count,
            enabledRuleCount = rules.Result?.Count(rule => !rule.Disabled),
            groups = groups.Result?.OrderByDescending(group => Mentioned(group.Name)).Take(16).Select(group => new { group.Id, name = Label(group.Name) }),
            locations = locations.Result?.OrderByDescending(location => Mentioned(location.Name)).Take(16).Select(location => new { location.Id, name = Label(location.Name) }),
            enabledRules = rules.Result?.Where(rule => !rule.Disabled).OrderByDescending(rule => Mentioned(rule.Name)).Take(16)
                .Select(rule => new { rule.Id, name = Label(rule.Name), severity = rule.Severity.ToString() }),
            sensorCount = sensors.Result?.Count,
            sensorClasses = sensors.Result?.Where(sensor => !string.IsNullOrWhiteSpace(sensor.SensorClass))
                .GroupBy(sensor => sensor.SensorClass!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count()).Take(64)
                .Select(group => new { sensorClass = Label(group.Key), readings = group.Count(sensor => sensor.HasReading),
                    devices = group.Select(sensor => sensor.DeviceId).Distinct().Count() }),
            warningOrCriticalCount = warnings?.Count,
            sensorIssues = warnings?.Take(12).Select(issue => new { issue.DeviceId, issue.SensorId, issue.sensorClass, severity = issue.severity.ToString() }),
            recentAlertTransitions = history.Result?.Take(50).GroupBy(entry => new { entry.RuleId, entry.DeviceId })
                .OrderByDescending(group => group.Count()).Take(10).Select(group => new { group.Key.RuleId, group.Key.DeviceId, count = group.Count(), latest = group.Max(entry => entry.TimeLogged) }),
        }, JsonSerializerOptions.Web);

        // Graphs a device didn't offer stay unknown (null) rather than empty, so a proposal isn't refused for a failed lookup.
        var offered = graphs.ToDictionary(graph => graph.graphDeviceId, graph => new DeviceGraphEvidence(
            graph.graphNames is null && graph.healthGraphNames is null ? null : (graph.graphNames ?? []).Concat(graph.healthGraphNames ?? []).ToArray(),
            graph.portIfNames));
        return new DashboardEvidence(json, devices.Result, groups.Result, locations.Result, offered);
    }
}
