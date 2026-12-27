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
        FitToScreen(window, owner);

        if (owner is { IsVisible: true })
        {
            _ = window.ShowDialog(owner);
        }
        else
        {
            // With nothing to sit over - sign-in before the main window shows -
            // a dialog is the app's only window, so it needs a taskbar entry
            // and a way to minimise (#670).
            ShowStandalone(window);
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
    /// Shows <paramref name="window"/> over <paramref name="owner"/> without waiting
    /// for it (#691), for one with nothing to answer. A wait here would also hold up
    /// a dialog underneath that's closed first, as its own wait couldn't end.
    /// </summary>
    public static void Open(Window window, Window owner)
    {
        var scrim = AttachScrim(owner);
        _open++;
        window.Closed += (_, _) =>
        {
            _open--;
            scrim?.Dispose();
        };

        // The dialog style's own only applies once it's shown, and until then
        // it would be measured against whichever screen (0, 0) is on.
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FitToScreen(window, owner);
        _ = window.ShowDialog(owner);
    }

    /// <summary>
    /// Keeps a tall dialog - the rule editor, Bulk add - inside the screen it opens
    /// on (#670), so its footer and Save button are never below the bottom edge
    /// of a 1280 x 800 display. Its content scrolls instead.
    /// </summary>
    private static void FitToScreen(Window window, Window? owner)
    {
        // A dialog reopening where it was left (WindowPlacementMemory) opens on
        // that screen, not necessarily the owner's.
        var anchor = owner ?? window;
        var opensOn = window.WindowStartupLocation == WindowStartupLocation.Manual
            ? window.Screens.ScreenFromPoint(window.Position)
            : anchor.Screens.ScreenFromWindow(anchor);
        if ((opensOn ?? anchor.Screens.Primary) is not { } screen)
        {
            return;
        }

        // The working area includes the title bar and frame; MaxHeight doesn't.
        const double margin = 64;
        var available = (screen.WorkingArea.Height / screen.Scaling) - margin;
        if (available > window.MinHeight && available < window.MaxHeight)
        {
            window.MaxHeight = available;
        }
    }

    /// <summary>Lets a dialog shown with no owner behave as a top-level window: on the taskbar and minimisable.</summary>
    internal static void ShowStandalone(Window window)
    {
        window.ShowInTaskbar = true;
        window.CanMinimize = true;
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
        };

        // Sized to the owner's client area rather than the layer's bounds: over a
        // dialog that sizes to its content, the layer can still report its first,
        // smaller measure when a prompt opens on it (#670), leaving the scrim in a corner.
        void Fit()
        {
            scrim.Width = Math.Max(owner.ClientSize.Width, layer.Bounds.Width);
            scrim.Height = Math.Max(owner.ClientSize.Height, layer.Bounds.Height);
        }

        void OnSizeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty || e.Property == TopLevel.ClientSizeProperty)
            {
                Fit();
            }
        }

        Fit();
        layer.PropertyChanged += OnSizeChanged;
        owner.PropertyChanged += OnSizeChanged;
        layer.Children.Add(scrim);

        return new ScrimHandle(layer, owner, scrim, OnSizeChanged);
    }

    private sealed class ScrimHandle(
        OverlayLayer layer,
        Window owner,
        Border scrim,
        EventHandler<AvaloniaPropertyChangedEventArgs> onSizeChanged) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            layer.PropertyChanged -= onSizeChanged;
            owner.PropertyChanged -= onSizeChanged;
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
