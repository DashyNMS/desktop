using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Demo;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopNMS.Services;

/// <summary>
/// Coordinates opt-in native desktop notifications for newly matched firmware
/// advisories (#750). Relies on Core's persistent per-account baseline so initial
/// enable and repeated refreshes stay quiet, each new match alerts once, and
/// turning alerts off or switching accounts withdraws stale notifications.
/// </summary>
public sealed class AdvisoryNotificationService : IDisposable
{
    public const string TagPrefix = "advisory-";
    public const string SummaryTag = "advisory-summary";

    private readonly IAdvisoryService _advisories;
    private readonly IAdvisoryNotificationPreferencesStore _preferences;
    private readonly ISettingsStore _settings;
    private readonly IDeviceCache _devices;
    private readonly IAlertNotificationService _notifications;
    private readonly DemoMode? _demo;
    private readonly TimeProvider _time;
    private readonly ILogger<AdvisoryNotificationService> _logger;
    private string? _lastObservedScope;
    private bool _wasEnabled;
    private bool _disposed;

    public AdvisoryNotificationService(
        IAdvisoryService advisories,
        IAdvisoryNotificationPreferencesStore preferences,
        ISettingsStore settings,
        IDeviceCache devices,
        IAlertNotificationService notifications,
        DemoMode? demo = null,
        TimeProvider? time = null,
        ILogger<AdvisoryNotificationService>? logger = null)
    {
        _advisories = advisories;
        _preferences = preferences;
        _settings = settings;
        _devices = devices;
        _notifications = notifications;
        _demo = demo;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<AdvisoryNotificationService>.Instance;
        _lastObservedScope = _advisories.ActiveScopeKey;
        _wasEnabled = _advisories.IsEnabled;

        _advisories.NewMatchesDetected += OnNewMatchesDetected;
        _advisories.Changed += OnAdvisoriesChanged;
        _preferences.Changed += OnPreferencesChanged;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>
    /// Evaluates newly matched advisories against opt-in preferences, master
    /// notification switch, severity threshold, CISA KEV filter, quiet hours,
    /// summary collapse threshold and lock-screen privacy.
    /// </summary>
    public IReadOnlyList<AdvisoryNotification> Plan(NewAdvisoryMatchesEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var notificationSettings = _settings.Current.Notifications;
        var options = _preferences.Current;
        if (!notificationSettings.Enabled || !options.Enabled || !_advisories.IsEnabled)
        {
            return Array.Empty<AdvisoryNotification>();
        }

        if (args.NewMatches.IsDefaultOrEmpty || !IsScopeActive(args.ScopeKey))
        {
            return Array.Empty<AdvisoryNotification>();
        }

        var minSeverity = options.MinimumSeverity;
        var kevOnly = options.KevOnly;
        var hideDetails = options.HideDetailsOnLockScreen;
        var localNow = _time.GetLocalNow().DateTime;
        var nameStyle = _settings.Current.DeviceNameStyle;

        var byDevice = args.Snapshot.Devices.ToDictionary(d => d.DeviceId);
        var matched = new List<(AdvisoryKey Key, DeviceAdvisory Advisory, AdvisorySeverityInfo Severity, AlertSeverity AlertSeverity, string DeviceName)>();

        foreach (var key in args.NewMatches.Distinct())
        {
            if (!byDevice.TryGetValue(key.DeviceId, out var deviceResult))
            {
                continue;
            }

            var advisory = deviceResult.Advisories.FirstOrDefault(a =>
                a.Applicability == AdvisoryApplicability.PotentialMatch
                && string.Equals(a.CveId, key.CveId, StringComparison.OrdinalIgnoreCase));
            if (advisory is null)
            {
                continue;
            }

            var severity = AdvisoryPresentation.ResolveSeverity(advisory.Scores);
            // "All severities" (Low) includes unscored CVEs (Unknown = 0) so
            // newly published or unrated CISA KEV advisories are never silently dropped.
            if (minSeverity != AdvisorySeverityLevel.Low && severity.Level < minSeverity)
            {
                continue;
            }

            if (kevOnly && advisory.Kev is null)
            {
                continue;
            }

            var alertSeverity = MapToAlertSeverity(severity.Level);
            if (notificationSettings.IsInQuietHours(localNow, alertSeverity))
            {
                continue;
            }

            var device = _devices.Get(key.DeviceId);
            var fallback = $"Device {key.DeviceId.ToString(CultureInfo.InvariantCulture)}";
            var deviceName = nameStyle.Resolve(device, device?.Hostname);
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                deviceName = fallback;
            }

            matched.Add((key, advisory, severity, alertSeverity, deviceName));
        }

        if (matched.Count == 0)
        {
            return Array.Empty<AdvisoryNotification>();
        }

        var maxIndividual = Math.Max(1, notificationSettings.MaxToastsPerPoll);
        if (matched.Count > maxIndividual)
        {
            var highestLevel = matched.Max(m => m.Severity.Level);
            var highestAlertSeverity = MapToAlertSeverity(highestLevel);
            var sevSettings = notificationSettings.ForSeverity(highestAlertSeverity);
            var distinctDevices = matched.Select(m => m.Key.DeviceId).Distinct().Count();
            var kevCount = matched.Count(m => m.Advisory.Kev is not null);
            var (title, body, detail) = NotificationPrivacyFormatter.FormatAdvisorySummary(
                matched.Count,
                distinctDevices,
                kevCount,
                hideDetails);

            return new[]
            {
                new AdvisoryNotification(
                    SummaryTag,
                    title,
                    body,
                    detail,
                    highestAlertSeverity,
                    sevSettings.Persistence != ToastPersistence.Transient,
                    sevSettings.PlaySound,
                    args.ScopeKey,
                    DeviceId: null,
                    CveId: null,
                    hideDetails),
            };
        }

        var planned = new List<AdvisoryNotification>(matched.Count);
        foreach (var item in matched)
        {
            var sevSettings = notificationSettings.ForSeverity(item.AlertSeverity);
            var (title, body, detail) = NotificationPrivacyFormatter.FormatAdvisory(
                item.Key.CveId,
                item.DeviceName,
                item.Severity,
                item.Advisory.Kev is not null,
                item.Advisory.Summary,
                hideDetails);

            planned.Add(new AdvisoryNotification(
                BuildTag(args.ScopeKey, item.Key.DeviceId, item.Key.CveId),
                title,
                body,
                detail,
                item.AlertSeverity,
                sevSettings.Persistence != ToastPersistence.Transient,
                sevSettings.PlaySound,
                args.ScopeKey,
                item.Key.DeviceId,
                item.Key.CveId,
                hideDetails));
        }

        return planned;
    }

