using System;
using System.IO;
using System.Text.Json;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Persists whether the user has confirmed sharing dashboard data with their
/// Intelligence provider so the inline confirmation only appears once per
/// profile rather than on every builder session.
/// </summary>
public sealed class DashboardSharingPreference
{
    private readonly string _path;
    private bool? _allowed;

    /// <summary>Default preference file inside the active desktop profile.</summary>
    public static string DefaultFilePath => Path.Combine(AppPaths.DataDirectory, "dashboard-sharing.json");

    public DashboardSharingPreference(string? path = null, bool? initial = null)
    {
        _path = path ?? DefaultFilePath;
        _allowed = initial;
    }

    /// <summary>True once the user has allowed dashboard data sharing.</summary>
    public bool IsAllowed => _allowed ??= Load(_path);

    /// <summary>Records the user's confirmation in memory and atomically on disk.</summary>
    public void Allow()
    {
        _allowed = true;
        Save(_path);
    }

    /// <summary>Reads the saved sharing confirmation from disk, or false if none has been saved yet.</summary>
    public static bool Load(string? path = null)
    {
        var file = path ?? DefaultFilePath;
        try
        {
            if (!File.Exists(file))
            {
                return false;
            }

            var info = new FileInfo(file);
            if (info.Length is <= 0 or > 512)
            {
                return false;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("allowed", out var prop)
                && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.GetBoolean();
            }
        }
        catch (Exception)
        {
            // Never let a corrupt or unreadable UI preference block the builder.
        }

        return false;
    }

    /// <summary>Writes the user's confirmation atomically to disk.</summary>
    public static void Save(string? path = null)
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
            File.WriteAllText(temp, "{\"allowed\":true}");
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception)
        {
            // Best-effort persistence: the in-memory confirmation still applies for this run.
        }
    }
}
