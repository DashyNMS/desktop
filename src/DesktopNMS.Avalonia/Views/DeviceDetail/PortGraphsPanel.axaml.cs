using Avalonia.Controls;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>The picked port's graphs, under the Ports table - see PortGraphsPanelViewModel.</summary>
public partial class PortGraphsPanel : UserControl
{
    private const double MinHeaderWidth = 384;

    /// <summary>The time range on one line, with the buttons beside the port's name.</summary>
    private const double TimeRangeWidth = 1000;

    public PortGraphsPanel()
    {
        InitializeComponent();

        // The port's name and description get what the time range leaves on a wide window,
        // and no less than they need on a narrow one, where the time range wraps instead.
        SizeChanged += (_, e) => HeaderText.MaxWidth = Math.Max(MinHeaderWidth, e.NewSize.Width - TimeRangeWidth);
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        (DataContext as PortGraphsPanelViewModel)?.SetCanvas(e.NewSize.Width, e.NewSize.Height);
}