    /// <summary>Delivers planned notifications for a refresh batch through the active native notifier.</summary>
    public void Handle(NewAdvisoryMatchesEventArgs args)
    {
        if (_disposed || _demo?.IsActive == true)
        {
            return;
        }

        var planned = Plan(args);
        if (planned.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Notifying {Count} newly matched firmware advisory notification(s)", planned.Count);
        foreach (var notification in planned)
        {
            if (!_preferences.Current.Enabled || !_settings.Current.Notifications.Enabled || !IsScopeActive(args.ScopeKey))
            {
                _notifications.WithdrawAdvisoryNotifications();
                return;
            }

            _notifications.ShowAdvisory(notification);
        }
    }

    /// <summary>
    /// Verifies that an incoming notification click still belongs to the currently
    /// active account and server connection so switching accounts cannot open another
    /// account's device.
    /// </summary>
    public bool IsScopeActive(string? scopeKey) =>
        !string.IsNullOrWhiteSpace(scopeKey)
        && _advisories.IsEnabled
        && string.Equals(_advisories.ActiveScopeKey, scopeKey, StringComparison.Ordinal);

    /// <summary>
    /// Short, deterministic tag under Windows' 64-character toast tag limit,
    /// unique per account/connection scope, device and CVE.
    /// </summary>
    public static string BuildTag(string scopeKey, int deviceId, string cveId)
    {
        var input = $"{scopeKey}|{deviceId.ToString(CultureInfo.InvariantCulture)}|{cveId.ToUpperInvariant()}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..16];
        return TagPrefix + hash;
    }

    private void OnNewMatchesDetected(object? sender, NewAdvisoryMatchesEventArgs e) => Handle(e);

    private void OnAdvisoriesChanged(object? sender, EventArgs e)
    {
        var currentScope = _advisories.ActiveScopeKey;
        var currentEnabled = _advisories.IsEnabled;

        // Withdraw only on a real transition (switching away from a connected
        // scope or disabling checks), never on initial startup before sign-in.
        var switchedAwayFromActiveScope = _lastObservedScope is not null
            && !string.Equals(_lastObservedScope, currentScope, StringComparison.Ordinal);
        var disabledChecks = _wasEnabled && !currentEnabled;

        _lastObservedScope = currentScope;
        _wasEnabled = currentEnabled;

        if (switchedAwayFromActiveScope || disabledChecks)
        {
            _notifications.WithdrawAdvisoryNotifications();
        }
    }

    private void OnPreferencesChanged(object? sender, AdvisoryNotificationOptions options)
    {
        if (!options.Enabled)
        {
            _notifications.WithdrawAdvisoryNotifications();
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (!settings.Notifications.Enabled)
        {
            _notifications.WithdrawAdvisoryNotifications();
        }
    }

    private static AlertSeverity MapToAlertSeverity(AdvisorySeverityLevel level) => level switch
    {
        AdvisorySeverityLevel.Critical => AlertSeverity.Critical,
        AdvisorySeverityLevel.High or AdvisorySeverityLevel.Medium => AlertSeverity.Warning,
        _ => AlertSeverity.Ok,
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.NewMatchesDetected -= OnNewMatchesDetected;
        _advisories.Changed -= OnAdvisoriesChanged;
        _preferences.Changed -= OnPreferencesChanged;
        _settings.Changed -= OnSettingsChanged;
    }
}

/// <summary>
/// Encodes and decodes the account-scoped navigation payload carried by a native
/// advisory notification across Windows, macOS and Linux (#750). Stores only a
/// one-way digest of the scope key so neither server URLs nor token hashes are
/// ever persisted in OS notification storage.
/// </summary>
public static class AdvisoryNotificationPayload
{
    /// <summary>Produces a one-way digest of an account/connection scope key safe for OS notification payloads.</summary>
    public static string HashScope(string scopeKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("advisory-scope:" + scopeKey)))[..32];
    }

