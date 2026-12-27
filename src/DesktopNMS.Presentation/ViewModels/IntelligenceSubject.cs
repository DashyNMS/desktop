using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Search;
using DesktopNMS.Core.Topology;

namespace DesktopNMS.ViewModels;

/// <summary>
/// What "Ask Intelligence" was chosen on (#331): an object the server knows by
/// ID, something without one - a log line, a graph - or both, as a log line and
/// the device it's about.
/// </summary>
public sealed record IntelligenceSubject(SpotlightOption? Target, IntelligenceAttachment? Attachment)
{
    /// <summary>What the starter questions are chosen by: the attachment's kind, else the object's.</summary>
    public string Kind => Attachment?.Kind ?? Target?.Identity.Kind ?? string.Empty;
}

/// <summary>
/// Describes the things on screen that have no ID to look up again, so the
/// question carries the thing itself and not just its device.
/// </summary>
internal static class IntelligenceAttachments
{
    public const string LogLine = "Log line";
    public const string AlertLogLine = "Alert log line";
    public const string GraylogMessage = "Graylog message";
    public const string Graph = "Graph";
    public const string ConfigBackup = "Config backup";
    public const string ConfigComparison = "Config comparison";
    public const string Neighbour = "Neighbour";
    public const string Address = "Address";
    public const string Link = "Link";

    /// <summary>The longest chip title; the fields carry the rest.</summary>
    private const int MaxTitle = 60;

    /// <summary>An attachment from its fields, leaving out the ones with nothing in them.</summary>
    public static IntelligenceAttachment Attach(string kind, string title, params (string Name, object? Value)[] fields)
        => new(kind, Shorten(title), fields
            .Select(f => (f.Name, Value: Text(f.Value)))
            .Where(f => !string.IsNullOrWhiteSpace(f.Value) && f.Value != "-")
            .ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal));

    public static IntelligenceAttachment Event(EventLogEntry entry, object? time)
        => Attach(LogLine, entry.Message ?? "Event", ("time", time), ("type", entry.Type), ("message", entry.Message),
            ("user", entry.Username), ("device_id", entry.DeviceId > 0 ? entry.DeviceId : null), ("event_id", entry.Id));

    public static IntelligenceAttachment Graylog(string source, object? time, string? level, string text, int? deviceId, string? facility = null)
        => Attach(GraylogMessage, text, ("time", time), ("source", source), ("level", level), ("facility", facility), ("message", text), ("device_id", deviceId));

    public static IntelligenceAttachment ForNeighbour(Neighbour neighbour, string? address, string? switchName, string? portName)
        => Attach(Neighbour, neighbour.Name, ("name", neighbour.Name), ("address", address), ("mac", neighbour.Mac), ("remote_port", neighbour.RemotePort), ("description", neighbour.Description),
            ("connected_to", switchName), ("connected_to_device_id", neighbour.SwitchDeviceId > 0 ? neighbour.SwitchDeviceId : null), ("port", portName));

    /// <summary>A graph and the window it shows. The times are in UTC, as the network tools take them.</summary>
    public static IntelligenceAttachment ForGraph(string title, string graphType, GraphTimeRange window, int deviceId, string? deviceName, Port? port, int? sensorId = null, string? sensorName = null)
        => Attach(Graph, title, ("graph", title), ("graph_type", graphType),
            ("from", window.Start?.ToUniversalTime()), ("to", window.End?.ToUniversalTime()),
            ("device_id", deviceId), ("device", deviceName), ("port_id", port?.PortId), ("port", port?.DisplayName),
            ("sensor_id", sensorId), ("sensor", sensorName));

    private static string? Text(object? value) => value switch
    {
        null => null,
        string text => text.Trim(),

        // Always with an offset: the reader is in another time zone, or none.
        DateTimeOffset time => time.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
        DateTime local => Text(new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(local))),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string Shorten(string title)
    {
        var line = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= MaxTitle) return line;
        var end = char.IsHighSurrogate(line[MaxTitle - 2]) ? MaxTitle - 2 : MaxTitle - 1;
        return line[..end].TrimEnd() + "…";
    }
}

/// <summary>Questions worth asking about one thing, offered beside its chip (#331).</summary>
public static class IntelligenceSubjectQuestions
{
    /// <summary>What "Explain this graph" puts in the question box.</summary>
    public const string ExplainGraph = "Explain this graph";

    public static IReadOnlyList<string> For(IntelligenceSubject subject) => subject.Kind switch
    {
        "device" => ["What changed on this device?", "Does this device have any problems?", "What is it connected to?"],
        "port" => ["What changed on this port?", "Is this port healthy?", "How busy is this port?"],
        "alert" or "fault" => ["Why is this alerting?", "When did this start?", "What else is affected?"],
        "rule" => ["What does this rule check?", "What is this rule alerting on now?"],
        "sensor" => ["Is this reading normal?", "How has this reading changed today?"],
        "group" or "location" => ["Which devices here need attention?", "What changed here in the last 24 hours?"],
        IntelligenceAttachments.LogLine => ["Is this log line a problem?", "What else happened around then?"],
        IntelligenceAttachments.AlertLogLine => ["Why did this alert?", "Has this happened before?"],
        IntelligenceAttachments.GraylogMessage => ["Is this message a problem?", "What else happened around then?"],
        IntelligenceAttachments.Graph => [ExplainGraph, "Is anything unusual here?"],
        IntelligenceAttachments.ConfigBackup => ["What changed in this backup?", "When did the configuration last change?"],
        IntelligenceAttachments.ConfigComparison => ["What changed between these backups?", "Did anything happen around this change?"],
        IntelligenceAttachments.Neighbour or IntelligenceAttachments.Address => ["Where is this connected?", "Is its connection healthy?"],
        IntelligenceAttachments.Link => ["Is this link healthy?", "How busy is this link?"],
        _ => [],
    };
}
