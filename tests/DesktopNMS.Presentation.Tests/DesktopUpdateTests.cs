using System.Net;
using DesktopNMS.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Updates;
using DesktopNMS.Demo;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class DesktopUpdateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dashy-update-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Package = Encoding.UTF8.GetBytes("example package bytes");
    private readonly Releases _releases = new();
    private readonly Installation _installation = new();
    private readonly Announcements _announcements = new();
    private readonly Download _download = new();
    private readonly ISettingsStore _settings;
    public DesktopUpdateTests() => _settings = new SettingsStore(NullLogger<SettingsStore>.Instance, Path.Combine(_directory, "settings.json"));
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private DesktopUpdateService Create(bool demo = false, IAppMetrics? metrics = null, string currentVersion = "2.0.0") => new(_releases, _settings, _installation, _announcements,
        new DemoMode(demo), NullLogger<DesktopUpdateService>.Instance, new HttpClient(_download), Path.Combine(_directory, "updates"), currentVersion, metrics);

    [Fact]
    public async Task A_verified_windows_update_announces_once_and_installs()
    {
        using var service = Create(); var exits = 0; service.InstallStarted += (_, _) => exits++;
        Assert.True((await service.CheckAsync(true)).IsNewerVersionAvailable); await service.WhenIdle;
        Assert.NotNull(service.ReadyUpdate); Assert.False(service.IsDownloading);
        await service.CheckAsync(true); await service.WhenIdle;
        Assert.Equal(1, _announcements.Calls); Assert.True(_announcements.Ready);
        Assert.True(await service.InstallAsync()); Assert.Equal(1, exits); Assert.Equal(1, _installation.Calls);
    }

    /// <summary>Release numbers went from counting features to counting years (#885), so the jump is a big one.</summary>
    [Theory]
    [InlineData("win-x64", "27.1.0", UpdateChannel.Stable)]
    [InlineData("osx-arm64", "27.1.0", UpdateChannel.Stable)]
    [InlineData("linux-x64", "27.1.0", UpdateChannel.Stable)]
    [InlineData("win-x64", "27.1.0-nightly.110", UpdateChannel.Nightly)]
    public async Task A_2_1_install_is_offered_and_installs_the_first_release_numbered_by_year(string runtime, string version, UpdateChannel channel)
    {
        _installation.Runtime = runtime;
        var release = Release(version, runtime);
        release.Prerelease = channel != UpdateChannel.Stable;
        _releases.Latest = release.Prerelease ? Release("2.1.0", runtime) : release;
        _releases.All = [release, Release("2.1.0", runtime)];
        using var service = Create(currentVersion: "2.1.0");

        Assert.True((await service.CheckAsync(false, channel)).IsNewerVersionAvailable);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("v" + version, service.ReadyUpdate!.Version);
        Assert.True(await service.InstallAsync());
        Assert.Equal(1, _installation.Calls);
    }

    [Fact]
    public async Task A_2_x_release_is_never_offered_to_one_numbered_by_year()
    {
        _releases.Latest = Release("2.9.0");
        using var service = Create(currentVersion: "27.1.0");
        Assert.False((await service.CheckAsync(false)).IsNewerVersionAvailable);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(service.ReadyUpdate);
    }

    [Fact]
    public async Task A_package_manager_install_announces_without_downloading_or_installing()
    {
        _installation.Runtime = null;
        using var service = Create();
        Assert.True((await service.CheckAsync(true)).IsNewerVersionAvailable); await service.WhenIdle;
        Assert.Null(service.ReadyUpdate); Assert.Equal(0, _download.Calls); Assert.False(_announcements.Ready);
        Assert.False(await service.InstallAsync()); Assert.Equal(0, _installation.Calls);
        Assert.False(service.CanInstallUpdate);
    }

    [Fact]
    public async Task An_unsupported_installation_explains_the_manual_route_without_downloading()
    {
        _installation.Runtime = null;
        _installation.UnavailableReason = "Move DashyNMS to your user Applications folder.";
        using var service = Create();
        await service.CheckAsync(true); await service.WhenIdle;
        Assert.False(service.CanInstallUpdate); Assert.Null(service.ReadyUpdate);
        Assert.Equal(0, _download.Calls);
        Assert.Equal(_installation.UnavailableReason, service.InstallationError);
        Assert.False(await service.InstallAsync());
    }

    [Fact]
    public async Task Notifications_only_checks_announce_once_without_fetching_a_package()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        using var service = Create();
        Assert.True(service.CanInstallUpdate);
        Assert.False(service.DownloadsAutomatically);
        Assert.True((await service.CheckAsync(true)).IsNewerVersionAvailable);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        await service.CheckAsync(true);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, _download.Calls);
        Assert.Null(service.ReadyUpdate);
        Assert.False(service.IsDownloading);
        Assert.Equal(1, _announcements.Calls);
        Assert.False(_announcements.Ready);
    }

    [Fact]
    public async Task Concurrent_checks_do_not_repeat_an_announcement_that_is_still_being_shown()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _announcements.Show = () => { started.TrySetResult(); return held.Task; };
        using var service = Create();
        await service.CheckAsync(true);
        var pending = service.WhenIdle;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await service.CheckAsync(true);
        Assert.Equal(pending, service.WhenIdle);
        Assert.Equal(1, _announcements.Calls);
        held.SetResult();
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("v2.1.0", _settings.Current.LastNotifiedUpdateVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_explicit_update_is_not_blocked_by_an_automatic_announcement_in_progress(bool automaticDownloads)
    {
        _settings.Current.DownloadUpdatesAutomatically = automaticDownloads;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _announcements.Show = () => { started.TrySetResult(); return held.Task; };
        using var service = Create();
        await service.CheckAsync(true);
        var automatic = service.WhenIdle;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.True(await service.InstallAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(1, _download.Calls);
            Assert.Equal(1, _installation.Calls);
        }
        finally
        {
            held.SetResult();
            await automatic.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Theory]
    [InlineData("win-x64", true)]
    [InlineData("osx-arm64", false)]
    [InlineData("linux-x64", true)]
    public async Task An_explicit_update_downloads_and_verifies_in_notifications_only_mode(string runtime, bool restarts)
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        _installation.Runtime = runtime;
        _installation.RestartsApp = restarts;
        _releases.Latest = Release("2.1.0", runtime);
        using var service = Create();
        var exits = 0;
        service.InstallStarted += (_, _) => exits++;
        Assert.True(await service.InstallAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, _download.Calls);
        Assert.Equal(1, _installation.Calls);
        Assert.Equal(restarts ? 1 : 0, exits);
        Assert.False(_settings.Current.DownloadUpdatesAutomatically);
    }

    [Fact]
    public async Task Disabling_automatic_downloads_cancels_the_request_and_enabling_retries_the_same_release()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _download.Read = _ => { started.TrySetResult(); return held.Task; };
        using var service = Create();
        await service.CheckAsync(false);
        var first = service.WhenIdle;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _settings.Current.DownloadUpdatesAutomatically = false;
        _settings.Save();
        await _download.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(service.ReadyUpdate);
        Assert.False(service.IsDownloading);
        Assert.Empty(Directory.GetFiles(Path.Combine(_directory, "updates")));

        _download.Read = _ => Task.FromResult(Package);
        _settings.Current.DownloadUpdatesAutomatically = true;
        _settings.Save();
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("v2.1.0", service.ReadyUpdate!.Version);
        Assert.Equal(2, _download.Calls);
    }

    [Fact]
    public async Task Changing_the_automatic_preference_does_not_cancel_an_explicit_update()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _download.Read = _ => { started.TrySetResult(); return held.Task; };
        using var service = Create();
        var install = service.InstallAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _settings.Current.DownloadUpdatesAutomatically = true;
        _settings.Save();
        _settings.Current.DownloadUpdatesAutomatically = false;
        _settings.Save();
        held.SetResult(Package);
        Assert.True(await install.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(_download.Cancelled.Task.IsCompleted);
        Assert.Equal(1, _installation.Calls);
    }

    [Fact]
    public async Task Notifications_only_preserves_a_verified_cached_update_for_explicit_installation()
    {
        using var service = Create();
        await service.CheckAsync(false);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        var ready = service.ReadyUpdate;
        _settings.Current.DownloadUpdatesAutomatically = false;
        _settings.Save();
        await service.CheckAsync(false);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ready, service.ReadyUpdate);
        Assert.True(await service.InstallAsync());
        Assert.Equal(1, _download.Calls);
    }

    [Fact]
    public async Task An_older_release_check_cannot_replace_the_newer_result()
    {
        var held = new TaskCompletionSource<GitHubRelease?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _releases.ReadLatest = () => held.Task;
        using var service = Create();
        var first = service.CheckAsync(false);
        _releases.ReadLatest = null;
        _releases.Latest = Release("2.2.0");
        await service.CheckAsync(false);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        held.SetResult(Release("2.1.0"));
        await first;
        Assert.Equal("v2.2.0", service.ReadyUpdate!.Version);
        Assert.Equal(1, _download.Calls);
    }

    [Fact]
    public async Task Disposing_cancels_a_download_without_publishing_a_ready_update()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _download.Read = _ => { started.TrySetResult(); return held.Task; };
        using var service = Create();
        await service.CheckAsync(false);
        var pending = service.WhenIdle;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        service.Dispose();
        await _download.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(service.ReadyUpdate);
        Assert.False(await service.InstallAsync());
    }

    [Fact]
    public async Task A_prepared_mac_update_offers_relaunch_and_shuts_down_after_handoff()
    {
        _installation.Runtime = "osx-arm64"; _installation.ActionText = "Relaunch";
        _releases.Latest = Release("2.1.0", "osx-arm64");
        using var service = Create(); var exits = 0; service.InstallStarted += (_, _) => exits++;
        await service.CheckAsync(false); await service.WhenIdle;
        Assert.EndsWith("osx-arm64.dmg", service.ReadyUpdate!.InstallerPath);
        Assert.Equal("Relaunch", service.UpdateActionText);
        Assert.True(await service.InstallAsync()); Assert.Equal(1, exits);
    }

    [Theory]
    [InlineData("osx-arm64", "2.0.0-preview.pr.536.123.1")]
    [InlineData("osx-x64", "2.0.0-preview.pr.536.123.1")]
    [InlineData("osx-arm64", "2.0.0-preview.ci.123.1")]
    [InlineData("osx-x64", "2.0.0-preview.ci.123.1")]
    public async Task A_development_package_can_offer_the_numbered_public_preview(string runtime, string developmentVersion)
    {
        _installation.Runtime = runtime;
        var preview = Release("2.0.0-preview.10", runtime); preview.Prerelease = true;
        _releases.All = new[] { preview }; _releases.Latest = Release("1.1.0", runtime);
        using var service = Create(currentVersion: developmentVersion);
        Assert.True((await service.CheckAsync(false, UpdateChannel.Nightly)).IsNewerVersionAvailable);
        await service.WhenIdle;
        Assert.Equal("v2.0.0-preview.10", service.ReadyUpdate?.Version);
        Assert.EndsWith(runtime + ".dmg", service.ReadyUpdate!.InstallerPath);
    }

    [Theory]
    [InlineData("2.0.0-edge.3", "2.0.0-edge.4", UpdateChannel.Edge, true)]
    [InlineData("2.0.0-nightly.9", "2.0.0-edge.4", UpdateChannel.Edge, true)]
    [InlineData("2.0.0", "2.1.0-edge.1", UpdateChannel.Edge, true)]
    [InlineData("2.0.0-edge.4", "2.0.0-edge.4", UpdateChannel.Edge, false)]
    [InlineData("2.0.0-preview.20", "2.0.0-edge.4", UpdateChannel.Nightly, false)]
    [InlineData("1.1.0", "2.0.0-edge.4", UpdateChannel.Stable, false)]
    public async Task Edge_builds_are_offered_only_on_edge(string running, string edge, UpdateChannel channel, bool offered)
    {
        _releases.Latest = Release("1.0.0");
        _releases.All = new[] { EdgeRelease(edge), Release("1.0.0") };
        using var service = Create(currentVersion: running);
        Assert.Equal(offered, (await service.CheckAsync(false, channel)).IsNewerVersionAvailable);
        await service.WhenIdle;
        Assert.Equal(offered ? "v" + edge : null, service.ReadyUpdate?.Version);
        if (offered) Assert.EndsWith("/releases/tag/v" + edge, service.ReadyUpdate!.ReleaseUrl);
    }

    [Fact]
    public async Task Leaving_edge_clears_its_build_and_offers_the_nightly()
    {
        var nightly = Release("2.0.0-nightly.2"); nightly.Prerelease = true;
        _releases.Latest = Release("1.1.0");
        _releases.All = new[] { EdgeRelease("2.0.0-edge.40"), nightly };
        using var service = Create(currentVersion: "2.0.0-edge.39");
        await service.CheckAsync(false, UpdateChannel.Edge); await service.WhenIdle;
        Assert.Equal("v2.0.0-edge.40", service.ReadyUpdate!.Version);
        await service.CheckAsync(false, UpdateChannel.Nightly); await service.WhenIdle;
        Assert.Equal("v2.0.0-nightly.2", service.ReadyUpdate!.Version);
    }

    [Fact]
    public async Task Automatic_downloads_do_not_open_an_install_progress_popup()
    {
        using var service = Create(); var changes = 0;
        service.InstallProgressChanged += (_, _) => changes++;
        await service.CheckAsync(false); await service.WhenIdle;
        Assert.NotNull(service.ReadyUpdate);
        Assert.Null(service.InstallProgress); Assert.Equal(0, changes);
    }

    [Fact]
    public async Task An_explicit_update_reports_real_stages_and_closes_progress_before_shutdown()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        using var service = Create();
        var stages = new List<UpdateStage?>();
        service.InstallProgressChanged += (_, _) => stages.Add(service.InstallProgress?.Stage);
        service.InstallStarted += (_, _) => Assert.Null(service.InstallProgress);
        Assert.True(await service.InstallAsync());
        Assert.Equal(UpdateStage.Checking, stages.First());
        Assert.Contains(UpdateStage.Downloading, stages);
        Assert.Contains(UpdateStage.Preparing, stages);
        Assert.Contains(UpdateStage.StartingInstaller, stages);
        Assert.Null(stages.Last()); Assert.Null(service.InstallProgress);
    }

    [Fact]
    public async Task Failed_preparation_closes_progress_without_claiming_an_installer_started()
    {
        _installation.Prepare = (_, _, _) => throw new IOException("Synthetic trust failure.");
        using var service = Create();
        var stages = new List<UpdateStage?>();
        service.InstallProgressChanged += (_, _) => stages.Add(service.InstallProgress?.Stage);
        Assert.False(await service.InstallAsync());
        Assert.Contains(UpdateStage.Preparing, stages);
        Assert.DoesNotContain(UpdateStage.StartingInstaller, stages);
        Assert.Null(stages.Last()); Assert.Null(service.InstallProgress);
    }

    [Fact]
    public async Task Relaunch_is_not_offered_until_platform_validation_finishes()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installation.Prepare = async (path, version, token) =>
        {
            Assert.True(File.Exists(path)); Assert.Equal("v2.1.0", version);
            started.SetResult(); await held.Task.WaitAsync(token);
        };
        using var service = Create();
        await service.CheckAsync(true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(service.ReadyUpdate); Assert.True(service.IsDownloading); Assert.Equal(0, _announcements.Calls);
        held.SetResult(); await service.WhenIdle;
        Assert.NotNull(service.ReadyUpdate); Assert.True(_announcements.Ready);
    }

    [Fact]
    public async Task A_platform_trust_or_permission_failure_keeps_the_app_running_and_explains_why()
    {
        _installation.Prepare = (_, _, _) => throw new IOException("Move DashyNMS to your user Applications folder.");
        using var service = Create(); var exits = 0; service.InstallStarted += (_, _) => exits++;
        await service.CheckAsync(true); await service.WhenIdle;
        Assert.Null(service.ReadyUpdate); Assert.False(_announcements.Ready);
        Assert.False(await service.InstallAsync()); Assert.Equal(0, exits); Assert.Equal(0, _installation.Calls);
        Assert.Equal("Move DashyNMS to your user Applications folder.", service.InstallationError);
    }

    [Fact]
    public async Task A_channel_change_cannot_publish_a_platform_preparation_that_completed_late()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installation.Prepare = async (_, _, _) => { started.SetResult(); await held.Task; };
        var preview = Release("2.2.0-preview.1"); preview.Prerelease = true;
        _releases.All = new[] { preview };
        using var service = Create();
        await service.CheckAsync(false, UpdateChannel.Nightly);
        var preparing = service.WhenIdle;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _releases.Latest = Release("2.0.0");
        await service.CheckAsync(false, UpdateChannel.Stable);
        held.SetResult(); await preparing;
        Assert.Null(service.ReadyUpdate); Assert.False(await service.InstallAsync());
    }

    [Fact]
    public async Task A_tampered_cached_package_cannot_reach_the_installer()
    {
        using var service = Create();
        await service.CheckAsync(false); await service.WhenIdle;
        await File.WriteAllTextAsync(service.ReadyUpdate!.InstallerPath, "tampered");
        _download.Read = _ => Task.FromResult(new byte[Package.Length]);
        Assert.False(await service.InstallAsync()); Assert.Equal(0, _installation.Calls);
    }

    [Fact]
    public async Task A_failed_download_finishes_without_a_ready_update()
    {
        _download.Read = _ => Task.FromResult(new byte[Package.Length]);
        using var service = Create();
        await service.CheckAsync(true); await service.WhenIdle;
        Assert.False(service.IsDownloading); Assert.Null(service.ReadyUpdate); Assert.False(_announcements.Ready);
    }

    [Fact]
    public async Task An_older_in_flight_download_cannot_replace_a_newer_ready_update()
    {
        var held = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _download.Read = request => request.RequestUri!.AbsolutePath.Contains("2.1.0") ? Hold() : Task.FromResult(Package);
        Task<byte[]> Hold() { started.TrySetResult(); return held.Task; }
        using var service = Create();
        await service.CheckAsync(false); var old = service.WhenIdle; await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _releases.Latest = Release("2.2.0");
        await service.CheckAsync(false); await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        await _download.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        held.SetResult(Package); await old.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("v2.2.0", service.ReadyUpdate!.Version);
    }

    [Fact]
    public async Task Opting_out_of_previews_clears_a_preview_even_when_the_stable_check_fails()
    {
        var preview = Release("2.2.0-preview.1"); preview.Prerelease = true;
        _releases.All = new[] { Release("2.1.0"), preview };
        using var service = Create();
        await service.CheckAsync(false, UpdateChannel.Nightly); await service.WhenIdle;
        Assert.Equal(preview.TagName, service.ReadyUpdate!.Version);
        _releases.Latest = null;
        Assert.False((await service.CheckAsync(false, UpdateChannel.Stable)).Succeeded);
        Assert.Null(service.ReadyUpdate);
    }

    [Fact]
    public async Task An_explicit_notifications_only_update_uses_the_preview_selected_in_settings()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        var preview = Release("2.2.0-preview.1"); preview.Prerelease = true;
        _releases.All = new[] { Release("2.1.0"), preview };
        using var service = Create();
        await service.CheckAsync(false, UpdateChannel.Nightly);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await service.InstallAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(preview.TagName, service.ReadyUpdate!.Version);
        // The check's own two reads, the recent releases and the latest; installing adds none.
        Assert.Equal(2, _releases.Calls);
    }

    [Fact]
    public async Task Enabling_downloads_after_a_failed_stable_check_does_not_fetch_an_opted_out_preview()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        var preview = Release("2.2.0-preview.1"); preview.Prerelease = true;
        _releases.All = new[] { preview };
        using var service = Create();
        await service.CheckAsync(false, UpdateChannel.Nightly);
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        _releases.Latest = null;
        Assert.False((await service.CheckAsync(false, UpdateChannel.Stable)).Succeeded);
        _settings.Current.DownloadUpdatesAutomatically = true;
        _settings.Save();
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, _download.Calls);
        Assert.Null(service.ReadyUpdate);
        Assert.False(await service.InstallAsync());
    }

    [Fact]
    public async Task The_demo_does_not_query_releases_download_or_install()
    {
        using var service = Create(demo: true);
        Assert.False((await service.CheckAsync(true)).IsNewerVersionAvailable);
        Assert.False(await service.InstallAsync()); Assert.Equal(0, _releases.Calls); Assert.Equal(0, _download.Calls);
    }

    [Fact]
    public async Task Telemetry_distinguishes_installer_launch_from_a_confirmed_target_startup()
    {
        var sink = new MetricsSink();
        using var service = Create(metrics: sink);
        await service.CheckAsync(false);
        await service.WhenIdle;
        Assert.True(await service.InstallAsync());
        Assert.Contains(sink.Points, p => p.Area == MetricArea.UpdateInstall && p.Outcome == MetricOutcome.Launched);
        Assert.DoesNotContain(sink.Points, p => p.Outcome == MetricOutcome.Confirmed);
        var metrics = new UpdateMetrics(sink, Path.Combine(_directory, "updates"), "2.1.0");
        metrics.ConfirmStartup("2.0.0");
        Assert.DoesNotContain(sink.Points, p => p.Outcome == MetricOutcome.Confirmed);
        metrics.ConfirmStartup("2.1.0");
        metrics.ConfirmStartup("2.1.0");
        var confirmed = Assert.Single(sink.Points, p => p.Outcome == MetricOutcome.Confirmed);
        Assert.Equal("2.0.0", confirmed.Update!.Source);
        Assert.Equal("2.1.0", confirmed.Update.Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Notification_only_and_demo_flows_do_not_invent_downloads(bool demo)
    {
        _installation.Runtime = null;
        var sink = new MetricsSink();
        using var service = Create(demo, sink);
        await service.CheckAsync(false);
        await service.WhenIdle;
        if (demo) Assert.Empty(sink.Points);
        else
        {
            Assert.Contains(sink.Points, p => p.Area == MetricArea.UpdateAvailability && p.Mode == MetricMode.Notification);
            Assert.DoesNotContain(sink.Points, p => p.Area == MetricArea.UpdateDownload || p.Area == MetricArea.UpdateInstall);
        }
    }

    [Fact]
    public async Task Manual_download_is_counted_once_and_cached_install_recheck_is_not_another_download()
    {
        _settings.Current.DownloadUpdatesAutomatically = false;
        var sink = new MetricsSink();
        using var service = Create(metrics: sink);
        await service.CheckAsync(false);
        await service.WhenIdle;
        Assert.DoesNotContain(sink.Points, p => p.Area == MetricArea.UpdateDownload);
        Assert.True(await service.InstallAsync());
        var download = Assert.Single(sink.Points, p => p.Name == MetricName.UpdateOutcome && p.Area == MetricArea.UpdateDownload);
        Assert.Equal(MetricMode.Manual, download.Mode);
        Assert.Equal(MetricOutcome.Success, download.Outcome);
    }

    [Fact]
    public void Startup_does_not_mark_notes_seen_before_the_user_can_dismiss_them()
    {
        using var service = Create(currentVersion: "2.0.0-preview.11");
        service.OnStartup();
        Assert.Null(_settings.Current.WhatsNewShownVersion);
        Assert.Equal("2.0.0-preview.11", _settings.Current.LastRunVersion);
    }

    [Fact]
    public void Untracked_version_startup_is_confirmed_once_without_inventing_an_installer()
    {
        _settings.Current.LastRunVersion = "2.0.0";
        var sink = new MetricsSink();
        using var service = Create(metrics: sink, currentVersion: "2.1.0");
        service.OnStartup();
        service.OnStartup();
        var point = Assert.Single(sink.Points);
        Assert.Equal(MetricOutcome.Confirmed, point.Outcome);
        Assert.Equal(MetricMode.Untracked, point.Mode);
        Assert.Equal(MetricArea.UpdateStartup, point.Area);
    }

    [Fact]
    public async Task Withdrawing_usage_removes_the_pending_target_even_without_a_download_preference_change()
    {
        var sink = new MetricsSink();
        using var service = Create(metrics: sink);
        await service.CheckAsync(false);
        await service.WhenIdle;
        await service.InstallAsync();
        var marker = Path.Combine(_directory, "updates", "pending-update-metrics.json");
        Assert.True(File.Exists(marker));
        _settings.Current.DiagnosticsSharing = DiagnosticsSharingPreference.None;
        _settings.Save();
        Assert.False(File.Exists(marker));
    }

    private sealed class MetricsSink : IAppMetrics
    {
        private readonly object _gate = new();
        private readonly List<MetricObservation> _points = [];
        public IReadOnlyList<MetricObservation> Points { get { lock (_gate) return _points.ToArray(); } }
        public void Record(MetricObservation observation) { lock (_gate) _points.Add(observation); }
    }

    private static GitHubRelease Release(string version, string runtime = "win-x64")
    {
        var name = runtime == "win-x64" ? $"DashyNMS-Setup-{version}.exe"
            : $"DashyNMS-{version}-{runtime}." + (runtime.StartsWith("linux-") ? "AppImage" : "dmg");
        return new() { TagName = "v" + version, Assets = { new() { Name = name, Size = Package.Length,
            Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Package)),
            BrowserDownloadUrl = UpdatePackage.DownloadPrefix + "v" + version + "/" + name } } };
    }
    private static GitHubRelease EdgeRelease(string version)
    {
        var release = Release(version);
        release.Prerelease = true;
        return release;
    }
    private sealed class Releases : IGitHubReleaseService
    {
        public GitHubRelease? Latest = Release("2.1.0"); public IReadOnlyList<GitHubRelease> All = Array.Empty<GitHubRelease>(); public int Calls;
        public Func<Task<GitHubRelease?>>? ReadLatest;
        public Task<GitHubRelease?> GetLatestReleaseAsync(CancellationToken cancellationToken = default) { Calls++; return ReadLatest?.Invoke() ?? Task.FromResult(Latest); }
        public Task<IReadOnlyList<GitHubRelease>> GetReleasesAsync(int count = 10, CancellationToken cancellationToken = default) { Calls++; return Task.FromResult(All); }
    }
    private sealed class Installation : IUpdateInstallation
    {
        public string? Runtime { get; set; } = "win-x64"; public string ActionText { get; set; } = "Restart to update"; public bool RestartsApp { get; set; } = true;
        public string? UnavailableReason { get; set; }
        public Func<string, string, CancellationToken, Task>? Prepare;
        public Task PrepareAsync(string package, string version, CancellationToken token) => Prepare?.Invoke(package, version, token) ?? Task.CompletedTask;
        public int Calls; public Task<bool> InstallAsync(string package) { Assert.True(File.Exists(package)); Calls++; return Task.FromResult(true); }
    }
    private sealed class Announcements : IUpdateAnnouncements
    {
        public int Calls; public bool Ready;
        public Func<Task>? Show;
        public Task ShowAsync(string title, string body, bool ready) { Calls++; Ready = ready; return Show?.Invoke() ?? Task.CompletedTask; }
    }
    private sealed class Download : HttpMessageHandler
    {
        public int Calls; public Func<HttpRequestMessage, Task<byte[]>> Read = _ => Task.FromResult(Package);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            try { return new(HttpStatusCode.OK) { Content = new ByteArrayContent(await Read(request).WaitAsync(cancellationToken)) }; }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { Cancelled.TrySetResult(); throw; }
        }
    }
}

public sealed class AppImageReplacementTests
{
    [LinuxFact]
    public void A_failed_restart_restores_the_previous_executable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dashy-image-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var image = Path.Combine(folder, "DashyNMS.AppImage"); var package = Path.Combine(folder, "new.AppImage");
            File.WriteAllText(image, "old"); File.WriteAllText(package, "new");
            Assert.Throws<IOException>(() => AppImageReplacement.Apply(package, image, _ => false));
            Assert.Equal("old", File.ReadAllText(image));
            Assert.True(AppImageReplacement.Apply(package, image, path => File.ReadAllText(path) == "new"));
            Assert.Equal("new", File.ReadAllText(image));
            if (OperatingSystem.IsLinux()) Assert.True(File.GetUnixFileMode(image).HasFlag(UnixFileMode.UserExecute));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally { Directory.Delete(folder, true); }
    }
    private sealed class LinuxFactAttribute : FactAttribute
    { public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "AppImage replacement requires Linux."; } }
}
