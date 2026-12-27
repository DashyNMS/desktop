using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DesktopNMS.Core.Help;

namespace DesktopNMS.Views.Help;

/// <summary>
/// A help page's screenshot on its own (#691), as large as the screen allows:
/// within the page it's shrunk to the text's width, too small to read. Escape
/// closes it.
/// </summary>
public sealed class HelpPictureWindow : Window
{
    /// <summary>Room for the window's frame and title bar, and a little of what's behind it.</summary>
    private const double ScreenMargin = 64;

    private const double Inset = 12;

    private readonly Bitmap _picture;

    /// <summary>For the designer and XAML tooling; it shows nothing.</summary>
    public HelpPictureWindow()
        : this(new RenderTargetBitmap(new PixelSize(1, 1)), string.Empty)
    {
    }

    private HelpPictureWindow(Bitmap picture, string description)
    {
        _picture = picture;
        Classes.AddRange(["dialog", "resizable"]);
        Title = description;
        MinWidth = 320;
        MinHeight = 200;
        Width = picture.Size.Width + (2 * Inset);
        Height = picture.Size.Height + (2 * Inset);
        var image = new Image { Source = picture, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        AutomationProperties.SetName(image, description);
        Content = new Border { Padding = new Thickness(Inset), Child = image };
        Closed += (_, _) => _picture.Dispose();
    }

    /// <summary>
    /// Reads the picture afresh, as the page lets go of its own when another
    /// page opens. Null when this platform can't draw it.
    /// </summary>
    public static HelpPictureWindow? For(HelpImage image, string description)
    {
        try
        {
            using var content = new MemoryStream(image.Content);
            return new HelpPictureWindow(new Bitmap(content), description);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Keeps it on the screen it opens on, in the picture's own proportions.</summary>
    public void FitTo(Size workingArea)
    {
        var width = workingArea.Width - ScreenMargin - (2 * Inset);
        var height = workingArea.Height - ScreenMargin - (2 * Inset);
        var scale = Math.Min(1, Math.Min(width / _picture.Size.Width, height / _picture.Size.Height));
        if (scale > 0)
        {
            Width = (_picture.Size.Width * scale) + (2 * Inset);
            Height = (_picture.Size.Height * scale) + (2 * Inset);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
