using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Demo;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services;

/// <summary>
/// Thin wrapper around Core's <see cref="AdvisoryRefreshService"/> (or a synthetic
/// demo backend) so tests and Demo mode can share the exact same UI lifecycle.
/// </summary>
public interface IAdvisoryBackend : IDisposable
{
    AdvisorySnapshot Snapshot { get; }

    void EnableAfterDisclosure();

    void Disable();

    void SignOut();

    void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete);

    Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default);

    Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
        bool manual,
        IProgress<AdvisoryRefreshProgress>? progress,
        CancellationToken cancellationToken = default) => RefreshAsync(manual, cancellationToken);
}

/// <summary>Factory creating a scoped backend for one account and server connection.</summary>
public interface IAdvisoryBackendFactory
{
    IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode);
}

/// <summary>Newly matched advisories discovered by a complete refresh for the active scope (#750).</summary>
public sealed class NewAdvisoryMatchesEventArgs : EventArgs
{
    /// <summary>Creates an event carrying the active scope key, full snapshot and newly matched keys.</summary>
    public NewAdvisoryMatchesEventArgs(
        string scopeKey,
        AdvisorySnapshot snapshot,
        ImmutableArray<AdvisoryKey> newMatches)
    {
        ScopeKey = scopeKey;
        Snapshot = snapshot;
        NewMatches = newMatches;
    }

    /// <summary>The account and server connection scope key that produced these matches.</summary>
    public string ScopeKey { get; }

    /// <summary>The advisory snapshot captured after the refresh completed.</summary>
    public AdvisorySnapshot Snapshot { get; }

    /// <summary>The newly matched device/CVE pairs reported by Core's persistent baseline.</summary>
    public ImmutableArray<AdvisoryKey> NewMatches { get; }
}

/// <summary>
/// Application-level coordinator for opt-in firmware advisory checks (#748).
/// Owns the active connection's <see cref="IAdvisoryBackend"/>, keeps it fed from
/// <see cref="DeviceMonitor"/>, exposes progress/errors for the UI, and clears
/// private state on sign-out while preserving cached results across normal restarts.
/// </summary>
public interface IAdvisoryService : IDisposable
{
    AdvisorySnapshot Snapshot { get; }

    bool IsEnabled { get; }

    bool IsRefreshing { get; }

    string? ProgressText { get; }

    string? ErrorMessage { get; }

    bool IsDemoMode { get; }

    bool HasConnection { get; }

    string? ActiveScopeKey { get; }

    event EventHandler? Changed;

    /// <summary>Raised after a complete refresh discovers newly matched advisories for the active scope (#750).</summary>
    event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected
    {
        add { }
        remove { }
    }

    Task EnableAsync(CancellationToken cancellationToken = default);

    Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default);

    void Disable();

    DeviceAdvisoryResult? GetDeviceResult(int deviceId);

    DateTimeOffset? GetFirstDetectedAt(int deviceId, string cveId) => null;

    void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete);
}

internal sealed class CoreAdvisoryBackend : IAdvisoryBackend
{
    private readonly AdvisoryRefreshService _inner;

    public CoreAdvisoryBackend(
        string dataDirectory,
        string accountId,
        string connectionId,
        VulnerabilityDefinitionStore? definitionsStore = null)
    {
        _inner = new AdvisoryRefreshService(dataDirectory, accountId, connectionId, definitionsStore);
    }

    public AdvisorySnapshot Snapshot => _inner.Snapshot;

    public void EnableAfterDisclosure() => _inner.EnableAfterDisclosure();

    public void Disable() => _inner.Disable();

    public void SignOut() => _inner.SignOut();

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) =>
        _inner.UpdateVisibleDevices(devices, isComplete);

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) =>
        _inner.RefreshAsync(manual, cancellationToken);

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
        bool manual,
        IProgress<AdvisoryRefreshProgress>? progress,
        CancellationToken cancellationToken = default) =>
        _inner.RefreshAsync(manual, progress, cancellationToken);

    public void Dispose() => _inner.Dispose();
}

internal sealed class DefaultAdvisoryBackendFactory : IAdvisoryBackendFactory
{
    private readonly string _dataDirectory;
    private readonly VulnerabilityDefinitionStore? _definitionsStore;

