using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class HealthRefreshTests
{
    [Fact]
    public void Failed_initial_load_ends_the_loading_state_and_a_later_timeout_keeps_readings()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!);

        health.ApplyPollResult(Failed());
        Assert.False(health.Temperature.LoadState.IsLoading);
        Assert.Contains("Try refreshing again", health.ErrorMessage);

        var observed = DateTimeOffset.Now.AddMinutes(-5);
        health.ApplyPollResult(new SensorPollResult
        {
            Succeeded = true, CompletedAt = observed, ObservedAt = observed,
            Sensors = new[] { new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "temperature", Current = 24.5 } },
        });
        var row = Assert.Single(health.Temperature.Sensors);
        health.ApplyPollResult(Failed(observed));

        Assert.Same(row, Assert.Single(health.Temperature.Sensors));
        Assert.False(health.Temperature.LoadState.IsLoading);
        Assert.Contains(observed.LocalDateTime.ToString("HH:mm"), health.ErrorMessage);
        Assert.StartsWith("LibreNMS took too long", health.ErrorMessage);
        Assert.Equal("Updating…", health.RefreshText);
    }

    [Fact]
    public void Cached_health_visit_reports_once_while_background_results_do_not()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        var sink = new MetricsSink();
        using var health = new HealthViewModel(monitor, session, store, cache, null!, sink);
        health.ApplyPollResult(new SensorPollResult { Succeeded = true, CompletedAt = DateTimeOffset.Now, Sensors = [] });
        Assert.Empty(sink.Points);
        health.OnShown();
        var point = Assert.Single(sink.Points);
        Assert.Equal(DesktopNMS.Diagnostics.MetricOutcome.Cached, point.Outcome);
        Assert.Equal(DesktopNMS.Diagnostics.MetricArea.Health, point.Area);
        health.ApplyPollResult(Failed());
        Assert.Single(sink.Points);
    }

    [Fact]
    public void Health_opens_alerting_first_with_critical_and_warning_and_all_is_one_click()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!);

        // Alerting-first defaults before data arrives.
        Assert.True(health.Dbm.ShowCritical);
        Assert.True(health.Dbm.ShowWarning);
        Assert.False(health.Dbm.ShowOk);
        Assert.False(health.Dbm.ShowUnknown);
        Assert.False(health.Dbm.IsAllSelected);

        health.ApplyPollResult(new SensorPollResult
        {
            Succeeded = true,
            CompletedAt = DateTimeOffset.Now,
            Sensors =
            [
                new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "dbm", Description = "OK optic", Current = -4.2 },
                new Sensor { SensorId = 2, DeviceId = 2, SensorClass = "dbm", Description = "Warn optic", Current = -13.1 },
                new Sensor { SensorId = 3, DeviceId = 3, SensorClass = "dbm", Description = "Crit optic", Current = -15.4 },
                new Sensor { SensorId = 4, DeviceId = 4, SensorClass = "dbm", Description = "Unplugged optic", Current = -40.0 },
            ],
        });

        Assert.Equal(4, health.Dbm.TotalCount);
        Assert.Equal(1, health.Dbm.CriticalCount);
        Assert.Equal(1, health.Dbm.WarningCount);
        Assert.Equal(1, health.Dbm.OkCount);
        Assert.Equal(1, health.Dbm.UnknownCount);

        // First view shows only critical and warning sensors, sorted critical before warning.
        var visible = health.Dbm.SensorsView.Cast<SensorItemViewModel>().ToList();
        Assert.Equal(2, visible.Count);
        Assert.Equal("Crit optic", visible[0].Description);
        Assert.Equal("Warn optic", visible[1].Description);
        Assert.True(health.Dbm.ShowAlertingFilterBanner);
        Assert.Equal(2, health.Dbm.HiddenCount);
        Assert.False(health.Dbm.ClearFiltersCommand.CanExecute(null));

        // One click on All reveals OK and No data sensors too.
        health.Dbm.ShowAllCommand.Execute(null);
        Assert.True(health.Dbm.IsAllSelected);
        Assert.Equal(4, health.Dbm.VisibleCount);
        Assert.False(health.Dbm.ShowAlertingFilterBanner);
        Assert.True(health.Dbm.ClearFiltersCommand.CanExecute(null));

        // Sentinel No data reading displays en-dash rather than -40 dBm, preserving raw value in tooltip and accessible name.
        var noData = health.Dbm.Sensors.Single(s => s.SensorId == 4);
        Assert.Equal("No data", noData.SeverityText);
        Assert.Equal("–", noData.ValueText);
        Assert.Equal("No data", noData.ValueAccessibleName);
        Assert.Equal("–", noData.HealthyRangeText);
        Assert.Equal("No healthy range", noData.HealthyRangeAccessibleName);
        Assert.Contains("-40 dBm", noData.ValueTooltip);

        // ClearFilters resets back to alerting-first (Critical + Warning) with empty search.
        health.Dbm.SearchText = "optic";
        health.Dbm.ClearFiltersCommand.Execute(null);
        Assert.Equal(string.Empty, health.Dbm.SearchText);
        Assert.True(health.Dbm.ShowCritical);
        Assert.True(health.Dbm.ShowWarning);
        Assert.False(health.Dbm.ShowOk);
        Assert.False(health.Dbm.ShowUnknown);
        Assert.Equal(2, health.Dbm.VisibleCount);

        // ResetAndShowAll recovers from a non-matching search by clearing search and enabling all statuses.
        health.Dbm.SearchText = "nonexistent-sensor-xyz";
        Assert.True(health.Dbm.ShowFilterNoMatches);
        health.Dbm.ResetAndShowAllCommand.Execute(null);
        Assert.Equal(string.Empty, health.Dbm.SearchText);
        Assert.True(health.Dbm.IsAllSelected);
        Assert.Equal(4, health.Dbm.VisibleCount);
        Assert.True(health.Dbm.ShowGrid);
    }

    [Fact]
    public void All_healthy_category_shows_alerting_empty_state_with_one_click_all()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!);

        health.ApplyPollResult(new SensorPollResult
        {
            Succeeded = true,
            CompletedAt = DateTimeOffset.Now,
            Sensors =
            [
                new Sensor { SensorId = 10, DeviceId = 1, SensorClass = "temperature", Description = "Chassis", Current = 32 },
                new Sensor { SensorId = 11, DeviceId = 2, SensorClass = "temperature", Description = "PSU", Current = 35 },
            ],
        });

        Assert.Equal(2, health.Temperature.TotalCount);
        Assert.Equal(0, health.Temperature.VisibleCount);
        Assert.False(health.Temperature.ShowGrid);
        Assert.True(health.Temperature.ShowAlertingEmpty);
        Assert.False(health.Temperature.ShowFilterNoMatches);
        Assert.Contains("2 sensors", health.Temperature.AlertingEmptyHint);

        health.Temperature.ShowAllCommand.Execute(null);
        Assert.True(health.Temperature.ShowGrid);
        Assert.False(health.Temperature.ShowAlertingEmpty);
        Assert.Equal(2, health.Temperature.VisibleCount);
    }

    [Fact]
    public void Healthy_range_reflects_effective_bounds_and_updates_when_settings_change()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!);

        health.ApplyPollResult(new SensorPollResult
        {
            Succeeded = true,
            CompletedAt = DateTimeOffset.Now,
            Sensors =
            [
                new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "dbm", Description = "App-only dBm", Current = -13 },
                new Sensor { SensorId = 2, DeviceId = 1, SensorClass = "dbm", Description = "Sensor-limited dBm", Current = -13, LimitLowWarn = -14, LimitHighWarn = -3 },
                new Sensor { SensorId = 3, DeviceId = 1, SensorClass = "temperature", Description = "CPU", Current = 65 },
                new Sensor { SensorId = 4, DeviceId = 1, SensorClass = "fanspeed", Description = "Fan 1", Current = 800 },
                new Sensor { SensorId = 5, DeviceId = 1, SensorClass = "state", Description = "PSU status", Current = 1 },
            ],
        });

        Assert.Equal("> -12.5 dBm", health.Dbm.Sensors.Single(s => s.SensorId == 1).HealthyRangeText);
        Assert.Equal("-14 to -3 dBm", health.Dbm.Sensors.Single(s => s.SensorId == 2).HealthyRangeText);
        Assert.Equal("0 to 60 °C", health.Temperature.Sensors.Single(s => s.SensorId == 3).HealthyRangeText);
        Assert.Equal("1000 to 20000 RPM", health.FanSpeed.Sensors.Single(s => s.SensorId == 4).HealthyRangeText);
        Assert.Equal("–", health.States.Sensors.Single(s => s.SensorId == 5).HealthyRangeText);

        // A stricter sensor critical limit (50) overrides a looser app warning limit (60).
        var tightCritical = new SensorItemViewModel(
            new Sensor { SensorId = 6, DeviceId = 1, SensorClass = "temperature", Description = "Hot ASIC", Current = 55, LimitHigh = 50 },
            "core-sw-01.example.net", null, SensorCategoryRegistry.Resolve("temperature")!.Thresholds(settings, new Sensor { LimitHigh = 50 }), " °C", settings);
        Assert.Equal("0 to 50 °C", tightCritical.HealthyRangeText);
        Assert.Equal("0 to 50 °C", tightCritical.HealthyRangeAccessibleName);

        // Overriding sensor limits with app thresholds updates the healthy range and accessible name live.
        var changedProps = new List<string?>();
        var cpu = health.Temperature.Sensors.Single(s => s.SensorId == 3);
        cpu.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        settings.OverrideSensorLimitsWithAppThresholds = true;
        settings.TemperatureThresholds.HighWarning = 55;
        health.Dbm.ApplyThresholds(settings);
        health.Temperature.ApplyThresholds(settings);

        Assert.Equal("> -12.5 dBm", health.Dbm.Sensors.Single(s => s.SensorId == 2).HealthyRangeText);
        Assert.Equal("0 to 55 °C", cpu.HealthyRangeText);
        Assert.Contains(nameof(SensorItemViewModel.HealthyRangeAccessibleName), changedProps);
    }

    [Fact]
    public void Switching_category_tabs_shows_skeleton_immediately_and_ignores_stale_switches()
    {
        var queued = new Queue<Action>();
        var deferred = new DeferredDispatcher(queued);
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!, dispatcher: deferred);

        health.ApplyPollResult(new SensorPollResult
        {
            Succeeded = true,
            CompletedAt = DateTimeOffset.Now,
            Sensors =
            [
                new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "dbm", Description = "Optic", Current = -15 },
                new Sensor { SensorId = 2, DeviceId = 1, SensorClass = "temperature", Description = "Chassis", Current = 80 },
                new Sensor { SensorId = 3, DeviceId = 1, SensorClass = "state", Description = "PSU", Current = 2, StateDefinition = new("Failed", AlertSeverity.Critical, true, "test/psu", "1.0") },
            ],
        });

        Assert.True(health.Dbm.ShowGrid);
        Assert.False(health.Dbm.ShowSkeleton);

        // Switch to Temperature: skeleton shows immediately, grid is hidden.
        health.SelectedCategory = HealthCategory.Temperature;
        Assert.Same(health.Temperature, health.CurrentCategory);
        Assert.True(health.Temperature.IsSwitching);
        Assert.True(health.Temperature.ShowSkeleton);
        Assert.False(health.Temperature.ShowGrid);

        // Switch again to State before Temperature's background callback runs.
        health.SelectedCategory = HealthCategory.State;
        Assert.Same(health.States, health.CurrentCategory);
        Assert.False(health.Temperature.IsSwitching);
        Assert.True(health.States.IsSwitching);
        Assert.True(health.States.ShowSkeleton);
        Assert.False(health.States.ShowGrid);

        // Running the first (stale) callback must not end State's switch early.
        queued.Dequeue()();
        Assert.True(health.States.IsSwitching);
        Assert.True(health.States.ShowSkeleton);

        // Running State's callback reveals the State grid.
        queued.Dequeue()();
        Assert.False(health.States.IsSwitching);
        Assert.False(health.States.ShowSkeleton);
        Assert.True(health.States.ShowGrid);
    }

    private sealed class DeferredDispatcher(Queue<Action> queue) : DesktopNMS.Infrastructure.IUiDispatcher
    {
        public bool CheckAccess() => true;
        public Task InvokeAsync(Action action, DesktopNMS.Infrastructure.UiPriority priority = DesktopNMS.Infrastructure.UiPriority.Normal) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func, DesktopNMS.Infrastructure.UiPriority priority = DesktopNMS.Infrastructure.UiPriority.Normal) => Task.FromResult(func());
        public void Post(Action action, DesktopNMS.Infrastructure.UiPriority priority = DesktopNMS.Infrastructure.UiPriority.Normal) => queue.Enqueue(action);
    }

    private sealed class MetricsSink : DesktopNMS.Diagnostics.IAppMetrics
    {
        public List<DesktopNMS.Diagnostics.MetricObservation> Points { get; } = [];
        public void Record(DesktopNMS.Diagnostics.MetricObservation observation) => Points.Add(observation);
    }

    private static SensorPollResult Failed(DateTimeOffset? observed = null) => new()
    {
        Succeeded = false, CompletedAt = DateTimeOffset.Now, ObservedAt = observed, IsTimeout = true, Sensors = Array.Empty<Sensor>(),
    };

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>(); ((Stub)(object)proxy).Handler = handler; return proxy;
    }
}
