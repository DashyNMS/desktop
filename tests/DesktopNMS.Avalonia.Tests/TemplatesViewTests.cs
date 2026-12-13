using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #683: Templates is a list beside a detail pane under
/// the shared page header, with no Title column, and the template editor
/// offers named variables and a preview.
/// </summary>
public sealed class TemplatesViewTests
{
    [AvaloniaFact]
    public void Templates_are_a_list_beside_a_detail_pane_under_the_shared_header()
    {
        var view = new TemplatesView();

        var title = view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("pageTitle"));
        Assert.Equal("Alert templates", title.Text);
        Assert.Contains("primary", view.FindControl<Button>("NewTemplateButton")!.Classes);
        Assert.Equal("New template", AutomationProperties.GetName(view.FindControl<Button>("NewTemplateButton")!));
        Assert.Equal("Export templates", AutomationProperties.GetName(view.FindControl<Button>("ExportButton")!));

        // A list, not a grid whose one tall row pushes the rest off screen.
        Assert.NotNull(view.FindControl<ListBox>("TemplatesList"));
        Assert.Empty(view.GetLogicalDescendants().OfType<DataGrid>());
        Assert.NotNull(view.FindControl<Grid>("DetailPane"));
    }

    [AvaloniaFact]
    public void Editor_offers_a_named_variable_list_and_a_preview()
    {
        var editor = new AlertTemplateEditorWindow();
        try
        {
            Assert.NotNull(editor.FindControl<TextBox>("TemplateBox"));
            Assert.NotNull(editor.FindControl<ItemsControl>("VariableList"));
            Assert.Contains("xl", editor.Classes);
            Assert.Contains(editor.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => AutomationProperties.GetName(t) == "Preview");
        }
        finally
        {
            editor.Close();
        }
    }
}