    public DefaultAdvisoryBackendFactory(
        string? dataDirectory = null,
        VulnerabilityDefinitionStore? definitionsStore = null)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? AppPaths.DataDirectory : dataDirectory;
        _definitionsStore = definitionsStore;
    }

    public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode) =>
        isDemoMode
            ? new DemoAdvisoryBackend()
            : new CoreAdvisoryBackend(_dataDirectory, accountId, connectionId, _definitionsStore);
}

public sealed class AdvisoryService : IAdvisoryService
{
    private static readonly AdvisorySnapshot DisabledSnapshot =
        new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);

    private readonly ISessionService _session;
    private readonly DeviceMonitor _deviceMonitor;
    private readonly DemoMode _demo;
    private readonly IAdvisoryBackendFactory _factory;
    private readonly VulnerabilityDefinitionStore? _definitionsStore;
    private readonly string _dataDirectory;
    private readonly ILogger<AdvisoryService> _logger;
    private readonly object _gate = new();

    private IAdvisoryBackend? _backend;
    private string? _activeScopeKey;
    private string? _firstSeenPath;
    private Dictionary<AdvisoryKey, DateTimeOffset> _firstDetected = new();
    private IReadOnlyList<Device> _latestDevices = Array.Empty<Device>();
    private bool _hasInventory;
    private bool _inventoryComplete;
    private CancellationTokenSource? _refreshCts;
    private bool _isRefreshing;
    private string? _progressText;
    private string? _errorMessage;
    private bool _disposed;

    public AdvisoryService(
        ISessionService session,
        DeviceMonitor deviceMonitor,
        DemoMode demo,
        ILogger<AdvisoryService> logger,
        IAdvisoryBackendFactory? factory = null,
        VulnerabilityDefinitionStore? definitionsStore = null,
        string? dataDirectory = null)
    {
        _session = session;
        _deviceMonitor = deviceMonitor;
        _demo = demo;
        _logger = logger;
        _definitionsStore = definitionsStore;
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? AppPaths.DataDirectory : dataDirectory;
        _factory = factory ?? new DefaultAdvisoryBackendFactory(_dataDirectory, definitionsStore);

        _session.StateChanged += OnSessionStateChanged;
        _deviceMonitor.Polled += OnDevicesPolled;
        if (_definitionsStore is not null)
        {
            _definitionsStore.Changed += OnDefinitionsChanged;
        }

        SyncSession();
    }

    public event EventHandler? Changed;

    public event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected;

    public AdvisorySnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _backend?.Snapshot ?? DisabledSnapshot;
            }
        }
    }

    public bool IsEnabled => Snapshot.Enabled;

    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
            {
                return _isRefreshing;
            }
        }
    }

    public string? ProgressText
    {
        get
        {
            lock (_gate)
            {
                return _progressText;
            }
        }
    }

    public string? ErrorMessage
    {
        get
        {
            lock (_gate)
            {
                return _errorMessage;
            }
        }
    }

    public bool IsDemoMode => _demo.IsActive;

    public bool HasConnection
    {
        get
        {
            lock (_gate)
            {
                return _backend is not null;
            }
        }
    }

    public string? ActiveScopeKey
    {
        get
        {
            lock (_gate)
            {
                return _activeScopeKey;
            }
        }
    }

    public DeviceAdvisoryResult? GetDeviceResult(int deviceId)
    {
        var snapshot = Snapshot;
        if (!snapshot.Enabled)
        {
            return null;
        }

        foreach (var result in snapshot.Devices)
        {
            if (result.DeviceId == deviceId)
            {
                return result;
            }
        }

        return null;
    }

    public DateTimeOffset? GetFirstDetectedAt(int deviceId, string cveId)
    {
        if (string.IsNullOrWhiteSpace(cveId))
        {
            return null;
        }

        lock (_gate)
        {
            if (_firstDetected.TryGetValue(new AdvisoryKey(deviceId, cveId), out var seenAt))
            {
                return seenAt;
            }
        }

        return null;
    }

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete)
    {
        var list = devices?.ToArray() ?? Array.Empty<Device>();
        bool shouldBackgroundRefresh;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _latestDevices = list;
            _hasInventory = true;
            _inventoryComplete = isComplete;
            _backend?.UpdateVisibleDevices(list, isComplete);
            shouldBackgroundRefresh = _backend is { Snapshot.Enabled: true } && !_isRefreshing;
        }

        RaiseChanged();

        if (shouldBackgroundRefresh)
        {
            _ = RefreshAsync(manual: false);
        }
    }

    public async Task EnableAsync(CancellationToken cancellationToken = default)
    {
        IAdvisoryBackend? backend;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_backend is null)
            {
                SyncSessionLocked();
            }

            backend = _backend;
            if (backend is null)
            {
                _errorMessage = "Sign in to a LibreNMS server before enabling vulnerability checks.";
                RaiseChanged();
                return;
            }

            _errorMessage = null;
            if (_firstSeenPath is null && !_demo.IsActive && !string.IsNullOrWhiteSpace(_activeScopeKey))
            {
                _firstSeenPath = BuildFirstSeenPath(_dataDirectory, _activeScopeKey);
            }
            backend.EnableAfterDisclosure();
            if (_hasInventory)
            {
                backend.UpdateVisibleDevices(_latestDevices, _inventoryComplete);
            }
        }

        RaiseChanged();

        if (!_hasInventory && _session.IsConnected)
        {
            _deviceMonitor.Start();
            _deviceMonitor.RequestRefresh();
        }

        await RefreshAsync(manual: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default)
    {
        IAdvisoryBackend? backend;
        CancellationTokenSource linkedCts;
        lock (_gate)
        {
            if (_disposed || _backend is not { Snapshot.Enabled: true })
            {
                return;
            }

            if (_isRefreshing)
            {
                if (!manual)
                {
                    return;
                }

                _refreshCts?.Cancel();
            }

            backend = _backend;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _refreshCts = linkedCts;
            _isRefreshing = true;
            _errorMessage = null;
            _progressText = manual
                ? "Refreshing NVD and CISA KEV advisory data…"
                : "Checking cached and daily advisory data…";
        }

        RaiseChanged();

        try
        {
            var progress = new InlineProgress<AdvisoryRefreshProgress>(update =>
            {
                var formatted = FormatRefreshProgress(update);
                lock (_gate)
                {
                    if (!ReferenceEquals(_refreshCts, linkedCts))
                    {
                        return;
                    }

                    _progressText = formatted;
                }

                RaiseChanged();
            });

            var additions = await backend.RefreshAsync(manual, progress, linkedCts.Token).ConfigureAwait(false);
            NewAdvisoryMatchesEventArgs? matchArgs = null;
            lock (_gate)
            {
                if (ReferenceEquals(_backend, backend))
                {
                    var snapshot = backend.Snapshot;
                    SyncFirstDetectedLocked(snapshot, additions);
                    if (!additions.IsDefaultOrEmpty && !string.IsNullOrWhiteSpace(_activeScopeKey))
                    {
                        matchArgs = new NewAdvisoryMatchesEventArgs(_activeScopeKey, snapshot, additions);
                    }
                }
            }

            if (matchArgs is not null)
            {
                // Isolate notification subscribers so a delivery error never
                // surfaces as an advisory feed failure in the Vulnerabilities view.
                try
                {
                    NewMatchesDetected?.Invoke(this, matchArgs);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Advisory match notification subscriber failed");
                }
            }
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            // Cancelled by disable, sign-out, or a newer manual refresh.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Advisory refresh failed");
            lock (_gate)
            {
                if (ReferenceEquals(_refreshCts, linkedCts))
                {
                    _errorMessage = "Could not refresh advisory feeds. Cached results remain visible where available.";
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_refreshCts, linkedCts))
                {
                    _refreshCts = null;
                    _isRefreshing = false;
                    _progressText = null;
                }
            }

            linkedCts.Dispose();
            RaiseChanged();
        }
    }

    public void Disable()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            CancelRefreshLocked();
            _errorMessage = null;
            _progressText = null;
            _backend?.Disable();
            ClearFirstDetectedLocked(deleteFile: true);
        }

        RaiseChanged();
    }

    private void OnDefinitionsChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
        }

        RaiseChanged();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        bool shouldRefresh;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            shouldRefresh = SyncSessionLocked();
        }

        RaiseChanged();

        if (shouldRefresh)
        {
            _ = RefreshAsync(manual: false);
        }
    }

    private void OnDevicesPolled(object? sender, DevicePollResult result)
    {
        if (result.Succeeded)
        {
            UpdateVisibleDevices(result.Devices, isComplete: true);
        }
    }

    private void SyncSession()
    {
        bool shouldRefresh;
        lock (_gate)
        {
            shouldRefresh = SyncSessionLocked();
        }

        if (shouldRefresh)
        {
            _ = RefreshAsync(manual: false);
        }
    }

    private bool SyncSessionLocked()
    {
        if (!_session.IsConnected || _session.Connection is not { } connection)
        {
            CancelRefreshLocked();
            if (_backend is not null)
            {
                _backend.SignOut();
                _backend.Dispose();
                _backend = null;
            }

            _activeScopeKey = null;
            ClearFirstDetectedLocked(deleteFile: true);
            _latestDevices = Array.Empty<Device>();
            _hasInventory = false;
            _inventoryComplete = false;
            _errorMessage = null;
            _progressText = null;
            return false;
        }

        var (accountId, connectionId) = BuildScope(connection, _demo.IsActive);
        var scopeKey = $"{accountId}|{connectionId}";
        if (string.Equals(_activeScopeKey, scopeKey, StringComparison.Ordinal) && _backend is not null)
        {
            return false;
        }

        CancelRefreshLocked();
        if (_backend is not null)
        {
            // Switching account or server connection: dispose the old handle without
            // deleting another connection's offline cache unless it was an explicit sign-out.
            _backend.Dispose();
            _backend = null;
        }

        _activeScopeKey = scopeKey;
        _firstSeenPath = _demo.IsActive ? null : BuildFirstSeenPath(_dataDirectory, scopeKey);
        _firstDetected = _firstSeenPath is not null ? LoadFirstDetected(_firstSeenPath) : new Dictionary<AdvisoryKey, DateTimeOffset>();
        _latestDevices = Array.Empty<Device>();
        _hasInventory = false;
        _inventoryComplete = false;
        _errorMessage = null;
        _progressText = null;
        _backend = _factory.Create(accountId, connectionId, _demo.IsActive);
        if (_backend.Snapshot.Enabled)
        {
            SyncFirstDetectedLocked(_backend.Snapshot, ImmutableArray<AdvisoryKey>.Empty);
        }

        return false;
    }

    private void SyncFirstDetectedLocked(AdvisorySnapshot snapshot, ImmutableArray<AdvisoryKey> additions)
    {
        if (!snapshot.Enabled)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var changed = false;

        foreach (var added in additions)
        {
            if (!_firstDetected.ContainsKey(added))
            {
                _firstDetected[added] = now;
                changed = true;
            }
        }

        foreach (var device in snapshot.Devices)
        {
            foreach (var advisory in device.Advisories)
            {
                var key = new AdvisoryKey(device.DeviceId, advisory.CveId);
                if (!_firstDetected.ContainsKey(key))
                {
                    var seeded = _demo.IsActive
                        ? DemoFirstDetected(device.DeviceId, advisory.CveId, snapshot.LastSuccess ?? now)
                        : (device.SourceRetrievedAt ?? snapshot.LastSuccess ?? now);
                    _firstDetected[key] = seeded;
                    changed = true;
                }
            }
        }

        if (changed && _firstSeenPath is not null)
        {
            SaveFirstDetected(_firstSeenPath, _firstDetected);
        }
    }

    private void ClearFirstDetectedLocked(bool deleteFile)
    {
        _firstDetected.Clear();
        if (deleteFile && !string.IsNullOrWhiteSpace(_firstSeenPath))
        {
            try
            {
                if (File.Exists(_firstSeenPath))
                {
                    File.Delete(_firstSeenPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        _firstSeenPath = null;
    }

    private static DateTimeOffset DemoFirstDetected(int deviceId, string cveId, DateTimeOffset anchor) => cveId switch
    {
        "CVE-2024-21762" => anchor.AddHours(-2),
        "CVE-2023-20198" => anchor.AddHours(-8),
        "CVE-2024-20356" => anchor.AddDays(-2),
        "CVE-2024-31497" => anchor.AddDays(-4),
        _ => anchor.AddDays(-1).AddMinutes(-(deviceId % 45)),
    };

    private static string BuildFirstSeenPath(string dataDirectory, string scopeKey)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scopeKey)))[..16];
        return Path.Combine(dataDirectory, $"advisory-first-seen-{hash}.json");
    }

    private static Dictionary<AdvisoryKey, DateTimeOffset> LoadFirstDetected(string path)
    {
        var map = new Dictionary<AdvisoryKey, DateTimeOffset>();
        try
        {
            if (!File.Exists(path))
            {
                return map;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > 512 * 1024)
            {
                return map;
            }

            var entries = JsonSerializer.Deserialize<List<FirstSeenEntry>>(bytes);
            if (entries is null)
            {
                return map;
            }

            foreach (var entry in entries)
            {
                if (entry.DeviceId > 0 && !string.IsNullOrWhiteSpace(entry.CveId))
                {
                    map[new AdvisoryKey(entry.DeviceId, entry.CveId)] = entry.FirstDetectedAt;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return map;
    }

    private static void SaveFirstDetected(string path, Dictionary<AdvisoryKey, DateTimeOffset> map)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var entries = map
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key.DeviceId)
                .ThenBy(kv => kv.Key.CveId, StringComparer.Ordinal)
                .Take(2000)
                .Select(kv => new FirstSeenEntry(kv.Key.DeviceId, kv.Key.CveId, kv.Value))
                .ToList();
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entries));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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

    private sealed record FirstSeenEntry(int DeviceId, string CveId, DateTimeOffset FirstDetectedAt);

    /// <summary>Core's IDs for a connection's stored results, shared with the bundled network tools that read them.</summary>
    internal static (string AccountId, string ConnectionId) BuildScope(LibreNmsConnection connection, bool isDemoMode)
    {
        if (isDemoMode)
        {
            return ("demo", "demo");
        }

        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connection.ApiToken)));
        var connectionId = connection.WebRoot.AbsoluteUri.TrimEnd('/').ToLowerInvariant();
        return (tokenHash, connectionId);
    }

    private void CancelRefreshLocked()
    {
        _refreshCts?.Cancel();
        _refreshCts = null;
        _isRefreshing = false;
        _progressText = null;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    internal static string FormatRefreshProgress(AdvisoryRefreshProgress progress)
    {
        if (progress.Phase == AdvisoryRefreshPhase.KevCatalogue)
        {
            return progress.Total > 0
                ? $"Checking CISA KEV catalogue ({progress.Total} of {progress.Total} firmware checked)…"
                : "Checking CISA KEV catalogue…";
        }

        if (progress.Total <= 0)
        {
            return "Checking NVD firmware advisories…";
        }

        var current = Math.Clamp(progress.Completed + 1, 1, progress.Total);
        var target = (string.IsNullOrWhiteSpace(progress.CurrentProduct), string.IsNullOrWhiteSpace(progress.CurrentVersion)) switch
        {
            (false, false) => $" ({progress.CurrentProduct} {progress.CurrentVersion})",
            (false, true) => $" ({progress.CurrentProduct})",
            _ => string.Empty,
        };
        return $"Checking firmware {current} of {progress.Total}{target}…";
    }

    private sealed class InlineProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _session.StateChanged -= OnSessionStateChanged;
            _deviceMonitor.Polled -= OnDevicesPolled;
            if (_definitionsStore is not null)
            {
                _definitionsStore.Changed -= OnDefinitionsChanged;
            }
            CancelRefreshLocked();

            // Normal shutdown disposes without calling SignOut so offline restarts
            // keep the cached advisory results on disk.
            _backend?.Dispose();
            _backend = null;
        }
    }
}

