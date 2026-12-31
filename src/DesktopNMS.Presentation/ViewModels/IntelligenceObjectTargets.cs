using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Search;
using DesktopNMS.Core.Spotlights;
using static DesktopNMS.ViewModels.IntelligenceAttachments;

namespace DesktopNMS.ViewModels;

/// <summary>Objects the UI can pass to Intelligence without resolving display names.</summary>
public static class IntelligenceObjectTargets
{
    /// <summary>
    /// What asking about <paramref name="value"/> carries: the object, and for a
    /// log line, graph or backup the thing itself, which has no ID to look up.
    /// </summary>
    public static IntelligenceSubject? Subject(object? value) => value switch
    {
        IntelligenceSubject subject => subject,
        LogFeedRowViewModel { Entry: EventLogEntry entry } row => new(From(row), Event(entry, row.Local)),
        LogFeedRowViewModel { Entry: GraylogMessage message } row => new(From(row),
            Graylog(message.Source ?? message.RemoteIp ?? row.Title, message.Timestamp, GraylogQuery.LevelText(message.Level), message.Text ?? row.Message, row.DeviceId)),
        FleetEventRow row => new(From(row), Event(row.Entry, row.Local)),
        EventLogItemViewModel row => new(null, Event(row.Entry, row.Local)),
        FleetAlertRow row => new(From(row), Attach(AlertLogLine, row.RuleName, ("time", row.Local), ("state", row.StateText), ("rule", row.RuleName),
            ("rule_id", row.Entry.RuleId), ("severity", row.SeverityText), ("detail", row.DetailText), ("device_id", row.Entry.DeviceId))),
        AlertLogItemViewModel row => new(null, Attach(AlertLogLine, row.RuleName, ("time", row.Local), ("state", row.StateText), ("rule", row.RuleName),
            ("rule_id", row.RuleId), ("severity", row.SeverityText), ("detail", row.DetailText))),
        GraylogMessageItemViewModel row => new(From(row), Graylog(row.SourceText, row.Timestamp, row.LevelText, row.FullText, row.DeviceId, row.FacilityText)),
        NeighbourItemViewModel { Device: null } row => new(From(row),
            ForNeighbour(row.Neighbour, row.IpText, row.SwitchName, row.Port?.DisplayName)),
        MapNode { Neighbour: { IsMonitored: false } neighbour } => new(null, ForNeighbour(neighbour, null, null, null)),
        MapEdge edge => new(null, Attach(Link, edge.A.Name + " – " + edge.B.Name,
            ("device_a", edge.A.Name), ("device_a_id", edge.A.IsNeighbour ? null : edge.A.DeviceId),
            ("device_b", edge.B.Name), ("device_b_id", edge.B.IsNeighbour ? null : edge.B.DeviceId),
            ("ports", string.Join("; ", edge.Source.Connections.Select(c => (c.PortA ?? "unknown") + " – " + (c.PortB ?? "unknown")))))),
        EndpointViewModel endpoint => Subject(endpoint.Record),
        EndpointRowViewModel row => Subject(row.Record),
        EndpointRecord { IsMonitored: false } record => new(From(record), Attach(Address, record.Title, ("name", record.Names.FirstOrDefault()),
            ("addresses", string.Join(", ", record.Addresses)), ("macs", string.Join(", ", record.Macs.Select(m => m.Hex))))),
        UnimusBackupItemViewModel backup => new(null, Attach(ConfigBackup, "Backup " + backup.DateText,
            ("backup_id", backup.Id), ("time", Utc(backup.Backup.ValidSinceUtc)))),
        GraphsSectionViewModel graphs => graphs.IntelligenceSubject,
        PortGraphViewModel graph => graph.IntelligenceSubject,
        GraphWidgetViewModel graph => graph.IntelligenceSubject,
        _ => From(value) is { } target ? new(target, null) : null,
    };

    /// <summary>Two backups compared: which, never what they say. The agent reads that through its own tool, as far as Settings lets it.</summary>
    internal static IntelligenceSubject Comparison(UnimusBackupItemViewModel original, UnimusBackupItemViewModel revised)
        => new(null, Attach(ConfigComparison, original.DateText + " – " + revised.DateText,
            ("from_backup_id", original.Id), ("from_time", Utc(original.Backup.ValidSinceUtc)),
            ("to_backup_id", revised.Id), ("to_time", Utc(revised.Backup.ValidSinceUtc))));

    /// <summary>Configuration backups follow the Settings choice of what Intelligence may see from Unimus.</summary>
    internal static bool IsConfiguration(IntelligenceSubject subject) => subject.Attachment?.Kind is ConfigBackup or ConfigComparison;

    private static DateTimeOffset? Utc(DateTime? time) => time is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;

