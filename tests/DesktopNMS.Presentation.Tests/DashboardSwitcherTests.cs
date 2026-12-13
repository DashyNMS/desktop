using System;
using System.Collections.Generic;
using System.Linq;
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

/// <summary>
/// Several dashboards on the Dashboard tab (#93): the switcher shows the
/// chosen dashboard's widgets, Undo starts again on each, a second empty
/// dashboard gets the plain empty state rather than the welcome, and delete
/// asks first.
/// </summary>
public sealed class DashboardSwitcherTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switching_shows_readings_received_while_no_sensor_widget_was_visible(bool showAlerts)
    {
        using var harness = new Harness();
        var sensor = new Sensor { SensorId = 7, DeviceId = 1, SensorClass = "temperature", Current = 24.5 };
        var original = harness.Layout.Current.Id;
        var widget = harness.Layout.AddWidget(DashboardWidgetTypes.Sensors, "Temperatures");
        harness.Layout.AddSensor(widget.Id, sensor, "Switch");
        harness.Vm.ShowDashboard(harness.Layout.CreateDashboard("Other").Id);
        if (showAlerts) harness.Layout.AddWidget(DashboardWidgetTypes.Alerts, "Active alerts");

        harness.Vm.ApplyPollResult(new SensorPollResult { Succeeded = true, CompletedAt = DateTimeOffset.Now, Sensors = [sensor] });
        harness.Vm.ShowDashboard(original);

        var temperatures = Assert.IsType<SensorWidgetViewModel>(Assert.Single(harness.Vm.Widgets));
        Assert.Equal(sensor.SensorId, Assert.Single(temperatures.Sensors).SensorId);
    }

    [Fact]
    public void Showing_another_dashboard_swaps_the_widgets_and_starts_Undo_again()
    {
        using var harness = new Harness();
        harness.Layout.AddWidget(DashboardWidgetTypes.Alerts, "Active alerts");
        var wireless = harness.Layout.CreateDashboard("Wireless");

        harness.Vm.ShowDashboard(wireless.Id);

        Assert.Empty(harness.Vm.Widgets);
        Assert.Equal("Wireless", harness.Vm.DashboardName);
        Assert.False(harness.Vm.UndoCommand.CanExecute(null));

        harness.Vm.ShowDashboard(harness.Settings.Dashboards[0].Id);

        Assert.Equal("Active alerts", Assert.Single(harness.Vm.Widgets).Title);
        Assert.False(harness.Vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void The_switcher_lists_every_dashboard_marking_the_shown_one_and_the_default()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Optics");

        harness.Vm.ShowDashboard(second.Id);

        Assert.Equal(new[] { "Dashboard", "Optics" }, harness.Vm.DashboardChoices.Select(c => c.Name));
        Assert.True(harness.Vm.DashboardChoices[1].IsCurrent);
        Assert.True(harness.Vm.DashboardChoices[0].IsDefault);
        Assert.Equal("Optics, shown", harness.Vm.DashboardChoices[1].AutomationName);
    }

    [Fact]
    public void Switching_is_ignored_while_editing()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Second");
        harness.Vm.IsEditMode = true;

        harness.Vm.ShowDashboard(second.Id);

        Assert.Equal("Dashboard", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_new_dashboard_opens_with_its_name_ready_to_type()
    {
        using var harness = new Harness();

        harness.Vm.NewDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "Core switches";
        harness.Vm.FinishRenamingDashboard(keep: true);

        Assert.Equal("Core switches", harness.Vm.DashboardName);
        Assert.Equal(2, harness.Vm.DashboardChoices.Count);
        Assert.False(harness.Vm.IsRenamingDashboard);
    }

    [Fact]
    public void Escape_leaves_the_name_as_it_was()
    {
        using var harness = new Harness();

        harness.Vm.RenameDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "Typo";
        harness.Vm.FinishRenamingDashboard(keep: false);

        Assert.Equal("Dashboard", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_cleared_name_keeps_the_old_one()
    {
        using var harness = new Harness();
        harness.Layout.RenameDashboard(harness.Layout.Current.Id, "Core switches");

        harness.Vm.RenameDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "   ";
        harness.Vm.FinishRenamingDashboard(keep: true);

        Assert.Equal("Core switches", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_duplicate_opens_with_its_name_ready_to_type()
    {
        using var harness = new Harness();

        harness.Vm.DuplicateDashboardCommand.Execute(null);

        Assert.Equal("Dashboard (copy)", harness.Vm.DashboardName);
        Assert.True(harness.Vm.IsRenamingDashboard);
    }

    [Fact]
    public void Deleting_the_start_dashboard_says_which_opens_instead()
    {
        using var harness = new Harness();
        harness.Layout.CreateDashboard("Wireless");
        harness.ConfirmAnswer = false;

        harness.Vm.DeleteDashboardCommand.Execute(null);

        Assert.Contains("\"Wireless\" will open at start instead.", harness.LastConfirmMessage);
    }

    [Fact]
    public void Only_the_first_dashboard_ever_shows_the_welcome()
    {
        using var harness = new Harness();
        Assert.True(harness.Vm.ShowWelcome);

        harness.Vm.NewDashboardCommand.Execute(null);

        Assert.False(harness.Vm.ShowWelcome);
    }

    [Fact]
    public void Delete_asks_first_and_is_not_offered_for_the_last_dashboard()
    {
        using var harness = new Harness();
        Assert.False(harness.Vm.DeleteDashboardCommand.CanExecute(null));

        harness.Vm.NewDashboardCommand.Execute(null);
        harness.Vm.FinishRenamingDashboard(keep: false);
        Assert.True(harness.Vm.DeleteDashboardCommand.CanExecute(null));

        harness.ConfirmAnswer = false;
        harness.Vm.DeleteDashboardCommand.Execute(null);
        Assert.Equal(2, harness.Layout.Dashboards.Count);

        harness.ConfirmAnswer = true;
        harness.Vm.DeleteDashboardCommand.Execute(null);
        Assert.Single(harness.Layout.Dashboards);
        Assert.Equal("Dashboard", harness.Vm.DashboardName);
        Assert.Contains("Delete \"Dashboard 2\"?", harness.LastConfirmMessage);
    }

    [Fact]
    public void Open_at_start_and_moving_follow_the_shown_dashboard()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Second");
        harness.Vm.ShowDashboard(second.Id);

        Assert.False(harness.Vm.IsDefaultDashboard);
        Assert.True(harness.Vm.MoveDashboardUpCommand.CanExecute(null));
        Assert.False(harness.Vm.MoveDashboardDownCommand.CanExecute(null));

        harness.Vm.SetDefaultDashboardCommand.Execute(null);
        harness.Vm.MoveDashboardUpCommand.Execute(null);

        Assert.True(harness.Vm.IsDefaultDashboard);
        Assert.Equal(new[] { "Second", "Dashboard" }, harness.Vm.DashboardChoices.Select(c => c.Name));
    }

    /// <summary>The Dashboard tab against the real layout service and an in-memory settings object, signed in.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly AlertMonitor _alertMonitor;
        private readonly DeviceMonitor _deviceMonitor;
        private readonly SensorMonitor _sensorMonitor;

        public Harness()
        {
            Settings.Normalise();
            var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? Settings : null);
            var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
            var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
            var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
            var windows = Proxy<IWindowService>((method, args) =>
            {
                if (method.Name != nameof(IWindowService.Confirm))
                {
                    return null;
                }

                LastConfirmMessage = (string?)args![1];
                return ConfirmAnswer;
            });
            var fleetPorts = Proxy<IFleetPorts>((_, _) => null);
            var graylog = Proxy<IGraylogApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
            var unimus = Proxy<IUnimusApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
            var client = Proxy<ILibreNmsClient>((_, _) => null);
            var notifications = Proxy<INotificationStateStore>((_, _) => null);

            Layout = new DashboardLayoutService(store);
            _alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
            _deviceMonitor = new DeviceMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
            _sensorMonitor = new SensorMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
            Vm = new DashboardViewModel(_sensorMonitor, session, store, cache, windows, Layout, _alertMonitor, _deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance);
        }

        public AppSettings Settings { get; } = new();

        public DashboardLayoutService Layout { get; }

        public DashboardViewModel Vm { get; }

        public bool ConfirmAnswer { get; set; }

        public string? LastConfirmMessage { get; private set; }

        public void Dispose()
        {
            Vm.Dispose();
            _sensorMonitor.Dispose();
            _deviceMonitor.Dispose();
            _alertMonitor.Dispose();
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