/// <summary>
/// Synthetic, offline-only advisory backend for Demo mode. Never contacts NVD or CISA,
/// starts disabled so the disclosure/consent flow is testable, and maps generic demo
/// devices to representative CVE states (Critical/KEV, High, Medium, Low, Unresolved,
/// NoKnownMatches, UnsupportedProduct, MissingVersion).
/// </summary>
internal sealed class DemoAdvisoryBackend : IAdvisoryBackend
{
    private readonly object _sync = new();
    private bool _enabled;
    private DateTimeOffset? _lastSuccess;
    private IReadOnlyList<Device> _devices = Array.Empty<Device>();
    private AdvisorySnapshot _snapshot = new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);

    public AdvisorySnapshot Snapshot
    {
        get
        {
            lock (_sync)
            {
                return _snapshot;
            }
        }
    }

    public void EnableAfterDisclosure()
    {
        lock (_sync)
        {
            _enabled = true;
            _lastSuccess ??= DateTimeOffset.UtcNow;
            RebuildLocked();
        }
    }

    public void Disable()
    {
        lock (_sync)
        {
            _enabled = false;
            _lastSuccess = null;
            _snapshot = new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);
        }
    }

    public void SignOut() => Disable();

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete)
    {
        lock (_sync)
        {
            _devices = devices?.ToArray() ?? Array.Empty<Device>();
            if (_enabled)
            {
                RebuildLocked();
            }
        }
    }

    public async Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default)
    {
        if (manual)
        {
            await Task.Delay(180, cancellationToken).ConfigureAwait(false);
        }

        lock (_sync)
        {
            if (!_enabled)
            {
                return ImmutableArray<AdvisoryKey>.Empty;
            }

            _lastSuccess = DateTimeOffset.UtcNow;
            RebuildLocked();
            return ImmutableArray<AdvisoryKey>.Empty;
        }
    }

    public void Dispose()
    {
    }

    private void RebuildLocked()
    {
        var now = _lastSuccess ?? DateTimeOffset.UtcNow;
        var kevPublished = now.AddHours(-6);
        var builder = ImmutableArray.CreateBuilder<DeviceAdvisoryResult>(_devices.Count);

        foreach (var device in _devices.OrderBy(d => d.DeviceId))
        {
            builder.Add(BuildDemoResult(device, now, kevPublished));
        }

        var results = builder.ToImmutable();
        var hasPartial = results.Any(r =>
            !r.IsCurrent ||
            r.Status == DeviceAdvisoryStatus.Unresolved ||
            r.Advisories.Any(a => a.Applicability == AdvisoryApplicability.Unresolved));

        _snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: hasPartial,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: kevPublished,
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices: results);
    }

    private static DeviceAdvisoryResult BuildDemoResult(Device device, DateTimeOffset retrievedAt, DateTimeOffset kevPublished)
    {
        var os = (device.Os ?? string.Empty).Trim().ToLowerInvariant();
        var version = (device.Version ?? string.Empty).Trim();

        if (os is "iosxe" or "ios")
        {
            if (string.IsNullOrEmpty(version))
            {
                return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.MissingVersion, null, false, ImmutableArray<DeviceAdvisory>.Empty, device.Os, "Firmware version is not reported by LibreNMS.");
            }

            var advisories = ImmutableArray.Create(
                new DeviceAdvisory(
                    CveId: "CVE-2023-20198",
                    Summary: "A vulnerability in the web UI feature of Cisco IOS XE Software could allow an unauthenticated remote attacker to create an account with privilege level 15 access.",
                    Published: new DateTime(2023, 10, 16, 0, 0, 0, DateTimeKind.Utc),
                    LastModified: new DateTime(2025, 2, 10, 0, 0, 0, DateTimeKind.Utc),
                    Scores: ImmutableArray.Create(new AdvisoryScore("3.1", 10.0, "CRITICAL")),
                    Kev: new AdvisoryKev(new DateOnly(2023, 10, 16), kevPublished, retrievedAt),
                    EvidenceLinks: ImmutableArray.Create(
                        "https://nvd.nist.gov/vuln/detail/CVE-2023-20198",
                        "https://www.cisa.gov/known-exploited-vulnerabilities-catalog"),
                    Applicability: AdvisoryApplicability.PotentialMatch,
                    MatchedRanges: ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "16.12.1", null, null, "17.9.4a")),
                    MissingEvidence: null),
                new DeviceAdvisory(
                    CveId: "CVE-2024-20356",
                    Summary: "A command injection vulnerability in the web-based management interface could allow an authenticated administrator to execute arbitrary commands on the underlying OS.",
                    Published: new DateTime(2024, 4, 24, 0, 0, 0, DateTimeKind.Utc),
                    LastModified: new DateTime(2024, 11, 12, 0, 0, 0, DateTimeKind.Utc),
                    Scores: ImmutableArray.Create(new AdvisoryScore("3.1", 7.2, "HIGH")),
                    Kev: null,
                    EvidenceLinks: ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2024-20356"),
                    Applicability: AdvisoryApplicability.PotentialMatch,
                    MatchedRanges: ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "17.3.1", null, "17.9.3", null)),
                    MissingEvidence: null));

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.PotentialMatches, retrievedAt, true, advisories, device.Os)
            {
                Caveats = [VulnerabilityCaveat.ReleaseNotListed],
            };
        }

        if (os is "fortigate" or "panos" or "junos" or "routeros")
        {
            if (string.IsNullOrEmpty(version))
            {
                return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.MissingVersion, null, false, ImmutableArray<DeviceAdvisory>.Empty, device.Os, "Firmware version is not reported by LibreNMS.");
            }

            var advisories = ImmutableArray.Create(
                new DeviceAdvisory(
                    CveId: "CVE-2024-21762",
                    Summary: "An out-of-bounds write vulnerability in SSL VPN handling may allow a remote unauthenticated attacker to execute arbitrary code via crafted HTTP requests.",
                    Published: new DateTime(2024, 2, 9, 0, 0, 0, DateTimeKind.Utc),
                    LastModified: new DateTime(2025, 1, 18, 0, 0, 0, DateTimeKind.Utc),
                    Scores: ImmutableArray.Create(new AdvisoryScore("3.1", 9.8, "CRITICAL")),
                    Kev: new AdvisoryKev(new DateOnly(2024, 2, 9), kevPublished, retrievedAt),
                    EvidenceLinks: ImmutableArray.Create(
                        "https://nvd.nist.gov/vuln/detail/CVE-2024-21762",
                        "https://www.cisa.gov/known-exploited-vulnerabilities-catalog"),
                    Applicability: AdvisoryApplicability.PotentialMatch,
                    MatchedRanges: ImmutableArray.Create(new AdvisoryRange($"cpe:2.3:o:{os}:{os}:*:*:*:*:*:*:*:*", "7.0.0", null, "7.4.2", null)),
                    MissingEvidence: null),
                new DeviceAdvisory(
                    CveId: "CVE-2024-31497",
                    Summary: "Hardware-dependent advisory whose applicability could not be fully confirmed from SNMP hardware strings alone.",
                    Published: new DateTime(2024, 5, 14, 0, 0, 0, DateTimeKind.Utc),
                    LastModified: new DateTime(2024, 9, 3, 0, 0, 0, DateTimeKind.Utc),
                    Scores: ImmutableArray.Create(new AdvisoryScore("3.1", 5.9, "MEDIUM")),
                    Kev: null,
                    EvidenceLinks: ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2024-31497"),
                    Applicability: AdvisoryApplicability.Unresolved,
                    MatchedRanges: ImmutableArray.Create(new AdvisoryRange($"cpe:2.3:o:{os}:{os}:*:*:*:*:*:*:*:*", "7.0.0", null, null, "7.4.4")),
                    MissingEvidence: "Requires matching hardware revision not reported in SNMP inventory."));

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.PotentialMatches, retrievedAt, true, advisories, device.Os);
        }

        if (os is "nxos" or "arubaos" or "arubaos-cx")
        {
            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.NoKnownMatches, retrievedAt, true, ImmutableArray<DeviceAdvisory>.Empty, device.Os)
            {
                Caveats = [VulnerabilityCaveat.FewRecentCves, VulnerabilityCaveat.PatchLevelNotReported],
            };
        }

        if (os is "unifi")
        {
            var unresolved = ImmutableArray.Create(
                new DeviceAdvisory(
                    CveId: "CVE-2024-42028",
                    Summary: "Local management interface input validation issue on select wireless access point hardware models.",
                    Published: new DateTime(2024, 8, 22, 0, 0, 0, DateTimeKind.Utc),
                    LastModified: new DateTime(2024, 10, 1, 0, 0, 0, DateTimeKind.Utc),
                    Scores: ImmutableArray.Create(new AdvisoryScore("3.1", 4.3, "LOW")),
                    Kev: null,
                    EvidenceLinks: ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2024-42028"),
                    Applicability: AdvisoryApplicability.Unresolved,
                    MatchedRanges: ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:ui:unifi_ap_ac_lite_firmware:*:*:*:*:*:*:*:*", null, null, null, "6.6.73")),
                    MissingEvidence: "Hardware model string could not be matched conclusively to an NVD CPE entry."));

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.Unresolved, retrievedAt, true, unresolved, device.Os, "Hardware model string could not be matched conclusively to an NVD CPE entry.");
        }

        return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.UnsupportedProduct, null, false, ImmutableArray<DeviceAdvisory>.Empty, device.Os, "Operating system is not in the active vulnerability definitions.");
    }
}