    public static SpotlightOption? From(object? value) => value switch
    {
        SpotlightOption option when option.Identity.IsValid => option,
        DeviceItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        DeviceDetailViewModel device => Create(new("device", device.DeviceId), device.Name),
        Device device => Create(new("device", device.DeviceId), device.BestName),
        TopRowViewModel row => row.PortId is { } port
            ? Create(new("port", port, row.DeviceId), row.Title + " · " + row.Subtitle)
            : Create(new("device", row.DeviceId), row.Title),
        PortItemViewModel port => From(port.Model),
        Port port => Create(new("port", port.PortId, port.DeviceId), port.DisplayName),
        PinnedDeviceItemViewModel device => Create(new("device", device.DeviceId), device.DisplayName),
        RecentlyViewedDeviceItemViewModel device => Create(new("device", device.DeviceId), device.DisplayName),
        FleetPortItemViewModel port => Create(new("port", port.PortId, port.DeviceId), port.Name),
        WirelessDeviceItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        WirelessControllerItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        LogFeedRowViewModel row when row.DeviceId is { } device => Create(new("device", device), row.Title),
        FleetEventRow row => Create(new("device", row.Entry.DeviceId), row.DeviceName),
        FleetAlertRow row => Create(new("device", row.Entry.DeviceId), row.DeviceName),
        DevicePickerItem device => Create(new("device", device.DeviceId), device.DisplayName),
        DevicePickerItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        RuleItemViewModel rule => From(rule.Rule),
        AlertRule rule => Create(new("rule", rule.Id), rule.Name ?? $"Rule {rule.Id}"),
        NeighbourItemViewModel neighbour => neighbour.Device is { } device ? From(device) : From(neighbour.Port),
        EndpointViewModel endpoint => From(endpoint.Record),
        EndpointRowViewModel row => From(row.Record),
        EndpointRecord record => record.MonitoredDevice is { } device ? From(device) : From(record.MonitoredInterface ?? record.BestLocation?.Port),
        LocationItemViewModel location => location.Location.Port is { } port ? From(port)
            : Create(new("device", location.Location.DeviceId), location.DeviceName),
        ArpNeighbourViewModel neighbour => Create(new("device", neighbour.DeviceId), neighbour.DeviceName),
        DeviceCardFacts { DeviceId: { } id } card => Create(new("device", id), card.Name),
        GeoDeviceRow device => Create(new("device", device.DeviceId), device.Name),
        GeoPin { Location.LocationId: { } id } pin => Create(new("location", id), pin.Name),
        MapNode { IsNeighbour: true } node => node.Neighbour!.RemoteDeviceId is > 0 and { } id ? Create(new("device", id), node.Name) : null,
        MapNode device => Create(new("device", device.DeviceId), device.Name),
        DependencyItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        BackupItemViewModel device => Create(new("device", device.DeviceId), device.Name),
        ConfigChangeItemViewModel change => Create(new("device", change.DeviceId), change.DeviceName),
        DependencyMapNode node => From(node.Item),
        GraylogMessageItemViewModel row when row.DeviceId is { } device => Create(new("device", device), row.SourceText),
        MentionedDeviceViewModel device => Create(new("device", device.DeviceId), device.Name),
        DeviceNeighbourItemViewModel neighbour when neighbour.IsKnownDevice => Create(new("device", neighbour.Model.RemoteDeviceId!.Value), neighbour.Name),
        GraphWidgetViewModel graph => graph.IntelligenceTarget,
        GraphSource source when source.Port is not null => From(source.Port),
        SensorPickerItem sensor => From(sensor.Sensor),
        SensorItemViewModel sensor => Create(new("sensor", sensor.SensorId, sensor.DeviceId), sensor.DeviceName + " · " + sensor.Description),
        Sensor sensor => Create(new("sensor", sensor.SensorId, sensor.DeviceId), sensor.Description ?? $"Sensor {sensor.SensorId}"),
        AlertFaultRowViewModel fault => From(fault.Fault),
        AlertItemViewModel alert => From(alert.Model),
        Alert alert => Create(new(alert.Source == AlertSource.Fault ? "fault" : "alert", alert.Id, alert.DeviceId, alert.RuleId), alert.DisplayRuleName),
        GroupListItemViewModel group => From(group.Group),
        DeviceGroupItemViewModel group => Create(new("group", group.Id), group.Name),
        DeviceGroup group => Create(new("group", group.Id), group.Name),
        LocationListItemViewModel location => From(location.Location),
        Location location => Create(new("location", location.Id), location.Name),
        _ => null,
    };

    public static SpotlightOption? Create(IntelligenceObjectReference target, string name)
    {
        if (!target.IsValid) return null;
        var kind = target.Kind switch
        {
            "device" => SpotlightKind.Device, "group" => SpotlightKind.Group, "location" => SpotlightKind.Location,
            "sensor" => SpotlightKind.Sensor, "alert" => SpotlightKind.Alert, "fault" => SpotlightKind.Fault,
            "port" => SpotlightKind.Port, "rule" => SpotlightKind.Rule,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        return new(kind, target.Id, name) { Object = target };
    }
}

/// <summary>A menu action belongs to the server and account where it was offered.</summary>
public sealed record IntelligenceChatRequest(SpotlightOption? Target, string Server, string? ChatScope)
{
    /// <summary>The thing itself, where it has no ID of its own.</summary>
    public IntelligenceAttachment? Attachment { get; init; }

    public IntelligenceSubject Subject => new(Target, Attachment);

    public bool Matches(string? server, string? chatScope) => ChatScope is not null && ChatScope == chatScope && Server == server;
}
