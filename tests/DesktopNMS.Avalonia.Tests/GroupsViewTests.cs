using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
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
/// Headless UI tests for #685: Groups has the shared page header and
/// All / Static / Dynamic chips, room for every column header, and an Edit
/// only on the rows that can use it (either type since #116).
/// </summary>
public sealed class GroupsViewTests
{
    private static DataGrid Grid(GroupsView view) => Assert.IsType<DataGrid>(view.FindControl<DataGrid>("GroupsGrid"));

    private static Control Cell(DataGrid grid, string header, GroupListItemViewModel item)
    {
        var column = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == header);
        var cell = column.CellTemplate!.Build(item)!;
        cell.DataContext = item;
        return cell;
    }

    private static GroupListItemViewModel Item(string type) =>
        new(new DeviceGroup { Id = 1, Name = "Core switches", Type = type }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { });

    [AvaloniaFact]
    public void The_page_has_the_shared_header_and_type_chips()
    {
        var view = new GroupsView();

        Assert.Equal("Groups", view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("pageTitle")).Text);
        var add = view.FindControl<Button>("NewGroupButton")!;
        Assert.Contains("primary", add.Classes);
        Assert.Equal("New group", AutomationProperties.GetName(add));
        Assert.Equal(3, view.GetLogicalDescendants().OfType<ToggleButton>().Count(t => t.Classes.Contains("statusFilter")));
    }

    [AvaloniaFact]
    public void Column_headers_have_room_for_their_text()
    {
        var grid = Grid(new GroupsView());

        // "Devic" clipped at 90 px before (#685); the header slot keeps 32 px for its sort arrow.
        var devices = grid.Columns.Single(c => (string?)c.Header == "Devices");
        Assert.True(devices.MinWidth >= 100, $"Devices is {devices.MinWidth} px wide.");
        Assert.All(grid.Columns.Where(c => c.Header is string { Length: > 0 }), c => Assert.True(c.MinWidth >= 90, $"{c.Header} can shrink to {c.MinWidth} px."));
    }

    [AvaloniaFact]
    public void Rows_show_edit_only_when_the_group_can_be_edited()
    {
        var grid = Grid(new GroupsView());

        foreach (var (type, expectEdit) in new[] { ("dynamic", true), ("static", true), ("", false) })
        {
            var item = Item(type);
            var actions = Cell(grid, "", item);
            var window = new Window { Content = actions, Width = 200, Height = 80 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var visible = actions.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
                Assert.Equal(expectEdit, visible.Any(b => AutomationProperties.GetName(b) == "Edit Core switches"));
                Assert.Contains(visible, b => AutomationProperties.GetName(b) == "More actions for Core switches");
                Assert.All(visible, b => Assert.True(b.IsEffectivelyEnabled, $"{AutomationProperties.GetName(b)} is shown disabled."));
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public void Maintenance_is_in_the_more_menu_and_off_with_the_reason_when_the_group_is_empty()
    {
        var item = Item("static");
        var actions = Cell(Grid(new GroupsView()), "", item);
        MaintenanceMenu.Check(actions, item, "More actions for Core switches", DesktopNMS.Core.Api.ApiPermission.EditGroups,
            count => item.MemberCount = count, "This group has no devices to put into maintenance.",
            ["Schedule maintenance…", "Rediscover devices", "Copy pattern", "Delete group…"]);
    }
}
