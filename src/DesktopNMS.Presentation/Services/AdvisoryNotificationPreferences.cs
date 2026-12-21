using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Demo;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Services;

/// <summary>
/// Persisted desktop notification preferences for opt-in firmware advisory alerts
/// and lock-screen notification privacy (#750). Kept separate from Core's
/// <see cref="AppSettings"/> so desktop-only options persist without a Core schema bump.
/// </summary>
public sealed record AdvisoryNotificationOptions(
    bool Enabled = false,
    AdvisorySeverityLevel MinimumSeverity = AdvisorySeverityLevel.High,
    bool KevOnly = false,
    bool HideDetailsOnLockScreen = false)
{
    /// <summary>Opt-in defaults: advisory notifications off, High &amp; Critical minimum, KEV-only off, privacy redaction off.</summary>
    public static AdvisoryNotificationOptions Default { get; } = new();

    /// <summary>Clamps an unknown or out-of-range severity loaded from disk back to <see cref="AdvisorySeverityLevel.High"/>.</summary>
    public AdvisoryNotificationOptions Normalise()
    {
        var severity = MinimumSeverity is >= AdvisorySeverityLevel.Low and <= AdvisorySeverityLevel.Critical
            ? MinimumSeverity
            : AdvisorySeverityLevel.High;
        return severity == MinimumSeverity ? this : this with { MinimumSeverity = severity };
    }
}

/// <summary>Stores and publishes <see cref="AdvisoryNotificationOptions"/>.</summary>
public interface IAdvisoryNotificationPreferencesStore
{
    AdvisoryNotificationOptions Current { get; }

    event EventHandler<AdvisoryNotificationOptions>? Changed;

    void Save(AdvisoryNotificationOptions options);
}

/// <summary>
/// JSON-backed store for <see cref="AdvisoryNotificationOptions"/> in
/// <c>advisory-notifications.json</c>. Demo mode stays strictly in memory.
/// </summary>
public sealed class AdvisoryNotificationPreferencesStore : IAdvisoryNotificationPreferencesStore
{
    private const string FileName = "advisory-notifications.json";
    private const int MaxFileBytes = 64 * 1024;

    private readonly string? _path;
    private readonly object _gate = new();
    private AdvisoryNotificationOptions _current;

    public AdvisoryNotificationPreferencesStore(DemoMode? demo = null, string? dataDirectory = null)
    {
        if (demo?.IsActive == true)
        {
            _path = null;
            _current = AdvisoryNotificationOptions.Default;
            return;
        }

        var dir = string.IsNullOrWhiteSpace(dataDirectory) ? AppPaths.DataDirectory : dataDirectory;
        _path = Path.Combine(dir, FileName);
        _current = Load(_path);
    }

    public AdvisoryNotificationOptions Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<AdvisoryNotificationOptions>? Changed;

    public void Save(AdvisoryNotificationOptions options)
    {
        var normalised = (options ?? AdvisoryNotificationOptions.Default).Normalise();
        bool changed;
        lock (_gate)
        {
            changed = _current != normalised;
            _current = normalised;
            if (_path is not null)
            {
                WriteFile(_path, normalised);
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, normalised);
        }
    }

    private static AdvisoryNotificationOptions Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return AdvisoryNotificationOptions.Default;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > MaxFileBytes)
            {
                return AdvisoryNotificationOptions.Default;
            }

            var dto = JsonSerializer.Deserialize<StoredOptions>(bytes);
            if (dto is null)
            {
                return AdvisoryNotificationOptions.Default;
            }

            var severity = Enum.TryParse<AdvisorySeverityLevel>(dto.MinimumSeverity, ignoreCase: true, out var parsed)
                ? parsed
                : AdvisorySeverityLevel.High;

            return new AdvisoryNotificationOptions(
                dto.Enabled,
                severity,
                dto.KevOnly,
                dto.HideDetailsOnLockScreen).Normalise();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return AdvisoryNotificationOptions.Default;
        }
    }

    private static void WriteFile(string path, AdvisoryNotificationOptions options)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var dto = new StoredOptions(
                options.Enabled,
                options.MinimumSeverity.ToString(),
                options.KevOnly,
                options.HideDetailsOnLockScreen);

            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(dto));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the updated in-memory preferences even if disk persistence fails.
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed record StoredOptions(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("minimumSeverity")] string? MinimumSeverity,
        [property: JsonPropertyName("kevOnly")] bool KevOnly,
        [property: JsonPropertyName("hideDetailsOnLockScreen")] bool HideDetailsOnLockScreen);
}
