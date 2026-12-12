using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Shows an Avalonia window modally and waits for it (#250). The shared
/// <see cref="Services.IWindowService"/> asks synchronously - "bool Confirm(...)",
/// as WPF's ShowDialog answers - so this runs a nested dispatcher loop until
/// the window closes, as WPF's own modal loop does, rather than making every
/// view model async.
/// </summary>
public static class Modal
{
    private static readonly IBrush FallbackScrim = new SolidColorBrush(Color.Parse("#9905070A"));

    private static int _open;

    /// <summary>Whether any is showing, so the windows under it can't be used.</summary>
    public static bool IsOpen => _open > 0;

    /// <summary>Shows <paramref name="window"/> over <paramref name="owner"/> (or on its own) and returns once it's closed.</summary>
    public static void Show(Window window, Window? owner)
    {
        using var closed = new CancellationTokenSource();
        window.Closed += (_, _) => closed.Cancel();

        using var scrim = owner is { IsVisible: true } ? AttachScrim(owner) : null;

        if (owner is { IsVisible: true })
        {
            _ = window.ShowDialog(owner);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
        }

        _open++;
        try
        {
            Dispatcher.UIThread.MainLoop(closed.Token);
        }
        finally
        {
            _open--;
        }
    }

    /// <summary>
    /// Adds a translucent scrim to <paramref name="owner"/>'s overlay layer while a
    /// modal dialog is open (#668) so the dimmed parent reinforces modality visually
    /// and blocks stray pointer hits.
    /// </summary>
    internal static IDisposable? AttachScrim(Window owner)
    {
        var layer = OverlayLayer.GetOverlayLayer(owner);
        if (layer is null)
        {
            return null;
        }

        var brush = Application.Current?.TryGetResource("DialogScrimBrush", owner.ActualThemeVariant, out var found) == true
            && found is IBrush resourceBrush
                ? resourceBrush
                : FallbackScrim;

        var scrim = new Border
        {
            Name = "ModalScrim",
            Background = brush,
            IsHitTestVisible = true,
            Width = layer.Bounds.Width,
            Height = layer.Bounds.Height,
        };

        void OnLayerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty)
            {
                scrim.Width = layer.Bounds.Width;
                scrim.Height = layer.Bounds.Height;
            }
        }

        layer.PropertyChanged += OnLayerPropertyChanged;
        layer.Children.Add(scrim);

        return new ScrimHandle(layer, scrim, OnLayerPropertyChanged);
    }

    private sealed class ScrimHandle(
        OverlayLayer layer,
        Border scrim,
        EventHandler<AvaloniaPropertyChangedEventArgs> onLayerPropertyChanged) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            layer.PropertyChanged -= onLayerPropertyChanged;
            layer.Children.Remove(scrim);
        }
    }

    /// <summary>Waits for <paramref name="task"/> - a file picker, say - while the UI keeps running.</summary>
    public static T Wait<T>(Task<T> task)
    {
        using var done = new CancellationTokenSource();
        task.ContinueWith(_ => done.Cancel(), TaskScheduler.Default);
        if (!task.IsCompleted)
        {
            Dispatcher.UIThread.MainLoop(done.Token);
        }

        return task.GetAwaiter().GetResult();
    }
}
