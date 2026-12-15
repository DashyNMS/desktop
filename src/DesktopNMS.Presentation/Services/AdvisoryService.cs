using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
}

/// <summary>Factory creating a scoped backend for one account and server connection.</summary>
public interface IAdvisoryBackendFactory
{
    IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode);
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

    Task EnableAsync(CancellationToken cancellationToken = default);

    Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default);

    void Disable();

    DeviceAdvisoryResult? GetDeviceResult(int deviceId);

    void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete);
}

internal sealed class CoreAdvisoryBackend : IAdvisoryBackend
{
    private readonly AdvisoryRefreshService _inner;

    public CoreAdvisoryBackend(string dataDirectory, string accountId, string connectionId)
    {
        _inner = new AdvisoryRefreshService(dataDirectory, accountId, connectionId);
    }

    public AdvisorySnapshot Snapshot => _inner.Snapshot;

    public void EnableAfterDisclosure() => _inner.EnableAfterDisclosure();

    public void Disable() => _inner.Disable();

    public void SignOut() => _inner.SignOut();

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) =>
        _inner.UpdateVisibleDevices(devices, isComplete);

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) =>
        _inner.RefreshAsync(manual, cancellationToken);

    public void Dispose() => _inner.Dispose();
}

internal sealed class DefaultAdvisoryBackendFactory : IAdvisoryBackendFactory
{
    private readonly string _dataDirectory;

    public DefaultAdvisoryBackendFactory(string? dataDirectory = null)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? AppPaths.DataDirectory : dataDirectory;
    }

    public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode) =>
        isDemoMode
            ? new DemoAdvisoryBackend()
            : new CoreAdvisoryBackend(_dataDirectory, accountId, connectionId);
}

public sealed class AdvisoryService : IAdvisoryService
{
    private static readonly AdvisorySnapshot DisabledSnapshot =
        new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);

    private readonly ISessionService _session;
    private readonly DeviceMonitor _deviceMonitor;
    private readonly DemoMode _demo;
    private readonly IAdvisoryBackendFactory _factory;
    private readonly ILogger<AdvisoryService> _logger;
    private readonly object _gate = new();

    private IAdvisoryBackend? _backend;
    private string? _activeScopeKey;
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
        IAdvisoryBackendFactory? factory = null)
    {
        _session = session;
        _deviceMonitor = deviceMonitor;
        _demo = demo;
        _logger = logger;
        _factory = factory ?? new DefaultAdvisoryBackendFactory();

        _session.StateChanged += OnSessionStateChanged;
        _deviceMonitor.Polled += OnDevicesPolled;

        SyncSession();
    }

    public event EventHandler? Changed;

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
            await backend.RefreshAsync(manual, linkedCts.Token).ConfigureAwait(false);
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
        _latestDevices = Array.Empty<Device>();
        _hasInventory = false;
        _inventoryComplete = false;
        _errorMessage = null;
        _progressText = null;
        _backend = _factory.Create(accountId, connectionId, _demo.IsActive);

        return false;
    }

    private static (string AccountId, string ConnectionId) BuildScope(LibreNmsConnection connection, bool isDemoMode)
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
                return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.MissingVersion, null, false, ImmutableArray<DeviceAdvisory>.Empty);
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

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.PotentialMatches, retrievedAt, true, advisories);
        }

        if (os is "fortigate" or "panos" or "junos" or "routeros")
        {
            if (string.IsNullOrEmpty(version))
            {
                return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.MissingVersion, null, false, ImmutableArray<DeviceAdvisory>.Empty);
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

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.PotentialMatches, retrievedAt, true, advisories);
        }

        if (os is "nxos" or "arubaos" or "arubaos-cx")
        {
            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.NoKnownMatches, retrievedAt, true, ImmutableArray<DeviceAdvisory>.Empty);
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

            return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.Unresolved, retrievedAt, true, unresolved);
        }

        return new DeviceAdvisoryResult(device.DeviceId, DeviceAdvisoryStatus.UnsupportedProduct, null, false, ImmutableArray<DeviceAdvisory>.Empty);
    }
}
