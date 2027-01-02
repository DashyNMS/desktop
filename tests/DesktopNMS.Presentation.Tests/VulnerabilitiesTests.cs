using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Demo;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class VulnerabilitiesTests
{
    private sealed class FakeSessionService : ISessionService
    {
        public bool IsConnected { get; private set; }
        public LibreNmsConnection? Connection { get; private set; }
        public SystemInfo? ServerInfo => null;
        public event EventHandler? StateChanged;

        public void Connect(string serverUrl = "https://nms.example.net/", string token = "demo-token-1")
        {
            Connection = new LibreNmsConnection(new Uri(serverUrl), token);
            IsConnected = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SignOut(bool forgetToken)
        {
            IsConnected = false;
            Connection = null;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<ConnectionTestResult> SignInAsync(string serverUrl, string apiToken, bool allowUntrustedCertificate, bool rememberToken, CancellationToken cancellationToken = default, string? backupAddress = null) =>
            throw new NotSupportedException();
        public Task<ConnectionTestResult> ReconnectAsync(string serverUrl, string? newApiToken, bool allowUntrustedCertificate, string? backupAddress, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void TrustCertificate(DesktopNMS.Core.Security.CertificateDetails certificate) { }
        public Task<ConnectionTestResult?> TryRestoreAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ConnectionTestResult?>(null);
    }

    private sealed class FakeSettingsStore : ISettingsStore
    {
        public AppSettings Current { get; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) => Changed?.Invoke(this, settings);
    }

    private sealed class FakeDeviceCache : IDeviceCache
    {
        private readonly Dictionary<int, Device> _devices = new();
        public bool IsLoaded => _devices.Count > 0;
        public DateTimeOffset? LastRefreshed => DateTimeOffset.UtcNow;
        public IReadOnlyCollection<Device> All => _devices.Values;
        public void Seed(IEnumerable<Device> devices)
        {
            _devices.Clear();
            foreach (var d in devices) _devices[d.DeviceId] = d;
        }
        public Device? Get(int deviceId) => _devices.GetValueOrDefault(deviceId);
        public Device? FindByAddress(string? address) => _devices.Values.FirstOrDefault(d => d.Ip == address || d.Hostname == address);
        public Task EnsureCurrentAsync(IEnumerable<int> deviceIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateFrom(IReadOnlyList<Device> devices) => Seed(devices);
        public void Invalidate() => _devices.Clear();
    }

    private sealed class FakeWindowService : IWindowService
    {
        public bool ConfirmResult { get; set; } = true;
        public (int DeviceId, string? CveId)? LastOpenedDeviceVulnerabilities { get; private set; }
        public Uri? LastOpenedUrl { get; private set; }

        public bool Confirm(string title, string message, string confirmLabel, bool destructive = false) => ConfirmResult;
        public void ShowDeviceVulnerabilities(int deviceId, string? cveId = null) => LastOpenedDeviceVulnerabilities = (deviceId, cveId);
        public void OpenUrl(Uri url) => LastOpenedUrl = url;

        public void ShowMain() { }
        public void HideMain() { }
        public void ShowDevicesTab() { }
        public void ShowAlertsForDevice(int deviceId, string deviceName) { }
        public void ShowDeviceDetail(int deviceId) { }
        public void ShowDeviceGraph(int deviceId, string graphName) { }
        public void ShowDevicePortGraph(int deviceId, string ifName, string graphType) { }
        public void ShowDeviceWireless(int deviceId) { }
        public void ShowDevicePort(int deviceId, int portId) { }
        public void ShowDeviceEventLog(int deviceId, int? eventId = null) { }
        public void ShowDeviceAlerts(int deviceId, int? alertLogId = null) { }
        public void AddPortGraphToDashboard(int deviceId, string ifName, string graphType, string title) { }
        public void ShowDeviceGraylog(int deviceId, GraylogMessage? message = null) { }
        public void ShowGraylogMessage(GraylogMessage message) { }
        public bool ShowWhatsNew() => false;
        public void ShowLicences() { }
        public void ShowNeighbour(string viewId, string? name, string? mac = null) { }
        public void ShowNeighbour(DesktopNMS.Core.Topology.Neighbour neighbour) { }
        public NeighbourViewDefinition? ShowNeighbourViewEditor(NeighbourViewDefinition? existing) => null;
        public void CloseDeviceDetail(int deviceId) { }
        public void ShowDevicesFilteredByLocation(string location) { }
        public void ShowDevicesFilteredByLocations(IReadOnlyCollection<string> locations) { }
        public void ShowDevicesFilteredByGroup(string groupName) { }
        public void ShowDevicesWithState(DeviceState state) { }
        public void ShowAlertsWithSeverity(AlertSeverity? severity) { }
        public bool ShowSettingsDialog(SettingsSection? section = null) => false;
        public void ShowMainTab(MainTab tab) { }
        public void ShowSettingsSection(SettingsSection section) { }
        public void ShowDeviceFiltersDialog() { }
        public void ShowNetworkSearchFiltersDialog() { }
        public bool ShowSignInDialog() => false;
        public bool ShowAddDeviceDialog() => false;
        public bool ShowBulkAddDevicesDialog() => false;
        public bool ShowAddDeviceGroupDialog() => false;
        public bool ShowEditDeviceGroupDialog(DeviceGroup group) => false;
        public bool ShowAddDevicesToGroupDialog(IReadOnlyList<int> deviceIds) => false;
        public bool ShowAddLocationDialog() => false;
        public bool ShowEditLocationDialog(Location location) => false;
        public bool ShowAddRuleDialog() => false;
        public bool ShowEditRuleDialog(AlertRule rule) => false;
        public bool ShowDuplicateRuleDialog(AlertRule rule) => false;
        public string? ShowScheduleMaintenanceDialog(int deviceId, string deviceName) => null;
        public string? ShowScheduleMaintenanceDialog(IReadOnlyList<MaintenanceTarget> devices) => null;
        public string? ShowScheduleMaintenanceDialog(MaintenanceScope scope) => null;
        public bool ShowAddAlertTemplateDialog() => false;
        public bool ShowEditAlertTemplateDialog(AlertTemplate template) => false;
        public void ShowHelp(DesktopNMS.Services.Help.HelpTopic topic) { }
        public void OpenExternalTool(Uri uri) { }
        public void ShowError(string title, string message) { }
        public void ShowInformation(string title, string message) { }
        public bool ConfirmTyped(string title, string message, string confirmLabel, string requiredText, string inputPrompt = "Type the name to confirm") => true;
        public bool ConfirmTrustCertificate(string service, DesktopNMS.Core.Security.CertificateDetails certificate) => false;
        public (bool Confirmed, bool DontAskAgain) ConfirmWithOptOut(string title, string message, string confirmLabel, string dontAskAgainLabel = "Don't ask me again") => (true, false);
        public void Exit() { }
    }

    private sealed class StubAdvisoryService : IAdvisoryService
    {
        private AdvisorySnapshot _snapshot;
        public int EnableCalls { get; private set; }
        public int RefreshCalls { get; private set; }
        public int DisableCalls { get; private set; }

        public StubAdvisoryService(AdvisorySnapshot? initial = null)
        {
            _snapshot = initial ?? new AdvisorySnapshot(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);
        }

        public AdvisorySnapshot Snapshot => _snapshot;
        public bool IsEnabled => _snapshot.Enabled;
        public bool IsRefreshing { get; set; }
        public string? ProgressText { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsDemoMode => true;
        public bool HasConnection => true;
        public string? ActiveScopeKey { get; set; } = "scope-a";
        public event EventHandler? Changed;

        public void SetSnapshot(AdvisorySnapshot snapshot)
        {
            _snapshot = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task EnableAsync(CancellationToken cancellationToken = default)
        {
            EnableCalls++;
            _snapshot = _snapshot with { Enabled = true };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default)
        {
            RefreshCalls++;
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void Disable()
        {
            DisableCalls++;
            _snapshot = new AdvisorySnapshot(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public DeviceAdvisoryResult? GetDeviceResult(int deviceId) =>
            _snapshot.Enabled ? _snapshot.Devices.FirstOrDefault(d => d.DeviceId == deviceId) : null;

        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }
        public void Dispose() { }
    }

    private sealed class FakeNotificationStateStore : INotificationStateStore
    {
        public AlertWatchState Load() => new(null, new Dictionary<AlertKey, AlertWatchEntry>(), false);
        public void Save(AlertWatchState state) { }
    }

    /// <summary>
    /// The fleet page and the bundled server on the same stored results and the same demo devices
    /// (#752): Intelligence must never contradict the page beside it, or write to the app's cache.
    /// </summary>
    [McpBundleFact]
    public async Task Intelligence_answers_with_what_the_fleet_page_shows()
    {
        var directory = Directory.CreateTempSubdirectory("dashynms-advisory-parity-").FullName;
        try
        {
            using var server = new DemoServer(new DesktopNMS.Core.Demo.DemoResponder(), NullLogger.Instance);
            server.Start();
            var connection = new LibreNmsConnection(server.Address, "example-token");
            var (account, scope) = AdvisoryService.BuildScope(connection, isDemoMode: false);
            static string Hash(string id) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)));
            var cache = Path.Combine(directory, "cache", "advisories", Hash(account), Hash(scope) + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, StoredResults);

            var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
            using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
            client.Connect(connection);
            var devices = await client.Devices.ListAsync();
            using var results = new AdvisoryRefreshService(directory, account, scope);
            results.UpdateVisibleDevices(devices, isComplete: true);

            var devicesCache = new FakeDeviceCache();
            devicesCache.Seed(devices);
            var settings = new FakeSettingsStore();
            using var page = new VulnerabilitiesViewModel(new StubAdvisoryService(results.Snapshot),
                CreateMonitor(new FakeSessionService(), settings, devicesCache), devicesCache, settings, new FakeWindowService());
            var values = DesktopNMS.Services.Intelligence.McpToolHost.ToolSettings(connection, settings.Current, () => null, () => null);
            values.AddRange(DesktopNMS.Services.Intelligence.McpToolHost.AdvisoryResults(connection, null, directory, demo: false));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var tools = await DesktopNMS.Services.Intelligence.StdioMcpToolProcess.StartAsync(
                McpBundleTests.Executable, values, NullLogger.Instance, timeout.Token);

            var answer = await tools.CallAsync("firmware_vulnerabilities", new Dictionary<string, object?> { ["cve"] = "CVE-2099-1001" }, timeout.Token);
            Assert.False(answer.IsError, answer.Output);
            using var json = System.Text.Json.JsonDocument.Parse(answer.Output);
            var data = json.RootElement.GetProperty("data");
            var coverage = data.GetProperty("coverage");

            Assert.NotEqual(0, page.AffectedDeviceCount);
            Assert.Equal(page.AffectedDeviceCount, coverage.GetProperty("affected").GetInt32());
            Assert.Equal(page.AssessedDeviceCount, coverage.GetProperty("assessed").GetInt32());
            Assert.Equal(page.UnsupportedDeviceCount, coverage.GetProperty("unsupported").GetInt32());
            Assert.Equal(page.MissingVersionDeviceCount, coverage.GetProperty("missing_version").GetInt32());
            Assert.Equal(page.UnavailableDeviceCount, coverage.GetProperty("unavailable").GetInt32());
            Assert.Equal(page.TotalScopedDeviceCount, coverage.GetProperty("devices").GetInt32());
            var finding = page.Findings[0];
            var vulnerability = Assert.Single(data.GetProperty("vulnerabilities").EnumerateArray());
            Assert.Equal(finding.CveId, vulnerability.GetProperty("cve").GetString());
            Assert.Equal(finding.Severity.ToString(), vulnerability.GetProperty("severity").GetString(), ignoreCase: true);
            Assert.Equal(finding.IsKev, vulnerability.GetProperty("known_exploited").GetBoolean());
            Assert.Equal(page.Findings.Select(f => f.DeviceId).Order(),
                data.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("device_id").GetInt32()).Order());
            Assert.Equal(StoredResults, File.ReadAllText(cache));

            // Turned off while the server is running, which clears the file.
            results.Disable();
            using var off = System.Text.Json.JsonDocument.Parse((await tools.CallAsync("firmware_vulnerabilities", new Dictionary<string, object?>(), timeout.Token)).Output);
            Assert.False(off.RootElement.GetProperty("data").GetProperty("checks_on").GetBoolean());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A cache file as Core writes it, holding one synthetic advisory for the demo's core switches.</summary>
    private const string StoredResults = """
        {"Enabled": true, "LastAttempt": "2099-01-05T00:00:00+00:00", "LastSuccess": "2099-01-05T00:00:00+00:00", "Kev": {"Published": "2099-01-04T00:00:00+00:00", "RetrievedAt": "2099-01-05T00:00:00+00:00", "Entries": {"CVE-2099-1001": "2099-01-03"}}, "KevLastAttempt": "2099-01-05T00:00:00+00:00", "LatestKevComplete": true, "Lookups": [{"Query": {"Product": {"Part": "o", "Vendor": "cisco", "Product": "ios_xe"}, "Version": "17.12.3", "Alternate": null, "Update": null}, "LastAttempt": "2099-01-05T00:00:00+00:00", "LastComplete": {"RetrievedAt": "2099-01-05T00:00:00+00:00", "Advisories": [{"Id": "CVE-2099-1001", "Summary": "Synthetic IOS XE advisory.", "Published": "2099-01-02T03:04:05", "LastModified": "2099-01-03T03:04:05", "Scores": [{"Version": "3.1", "BaseScore": 8.6, "Severity": "HIGH"}], "References": ["https://example.net/advisory"], "Configurations": [{"Nodes": [{"Operator": "OR", "CpeMatch": [{"Criteria": "cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "Vulnerable": true, "VersionStartIncluding": "17.12.1", "VersionStartExcluding": null, "VersionEndIncluding": null, "VersionEndExcluding": "17.12.4", "MatchCriteriaId": "00000000-0000-0000-0000-000000000001"}], "Negate": false}], "Operator": "AND", "Negate": false}], "Status": null}], "Applicability": {"CpeName": "cpe:2.3:o:cisco:ios_xe:17.12.3:*:*:*:*:*:*:*", "Included": ["00000000-0000-0000-0000-000000000001"], "Excluded": []}}, "Pending": {"TotalResults": null, "Advisories": [], "Applicability": null}, "PendingSince": null, "LatestComplete": true}], "Seen": []}
        """;

    private static DeviceMonitor CreateMonitor(ISessionService session, ISettingsStore settings, IDeviceCache cache)
    {
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, new FakeNotificationStateStore(), cache, NullLogger<AlertMonitor>.Instance);
        return new DeviceMonitor(client, session, settings, cache, alertMonitor, new StaticActivity(), NullLogger<DeviceMonitor>.Instance);
    }

    private sealed class StaticActivity : IAppActivity
    {
        public bool IsInBackground => false;
        public event EventHandler? Changed { add { } remove { } }
    }

    private static List<Device> SyntheticFleet() =>
    [
        new Device { DeviceId = 1, Hostname = "core-sw-01.example.net", SysName = "core-sw-01", Ip = "192.0.2.10", Os = "iosxe", Hardware = "C9300-48P", Version = "17.6.5", Location = "DC1" },
        new Device { DeviceId = 2, Hostname = "edge-fw-01.example.net", SysName = "edge-fw-01", Ip = "192.0.2.1", Os = "fortigate", Hardware = "FortiGate-60F", Version = "7.4.1", Location = "Branch" },
        new Device { DeviceId = 3, Hostname = "dist-sw-01.example.net", SysName = "dist-sw-01", Ip = "192.0.2.11", Os = "nxos", Hardware = "N9K-C93180YC-FX", Version = "10.3(2)", Location = "DC1" },
        new Device { DeviceId = 4, Hostname = "dc-ups-1.example.net", SysName = "dc-ups-1", Ip = "192.0.2.50", Os = "apc", Hardware = "Smart-UPS", Version = "6.8.2", Location = "DC1" },
        new Device { DeviceId = 5, Hostname = "branch-sw-02.example.net", SysName = "branch-sw-02", Ip = "198.51.100.12", Os = "ios", Hardware = "WS-C2960X", Version = "", Location = "Branch" },
    ];

    private static AdvisorySnapshot SyntheticSnapshot(DateTimeOffset now, bool stale = false)
    {
        var kev = new AdvisoryKev(new DateOnly(2023, 10, 16), now.AddHours(-2), now);
        var critKev = new DeviceAdvisory(
            "CVE-2023-20198",
            "Cisco IOS XE web UI privilege escalation.",
            new DateTime(2023, 10, 16, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            [new AdvisoryScore("3.1", 10.0, "CRITICAL")],
            kev,
            ["https://nvd.nist.gov/vuln/detail/CVE-2023-20198"],
            AdvisoryApplicability.PotentialMatch,
            [new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "16.12.1", null, null, "17.9.4a")],
            null);

        var high = new DeviceAdvisory(
            "CVE-2024-21762",
            "FortiOS SSL VPN out-of-bounds write.",
            new DateTime(2024, 2, 9, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            [new AdvisoryScore("3.1", 8.6, "HIGH")],
            null,
            ["https://nvd.nist.gov/vuln/detail/CVE-2024-21762"],
            AdvisoryApplicability.PotentialMatch,
            [new AdvisoryRange("cpe:2.3:o:fortinet:fortios:*:*:*:*:*:*:*:*", "7.0.0", null, "7.4.2", null)],
            null);

        var uncertain = new DeviceAdvisory(
            "CVE-2024-99999",
            "=SUM(1+1) formula test summary",
            new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2024, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            [new AdvisoryScore("3.1", 5.3, "MEDIUM")],
            null,
            ["https://nvd.nist.gov/vuln/detail/CVE-2024-99999"],
            AdvisoryApplicability.Unresolved,
            [new AdvisoryRange("cpe:2.3:o:fortinet:fortios:*:*:*:*:*:*:*:*", "7.0.0", null, null, "7.4.4")],
            "Hardware revision missing from SNMP.");

        return new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now.AddHours(-2),
            KevRetrievedAt: now,
            IsKevCurrent: !stale,
            Devices:
            [
                new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, now, !stale, [critKev]),
                new DeviceAdvisoryResult(2, DeviceAdvisoryStatus.PotentialMatches, now, !stale, [high, uncertain]),
                new DeviceAdvisoryResult(3, DeviceAdvisoryStatus.NoKnownMatches, now, !stale, []),
                new DeviceAdvisoryResult(4, DeviceAdvisoryStatus.UnsupportedProduct, null, false, []),
                new DeviceAdvisoryResult(5, DeviceAdvisoryStatus.MissingVersion, null, false, []),
            ]);
    }

    [Fact]
    public void Disclosure_mentions_vendor_product_firmware_and_public_ip_and_decline_makes_no_requests()
    {
        var session = new FakeSessionService();
        var settings = new FakeSettingsStore();
        var cache = new FakeDeviceCache();
        using var monitor = CreateMonitor(session, settings, cache);
        var advisories = new StubAdvisoryService();
        var windows = new FakeWindowService();
        using var vm = new VulnerabilitiesViewModel(advisories, monitor, cache, settings, windows);

        Assert.True(vm.ShowConsentCard);
        Assert.False(vm.IsEnabled);
        Assert.Contains("vendor", vm.ConsentDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("product", vm.ConsentDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("firmware version", vm.ConsentDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("public IP", vm.PublicIpDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only to vulnerability checks", vm.ScopeDisclosureText, StringComparison.OrdinalIgnoreCase);

        vm.DeclineCommand.Execute(null);
        Assert.True(vm.WasDeclined);
        Assert.False(vm.IsEnabled);
        Assert.Equal(0, advisories.EnableCalls);
        Assert.Equal(0, advisories.RefreshCalls);
    }

    [Fact]
    public void Filters_reconcile_totals_and_csv_export_neutralizes_formulas()
    {
        var session = new FakeSessionService();
        var settings = new FakeSettingsStore();
        var cache = new FakeDeviceCache();
        var fleet = SyntheticFleet();
        cache.Seed(fleet);
        using var monitor = CreateMonitor(session, settings, cache);
        var now = DateTimeOffset.UtcNow;
        var advisories = new StubAdvisoryService(SyntheticSnapshot(now));
        var windows = new FakeWindowService();
        using var vm = new VulnerabilitiesViewModel(advisories, monitor, cache, settings, windows);

        // Unfiltered totals reconcile with all 3 findings across 2 devices.
        Assert.Equal(3, vm.VisibleFindingCount);
        Assert.Equal(2, vm.AffectedDeviceCount);
        Assert.Equal(3, vm.DistinctCveCount);
        Assert.Equal(1, vm.KevFindingCount);
        Assert.Equal(3, vm.AssessedDeviceCount);
        Assert.Equal(5, vm.TotalScopedDeviceCount);
        Assert.Equal(1, vm.UnsupportedDeviceCount);
        Assert.Equal(1, vm.MissingVersionDeviceCount);

        // Filter to Critical only -> reconciles to 1 device, 1 CVE, 1 KEV.
        vm.ToggleSeverityFilter("Critical", additive: false);
        Assert.Equal(1, vm.VisibleFindingCount);
        Assert.Equal(1, vm.AffectedDeviceCount);
        Assert.Equal(1, vm.DistinctCveCount);
        Assert.Equal(1, vm.KevFindingCount);

        // Filter by Location = Branch (after resetting severity) -> 2 findings on 1 device, 0 KEV.
        vm.SelectAllSeverities();
        vm.LocationFilter.IsolateOne("branch");
        Assert.Equal(2, vm.VisibleFindingCount);
        Assert.Equal(1, vm.AffectedDeviceCount);
        Assert.Equal(2, vm.DistinctCveCount);
        Assert.Equal(0, vm.KevFindingCount);
        Assert.Equal(1, vm.AssessedDeviceCount);
        Assert.Equal(2, vm.TotalScopedDeviceCount);

        // Safe CSV export only contains filtered rows and prefixes leading '=' with single quote.
        var csv = vm.CsvExport.ToCsv();
        Assert.DoesNotContain("CVE-2023-20198", csv, StringComparison.Ordinal);
        Assert.Contains("CVE-2024-21762", csv, StringComparison.Ordinal);
        Assert.Contains("CVE-2024-99999", csv, StringComparison.Ordinal);
        Assert.Contains("'=SUM(1+1) formula test summary", csv, StringComparison.Ordinal);

        // Navigating to device opens Device Details on Vulnerabilities with CVE selected.
        vm.OpenDeviceForFinding(vm.SelectedFinding);
        Assert.NotNull(windows.LastOpenedDeviceVulnerabilities);
        Assert.Equal(2, windows.LastOpenedDeviceVulnerabilities!.Value.DeviceId);
    }

    [Fact]
    public void Distinguishes_stale_data_unavailable_data_and_no_matches()
    {
        var session = new FakeSessionService();
        var settings = new FakeSettingsStore();
        var cache = new FakeDeviceCache();
        cache.Seed(SyntheticFleet());
        using var monitor = CreateMonitor(session, settings, cache);
        var now = DateTimeOffset.UtcNow;

        // Stale snapshot
        var advisories = new StubAdvisoryService(SyntheticSnapshot(now, stale: true));
        var windows = new FakeWindowService();
        using var vm = new VulnerabilitiesViewModel(advisories, monitor, cache, settings, windows);
        Assert.True(vm.IsStale);
        Assert.Contains("Stale", vm.SummaryText, StringComparison.OrdinalIgnoreCase);

        // Data unavailable snapshot (never treated as zero matches!)
        advisories.SetSnapshot(new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: now,
            LastSuccess: null,
            KevCataloguePublished: null,
            KevRetrievedAt: null,
            IsKevCurrent: false,
            Devices: [new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.DataUnavailable, null, false, [])]));
        Assert.True(vm.IsDataUnavailable);
        Assert.False(vm.ShowNoMatchesState);

        // Assessed with zero matches
        advisories.SetSnapshot(new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: false,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now,
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices: [new DeviceAdvisoryResult(3, DeviceAdvisoryStatus.NoKnownMatches, now, true, [])]));
        Assert.False(vm.IsDataUnavailable);
        Assert.True(vm.ShowNoMatchesState);
    }

    [Fact]
    public void Offline_restart_preserves_consent_and_sign_out_clears_private_cache()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-advisory-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var session = new FakeSessionService();
            var settings = new FakeSettingsStore();
            var cache = new FakeDeviceCache();
            using var monitor = CreateMonitor(session, settings, cache);
            session.Connect("https://nms.example.net/", "test-token-alpha");

            // First run: enable and persist consent on disk (no network needed for EnableAfterDisclosure)
            var backendFactory = new DefaultAdvisoryBackendFactory(tempDir);
            var service1 = new AdvisoryService(session, monitor, new DemoMode(isActive: false), NullLogger<AdvisoryService>.Instance, backendFactory);
            Assert.False(service1.IsEnabled);

            // Simulate user enabling via Core backend directly (without hitting live NVD)
            var coreBackend = new AdvisoryRefreshService(tempDir,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("test-token-alpha"))),
                "https://nms.example.net");
            coreBackend.EnableAfterDisclosure();
            coreBackend.Dispose();
            service1.Dispose();

            // Second run (offline restart): consent is still enabled on disk
            using var service2 = new AdvisoryService(session, monitor, new DemoMode(isActive: false), NullLogger<AdvisoryService>.Instance, backendFactory);
            Assert.True(service2.IsEnabled);

            // Sign out: clears private cache on disk and resets to disabled
            session.SignOut(forgetToken: true);
            Assert.False(service2.IsEnabled);

            // Third run after sign-out: stays disabled
            session.Connect("https://nms.example.net/", "test-token-alpha");
            Assert.False(service2.IsEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Firmware_upgrade_updates_demo_and_device_detail_findings()
    {
        var settings = new FakeSettingsStore();
        var windows = new FakeWindowService();
        var device = new Device { DeviceId = 1, Hostname = "core-sw-01.example.net", SysName = "core-sw-01", Ip = "192.0.2.10", Os = "iosxe", Hardware = "C9300-48P", Version = "17.6.5", Location = "DC1" };
        var now = DateTimeOffset.UtcNow;
        var advisories = new StubAdvisoryService(SyntheticSnapshot(now));

        using var detailVm = new DeviceVulnerabilitiesViewModel(1, () => device, advisories, settings, windows);
        Assert.True(detailVm.IsEnabled);
        Assert.True(detailVm.HasFindings);
        Assert.Equal(1, detailVm.PotentialMatchCount);
        Assert.Equal("17.6.5", detailVm.InstalledFirmware);

        detailVm.SelectCve("CVE-2023-20198");
        Assert.Equal("CVE-2023-20198", detailVm.SelectedFinding?.CveId);

        // Simulate firmware upgrade resolving the CVE
        device.Version = "17.9.5";
        advisories.SetSnapshot(new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: false,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now,
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices: [new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.NoKnownMatches, now, true, [])]));
        detailVm.RefreshDeviceContext();

        Assert.False(detailVm.HasFindings);
        Assert.Equal(0, detailVm.PotentialMatchCount);
        Assert.Equal("17.9.5", detailVm.InstalledFirmware);
        Assert.Equal("No known CVE matches", detailVm.EmptyStateTitle);

        // Disable from Device Details clears advisory state
        detailVm.DisableCommand.Execute(null);
        Assert.False(detailVm.IsEnabled);
        Assert.Equal(1, advisories.DisableCalls);
    }

    [Fact]
    public void Unsupported_only_fleet_does_not_show_no_known_matches()
    {
        var session = new FakeSessionService();
        var settings = new FakeSettingsStore();
        var cache = new FakeDeviceCache();
        cache.Seed(SyntheticFleet());
        using var monitor = CreateMonitor(session, settings, cache);
        var now = DateTimeOffset.UtcNow;

        var advisories = new StubAdvisoryService(new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now,
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices:
            [
                new DeviceAdvisoryResult(4, DeviceAdvisoryStatus.UnsupportedProduct, null, false, []),
                new DeviceAdvisoryResult(5, DeviceAdvisoryStatus.MissingVersion, null, false, []),
            ]));
        var windows = new FakeWindowService();
        using var vm = new VulnerabilitiesViewModel(advisories, monitor, cache, settings, windows);

        Assert.True(vm.ShowNoAssessedDevicesState);
        Assert.False(vm.ShowNoMatchesState);
    }

    [Fact]
    public void AdvisoryService_clears_previous_inventory_on_connection_switch_and_forwards_firmware_upgrades()
    {
        var session = new FakeSessionService();
        var settings = new FakeSettingsStore();
        var cache = new FakeDeviceCache();
        using var monitor = CreateMonitor(session, settings, cache);

        var createdBackends = new List<RecordingBackend>();
        var factory = new RecordingBackendFactory(createdBackends);

        session.Connect("https://nms-a.example.net/", "token-a");
        using var service = new AdvisoryService(session, monitor, new DemoMode(isActive: false), NullLogger<AdvisoryService>.Instance, factory);
        Assert.Single(createdBackends);
        var backendA = createdBackends[0];

        service.UpdateVisibleDevices(
            [new Device { DeviceId = 1, Hostname = "core-sw-01.example.net", Os = "iosxe", Version = "17.6.5" }],
            isComplete: true);
        Assert.Single(backendA.LastDevices);
        Assert.Equal("17.6.5", backendA.LastDevices[0].Version);

        // Firmware upgrade forwards the new version to the active backend
        service.UpdateVisibleDevices(
            [new Device { DeviceId = 1, Hostname = "core-sw-01.example.net", Os = "iosxe", Version = "17.9.5" }],
            isComplete: true);
        Assert.Equal("17.9.5", backendA.LastDevices[0].Version);

        // Switching to a different LibreNMS connection must NOT forward connection A's inventory
        session.Connect("https://nms-b.example.net/", "token-b");
        Assert.Equal(2, createdBackends.Count);
        var backendB = createdBackends[1];
        Assert.Empty(backendB.LastDevices);
    }

    private sealed class RecordingBackend : IAdvisoryBackend
    {
        public IReadOnlyList<Device> LastDevices { get; private set; } = Array.Empty<Device>();
        public AdvisorySnapshot Snapshot => new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty);
        public void EnableAfterDisclosure() { }
        public void Disable() { }
        public void SignOut() { }
        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) => LastDevices = devices.ToArray();
        public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) => Task.FromResult(ImmutableArray<AdvisoryKey>.Empty);
        public void Dispose() { }
    }

    private sealed class RecordingBackendFactory(List<RecordingBackend> created) : IAdvisoryBackendFactory
    {
        public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode)
        {
            var backend = new RecordingBackend();
            created.Add(backend);
            return backend;
        }
    }
}
