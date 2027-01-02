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
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #686: Locations has the shared page header and its
/// two filter chips, no column narrow enough to clip its header, and a
/// Coordinates column in place of Fixed.
/// </summary>
public sealed class LocationsViewTests
{
    [AvaloniaFact]
    public void The_page_has_the_shared_header_and_filter_chips()
    {
        var view = new LocationsView();

        Assert.Equal("Locations", view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("pageTitle")).Text);
        var add = view.FindControl<Button>("NewLocationButton")!;
        Assert.Contains("primary", add.Classes);
        Assert.Equal("New location", AutomationProperties.GetName(add));
        Assert.Equal(2, view.GetLogicalDescendants().OfType<ToggleButton>().Count(t => t.Classes.Contains("statusFilter")));
    }

    [AvaloniaFact]
    public void Headers_never_clip_and_coordinates_replace_fixed()
    {
        var grid = new LocationsView().FindControl<DataGrid>("LocationsGrid")!;
        var headers = grid.Columns.Select(c => c.Header as string).ToList();

        Assert.Equal(["Name", "Latitude", "Longitude", "Coordinates", "Devices", ""], headers);

        // Each header's text plus the 32 px sort-arrow slot and padding: "Longitude" clipped at 115 px before.
        Assert.True(grid.Columns.Single(c => (string?)c.Header == "Longitude").MinWidth >= 130);
        Assert.True(grid.Columns.Single(c => (string?)c.Header == "Devices").MinWidth >= 100);
        Assert.True(grid.Columns.Single(c => (string?)c.Header == "Coordinates").MinWidth >= 200);
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void A_shared_pin_shows_both_tags_inside_the_column(string theme)
    {
        var grid = new LocationsView().FindControl<DataGrid>("LocationsGrid")!;
        var column = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "Coordinates");
        var item = new LocationListItemViewModel(
            new DesktopNMS.Core.Models.Location { Id = 1, Name = "Annex", Latitude = 51.5079, Longitude = -0.0877, FixedCoordinates = false }, _ => { }, _ => { }, _ => { }, _ => { })
        {
            SharedWith = ["DC1, London"],
        };
        var cell = column.CellTemplate!.Build(item)!;
        cell.DataContext = item;

        var window = new Window { Width = column.MinWidth, Height = 60, Content = cell, RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var tags = cell.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Equal(["Not locked", "Shared"], tags);
            Assert.True(cell.DesiredSize.Width <= column.MinWidth, $"Tags need {cell.DesiredSize.Width} px; the column can be {column.MinWidth} px.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Maintenance_and_delete_are_in_the_more_menu()
    {
        var grid = new LocationsView().FindControl<DataGrid>("LocationsGrid")!;
        var item = new LocationListItemViewModel(new DesktopNMS.Core.Models.Location { Id = 1, Name = "Annex" }, _ => { }, _ => { }, _ => { }, _ => { });
        var actions = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "").CellTemplate!.Build(item)!;
        actions.DataContext = item;
        MaintenanceMenu.Check(actions, item, "More actions for Annex", DesktopNMS.Core.Api.ApiPermission.EditLocations,
            count => item.MemberCount = count, "This location has no devices to put into maintenance.",
            ["Schedule maintenance…", "Delete location…"]);
    }
}
