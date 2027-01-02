using DesktopNMS.Core.Configuration;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Whether Poller Status was last left grouped by poller group (#882). Kept
/// beside the sidebar's choice (<see cref="NavRailPreference"/>) rather than in
/// Core's settings, as no other app has this page to share it with.
/// </summary>
public static class PollerGroupingPreference
{
    private const string Grouped = "grouped";

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "poller-status-view.txt");

    /// <summary>False, the flat list, until someone chooses otherwise.</summary>
    public static bool Load(string? path = null)
    {
        try
        {
            var file = path ?? FilePath;
            return File.Exists(file) && File.ReadAllText(file).Trim() == Grouped;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never let a display preference stop the page.
            return false;
        }
    }

    public static void Save(bool grouped, string? path = null)
    {
        try
        {
            var file = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, grouped ? Grouped : "flat");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The choice still holds until the app closes.
        }
    }
}
