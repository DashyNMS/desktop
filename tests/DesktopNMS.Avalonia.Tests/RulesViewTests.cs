using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #682: rules read as plain language on equal-height
/// rows under the shared page header, the firing count is right-aligned,
/// every row action has a name and delete is never a one-click row action.
/// </summary>
public sealed class RulesViewTests
{
    private const string LongBuilder = """
        {"condition":"AND","rules":[
          {"id":"macros.device_up","field":"macros.device_up","type":"integer","input":"radio","operator":"equal","value":"1"},
          {"condition":"OR","rules":[
            {"id":"sensors.sensor_descr","field":"sensors.sensor_descr","type":"string","input":"text","operator":"contains","value":"PSU"},
            {"id":"sensors.sensor_descr","field":"sensors.sensor_descr","type":"string","input":"text","operator":"contains","value":"power"},
            {"id":"sensors.sensor_descr","field":"sensors.sensor_descr","type":"string","input":"text","operator":"contains","value":"supply"}]},
          {"condition":"OR","rules":[
            {"id":"sensors.sensor_current","field":"sensors.sensor_current","type":"string","input":"text","operator":"greater","value":"`sensors.sensor_limit`"},
            {"id":"sensors.sensor_current","field":"sensors.sensor_current","type":"string","input":"text","operator":"less","value":"`sensors.sensor_limit_low`"}]}],
         "valid":true}
        """;

    private const string ShortBuilder = """{"condition":"AND","rules":[{"id":"macros.device_down","field":"macros.device_down","type":"integer","input":"radio","operator":"equal","value":"1"}],"valid":true}""";

    private static Window Host(Control content, double width, double height, ThemeVariant variant)
    {
        var window = new Window { Width = width, Height = height, RequestedThemeVariant = variant, Content = content };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
        return window;
    }

    private static RuleItemViewModel Item(int id, string name, string builder, AlertSeverity severity = AlertSeverity.Critical, int firing = 0) =>
        new(new AlertRule { Id = id, Name = name, Builder = builder, SeverityText = severity.ToString().ToLowerInvariant() }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { })
        {
            ActiveAlertCount = firing,
            TemplateName = "Default Alert Template",
        };

    private static DataGrid Grid(RulesView view) => Assert.IsType<DataGrid>(view.FindControl<DataGrid>("RulesGrid"));

    private static Control Cell(DataGrid grid, string header, RuleItemViewModel item)
    {
        var column = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == header);
        var cell = column.CellTemplate!.Build(item)!;
        cell.DataContext = item;
        return cell;
    }

    [AvaloniaFact]
    public void Columns_name_the_rule_its_scope_and_what_is_firing()
    {
        var view = new RulesView();
        var grid = Grid(view);
        var headers = grid.Columns.Select(c => c.Header as string).ToList();

        Assert.Equal(["Severity", "Rule", "Applies to", "Template", "Firing", "Status", ""], headers);

        // A fixed height, so a long condition can't stretch its row.
        Assert.Equal(52, grid.RowHeight);
    }

    [AvaloniaTheory]
    [InlineData(1280, 800, "Dark")]
    [InlineData(1920, 1080, "Dark")]
    [InlineData(1280, 800, "Light")]
    [InlineData(1920, 1080, "Light")]
    public void A_long_multi_group_rule_is_as_tall_as_a_one_condition_rule(double width, double height, string theme)
    {
        var view = new RulesView();
        var grid = Grid(view);
        var cells = new[] { Item(1, "Device offline", ShortBuilder), Item(2, "Power supply issue", LongBuilder) }
            .Select(item => Cell(grid, "Rule", item))
            .ToList();

        var panel = new StackPanel { Width = 520 };
        foreach (var cell in cells)
        {
            panel.Children.Add(cell);
        }

        var window = Host(panel, width, height, theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            Assert.Equal(cells[0].Bounds.Height, cells[1].Bounds.Height);
            Assert.True(cells[0].Bounds.Height <= 52, $"A rule cell is {cells[0].Bounds.Height}px, taller than the 52px row.");

            var summaries = panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("subtle")).ToList();
            Assert.Contains(summaries, t => t.Text == "Device is down");
            Assert.All(summaries, t => Assert.Equal(TextTrimming.CharacterEllipsis, t.TextTrimming));

            foreach (var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)))
            {
                Assert.True(text.FontSize >= 12, $"'{text.Text}' is {text.FontSize}px.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Row_actions_are_named_and_delete_is_behind_more()
    {
        var view = new RulesView();
        var item = Item(3, "UPS on battery", ShortBuilder, AlertSeverity.Warning, firing: 2);
        var actions = Cell(Grid(view), "", item);

        var window = Host(actions, 400, 200, ThemeVariant.Dark);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var buttons = actions.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Equal(3, buttons.Count);
            Assert.Equal(["Edit UPS on battery", "Duplicate UPS on battery", "More actions for UPS on battery"], buttons.Select(AutomationProperties.GetName));

            // Delete is a menu item that asks first, never a button on the row.
            Assert.DoesNotContain(buttons, b => ReferenceEquals(b.Command, item.DeleteCommand));
            var menu = Assert.IsType<MenuFlyout>(buttons[2].Flyout);
            foreach (var menuItem in menu.Items.OfType<MenuItem>())
            {
                menuItem.DataContext = item; // as the flyout gives them when it opens
            }

            Assert.Contains(menu.Items.OfType<MenuItem>(), m => ReferenceEquals(m.Command, item.DeleteCommand) && (string?)m.Header == "Delete rule…");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_page_has_the_shared_header_with_labelled_actions()
    {
        var view = new RulesView();

        var title = view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("pageTitle"));
        Assert.Equal("Alert rules", title.Text);
        Assert.Equal("New rule", AutomationProperties.GetName(view.FindControl<Button>("NewRuleButton")!));
        Assert.Contains("primary", view.FindControl<Button>("NewRuleButton")!.Classes);
        Assert.Equal("Export rules", AutomationProperties.GetName(view.FindControl<Button>("ExportButton")!));

        // The Alerts tab's filter chips, each named.
        var chips = view.GetLogicalDescendants().OfType<ToggleButton>().Where(t => t.Classes.Contains("statusFilter")).ToList();
        Assert.Equal(["Critical rules", "Warning rules", "Ok rules"], chips.Select(AutomationProperties.GetName));
    }

    [AvaloniaFact]
    public void The_firing_count_is_right_aligned_and_named()
    {
        var view = new RulesView();
        var item = Item(4, "Port errors rising", ShortBuilder, AlertSeverity.Warning, firing: 3);
        var cell = Cell(Grid(view), "Firing", item);

        Assert.Equal(HorizontalAlignment.Right, cell.HorizontalAlignment);
        var button = cell.GetLogicalDescendants().OfType<Button>().Single();
        Assert.Contains("3 alerts", AutomationProperties.GetName(button));
    }
}
