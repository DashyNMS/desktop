using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #676: Event log non-clipping monospace Time column
/// (170 px minimum), segmented Live / Paused auto-update toggle with cadence
/// picker, active-filter chips with count and Clear all, sticky footer with
/// Load older, accessible names, and >= 12 px typography floor.
/// </summary>
public sealed class FleetLogsViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, double width = 1072, double height = 800, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            Content = content,
        };
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return window;
    }

    [AvaloniaTheory]
    [InlineData(1072, 800, "Dark")]
    [InlineData(1712, 1080, "Dark")]
    [InlineData(1072, 800, "Light")]
    [InlineData(1712, 1080, "Light")]
    public void Time_column_meets_minimum_width_and_never_truncates_in_either_theme(double contentWidth, double height, string themeName)
    {
        var fixture = new Fixture();
        fixture.ViewModel.Activate();

        var view = new FleetLogsView { DataContext = fixture.ViewModel };
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = HostWithTheme(view, contentWidth, height, variant);
        window.Show();
        window.UpdateLayout();
        try
        {
            var eventsGrid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("EventsGrid"));
            var timeCol = Assert.IsType<DataGridTemplateColumn>(eventsGrid.Columns[0]);
            Assert.Equal("Time", timeCol.Header);
            Assert.True(timeCol.MinWidth >= 170, $"Expected Time column MinWidth >= 170, got {timeCol.MinWidth}.");
            Assert.True(timeCol.ActualWidth >= 170, $"Expected Time column ActualWidth >= 170 at {contentWidth}px, got {timeCol.ActualWidth}.");

            var alertsGrid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("AlertsGrid"));
            var alertTimeCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[0]);
            Assert.True(alertTimeCol.MinWidth >= 170, $"Expected Alert Time column MinWidth >= 170, got {alertTimeCol.MinWidth}.");

            // Rendered timestamp cell uses TextTrimming.None and >= 12 px font.
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var expectedTime = fixture.ViewModel.Events[0].TimeText;
            var builtCell = Assert.IsType<TextBlock>(timeCol.CellTemplate!.Build(fixture.ViewModel.Events[0]));
            builtCell.DataContext = fixture.ViewModel.Events[0];
            Assert.Equal(TextTrimming.None, builtCell.TextTrimming);
            Assert.True(builtCell.FontSize >= 12, $"Expected Time FontSize >= 12, got {builtCell.FontSize}.");
            Assert.Equal(expectedTime, builtCell.Text);
            Assert.True(double.IsNaN(builtCell.Width), $"Expected Time TextBlock to size freely to its column, got Width={builtCell.Width}.");
            Assert.True(double.IsPositiveInfinity(builtCell.MaxWidth), $"Expected Time TextBlock to have no MaxWidth cap, got MaxWidth={builtCell.MaxWidth}.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Live_paused_segmented_control_and_active_filter_chips_update_cleanly()
    {
        var fixture = new Fixture();
        fixture.ViewModel.Activate();

        var view = new FleetLogsView { DataContext = fixture.ViewModel };
        var window = HostWithTheme(view);
        window.Show();
        window.UpdateLayout();
        try
        {
            var liveRadio = Assert.IsType<RadioButton>(view.FindControl<RadioButton>("LiveRadio"));
            var pausedRadio = Assert.IsType<RadioButton>(view.FindControl<RadioButton>("PausedRadio"));
            var activeBar = Assert.IsType<WrapPanel>(view.FindControl<WrapPanel>("ActiveFiltersBar"));
            var loadOlder = Assert.IsType<Button>(view.FindControl<Button>("LoadOlderButton"));
            var footerLive = Assert.IsType<StackPanel>(view.FindControl<StackPanel>("FooterLiveBadge"));
            var footerPaused = Assert.IsType<StackPanel>(view.FindControl<StackPanel>("FooterPausedBadge"));

            Assert.True(liveRadio.IsChecked);
            Assert.False(pausedRadio.IsChecked);
            Assert.True(footerLive.IsVisible);
            Assert.False(footerPaused.IsVisible);
            Assert.False(activeBar.IsVisible);
            Assert.True(loadOlder.IsVisible);

            // Pause auto-update via ViewModel -> Paused radio checks and footer reflects Paused.
            fixture.ViewModel.IsPaused = true;
            window.UpdateLayout();
            Assert.False(liveRadio.IsChecked);
            Assert.True(pausedRadio.IsChecked);
            Assert.False(footerLive.IsVisible);
            Assert.True(footerPaused.IsVisible);
            Assert.False(fixture.ViewModel.AutoUpdate);

            // Apply two filters -> active-filters bar appears with count 2.
            fixture.ViewModel.SearchText = "Eth1/12";
            fixture.ViewModel.SelectedRange = FleetLogsViewModel.RangeOptions[2];
            window.UpdateLayout();
            Assert.True(activeBar.IsVisible);
            Assert.Equal(2, fixture.ViewModel.ActiveFilterCount);

            // Clear all -> hides active-filters bar.
            fixture.ViewModel.ClearFiltersCommand.Execute(null);
            window.UpdateLayout();
            Assert.False(activeBar.IsVisible);
            Assert.Equal(0, fixture.ViewModel.ActiveFilterCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Every_interactive_control_has_an_accessible_name_and_meets_text_floor()
    {
        var fixture = new Fixture();
        fixture.ViewModel.Activate();
        fixture.ViewModel.SearchText = "interface";
        fixture.ViewModel.SelectedRange = FleetLogsViewModel.RangeOptions[2];

        var view = new FleetLogsView { DataContext = fixture.ViewModel };
        var window = HostWithTheme(view);
        window.Show();
        window.UpdateLayout();
        try
        {
            foreach (var box in view.GetVisualDescendants().OfType<TextBox>())
            {
                if (box.TemplatedParent is not null)
                {
                    continue;
                }

                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(box)),
                    $"Unnamed TextBox (PlaceholderText='{box.PlaceholderText}') in FleetLogsView.");
            }

            foreach (var combo in view.GetVisualDescendants().OfType<ComboBox>())
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(combo)),
                    $"Unnamed ComboBox (Name='{combo.Name}') in FleetLogsView.");
            }

            foreach (var radio in view.GetVisualDescendants().OfType<RadioButton>())
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(radio)),
                    $"Unnamed RadioButton (Name='{radio.Name}') in FleetLogsView.");
            }

            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                // Skip internal template chrome buttons inside DataGrid/ScrollBar/ComboBox.
                if (button.TemplatedParent is not null)
                {
                    continue;
                }

                var name = AutomationProperties.GetName(button);
                Assert.False(string.IsNullOrWhiteSpace(name),
                    $"Unnamed Button (Name='{button.Name}') in FleetLogsView.");
            }

            foreach (var tb in view.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                {
                    Assert.True(tb.FontSize >= 12,
                        $"TextBlock '{tb.Text}' has FontSize {tb.FontSize} < 12.");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1072, 800, "Dark")]
    [InlineData(1712, 1080, "Dark")]
    [InlineData(1072, 800, "Light")]
    [InlineData(1712, 1080, "Light")]
    public void Alert_log_shows_unclipped_time_middle_elided_device_state_tags_and_expandable_raw_detail(
        double contentWidth, double height, string themeName)
    {
        var fixture = new Fixture();
        fixture.ViewModel.ShowingAlertLog = true;
        fixture.ViewModel.Activate();

        var view = new FleetLogsView { DataContext = fixture.ViewModel };
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = HostWithTheme(view, contentWidth, height, variant);
        window.Show();
        window.UpdateLayout();
        try
        {
            var alertsGrid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("AlertsGrid"));
            Assert.True(alertsGrid.IsVisible);

            // 1. Time column: >= 170 px, no trimming, >= 12 px.
            var timeCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[0]);
            Assert.Equal("Time", timeCol.Header);
            Assert.True(timeCol.MinWidth >= 170, $"Expected Alert Time MinWidth >= 170, got {timeCol.MinWidth}.");
            Assert.True(timeCol.ActualWidth >= 170, $"Expected Alert Time ActualWidth >= 170 at {contentWidth}px, got {timeCol.ActualWidth}.");

            // 2. Device column: MiddleEllipsisTextBlock with full-name tooltip.
            var deviceCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[1]);
            Assert.Equal("Device", deviceCol.Header);
            var firstAlert = fixture.ViewModel.Alerts[0];
            var deviceCell = Assert.IsType<MiddleEllipsisTextBlock>(deviceCol.CellTemplate!.Build(firstAlert));
            deviceCell.DataContext = firstAlert;
            Assert.Equal(firstAlert.DeviceName, deviceCell.FullText);
            Assert.Equal(firstAlert.DeviceName, ToolTip.GetTip(deviceCell));

            // 2b. Rule column: carries combined rule + severity accessible name.
            var ruleCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[2]);
            var ruleCell = Assert.IsType<Grid>(ruleCol.CellTemplate!.Build(firstAlert));
            ruleCell.DataContext = firstAlert;
            Assert.Equal("Processor usage (Warning)", AutomationProperties.GetName(ruleCell));

            // 3. State column: semantic stateTag pills ("down" for Alerted, "up" for Recovered).
            var stateCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[3]);
            Assert.Equal("State", stateCol.Header);
            var alertedTag = Assert.IsType<Border>(stateCol.CellTemplate!.Build(fixture.ViewModel.Alerts[0]));
            alertedTag.DataContext = fixture.ViewModel.Alerts[0];
            Assert.Contains("stateTag", alertedTag.Classes);
            Assert.Contains("down", alertedTag.Classes);

            var recoveredTag = Assert.IsType<Border>(stateCol.CellTemplate!.Build(fixture.ViewModel.Alerts[1]));
            recoveredTag.DataContext = fixture.ViewModel.Alerts[1];
            Assert.Contains("stateTag", recoveredTag.Classes);
            Assert.Contains("up", recoveredTag.Classes);

            // 4. Detail column: concise key-value summary without raw OIDs/processor_id, and named expand toggle.
            Assert.Contains("processor_usage = 96", firstAlert.DetailText);
            Assert.DoesNotContain("processor_oid", firstAlert.DetailText);
            Assert.DoesNotContain("processor_id", firstAlert.DetailText);
            Assert.DoesNotContain("processor_index", firstAlert.DetailText);

            var detailCol = Assert.IsType<DataGridTemplateColumn>(alertsGrid.Columns[4]);
            Assert.Equal("Detail", detailCol.Header);
            var detailCell = Assert.IsType<Grid>(detailCol.CellTemplate!.Build(firstAlert));
            detailCell.DataContext = firstAlert;
            Assert.Equal(new GridLength(22), detailCell.ColumnDefinitions[0].Width);
            var expandButton = Assert.IsType<Button>(detailCell.Children[0]);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(expandButton)));
            Assert.Contains("Show raw detail", AutomationProperties.GetName(expandButton));
            Assert.False(firstAlert.IsExpanded);

            firstAlert.ToggleExpandedCommand.Execute(null);
            Assert.True(firstAlert.IsExpanded);
            Assert.Contains("Hide raw detail", firstAlert.ExpandAccessibleName);

            // RowDetailsTemplate builds the inline raw-detail card with >= 12 px typography.
            Assert.NotNull(alertsGrid.RowDetailsTemplate);
            var detailsCard = Assert.IsType<AlertRawDetail>(alertsGrid.RowDetailsTemplate!.Build(firstAlert));
            detailsCard.DataContext = firstAlert;
            foreach (var tb in detailsCard.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                {
                    Assert.True(tb.FontSize >= 12,
                        $"RowDetails TextBlock '{tb.Text}' has FontSize {tb.FontSize} < 12.");
                }
            }

            // 5. Every interactive control in Alert log mode has an accessible name and >= 12 px text floor.
            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                if (button.TemplatedParent is not null)
                {
                    continue;
                }

                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)),
                    $"Unnamed Button (Name='{button.Name}') in Alert log view.");
            }

            foreach (var tb in view.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                {
                    Assert.True(tb.FontSize >= 12,
                        $"TextBlock '{tb.Text}' has FontSize {tb.FontSize} < 12.");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Fixture
    {
        public FleetLogsViewModel ViewModel { get; }

        public Fixture()
        {
            var entries = Enumerable.Range(1, 100)
                .Select(i => new EventLogEntry
                {
                    Id = i,
                    DeviceId = 1,
                    SysName = "core-sw-01.example.net",
                    Timestamp = new DateTime(2026, 11, 30, 12, 4, 21),
                    Type = i % 2 == 0 ? "state" : "interface",
                    Message = $"Eth1/{i} changed: down -> up",
                    Username = "-",
                })
                .ToList();

            const string alertDetailsJson = """
                {
                  "rule": [
                    {
                      "processor_id": 42,
                      "processor_oid": ".1.3.6.1.2.1.25.3.3.1.2.196608",
                      "processor_index": "196608",
                      "processor_descr": "Intel Xeon package 0",
                      "processor_usage": 96
                    }
                  ]
                }
                """;
            var alertEntries = new[]
            {
                MakeAlertEntry(1001, 7, (int)AlertState.Active, "2026-11-30T11:23:04", "access-switch-building-north-floor-03.campus.example.net", alertDetailsJson),
                MakeAlertEntry(1002, 7, (int)AlertState.Recovered, "2026-11-30T11:28:19", "access-switch-building-north-floor-03.campus.example.net", alertDetailsJson),
            };

            var logs = Proxy<ILogsApi>((method, _) => method.Name switch
            {
                nameof(ILogsApi.ListEventLogAsync) => Task.FromResult<IReadOnlyList<EventLogEntry>>(entries),
                nameof(ILogsApi.ListAlertLogAsync) => Task.FromResult<IReadOnlyList<AlertLogEntry>>(alertEntries),
                _ => throw new NotSupportedException(method.Name),
            });
            var rules = Proxy<IAlertRulesApi>((_, _) => Task.FromResult<IReadOnlyList<AlertRule>>(new[]
            {
                JsonSerializer.Deserialize<AlertRule>("""{"id":7,"name":"Processor usage","severity":"warning"}""")!,
            }));
            var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Logs" ? logs : rules);
            var cache = Proxy<IDeviceCache>((_, _) => null);
            var settings = Proxy<ISettingsStore>((_, _) => new AppSettings());
            ViewModel = new(client, cache, settings, null!, NullLogger.Instance);
        }

        private static AlertLogEntry MakeAlertEntry(int id, int ruleId, int stateCode, string timeLogged, string sysName, string detailsJson)
        {
            var json = $$"""
                {
                  "id": {{id}},
                  "rule_id": {{ruleId}},
                  "device_id": 1,
                  "state": {{stateCode}},
                  "time_logged": "{{timeLogged}}",
                  "sysName": "{{sysName}}",
                  "details": {{detailsJson}}
                }
                """;
            return JsonSerializer.Deserialize<AlertLogEntry>(json)!;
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

    private sealed class StubTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
        public bool IsEnabled { get; private set; }
        public event EventHandler? Tick;
        public void Start() => IsEnabled = true;
        public void Stop() => IsEnabled = false;
        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }
}