    /// <summary>Returns true when <paramref name="scopeToken"/> matches <paramref name="activeScopeKey"/> (as a digest or exact scope).</summary>
    public static bool MatchesScope(string? scopeToken, string? activeScopeKey)
    {
        if (string.IsNullOrWhiteSpace(scopeToken) || string.IsNullOrWhiteSpace(activeScopeKey))
        {
            return false;
        }

        return string.Equals(scopeToken, HashScope(activeScopeKey), StringComparison.Ordinal)
            || string.Equals(scopeToken, activeScopeKey, StringComparison.Ordinal);
    }

    public static string Encode(string scopeKey, int? deviceId, string? cveId)
    {
        var dto = new PayloadDto(HashScope(scopeKey), deviceId, cveId);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(dto);
        return Convert.ToBase64String(json)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool TryDecode(string? encoded, out string? scopeToken, out int? deviceId, out string? cveId)
    {
        scopeToken = null;
        deviceId = null;
        cveId = null;
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return false;
        }

        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            var padding = (4 - (base64.Length % 4)) % 4;
            if (padding > 0)
            {
                base64 = base64 + new string('=', padding);
            }

            var bytes = Convert.FromBase64String(base64);
            var dto = System.Text.Json.JsonSerializer.Deserialize<PayloadDto>(bytes);
            if (dto is null || string.IsNullOrWhiteSpace(dto.ScopeHash))
            {
                return false;
            }

            scopeToken = dto.ScopeHash;
            deviceId = dto.DeviceId is > 0 ? dto.DeviceId : null;
            cveId = string.IsNullOrWhiteSpace(dto.CveId) ? null : dto.CveId.Trim();
            return true;
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private sealed record PayloadDto(string ScopeHash, int? DeviceId, string? CveId);
}
