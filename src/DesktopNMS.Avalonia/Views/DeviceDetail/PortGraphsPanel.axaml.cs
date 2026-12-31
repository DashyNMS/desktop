using Avalonia.Controls;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>The picked port's graphs, under the Ports table - see PortGraphsPanelViewModel.</summary>
public partial class PortGraphsPanel : UserControl
{
    public PortGraphsPanel()
    {
        InitializeComponent();
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        (DataContext as PortGraphsPanelViewModel)?.SetCanvas(e.NewSize.Width, e.NewSize.Height);
}
