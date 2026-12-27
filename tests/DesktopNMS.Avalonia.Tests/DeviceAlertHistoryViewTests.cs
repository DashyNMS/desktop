using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Xunit;
using static DesktopNMS.Avalonia.Tests.DeviceSensorsAndGraphsViewTests;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for #690: a device's active alerts with Acknowledge, and its history in words.</summary>
public sealed class DeviceAlertHistoryViewTests
{
    [AvaloniaTheory]
    [InlineData(1000, 700, "Dark")]
    [InlineData(1640, 980, "Light")]
    public void History_shows_a_sentence_and_opens_the_raw_values_on_request(double width, double height, string theme)
    {
        var (vm, section, window) = Show(width, height, theme);

        try
        {
            Assert.Contains("Eth1/7: 18 inbound errors/s", Texts(section));
            Assert.DoesNotContain(Texts(section), t => t?.Contains("snmpEngineID") == true);

            var details = Buttons(section).First(b => AutomationProperties.GetName(b)?.StartsWith("Show raw detail for Interface errors") == true);
            Click(details);

            Assert.True(vm.AlertHistory[0].IsExpanded);
            Assert.Contains("snmpEngineID", Texts(section));
            Assert.StartsWith("Hide raw detail", AutomationProperties.GetName(details));

            Assert.All(section.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)),
                t => Assert.True(t.FontSize >= 12, $"'{t.Text}' is {t.FontSize} px"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Chips_narrow_the_history_and_pressing_one_again_shows_everything()
    {
        var (vm, section, window) = Show();

        try
        {
            var recovered = Chip("Recovered, 1 alert");
            Click(recovered);
            Assert.Equal(AlertHistoryState.Recovered, vm.AlertHistoryList.State);
            Assert.True(recovered.IsChecked);
            Assert.False(Chip("All, 2 alerts").IsChecked);
            Assert.Equal([2], Rows());

            Click(recovered);
            Assert.Equal(AlertHistoryState.All, vm.AlertHistoryList.State);
            Assert.False(recovered.IsChecked);
            Assert.True(Chip("All, 2 alerts").IsChecked);
            Assert.Equal([1, 2], Rows());

            IEnumerable<int> Rows() => section.FindControl<DataGrid>("AlertHistoryGrid")!.CollectionView.Cast<AlertLogItemViewModel>().Select(e => e.Id);

            ToggleButton Chip(string name) => section.GetVisualDescendants().OfType<ToggleButton>().Single(b => AutomationProperties.GetName(b) == name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Each_active_alert_can_be_acknowledged_from_the_card()
    {
        var (_, section, window) = Show();

        try
        {
            var acknowledge = Buttons(section).Single(b => AutomationProperties.GetName(b)?.StartsWith("Acknowledge ") == true);
            Assert.True(acknowledge.IsEffectivelyVisible);
            Assert.True(acknowledge.Command!.CanExecute(null));
            Assert.Contains("alerting", section.FindControl<Border>("ActiveCard")!.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>();

    private static (DeviceDetailViewModel ViewModel, AlertsLogSections Section, Window Window) Show(double width = 1000, double height = 700, string theme = "Dark")
    {
        var vm = CreateDeviceDetail();
        vm.SelectedSection = DeviceDetailSection.Alerts;
        var section = new AlertsLogSections { DataContext = vm };
        var window = Host(section, width, height, theme);
        Settle();

        // What the first alert poll and the device's alert log would bring.
        var alert = JsonSerializer.Deserialize<Alert>("""{"id":3,"device_id":42,"rule_id":7,"state":1,"severity":"critical","name":"Device offline"}""")!;
        typeof(DeviceDetailViewModel).GetMethod("ApplyActiveAlerts", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [new[] { alert }]);
        using (vm.AlertHistory.BeginBatch())
        {
            vm.AlertHistory.Clear();
            vm.AlertHistory.Add(Entry(1, AlertState.Active));
            vm.AlertHistory.Add(Entry(2, AlertState.Recovered));
        }

        typeof(DeviceDetailViewModel).GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
            .Invoke(vm, [nameof(DeviceDetailViewModel.HasAlertHistory)]);
        Settle();
        return (vm, section, window);
    }

    private static AlertLogItemViewModel Entry(int id, AlertState state)
    {
        var entry = JsonSerializer.Deserialize<AlertLogEntry>($$$"""
            {"id":{{{id}}},"rule_id":7,"device_id":42,"state":{{{(int)state}}},"time_logged":"2026-12-19T12:03:4{{{id}}}",
             "details":{"rule":[{"ifName":"Eth1/7","ifInErrors_rate":18,"snmpEngineID":"80 00 4F 4D"}]}}
            """)!;
        var rule = JsonSerializer.Deserialize<AlertRule>("""{"id":7,"name":"Interface errors","severity":"critical"}""")!;
        return new AlertLogItemViewModel(entry, rule, AlertFaultParser.Parse(entry, new HashSet<string> { "ifInErrors_rate" }), serverTimestampsAreUtc: false);
    }
}
