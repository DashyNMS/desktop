using Avalonia.Controls;
using Avalonia.Input;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>
/// A device graph full screen (#749). It shares the Graphs section's view
/// model, so the window, comparison and legend carry on where they were;
/// closing it in any way leaves full screen.
/// </summary>
public partial class GraphFullScreenWindow : Window
{
    public GraphFullScreenWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            if (DataContext is GraphsSectionViewModel { IsFullScreen: true } graphs)
            {
                graphs.IsFullScreen = false;
            }
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Esc, or F as on the graph - but not while typing a custom time.
        if (!e.Handled && (e.Key == Key.Escape || (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox)))
        {
            Close();
            e.Handled = true;
        }
    }
}
