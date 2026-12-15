using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>One graph to explore, with its legend - Device Details' Graphs and its full screen (#749).</summary>
public partial class GraphExplorer : UserControl
{
    public GraphExplorer()
    {
        InitializeComponent();

        // Tunnelling, so a shift-click on a legend entry is seen before it toggles.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
    }

    /// <summary>Shift-clicking a legend entry shows only that series, as the severity pills do.</summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Shift
            && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { DataContext: GraphLegendItemViewModel item } button
            && button.Classes.Contains("legendItem"))
        {
            item.OnlyCommand.Execute(null);
            e.Handled = true;
        }
    }
}
