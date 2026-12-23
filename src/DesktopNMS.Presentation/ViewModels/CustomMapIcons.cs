using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The symbols a node's Icon style can show (#785). Maps store the name, and
/// the canvas draws it from vectors shipped with the app, so a map looks the
/// same on Windows, macOS and Linux. Maps saved before 2.1.0 hold a Segoe
/// Fluent Icons code instead, a font only Windows has; those are read as the
/// symbol they showed and left as they are in the file.
/// </summary>
public static class CustomMapIcons
{
    /// <summary>What a device shows with no icon of its own, and what an unknown one falls back to.</summary>
    public const string Default = "router";

    public static IReadOnlyList<MapChoice> All { get; } = new[]
    {
        new MapChoice("router", "Router"),
        new MapChoice("switch", "Switch"),
        new MapChoice("firewall", "Firewall"),
        new MapChoice("server", "Server"),
        new MapChoice("storage", "Storage"),
        new MapChoice("database", "Database"),
        new MapChoice("cloud", "Cloud"),
        new MapChoice("globe", "Internet"),
        new MapChoice("wifi", "Wi-Fi"),
        new MapChoice("tower", "Radio tower"),
        new MapChoice("dish", "Satellite dish"),
        new MapChoice("plug", "Power"),
        new MapChoice("battery", "Battery or UPS"),
        new MapChoice("computer", "Computer"),
        new MapChoice("laptop", "Laptop"),
        new MapChoice("monitor", "Monitor"),
        new MapChoice("phone", "Phone"),
        new MapChoice("printer", "Printer"),
        new MapChoice("camera", "Camera"),
        new MapChoice("lock", "Lock"),
        new MapChoice("shield", "Shield"),
        new MapChoice("building", "Building"),
    };

    private static readonly Dictionary<string, string> Legacy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["E774"] = "globe",
        ["E753"] = "cloud",
        ["E701"] = "wifi",
        ["E770"] = "computer",
        ["E7F4"] = "monitor",
        ["E717"] = "phone",
        ["E749"] = "printer",
        ["E72E"] = "lock",
        ["EA18"] = "shield",
        ["E80F"] = "building",
        ["E968"] = "router",
        ["E839"] = "router",
    };

    /// <summary>The name of the symbol to draw for what a map stores.</summary>
    public static string Resolve(string? stored)
    {
        if (stored is not null && Legacy.TryGetValue(stored, out var name))
        {
            return name;
        }

        return All.FirstOrDefault(i => string.Equals(i.Value, stored, StringComparison.OrdinalIgnoreCase))?.Value ?? Default;
    }

    public static MapChoice Choice(string? stored)
    {
        var name = Resolve(stored);
        return All.First(i => i.Value == name);
    }
}
