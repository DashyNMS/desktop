using System.ComponentModel;
using Avalonia.Controls;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>Device Details' Graphs - and, full screen, the window its graph moves to (#749).</summary>
public partial class GraphsSection : UserControl
{
    private GraphsSectionViewModel? _graphs;
    private GraphFullScreenWindow? _fullScreen;

    public GraphsSection()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => _fullScreen?.Close();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_graphs is not null)
        {
            _graphs.PropertyChanged -= OnGraphsChanged;
        }

        // Another device in this window: the last one's full screen goes with it.
        _fullScreen?.Close();
        _graphs = (DataContext as DeviceDetailViewModel)?.Graphs;
        if (_graphs is not null)
        {
            _graphs.PropertyChanged += OnGraphsChanged;
        }
    }

    private void OnGraphsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GraphsSectionViewModel.IsFullScreen) || _graphs is not { } graphs)
        {
            return;
        }

        if (graphs.IsFullScreen && _fullScreen is null && TopLevel.GetTopLevel(this) is Window owner)
        {
            _fullScreen = new GraphFullScreenWindow { DataContext = graphs };
            _fullScreen.Closed += (_, _) => _fullScreen = null;
            _fullScreen.Show(owner);
        }
        else if (!graphs.IsFullScreen)
        {
            _fullScreen?.Close();
        }
    }
}
