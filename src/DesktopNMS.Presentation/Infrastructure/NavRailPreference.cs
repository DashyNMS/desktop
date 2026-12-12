using System.Text.Json;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Persists whether the user explicitly chose an expanded or collapsed navigation rail (#669),
/// separate from <see cref="AppSettings.NavExpanded"/> (which defaults to false in Core 2.0)
/// so wide windows can default to the labelled rail while an explicit collapse survives restart.
/// </summary>
public static class NavRailPreference
{
    /// <summary>Window width (DIPs) at or above which the rail starts expanded when the user has not chosen.</summary>
    public const double DefaultExpandedMinWidth = 1280;

    /// <summary>Default preference file inside the active desktop profile.</summary>
    public static string DefaultFilePath => Path.Combine(AppPaths.DataDirectory, "nav-rail.json");

    /// <summary>
    /// Resolves the initial rail state for a window of <paramref name="windowWidth"/> DIPs.
    /// An explicit saved preference always wins; otherwise an existing expanded setting wins;
    /// otherwise windows at least <see cref="DefaultExpandedMinWidth"/> wide start expanded.
    /// </summary>
    public static bool ResolveInitial(bool settingsNavExpanded, bool? savedPreference, double windowWidth)
    {
        if (savedPreference.HasValue)
        {
            return savedPreference.Value;
        }

        if (settingsNavExpanded)
        {
            return true;
        }

        return windowWidth >= DefaultExpandedMinWidth;
    }

    /// <summary>Reads the explicit preference from disk, or null if none has been saved yet.</summary>
    public static bool? Load(string? path = null)
    {
        var file = path ?? DefaultFilePath;
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            var info = new FileInfo(file);
            if (info.Length is <= 0 or > 512)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("expanded", out var prop)
                && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.GetBoolean();
            }
        }
        catch (Exception)
        {
            // Never let a corrupt or unreadable UI preference block startup.
        }

        return null;
    }

    /// <summary>Writes the user's explicit rail choice atomically to disk.</summary>
    public static void Save(bool expanded, string? path = null)
    {
        var file = path ?? DefaultFilePath;
        try
        {
            var directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = file + ".tmp";
            File.WriteAllText(temp, expanded ? "{\"expanded\":true}" : "{\"expanded\":false}");
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception)
        {
            // Best-effort persistence: the in-memory toggle still applies.
        }
    }
}
