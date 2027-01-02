using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

public sealed class VulnerabilitiesViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    [Fact]
    public void Advisory_severity_pills_meet_wcag_aa_contrast()
    {
        foreach (var level in Enum.GetValues<AdvisorySeverityLevel>())
        {
            var bg = Assert.IsAssignableFrom<ISolidColorBrush>(
                Converters.AdvisorySeverityToBrush.Convert(level, typeof(IBrush), null, CultureInfo.InvariantCulture));
            var fg = Assert.IsAssignableFrom<ISolidColorBrush>(
                Converters.AdvisorySeverityToForegroundBrush.Convert(level, typeof(IBrush), null, CultureInfo.InvariantCulture));

            var ratio = ThemeSetup.ContrastRatio(fg.Color, bg.Color);
            Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
                $"Severity {level} pill contrast {ratio:F2}:1 is below WCAG AA (4.5:1).");
        }
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Fleet_and_device_vulnerability_views_render_in_both_themes(string themeName)
    {
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }

        var now = DateTimeOffset.UtcNow;
        var advisory = new DeviceAdvisory(
            "CVE-2023-20198",
            "Synthetic Cisco IOS XE web UI advisory.",
            new DateTime(2023, 10, 16, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            [new AdvisoryScore("3.1", 10.0, "CRITICAL")],
            new AdvisoryKev(new DateOnly(2023, 10, 16), now, now),
            ["https://nvd.nist.gov/vuln/detail/CVE-2023-20198"],
            AdvisoryApplicability.PotentialMatch,
            [new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "16.12.1", null, null, "17.9.4a")],
            null);

        var snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: false,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now,
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices: [new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, now, true, [advisory]) { Caveats = [VulnerabilityCaveat.ReleaseNotListed] }]);

        var settings = new InMemorySettings();
        var cache = new InMemoryDeviceCache(new Device
        {
            DeviceId = 1,
            Hostname = "core-sw-01.example.net",
            SysName = "core-sw-01",
            Ip = "192.0.2.10",
            Os = "iosxe",
            Hardware = "C9300-48P",
            Version = "17.6.5",
            Location = "DC1",
        });
        var session = new InertSession();
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, new InertNotificationStateStore(), cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, new StaticActivity(), NullLogger<DeviceMonitor>.Instance);
        var advisories = new StaticAdvisoryService(snapshot);
        var windows = new InertWindowService();

        using var fleetVm = new VulnerabilitiesViewModel(advisories, deviceMonitor, cache, settings, windows);
        var fleetView = new VulnerabilitiesView { DataContext = fleetVm };
        var host1 = new Window { Width = 1280, Height = 800, Content = fleetView, RequestedThemeVariant = variant };
        host1.Resources.MergedDictionaries.Add(LoadPalette());
        host1.Resources["MonoFont"] = FontFamily.Default;
        host1.Show();
        try
        {
            Assert.Equal(1, fleetVm.VisibleFindingCount);
            var grid = fleetView.FindControl<DataGrid>("FindingsGrid");
            Assert.NotNull(grid);
            Assert.NotNull(fleetView.FindControl<TextBox>("SearchBox"));
            Assert.NotNull(fleetView.FindControl<Button>("FiltersButton"));
            Assert.Equal("Release not listed by NVD", Assert.Single(ShownCaveats(fleetView)).Label);
        }
        finally
        {
            host1.Close();
        }

        using var deviceVm = new DeviceVulnerabilitiesViewModel(1, () => cache.Get(1), advisories, settings, windows);
        var deviceView = new VulnerabilitiesSection { DataContext = deviceVm };
        var host2 = new Window { Width = 1000, Height = 700, Content = deviceView, RequestedThemeVariant = variant };
        host2.Resources.MergedDictionaries.Add(LoadPalette());
        host2.Resources["MonoFont"] = FontFamily.Default;
        host2.Show();
        try
        {
            Assert.True(deviceVm.HasFindings);
            Assert.Equal("CVE-2023-20198", deviceVm.SelectedFinding?.CveId);
            Assert.Equal("Release not listed by NVD", Assert.Single(ShownCaveats(deviceView)).Label);
        }
        finally
        {
            host2.Close();
        }
    }

    private static IEnumerable<VulnerabilityCaveatItem> ShownCaveats(Control view) =>
        view.GetVisualDescendants().OfType<CaveatNotes>().Where(notes => notes.IsEffectivelyVisible)
            .SelectMany(notes => (IReadOnlyList<VulnerabilityCaveatItem>)notes.DataContext!);

    [AvaloniaFact]
    public void VulnerabilitiesView_UnsupportedBreakdown_ShowsInPopoverAndEmptyState()
    {
        var device = new Device { DeviceId = 20, Hostname = "sw-procurve.example.net", Os = "procurve", Version = "WC.16.11.0018" };
        var snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: DateTimeOffset.UtcNow,
            LastSuccess: DateTimeOffset.UtcNow,
            KevCataloguePublished: DateTimeOffset.UtcNow,
            KevRetrievedAt: DateTimeOffset.UtcNow,
            IsKevCurrent: true,
            Devices: ImmutableArray.Create(
                new DeviceAdvisoryResult(20, DeviceAdvisoryStatus.UnsupportedProduct, null, false, ImmutableArray<DeviceAdvisory>.Empty, "procurve")));

        var settings = new InMemorySettings();
        var cache = new InMemoryDeviceCache(device);
        var session = new InertSession();
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, new InertNotificationStateStore(), cache, NullLogger<AlertMonitor>.Instance);
        var monitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, new StaticActivity(), NullLogger<DeviceMonitor>.Instance);
        using var vm = new VulnerabilitiesViewModel(new StaticAdvisoryService(snapshot), monitor, cache, settings, new InertWindowService());

        var view = new VulnerabilitiesView { DataContext = vm };
        var host = new Window { Width = 1280, Height = 820, Content = view };
        host.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var unsupportedBtn = view.FindControl<Button>("UnsupportedMetricButton");
            Assert.NotNull(unsupportedBtn);
            Assert.NotNull(unsupportedBtn!.Flyout);

            var emptyCard = view.FindControl<Border>("EmptyStateBreakdownCard");
            Assert.NotNull(emptyCard);
            Assert.True(emptyCard!.IsVisible);
            Assert.Single(vm.UnsupportedDeviceTypes);
            Assert.Equal("HP ProCurve (procurve) · 1", vm.UnsupportedDeviceTypes[0].DisplayWithCount);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public void VulnerabilitiesView_UnsupportedBreakdownFlyout_ButtonsExecuteCommands()
    {
        var devices = new[]
        {
            new Device { DeviceId = 20, Hostname = "sw-procurve-01.example.net", Os = "procurve", Version = "WC.16.11.0018" },
            new Device { DeviceId = 21, Hostname = "sw-procurve-02.example.net", Os = "procurve", Version = "WC.16.11.0018" },
            new Device { DeviceId = 22, Hostname = "sw-missing-ver.example.net", Os = "iosxe", Version = "" },
        };
        var snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: DateTimeOffset.UtcNow,
            LastSuccess: DateTimeOffset.UtcNow,
            KevCataloguePublished: DateTimeOffset.UtcNow,
            KevRetrievedAt: DateTimeOffset.UtcNow,
            IsKevCurrent: true,
            Devices: ImmutableArray.Create(
                new DeviceAdvisoryResult(20, DeviceAdvisoryStatus.UnsupportedProduct, null, false, ImmutableArray<DeviceAdvisory>.Empty, "procurve"),
                new DeviceAdvisoryResult(21, DeviceAdvisoryStatus.UnsupportedProduct, null, false, ImmutableArray<DeviceAdvisory>.Empty, "procurve"),
                new DeviceAdvisoryResult(22, DeviceAdvisoryStatus.MissingVersion, null, false, ImmutableArray<DeviceAdvisory>.Empty, "iosxe")));

        var settings = new InMemorySettings();
        var cache = new InMemoryDeviceCache(devices);
        var session = new InertSession();
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, new InertNotificationStateStore(), cache, NullLogger<AlertMonitor>.Instance);
        using var monitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, new StaticActivity(), NullLogger<DeviceMonitor>.Instance);
        var windows = new InertWindowService();
        using var vm = new VulnerabilitiesViewModel(new StaticAdvisoryService(snapshot), monitor, cache, settings, windows);

        var view = new VulnerabilitiesView { DataContext = vm };
        var host = new Window { Width = 1280, Height = 820, Content = view };
        host.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var unsupportedBtn = view.FindControl<Button>("UnsupportedMetricButton")!;
            var flyout = Assert.IsType<Flyout>(unsupportedBtn.Flyout);
            flyout.ShowAt(unsupportedBtn);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var flyoutRoot = Assert.IsAssignableFrom<Control>(flyout.Content);
            var typesList = flyoutRoot.FindControl<ItemsControl>("UnsupportedTypesList")!;
            var typeButton = Assert.Single(typesList.GetVisualDescendants().OfType<Button>(), b => b.Command == vm.InspectUnsupportedTypeCommand);
            Assert.NotNull(typeButton.Command);

            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(typeButton)).Invoke();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal([20, 21], windows.ShownDeviceIdFilters.Single());

            // The definitions link beside it (#823).
            flyout.ShowAt(unsupportedBtn);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var definitionsButton = Assert.Single(typesList.GetVisualDescendants().OfType<Button>(), b => b.Command == vm.BrowseDefinitionsForTypeCommand);
            Assert.Equal("See what the vulnerability definitions cover for HP ProCurve (procurve)", AutomationProperties.GetName(definitionsButton));
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(definitionsButton)).Invoke();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("procurve", Assert.Single(windows.ShownDefinitions));

            flyout.ShowAt(unsupportedBtn);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var missingVersionBtn = flyoutRoot.FindControl<Button>("InspectMissingVersionButton")!;
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(missingVersionBtn)).Invoke();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(22, Assert.Single(windows.ShownDeviceVulnerabilities));

            flyout.ShowAt(unsupportedBtn);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var settingsBtn = flyoutRoot.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Command == vm.OpenVulnerabilityDefinitionsSettingsCommand);
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(settingsBtn)).Invoke();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(SettingsSection.VulnerabilityDefinitions, Assert.Single(windows.ShownSettingsSections));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public void VulnerabilitiesView_InitialLoading_ShowsLiveProgressCounter()
    {
        var device = new Device { DeviceId = 30, Hostname = "sw-core.example.net", Os = "iosxe", Version = "17.6.5" };
        var snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: true,
            LastAttempt: null,
            LastSuccess: null,
            KevCataloguePublished: null,
            KevRetrievedAt: null,
            IsKevCurrent: false,
            Devices: ImmutableArray<DeviceAdvisoryResult>.Empty);

        var settings = new InMemorySettings();
        var cache = new InMemoryDeviceCache(device);
        var session = new InertSession();
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, new InertNotificationStateStore(), cache, NullLogger<AlertMonitor>.Instance);
        using var monitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, new StaticActivity(), NullLogger<DeviceMonitor>.Instance);
        var advisories = new StaticAdvisoryService(snapshot, isRefreshing: true, progressText: "Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…");
        using var vm = new VulnerabilitiesViewModel(advisories, monitor, cache, settings, new InertWindowService());

        var view = new VulnerabilitiesView { DataContext = vm };
        var host = new Window { Width = 1280, Height = 820, Content = view };
        host.Resources["MonoFont"] = FontFamily.Default;
        host.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(vm.ShowInitialProgress);
            var counter = view.FindControl<TextBlock>("InitialProgressCounter");
            Assert.NotNull(counter);
            Assert.True(counter!.IsVisible);
            Assert.Equal("Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…", counter.Text);
        }
        finally
        {
            host.Close();
        }
    }

    private sealed class InMemorySettings : ISettingsStore
    {
        public AppSettings Current { get; } = new();
        public event EventHandler<AppSettings>? Changed { add { } remove { } }
        public AppSettings Load() => Current;
        public void Save() { }
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) { }
    }

    private sealed class InMemoryDeviceCache(params Device[] devices) : IDeviceCache
    {
        public bool IsLoaded => true;
        public DateTimeOffset? LastRefreshed => DateTimeOffset.UtcNow;
        public IReadOnlyCollection<Device> All => devices;
        public Device? Get(int deviceId) => devices.FirstOrDefault(d => d.DeviceId == deviceId);
        public Device? FindByAddress(string? address) => devices.FirstOrDefault(d => d.Ip == address || d.Hostname == address);
        public Task EnsureCurrentAsync(IEnumerable<int> deviceIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateFrom(IReadOnlyList<Device> devices) { }
        public void Invalidate() { }
    }

    private sealed class InertNotificationStateStore : INotificationStateStore
    {
        public AlertWatchState Load() => new(null, new Dictionary<AlertKey, AlertWatchEntry>(), false);
        public void Save(AlertWatchState state) { }
    }

    private sealed class StaticActivity : IAppActivity
    {
        public bool IsInBackground => false;
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class InertSession : ISessionService
    {
        public bool IsConnected => true;
        public LibreNmsConnection? Connection => new(new Uri("https://nms.example.net/"), "demo");
        public SystemInfo? ServerInfo => null;
        public event EventHandler? StateChanged { add { } remove { } }
        public Task<ConnectionTestResult> SignInAsync(string serverUrl, string apiToken, bool allowUntrustedCertificate, bool rememberToken, CancellationToken cancellationToken = default, string? backupAddress = null) => throw new NotSupportedException();
        public Task<ConnectionTestResult> ReconnectAsync(string serverUrl, string? newApiToken, bool allowUntrustedCertificate, string? backupAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void TrustCertificate(DesktopNMS.Core.Security.CertificateDetails certificate) { }
        public Task<ConnectionTestResult?> TryRestoreAsync(CancellationToken cancellationToken = default) => Task.FromResult<ConnectionTestResult?>(null);
        public void SignOut(bool forgetToken) { }
    }

    private sealed class StaticAdvisoryService(AdvisorySnapshot snapshot, bool isRefreshing = false, string? progressText = null) : IAdvisoryService
    {
        public AdvisorySnapshot Snapshot => snapshot;
        public bool IsEnabled => snapshot.Enabled;
        public bool IsRefreshing => isRefreshing;
        public string? ProgressText => progressText;
        public string? ErrorMessage => null;
        public bool IsDemoMode => true;
        public bool HasConnection => true;
        public string? ActiveScopeKey => "demo";
        public event EventHandler? Changed { add { } remove { } }
        public Task EnableAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Disable() { }
        public DeviceAdvisoryResult? GetDeviceResult(int deviceId) => snapshot.Devices.Length > 0 && snapshot.Devices[0].DeviceId == deviceId ? snapshot.Devices[0] : null;
        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }
        public void Dispose() { }
    }

    private sealed class InertWindowService : IWindowService
    {
        public List<int> ShownDeviceVulnerabilities { get; } = new();
        public List<IReadOnlyList<int>> ShownDeviceIdFilters { get; } = new();
        public List<SettingsSection> ShownSettingsSections { get; } = new();

        public void ShowMain() { }
        public void HideMain() { }
        public void ShowDevicesTab() { }
        public void ShowDevicesByIds(IReadOnlyCollection<int> deviceIds) => ShownDeviceIdFilters.Add(deviceIds.ToArray());
        public void ShowAlertsForDevice(int deviceId, string deviceName) { }
        public void ShowDeviceDetail(int deviceId) { }
        public void ShowDeviceGraph(int deviceId, string graphName) { }
        public void ShowDevicePortGraph(int deviceId, string ifName, string graphType) { }
        public void ShowDeviceWireless(int deviceId) { }
        public void ShowDevicePort(int deviceId, int portId) { }
        public void ShowDeviceEventLog(int deviceId, int? eventId = null) { }
        public void ShowDeviceAlerts(int deviceId, int? alertLogId = null) { }
        public void ShowDeviceVulnerabilities(int deviceId, string? cveId = null) => ShownDeviceVulnerabilities.Add(deviceId);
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
        public void ShowSettingsSection(SettingsSection section) => ShownSettingsSections.Add(section);
        public List<string?> ShownDefinitions { get; } = [];
        public void ShowVulnerabilityDefinitions(string? operatingSystem = null) => ShownDefinitions.Add(operatingSystem);
        public void ShowDeviceFiltersDialog() { }
        public void ShowNetworkSearchFiltersDialog() { }
        public bool ShowSignInDialog() => false;
        public bool ShowAddDeviceDialog() => false;
        public bool ShowBulkAddDevicesDialog() => false;
        public bool ShowAddDeviceGroupDialog() => false;
        public bool ShowEditDeviceGroupDialog(DeviceGroup group) => false;
        public bool ShowAddDevicesToGroupDialog(IReadOnlyList<int> deviceIds) => false;
        public bool ShowAddLocationDialog() => false;
        public bool ShowEditLocationDialog(DesktopNMS.Core.Models.Location location) => false;
        public bool ShowAddRuleDialog() => false;
        public bool ShowEditRuleDialog(AlertRule rule) => false;
        public bool ShowDuplicateRuleDialog(AlertRule rule) => false;
        public string? ShowScheduleMaintenanceDialog(int deviceId, string deviceName) => null;
        public string? ShowScheduleMaintenanceDialog(IReadOnlyList<MaintenanceTarget> devices) => null;
        public string? ShowScheduleMaintenanceDialog(MaintenanceScope scope) => null;
        public bool ShowAddAlertTemplateDialog() => false;
        public bool ShowEditAlertTemplateDialog(AlertTemplate template) => false;
        public void ShowHelp(DesktopNMS.Services.Help.HelpTopic topic) { }
        public void OpenUrl(Uri url) { }
        public void OpenExternalTool(Uri uri) { }
        public void ShowError(string title, string message) { }
        public void ShowInformation(string title, string message) { }
        public bool Confirm(string title, string message, string confirmLabel, bool destructive = false) => true;
        public bool ConfirmTyped(string title, string message, string confirmLabel, string requiredText, string inputPrompt = "Type the name to confirm") => true;
        public bool ConfirmTrustCertificate(string service, DesktopNMS.Core.Security.CertificateDetails certificate) => false;
        public (bool Confirmed, bool DontAskAgain) ConfirmWithOptOut(string title, string message, string confirmLabel, string dontAskAgainLabel = "Don't ask me again") => (true, false);
        public void Exit() { }
    }
}
