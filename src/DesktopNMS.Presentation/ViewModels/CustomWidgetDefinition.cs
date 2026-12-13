using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.ViewModels;

public sealed record CustomWidgetDefinition(string Source, string Visual, string Field, string Operator,
    string Value, string Devices, string Group, string Location, int Limit, string SensorClass = "")
{
    public const string Kind = "Custom";
    private const string Key = "customWidget";
    public static IReadOnlyList<string> Sources { get; } = ["devices", "ports", "sensors", "alerts"];
    public static IReadOnlyList<string> Visuals { get; } = ["table", "stat", "tiles", "bars", "honeycomb"];
    internal static IReadOnlyList<string> TextOperators { get; } = ["any", "contains", "equals"];
    public static IReadOnlyList<string> Operators { get; } = [.. TextOperators, ">", "<", ">=", "<="];

    public static string Label(string? key) => key switch
    {
        null => "",
        "" => "All sensor classes",
        "id" => "ID",
        "os" => "Operating system",
        "stat" => "Count",
        "any" => "Any value",
        "inbps" => "Inbound (bps)",
        "outbps" => "Outbound (bps)",
        "speed" => "Speed (bps)",
        "errors" => "Errors per second",
        "current" => "Reading",
        "dbm" => "Optical power (dBm)",
        "fanspeed" => "Fan speed",
        _ => char.ToUpperInvariant(key[0]) + key[1..],
    };

    public void Validate()
    {
        if (!Sources.Contains(Source) || !Visuals.Contains(Visual) || !Operators.Contains(Operator)
            || !CustomWidgetFields.For(Source).Contains(Field))
            throw new FormatException("Choose a supported source, display, field and condition.");
        if (Limit is < 1 or > 100) throw new FormatException("Choose a limit from 1 to 100.");
        if (SensorClass is null or { Length: > 64 } || (SensorClass.Length > 0 && Source != "sensors"))
            throw new FormatException("Choose a sensor class or leave it blank for all readings.");
        if (new[] { Value, Devices, Group, Location }.Any(text => text is null || text.Length > 500))
            throw new FormatException("Use at most 500 characters per filter.");
        if (Operator != "any" && string.IsNullOrWhiteSpace(Value)) throw new FormatException("Enter a comparison value.");
        if (Operator is ">" or "<" or ">=" or "<=" &&
            (!CustomWidgetFields.IsNumeric(Field) || !double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)))
            throw new FormatException("Enter a number for the comparison, such as 70 or 2.5.");
    }

    public static CustomWidgetDefinition? Read(DashboardWidget widget)
    {
        if (widget.WidgetType != Kind || widget.Extra?.TryGetValue(Key, out var json) != true) return null;
        try
        {
            var definition = json.Deserialize<CustomWidgetDefinition>();
            definition?.Validate();
            return definition;
        }
        catch (JsonException) { return null; }
        catch (FormatException) { return null; }
    }

    public DashboardWidget Create(string title)
    {
        Validate();
        return new DashboardWidget { Title = title, WidgetType = Kind, Extra = new() { [Key] = JsonSerializer.SerializeToElement(this) } };
    }
}

internal sealed class WidgetLibrary(string path)
{
    public IReadOnlyList<DashboardWidget> Load()
    {
        if (!File.Exists(path)) return [];
        var widgets = DashboardFile.Read(File.ReadAllText(path)).Widgets;
        if (widgets.Any(widget => CustomWidgetDefinition.Read(widget) is null))
            throw new FormatException("The widget library contains an unsupported widget. Your file has not been changed.");
        return widgets;
    }

    public void Save(IEnumerable<DashboardWidget> additions)
    {
        var widgets = Load().ToList();
        var count = widgets.Count;
        foreach (var widget in additions)
        {
            if (CustomWidgetDefinition.Read(widget) is not { } definition ||
                widgets.Any(saved => saved.Title == widget.Title && CustomWidgetDefinition.Read(saved) == definition)) continue;
            var copy = widget.Clone();
            copy.Id = Guid.NewGuid().ToString("N");
            widgets.Add(copy);
        }
        if (count == widgets.Count) return;
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, DashboardFile.Write(new DashboardDefinition { Name = "Widget library", Widgets = widgets }));
        File.Move(temporary, path, true);
    }
}
