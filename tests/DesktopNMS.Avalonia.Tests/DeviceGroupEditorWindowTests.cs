using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>#116: one dialog for both types of group, showing devices for a static one and conditions for a dynamic one.</summary>
public sealed class DeviceGroupEditorWindowTests
{
    private const string Rules = """{"condition":"OR","rules":[{"id":"devices.os","field":"devices.os","type":"string","input":"text","operator":"equal","value":"ios"},{"condition":"AND","rules":[{"id":"devices.hostname","field":"devices.hostname","type":"string","input":"text","operator":"contains","value":"core"}]}],"valid":true}""";

    private static (DeviceGroupEditorWindow Window, DeviceGroupEditorViewModel Editor) Show(DeviceGroup? group = null)
    {
        var editor = new DeviceGroupEditorViewModel(DispatchProxy.Create<ILibreNmsClient, NoAnswers>(), NullLogger<DeviceGroupEditorViewModel>.Instance);
        if (group is not null)
        {
            editor.Initialize(group);
        }

        var window = new DeviceGroupEditorWindow(editor);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, editor);
    }

    private static int Values(Window window) => window.GetVisualDescendants().OfType<TextBox>()
        .Count(t => t.IsEffectivelyVisible && AutomationProperties.GetName(t) == "Value");

    [AvaloniaFact]
    public void Choosing_dynamic_swaps_the_devices_for_conditions()
    {
        var (window, editor) = Show();

        Assert.True(window.FindControl<Grid>("DevicesPanel")!.IsEffectivelyVisible);
        Assert.False(window.FindControl<Grid>("ConditionsPanel")!.IsEffectivelyVisible);

        window.FindControl<RadioButton>("DynamicRadio")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(editor.IsDynamic);
        Assert.False(window.FindControl<Grid>("DevicesPanel")!.IsEffectivelyVisible);
        Assert.Equal(1, Values(window));

        window.FindControl<RadioButton>("StaticRadio")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.IsStatic);
        window.Close();
    }

    [AvaloniaFact]
    public void An_existing_dynamic_group_shows_its_conditions_and_no_choice_of_type()
    {
        var (window, _) = Show(new DeviceGroup { Id = 4, Name = "Core", Type = "dynamic", Rules = Rules });

        Assert.Equal(2, Values(window));
        Assert.False(window.FindControl<RadioButton>("StaticRadio")!.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Conditions_it_cannot_read_are_shown_as_text()
    {
        var (window, _) = Show(new DeviceGroup { Id = 4, Name = "Core", Type = "dynamic", Rules = "not json" });

        Assert.Equal(0, Values(window));
        Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.IsEffectivelyVisible && t.Text == "not json");
        window.Close();
    }

    [AvaloniaFact]
    public void Dragging_a_condition_by_its_grip_moves_it()
    {
        var (window, editor) = Show(new DeviceGroup { Id = 4, Name = "Core", Type = "dynamic", Rules = Rules });
        var nested = editor.Root.Children.OfType<RuleConditionGroupViewModel>().Single();
        Control Visual(object item) => window.GetVisualDescendants().OfType<Control>().First(c => c.Classes.Contains("dropTarget") && ReferenceEquals(c.DataContext, item));
        Point Centre(Visual visual) => visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), window)!.Value;

        var grip = Visual(editor.Root.Children[0]).GetVisualDescendants().OfType<Control>().First(c => c.Classes.Contains("grip"));
        var onto = Centre(Visual(nested.Children[0]));
        window.MouseDown(Centre(grip), MouseButton.Left);
        window.MouseMove(onto);
        window.MouseUp(onto, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(nested, Assert.Single(editor.Root.Children));
        Assert.Equal(["core", "ios"], nested.Rows().Select(r => r.Value).Order());
        
        // Closing would ask about the unsaved change, and wait for an answer.
        window.Hide();
    }

    /// <summary>A client that answers nothing, so the dialog shows what it was opened with.</summary>
    public class NoAnswers : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
    }
}
