using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #687: the device Overview leads with its alerts, each acknowledgeable
/// where it stands, and names every sensor with what it measures.
/// </summary>
public sealed class DeviceOverviewCardsTests
{
    private static ActiveAlertItemViewModel Alert(int state, Action<ActiveAlertItemViewModel>? onAcknowledge = null)
    {
        var group = AlertGrouping.ByDeviceAndRule(
        [
            new Alert { Id = 1, DeviceId = 14, RuleId = 2, RuleName = "Device offline", SeverityText = "critical", StateValue = state, Timestamp = DateTime.Now.AddHours(-13) },
        ]).Single();
        return new ActiveAlertItemViewModel(group, serverTimestampsAreUtc: false, onAcknowledge);
    }

    [Fact]
    public void An_active_alert_can_be_acknowledged_from_the_overview()
    {
        ActiveAlertItemViewModel? acknowledged = null;
        var item = Alert(state: 1, a => acknowledged = a);

        Assert.True(item.CanAcknowledge);
        Assert.True(item.IsCritical);
        Assert.StartsWith("Active · 13h", item.DetailText);
        Assert.Equal("Acknowledge Device offline", item.AcknowledgeName);

        item.AcknowledgeCommand.Execute(null);
        Assert.Same(item, acknowledged);

        item.IsUpdating = true;
        Assert.False(item.AcknowledgeCommand.CanExecute(null)); // not twice while the first is on its way
        Assert.Equal("Acknowledging…", item.AcknowledgeLabel);

        item.MarkAcknowledged();
        Assert.False(item.CanAcknowledge); // hidden at once, ahead of the next poll
        Assert.False(item.AcknowledgeCommand.CanExecute(null));
        Assert.Equal("Acknowledge", item.AcknowledgeLabel);
    }

    [Fact]
    public void A_reading_that_already_names_its_unit_is_not_repeated()
    {
        var sensor = new Sensor { SensorId = 8, DeviceId = 12, SensorClass = "dbm", Description = "Rx power", Current = -3.3 };
        var item = new SensorItemViewModel(sensor, "core-sw-01", null, new Thresholds(AlertSeverity.Ok), " dBm");

        Assert.DoesNotContain("·", item.OverviewDetailText);
        Assert.False(item.IsNotOk);
    }

    [Fact]
    public void An_acknowledged_alert_offers_no_acknowledge()
    {
        var item = Alert(state: 2, _ => { });

        Assert.False(item.CanAcknowledge);
        Assert.False(item.AcknowledgeCommand.CanExecute(null));
    }

    [Fact]
    public void A_sensor_says_what_it_measures_and_reads()
    {
        var sensor = new Sensor { SensorId = 7, DeviceId = 12, SensorClass = "fanspeed", Description = "Fan 2", Current = 3185 };
        var item = new SensorItemViewModel(sensor, "core-sw-01", null, new Thresholds(AlertSeverity.Warning), " RPM");

        Assert.Equal("Fan 2", item.Description);
        Assert.StartsWith("Fan speed · 3185", item.OverviewDetailText);
        Assert.True(item.IsNotOk);
        Assert.True(item.IsWarning);
    }

    private sealed class Thresholds(AlertSeverity severity) : IThresholdEvaluator
    {
        public AlertSeverity Evaluate(double value) => severity;
    }
}
