using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Core.Updates;
using DesktopNMS.Demo;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence.Agents;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #750: opt-in firmware advisory notifications, severity/KEV
/// filtering, quiet hours, lock-screen privacy for alerts and advisories,
/// Core baseline deduplication, offline recovery, disable/withdrawal,
/// click-to-open navigation and cross-account protection.
/// </summary>
public sealed class AdvisoryNotificationsTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 6, 15, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Preferences_are_opt_in_by_default_persist_to_disk_and_stay_isolated_in_demo_mode()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-adv-notif-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AdvisoryNotificationPreferencesStore(demo: null, dataDirectory: tempDir);
            Assert.False(store.Current.Enabled);
            Assert.Equal(AdvisorySeverityLevel.High, store.Current.MinimumSeverity);
            Assert.False(store.Current.KevOnly);
            Assert.False(store.Current.HideDetailsOnLockScreen);

            AdvisoryNotificationOptions? raised = null;
            store.Changed += (_, opts) => raised = opts;
            store.Save(new AdvisoryNotificationOptions(
                Enabled: true,
                MinimumSeverity: AdvisorySeverityLevel.Critical,
                KevOnly: true,
                HideDetailsOnLockScreen: true));

            Assert.NotNull(raised);
            Assert.True(raised!.Enabled);

            var reloaded = new AdvisoryNotificationPreferencesStore(demo: null, dataDirectory: tempDir);
            Assert.Equal(store.Current, reloaded.Current);

            // Demo mode must never write to disk.
            var demoDir = Path.Combine(tempDir, "demo-only");
            var demoMode = new DemoMode(isActive: true);
            var demoStore = new AdvisoryNotificationPreferencesStore(demoMode, dataDirectory: demoDir);
            demoStore.Save(new AdvisoryNotificationOptions(Enabled: true));
            Assert.True(demoStore.Current.Enabled);
            Assert.False(Directory.Exists(demoDir));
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
    public async Task Initial_enable_and_repeated_refreshes_stay_quiet_and_new_match_alerts_once()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-adv-svc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new ScriptedAdvisoryBackend();
            var (advisoryService, deviceMonitor) = CreateAdvisoryService(backend, tempDir);
            using var _1 = advisoryService;
            using var _2 = deviceMonitor;

            var settings = new InMemorySettingsStore(new AppSettings());
            var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.High));
            var cache = new InMemoryDeviceCache(MakeDevice(10, "core-sw-01.example.net"));
            var notifier = new RecordingAlertNotificationService();
            using var coordinator = new AdvisoryNotificationService(
                advisoryService,
                prefs,
                settings,
                cache,
                notifier,
                time: new FixedTimeProvider(BaseNow));

            // 1. Initial enable: backend returns no additions (baseline established).
            var initialAdvisory = MakeAdvisory("CVE-2026-10001", 9.8, "CRITICAL", isKev: true, summary: "Critical RCE on synthetic firmware.");
            backend.NextSnapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(10, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [initialAdvisory]));
            backend.NextAdditions = ImmutableArray<AdvisoryKey>.Empty;
            await advisoryService.EnableAsync();
            Assert.Empty(notifier.Advisories);

            // 2. Repeated refresh with no new matches stays quiet.
            backend.NextAdditions = ImmutableArray<AdvisoryKey>.Empty;
            await advisoryService.RefreshAsync(manual: true);
            Assert.Empty(notifier.Advisories);

            // 3. New match discovered on next refresh alerts once.
            var newAdvisory = MakeAdvisory("CVE-2026-10002", 8.4, "HIGH", isKev: true, summary: "Synthetic auth bypass in management interface.");
            backend.NextSnapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(10, DeviceAdvisoryStatus.PotentialMatches, BaseNow.AddHours(1), true, [initialAdvisory, newAdvisory]));
            backend.NextAdditions = [new AdvisoryKey(10, "CVE-2026-10002")];
            await advisoryService.RefreshAsync(manual: true);

            var shown = Assert.Single(notifier.Advisories);
            Assert.Equal("CVE-2026-10002 on core-sw-01.example.net", shown.Title);
            Assert.Contains("High (8.4)", shown.Body);
            Assert.Contains("CISA KEV", shown.Body);
            Assert.Equal(10, shown.DeviceId);
            Assert.Equal("CVE-2026-10002", shown.CveId);
            Assert.Equal(advisoryService.ActiveScopeKey, shown.ScopeKey);

            // 4. Another refresh with no new additions stays quiet.
            backend.NextAdditions = ImmutableArray<AdvisoryKey>.Empty;
            await advisoryService.RefreshAsync(manual: true);
            Assert.Single(notifier.Advisories);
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
    public async Task Offline_failure_stays_quiet_and_recovery_alerts_once_for_new_match()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-adv-off-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new ScriptedAdvisoryBackend();
            var (advisoryService, deviceMonitor) = CreateAdvisoryService(backend, tempDir);
            using var _1 = advisoryService;
            using var _2 = deviceMonitor;

            var settings = new InMemorySettingsStore(new AppSettings());
            var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.Medium));
            var cache = new InMemoryDeviceCache(MakeDevice(20, "edge-fw-01.example.net"));
            var notifier = new RecordingAlertNotificationService();
            using var coordinator = new AdvisoryNotificationService(
                advisoryService,
                prefs,
                settings,
                cache,
                notifier,
                time: new FixedTimeProvider(BaseNow));

            // Establish baseline.
            backend.NextSnapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(20, DeviceAdvisoryStatus.NoKnownMatches, BaseNow, true, []));
            backend.NextAdditions = [];
            await advisoryService.EnableAsync();
            Assert.Empty(notifier.Advisories);

            // Offline refresh throws a network exception: stays quiet and records error message.
            backend.ThrowOnRefresh = new HttpRequestException("Simulated offline network failure");
            await advisoryService.RefreshAsync(manual: true);
            Assert.NotNull(advisoryService.ErrorMessage);
            Assert.Empty(notifier.Advisories);

            // Back online: new advisory appears and notifies once.
            backend.ThrowOnRefresh = null;
            var recoveredMatch = MakeAdvisory("CVE-2026-20001", 7.5, "HIGH", isKev: false, summary: "Synthetic firewall DoS.");
            backend.NextSnapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(20, DeviceAdvisoryStatus.PotentialMatches, BaseNow.AddHours(2), true, [recoveredMatch]));
            backend.NextAdditions = [new AdvisoryKey(20, "CVE-2026-20001")];
            await advisoryService.RefreshAsync(manual: true);

            Assert.Null(advisoryService.ErrorMessage);
            var shown = Assert.Single(notifier.Advisories);
            Assert.Equal("CVE-2026-20001", shown.CveId);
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
    public void Filters_by_minimum_severity_kev_only_and_respects_quiet_hours()
    {
        var critical = MakeAdvisory("CVE-2026-30001", 9.8, "CRITICAL", isKev: false);
        var highKev = MakeAdvisory("CVE-2026-30002", 8.1, "HIGH", isKev: true);
        var medium = MakeAdvisory("CVE-2026-30003", 5.5, "MEDIUM", isKev: false);
        var low = MakeAdvisory("CVE-2026-30004", 2.4, "LOW", isKev: false);

        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [critical, highKev, medium, low]));
        var args = new NewAdvisoryMatchesEventArgs(
            "acct-a|https://nms.example.net",
            snapshot,
            [
                new AdvisoryKey(1, critical.CveId),
                new AdvisoryKey(1, highKev.CveId),
                new AdvisoryKey(1, medium.CveId),
                new AdvisoryKey(1, low.CveId),
            ]);

        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.High));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");
        var cache = new InMemoryDeviceCache(MakeDevice(1, "core-01.example.net"));
        var notifier = new RecordingAlertNotificationService();

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));

        // High & Critical -> 2 matches.
        var highAndCrit = service.Plan(args);
        Assert.Equal(2, highAndCrit.Count);
        Assert.Contains(highAndCrit, n => n.CveId == critical.CveId);
        Assert.Contains(highAndCrit, n => n.CveId == highKev.CveId);

        // KEV only -> 1 match.
        prefs.Save(prefs.Current with { KevOnly = true });
        var kevOnly = service.Plan(args);
        Assert.Equal(highKev.CveId, Assert.Single(kevOnly).CveId);

        // Quiet hours (22:00 - 07:00) at 23:00 local time with QuietHoursAllowCritical = true.
        prefs.Save(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.Low, KevOnly: false));
        settings.Current.Notifications.QuietHoursEnabled = true;
        settings.Current.Notifications.QuietHoursStartHour = 22;
        settings.Current.Notifications.QuietHoursEndHour = 7;
        settings.Current.Notifications.QuietHoursAllowCritical = true;

        var quietLocal = new DateTimeOffset(2026, 6, 15, 23, 30, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 6, 15, 23, 30, 0)));
        using var quietService = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(quietLocal));
        var allowedDuringQuiet = quietService.Plan(args);
        Assert.Equal(critical.CveId, Assert.Single(allowedDuringQuiet).CveId);

        // With QuietHoursAllowCritical = false, even Critical is suppressed.
        settings.Current.Notifications.QuietHoursAllowCritical = false;
        Assert.Empty(quietService.Plan(args));
    }

    [Fact]
    public void Collapses_burst_above_max_toasts_into_one_summary()
    {
        var list = Enumerable.Range(1, 6)
            .Select(i => MakeAdvisory($"CVE-2026-4000{i}", 9.1, "CRITICAL", isKev: i <= 2))
            .ToImmutableArray();
        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(5, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, list));
        var args = new NewAdvisoryMatchesEventArgs(
            "acct-a|https://nms.example.net",
            snapshot,
            [.. list.Select(a => new AdvisoryKey(5, a.CveId))]);

        var appSettings = new AppSettings();
        appSettings.Notifications.MaxToastsPerPoll = 5;
        var settings = new InMemorySettingsStore(appSettings);
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.High));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");
        var cache = new InMemoryDeviceCache(MakeDevice(5, "dist-sw-01.example.net"));
        var notifier = new RecordingAlertNotificationService();

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));
        var planned = service.Plan(args);
        var summary = Assert.Single(planned);
        Assert.Equal(AdvisoryNotificationService.SummaryTag, summary.Id);
        Assert.Null(summary.DeviceId);
        Assert.Null(summary.CveId);
        Assert.Contains("6 new advisories", summary.Body);
        Assert.Contains("2 CISA KEV", summary.Body);
    }

    [Fact]
    public async Task Lock_screen_privacy_redacts_both_advisory_and_alert_notifications()
    {
        // 1. Advisory redaction
        var advisory = MakeAdvisory("CVE-2026-50001", 9.8, "CRITICAL", isKev: true, summary: "Secret internal firewall exploit.");
        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(7, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [advisory]));
        var args = new NewAdvisoryMatchesEventArgs("acct-a|https://nms.example.net", snapshot, [new AdvisoryKey(7, advisory.CveId)]);
        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(
            Enabled: true,
            MinimumSeverity: AdvisorySeverityLevel.High,
            HideDetailsOnLockScreen: true));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");
        var cache = new InMemoryDeviceCache(MakeDevice(7, "secret-core-01.example.net"));
        var notifier = new RecordingAlertNotificationService();

        using var advService = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));
        var planned = Assert.Single(advService.Plan(args));
        Assert.Equal("Critical firmware advisory", planned.Title);
        Assert.Equal(NotificationPrivacyFormatter.PrivateBody, planned.Body);
        Assert.Null(planned.Detail);
        Assert.DoesNotContain("CVE-2026-50001", planned.Title + planned.Body);
        Assert.DoesNotContain("secret-core-01", planned.Title + planned.Body);

        // 2. Alert redaction in NativeAlertNotifications
        var backend = new FakeNativeBackend();
        using var nativeAlerts = new NativeAlertNotifications(
            settings,
            cache,
            Proxy<ISelfActionTracker>((_, _) => false),
            Proxy<ILibreNmsClient>((_, _) => new ApiPermissions()),
            backend,
            NullLogger<NativeAlertNotifications>.Instance,
            prefs);

        var alert = new Alert
        {
            Id = 42,
            DeviceId = 7,
            RuleId = 3,
            Source = AlertSource.Fault,
            StateValue = 1,
            SeverityText = "critical",
            Hostname = "secret-core-01.example.net",
            RuleName = "BGP peer down on transit link",
            Note = "Private peering note",
        };
        nativeAlerts.Handle(new AlertPollResult
        {
            Succeeded = true,
            CompletedAt = DateTimeOffset.Now,
            IsFirstPoll = false,
            Alerts = new[] { alert },
            Changes = new[] { new AlertChange(alert, AlertChangeKind.New, null) },
        });
        await nativeAlerts.WhenIdle;

        var sent = Assert.Single(backend.Shown);
        Assert.Equal("Critical alert", sent.Title);
        Assert.Equal(NotificationPrivacyFormatter.PrivateBody, sent.Body);
        Assert.False(sent.CanAcknowledge);
        Assert.DoesNotContain("secret-core-01", sent.Title + sent.Body);
        Assert.DoesNotContain("BGP", sent.Title + sent.Body);
        Assert.DoesNotContain("Private peering", sent.Title + sent.Body);
    }

    [Fact]
    public void Disabling_alerts_disabling_checks_or_switching_accounts_withdraws_notifications()
    {
        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.NoKnownMatches, BaseNow, true, []));
        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");
        var cache = new InMemoryDeviceCache(MakeDevice(1, "core-01.example.net"));
        var notifier = new RecordingAlertNotificationService();

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));

        // Turning advisory alerts off withdraws.
        prefs.Save(prefs.Current with { Enabled = false });
        Assert.Equal(1, notifier.WithdrawAdvisoryCount);

        // Turning back on, then turning master notifications off withdraws.
        prefs.Save(prefs.Current with { Enabled = true });
        var disabledAll = settings.Current.Clone();
        disabledAll.Notifications.Enabled = false;
        settings.Replace(disabledAll);
        Assert.Equal(2, notifier.WithdrawAdvisoryCount);

        // Switching account scope withdraws.
        advisories.SwitchScope("acct-b|https://nms-b.example.net", enabled: true);
        Assert.Equal(3, notifier.WithdrawAdvisoryCount);

        // Disabling vulnerability checks withdraws.
        advisories.SwitchScope("acct-b|https://nms-b.example.net", enabled: false);
        Assert.Equal(4, notifier.WithdrawAdvisoryCount);
    }

    [Fact]
    public void Clicking_advisory_notification_opens_finding_and_blocks_cross_account_clicks()
    {
        var cve1 = MakeAdvisory("CVE-2026-60001", 9.8, "CRITICAL", isKev: true);
        var cve2 = MakeAdvisory("CVE-2026-60002", 5.3, "MEDIUM", isKev: false);
        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(10, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [cve1, cve2]));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");

        var settings = new InMemorySettingsStore(new AppSettings());
        var cache = new InMemoryDeviceCache(MakeDevice(10, "core-sw-01.example.net"));
        var session = Proxy<ISessionService>((_, _) => null);
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, Proxy<IAppActivity>((_, _) => true), NullLogger<DeviceMonitor>.Instance);
        var windows = Proxy<IWindowService>((_, _) => null);

        using var vm = new VulnerabilitiesViewModel(advisories, deviceMonitor, cache, settings, windows);
        vm.EnsureLoaded();

        // Filter to Critical only so cve2 (Medium) is currently hidden.
        vm.ToggleSeverityFilter("Critical", additive: false);
        Assert.Single(vm.FindingsView.OfItems<VulnerabilityFindingItemViewModel>());

        // Clicking a notification for cve2 on the active account clears filters and selects cve2.
        var opened = vm.OpenFromNotification("acct-a|https://nms.example.net", 10, "CVE-2026-60002");
        Assert.True(opened);
        Assert.NotNull(vm.SelectedFinding);
        Assert.Equal(10, vm.SelectedFinding!.DeviceId);
        Assert.Equal("CVE-2026-60002", vm.SelectedFinding.CveId);

        // Switching accounts rejects clicks from the previous account's notification.
        advisories.SwitchScope("acct-b|https://nms-b.example.net", enabled: true);
        var crossAccountOpened = vm.OpenFromNotification("acct-a|https://nms.example.net", 10, "CVE-2026-60001");
        Assert.False(crossAccountOpened);
        Assert.Equal("CVE-2026-60002", vm.SelectedFinding.CveId);
    }

    [Fact]
    public void Payload_hashes_scope_without_leaking_url_or_token_and_rejects_malformed_input()
    {
        var scope = "AB12CD34|https://nms.example.net:8443/sub";
        var encoded = AdvisoryNotificationPayload.Encode(scope, 42, "CVE-2026-70001");
        Assert.True(AdvisoryNotificationPayload.TryDecode(encoded, out var decodedScopeToken, out var deviceId, out var cveId));
        Assert.NotNull(decodedScopeToken);
        Assert.DoesNotContain("example.net", decodedScopeToken!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AB12CD34", decodedScopeToken!, StringComparison.OrdinalIgnoreCase);
        Assert.True(AdvisoryNotificationPayload.MatchesScope(decodedScopeToken, scope));
        Assert.False(AdvisoryNotificationPayload.MatchesScope(decodedScopeToken, "OTHER|https://other.example.net"));
        Assert.Equal(42, deviceId);
        Assert.Equal("CVE-2026-70001", cveId);

        var summaryEncoded = AdvisoryNotificationPayload.Encode(scope, null, null);
        Assert.True(AdvisoryNotificationPayload.TryDecode(summaryEncoded, out var summaryScopeToken, out var summaryDevice, out var summaryCve));
        Assert.True(AdvisoryNotificationPayload.MatchesScope(summaryScopeToken, scope));
        Assert.Null(summaryDevice);
        Assert.Null(summaryCve);

        Assert.False(AdvisoryNotificationPayload.TryDecode(null, out _, out _, out _));
        Assert.False(AdvisoryNotificationPayload.TryDecode("not-valid-base64!!!", out _, out _, out _));
    }

    [Fact]
    public void All_severities_includes_unscored_cves_including_unscored_kev()
    {
        var unscoredKev = new DeviceAdvisory(
            "CVE-2026-80001",
            "Newly published unscored KEV advisory.",
            new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            ImmutableArray<AdvisoryScore>.Empty,
            new AdvisoryKev(new DateOnly(2026, 6, 1), BaseNow, BaseNow),
            ["https://nvd.nist.gov/vuln/detail/CVE-2026-80001"],
            AdvisoryApplicability.PotentialMatch,
            ImmutableArray<AdvisoryRange>.Empty,
            null);

        var snapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [unscoredKev]));
        var args = new NewAdvisoryMatchesEventArgs("acct-a|https://nms.example.net", snapshot, [new AdvisoryKey(1, unscoredKev.CveId)]);
        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true, MinimumSeverity: AdvisorySeverityLevel.Low));
        var advisories = new FakeAdvisoryService(snapshot, "acct-a|https://nms.example.net");
        var cache = new InMemoryDeviceCache(MakeDevice(1, "core-01.example.net"));
        var notifier = new RecordingAlertNotificationService();

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));
        var planned = service.Plan(args);
        Assert.Equal("CVE-2026-80001", Assert.Single(planned).CveId);

        // High & Critical still filters out unscored CVEs.
        prefs.Save(prefs.Current with { MinimumSeverity = AdvisorySeverityLevel.High });
        Assert.Empty(service.Plan(args));
    }

    [Fact]
    public void Initial_startup_sign_in_does_not_withdraw_previous_session_notifications()
    {
        var advisories = new FakeAdvisoryService(MakeSnapshot(enabled: false), scopeKey: null);
        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(new AdvisoryNotificationOptions(Enabled: true));
        var cache = new InMemoryDeviceCache();
        var notifier = new RecordingAlertNotificationService();

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, cache, notifier, time: new FixedTimeProvider(BaseNow));

        // Transitioning from null scope (pre-sign-in) to connected must NOT withdraw.
        advisories.SwitchScope("acct-a|https://nms.example.net", enabled: true);
        Assert.Equal(0, notifier.WithdrawAdvisoryCount);

        // Switching away from an active scope DOES withdraw.
        advisories.SwitchScope("acct-b|https://nms-b.example.net", enabled: true);
        Assert.Equal(1, notifier.WithdrawAdvisoryCount);
    }

    [Fact]
    public async Task Native_alert_notifications_delivers_and_withdraws_advisories_without_touching_alerts()
    {
        var backend = new FakeNativeBackend();
        var settings = new InMemorySettingsStore(new AppSettings());
        var cache = new InMemoryDeviceCache(MakeDevice(1, "core-01.example.net"));
        using var native = new NativeAlertNotifications(
            settings,
            cache,
            Proxy<ISelfActionTracker>((_, _) => false),
            Proxy<ILibreNmsClient>((_, _) => new ApiPermissions()),
            backend,
            NullLogger<NativeAlertNotifications>.Instance);

        native.ShowPreview(AlertSeverity.Warning);
        native.ShowAdvisory(new AdvisoryNotification(
            "advisory-abc123",
            "CVE-2026-90001 on core-01.example.net",
            "Critical (9.8)",
            "Synthetic summary",
            AlertSeverity.Critical,
            Persistent: true,
            PlaySound: true,
            ScopeKey: "acct-a|https://nms.example.net",
            DeviceId: 1,
            CveId: "CVE-2026-90001"));
        await native.WhenIdle;

        Assert.Equal(2, backend.Shown.Count);
        var sentAdvisory = backend.Shown[1];
        Assert.Equal("advisory", sentAdvisory.DefaultAction);
        Assert.False(sentAdvisory.CanAcknowledge);
        Assert.True(AdvisoryNotificationPayload.TryDecode(sentAdvisory.Payload, out var scopeToken, out var deviceId, out var cveId));
        Assert.True(AdvisoryNotificationPayload.MatchesScope(scopeToken, "acct-a|https://nms.example.net"));
        Assert.Equal(1, deviceId);
        Assert.Equal("CVE-2026-90001", cveId);

        native.WithdrawAdvisoryNotifications();
        await native.WhenIdle;
        Assert.Equal("advisory-abc123", Assert.Single(backend.Closed));
    }

    [Fact]
    public async Task Subscriber_exception_on_new_matches_does_not_surface_as_feed_error()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-adv-suberr-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new ScriptedAdvisoryBackend();
            var (advisoryService, deviceMonitor) = CreateAdvisoryService(backend, tempDir);
            using var _1 = advisoryService;
            using var _2 = deviceMonitor;

            advisoryService.NewMatchesDetected += (_, _) => throw new InvalidOperationException("Simulated subscriber boom");

            var adv = MakeAdvisory("CVE-2026-91001", 9.8, "CRITICAL", isKev: false);
            backend.NextSnapshot = MakeSnapshot(enabled: true, new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, BaseNow, true, [adv]));
            backend.NextAdditions = [new AdvisoryKey(1, adv.CveId)];
            await advisoryService.EnableAsync();

            Assert.Null(advisoryService.ErrorMessage);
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
    public async Task Settings_tracks_advisory_notification_edits_reverts_and_saves()
    {
        var settings = new InMemorySettingsStore(new AppSettings());
        var prefs = new InMemoryAdvisoryPreferences(AdvisoryNotificationOptions.Default);
        var advisories = new FakeAdvisoryService(MakeSnapshot(enabled: false), "acct-a|https://nms.example.net");
        var vm = CreateSettingsViewModel(settings, prefs, advisories);

        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.AdvisoryNotificationsEnabled);
        Assert.False(vm.ShowVulnerabilityChecksDisabledHint);

        vm.AdvisoryNotificationsEnabled = true;
        vm.SelectedAdvisoryMinimumSeverity = vm.AdvisorySeverityOptions.First(o => o.Value == AdvisorySeverityLevel.Critical);
        vm.AdvisoryNotificationsKevOnly = true;
        vm.HideNotificationDetailsOnLockScreen = true;

        Assert.True(vm.ShowVulnerabilityChecksDisabledHint);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(4, vm.UnsavedChangeCount);

        // Revert restores all four fields.
        vm.RevertCommand.Execute(null);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.AdvisoryNotificationsEnabled);
        Assert.Equal(AdvisorySeverityLevel.High, vm.SelectedAdvisoryMinimumSeverity.Value);
        Assert.False(vm.AdvisoryNotificationsKevOnly);
        Assert.False(vm.HideNotificationDetailsOnLockScreen);

        // Edit and save persists to store.
        vm.AdvisoryNotificationsEnabled = true;
        vm.HideNotificationDetailsOnLockScreen = true;
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Applied += (_, _) => applied.TrySetResult();
        vm.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(prefs.Current.Enabled);
        Assert.True(prefs.Current.HideDetailsOnLockScreen);
    }

    // --------------------------------------------------------- helpers

    private static (AdvisoryService Service, DeviceMonitor Monitor) CreateAdvisoryService(ScriptedAdvisoryBackend backend, string dataDir)
    {
        var settings = new InMemorySettingsStore(new AppSettings());
        var cache = new InMemoryDeviceCache();
        var session = new FakeSessionService(new LibreNmsConnection(new Uri("https://nms.example.net/api/v0/"), "synthetic-token"));
        var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        var alertMonitor = new AlertMonitor(client, session, settings, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        var deviceMonitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, Proxy<IAppActivity>((_, _) => true), NullLogger<DeviceMonitor>.Instance);
        var demo = new DemoMode(isActive: false);
        var factory = new SingleBackendFactory(backend);
        var service = new AdvisoryService(session, deviceMonitor, demo, NullLogger<AdvisoryService>.Instance, factory, dataDirectory: dataDir);
        return (service, deviceMonitor);
    }

    private static SettingsViewModel CreateSettingsViewModel(
        ISettingsStore store,
        IAdvisoryNotificationPreferencesStore advisoryPrefs,
        IAdvisoryService advisories)
    {
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var updates = Proxy<IUpdateCheckService>((method, _) =>
            method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult<UpdateCheckResult?>(null) : null);
        var intelligence = new IntelligenceViewModel(
            Proxy<IChatGptCredentialStore>((_, _) => null),
            null!,
            session,
            Proxy<IWindowService>((_, _) => null),
            devices,
            client,
            store,
            new AlertMonitor(client, null!, store, null!, devices, NullLogger<AlertMonitor>.Instance),
            Proxy<IIntelligenceChatStore>((_, _) => null),
            NullLogger<IntelligenceViewModel>.Instance);

        return new SettingsViewModel(
            store,
            Proxy<IStartupRegistration>((_, _) => false),
            new RecordingAlertNotificationService(),
            updates,
            Proxy<IWindowService>((_, _) => null),
            session,
            client,
            Proxy<IUnimusApi>((_, _) => null),
            Proxy<IUnimusTokenProtector>((_, _) => false),
            Proxy<IUnimusDeviceResolver>((_, _) => null),
            Proxy<IGraylogApi>((_, _) => null),
            Proxy<IGraylogPasswordProtector>((_, _) => false),
            Proxy<ICustomMapStore>((_, _) => null),
            intelligence,
            advisoryNotificationPreferences: advisoryPrefs,
            advisories: advisories);
    }

    private static Device MakeDevice(int id, string hostname) => new()
    {
        DeviceId = id,
        Hostname = hostname,
        SysName = hostname,
        Ip = "192.0.2.10",
        Os = "iosxe",
        Hardware = "C9300-48P",
        Version = "17.6.5",
        Location = "DC1",
    };

    private static DeviceAdvisory MakeAdvisory(string cveId, double score, string severity, bool isKev, string? summary = null) => new(
        cveId,
        summary ?? $"Synthetic advisory {cveId}",
        new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Utc),
        [new AdvisoryScore("3.1", score, severity)],
        isKev ? new AdvisoryKev(new DateOnly(2026, 6, 1), BaseNow, BaseNow) : null,
        [$"https://nvd.nist.gov/vuln/detail/{cveId}"],
        AdvisoryApplicability.PotentialMatch,
        [new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "17.0.0", null, null, "17.9.5")],
        null);

    private static AdvisorySnapshot MakeSnapshot(bool enabled, params DeviceAdvisoryResult[] devices) => new(
        Enabled: enabled,
        HasPartialCoverage: false,
        LastAttempt: enabled ? BaseNow : null,
        LastSuccess: enabled ? BaseNow : null,
        KevCataloguePublished: enabled ? BaseNow : null,
        KevRetrievedAt: enabled ? BaseNow : null,
        IsKevCurrent: enabled,
        Devices: [.. devices]);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public InMemorySettingsStore(AppSettings initial) => Current = initial;
        public AppSettings Current { get; private set; }
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Replace(AppSettings updated) { Current = updated; Changed?.Invoke(this, updated); }
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
    }

    private sealed class InMemoryAdvisoryPreferences(AdvisoryNotificationOptions initial) : IAdvisoryNotificationPreferencesStore
    {
        public AdvisoryNotificationOptions Current { get; private set; } = initial;
        public event EventHandler<AdvisoryNotificationOptions>? Changed;
        public void Save(AdvisoryNotificationOptions options)
        {
            var normalised = options.Normalise();
            if (Current == normalised) return;
            Current = normalised;
            Changed?.Invoke(this, normalised);
        }
    }

    private sealed class InMemoryDeviceCache : IDeviceCache
    {
        private readonly Dictionary<int, Device> _devices;
        public InMemoryDeviceCache(params Device[] devices) => _devices = devices.ToDictionary(d => d.DeviceId);
        public int Count => _devices.Count;
        public bool IsLoaded => true;
        public DateTimeOffset? LastRefreshed => BaseNow;
        public IReadOnlyCollection<Device> All => _devices.Values;
        public event EventHandler? Updated { add { } remove { } }
        public Device? Get(int deviceId) => _devices.GetValueOrDefault(deviceId);
        public Device? FindByAddress(string? address) => null;
        public void Invalidate() { }
        public void Clear() => _devices.Clear();
        public void UpdateFrom(IReadOnlyList<Device> devices) => Replace(devices);
        public void Replace(IEnumerable<Device> devices)
        {
            _devices.Clear();
            foreach (var d in devices) _devices[d.DeviceId] = d;
        }
        public Task EnsureCurrentAsync(IEnumerable<int> deviceIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingAlertNotificationService : IAlertNotificationService
    {
        public List<AdvisoryNotification> Advisories { get; } = new();
        public int WithdrawAdvisoryCount { get; private set; }
        public event EventHandler<ToastActionRequest>? ActionRequested { add { } remove { } }
        public void Handle(AlertPollResult result) { }
        public void ShowAdvisory(AdvisoryNotification notification) => Advisories.Add(notification);
        public void WithdrawAdvisoryNotifications() => WithdrawAdvisoryCount++;
        public void ShowPreview(AlertSeverity severity) { }
        public void ClearHistory() { }
    }

    private sealed class FakeNativeBackend : INativeNotificationBackend
    {
        public List<NativeNotification> Shown { get; } = new();
        public List<string> Closed { get; } = new();
        public event EventHandler<ToastActionRequest>? ActionRequested { add { } remove { } }
        public Task ShowAsync(NativeNotification notification) { Shown.Add(notification); return Task.CompletedTask; }
        public Task CloseAsync(string id) { Closed.Add(id); return Task.CompletedTask; }
        public void Dispose() { }
    }

    private sealed class FakeAdvisoryService : IAdvisoryService
    {
        private AdvisorySnapshot _snapshot;
        private string? _scopeKey;

        public FakeAdvisoryService(AdvisorySnapshot snapshot, string? scopeKey)
        {
            _snapshot = snapshot;
            _scopeKey = scopeKey;
        }

        public AdvisorySnapshot Snapshot => _snapshot;
        public bool IsEnabled => _snapshot.Enabled;
        public bool IsRefreshing => false;
        public string? ProgressText => null;
        public string? ErrorMessage => null;
        public bool IsDemoMode => false;
        public bool HasConnection => _scopeKey is not null;
        public string? ActiveScopeKey => _scopeKey;
        public event EventHandler? Changed;
        public event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected;

        public void SwitchScope(string? newScope, bool enabled)
        {
            _scopeKey = newScope;
            _snapshot = _snapshot with { Enabled = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void EmitNewMatches(ImmutableArray<AdvisoryKey> keys) =>
            NewMatchesDetected?.Invoke(this, new NewAdvisoryMatchesEventArgs(_scopeKey ?? string.Empty, _snapshot, keys));

        public Task EnableAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Disable() => SwitchScope(_scopeKey, enabled: false);
        public DeviceAdvisoryResult? GetDeviceResult(int deviceId) => _snapshot.Devices.FirstOrDefault(d => d.DeviceId == deviceId);
        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }
        public void Dispose() { }
    }

    private sealed class ScriptedAdvisoryBackend : IAdvisoryBackend
    {
        public AdvisorySnapshot NextSnapshot { get; set; } = new(false, false, null, null, null, null, false, []);
        public ImmutableArray<AdvisoryKey> NextAdditions { get; set; } = [];
        public Exception? ThrowOnRefresh { get; set; }
        public AdvisorySnapshot Snapshot => NextSnapshot;
        public void EnableAfterDisclosure() => NextSnapshot = NextSnapshot with { Enabled = true };
        public void Disable() => NextSnapshot = NextSnapshot with { Enabled = false, Devices = [] };
        public void SignOut() => Disable();
        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }
        public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default)
        {
            if (ThrowOnRefresh is not null) throw ThrowOnRefresh;
            return Task.FromResult(NextAdditions);
        }
        public void Dispose() { }
    }

    private sealed class SingleBackendFactory(IAdvisoryBackend backend) : IAdvisoryBackendFactory
    {
        public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode) => backend;
    }

    private sealed class FakeSessionService(LibreNmsConnection connection) : ISessionService
    {
        public bool IsConnected => true;
        public bool IsSigningIn => false;
        public bool IsOnBackupAddress => false;
        public LibreNmsConnection? Connection => connection;
        public SystemInfo? ServerInfo => null;
        public string? LastError => null;
        public bool HasSavedCredentials => true;
        public event EventHandler? StateChanged { add { } remove { } }
        public Task<ConnectionTestResult?> TryRestoreAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ConnectionTestResult?>(null);
        public Task<ConnectionTestResult> SignInAsync(string serverUrl, string apiToken, bool allowUntrustedCertificate, bool rememberCredentials, CancellationToken cancellationToken = default, string? backupAddress = null) =>
            throw new NotSupportedException();
        public Task<ConnectionTestResult> ReconnectAsync(string serverUrl, string? newApiToken, bool allowUntrustedCertificate, string? backupAddress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void TrustCertificate(CertificateDetails certificate) { }
        public void SignOut(bool clearSavedCredentials = false) { }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FuncProxy>();
        ((FuncProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private class FuncProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            var result = Handler?.Invoke(targetMethod, args);
            if (result is not null) return result;
            return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}
