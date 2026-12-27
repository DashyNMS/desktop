using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DesktopNMS.ViewModels;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// The pictures behind <see cref="CustomMapIcons"/> (#785): Fluent symbols
/// shipped with the app, and a few network ones drawn here to match, as the
/// set has none. None depends on a font the computer might not have.
/// </summary>
public static class CustomMapSymbols
{
    /// <summary>The square the drawn ones are laid out in - Fluent's own 20-unit grid.</summary>
    private const double Grid = 20;

    private static readonly Dictionary<string, Symbol> Fluent = new()
    {
        ["router"] = Symbol.Router,
        ["server"] = Symbol.Server,
        ["storage"] = Symbol.Storage,
        ["database"] = Symbol.Database,
        ["cloud"] = Symbol.Cloud,
        ["globe"] = Symbol.Globe,
        ["wifi"] = Symbol.WiFi1,
        ["plug"] = Symbol.PlugConnected,
        ["battery"] = Symbol.Battery10,
        ["computer"] = Symbol.DesktopTower,
        ["laptop"] = Symbol.Laptop,
        ["monitor"] = Symbol.Desktop,
        ["phone"] = Symbol.Phone,
        ["printer"] = Symbol.Print,
        ["camera"] = Symbol.CameraDome,
        ["lock"] = Symbol.LockClosed,
        ["shield"] = Symbol.Shield,
        ["building"] = Symbol.Building,
    };

    private static readonly Dictionary<string, string> Drawn = new()
    {
        // A slim box with four ports.
        ["switch"] = "M3.5,6 H16.5 A1.5,1.5 0 0 1 18,7.5 V12.5 A1.5,1.5 0 0 1 16.5,14 H3.5 A1.5,1.5 0 0 1 2,12.5 V7.5 A1.5,1.5 0 0 1 3.5,6 Z M4.5,9 H6.5 V11 H4.5 Z M7.5,9 H9.5 V11 H7.5 Z M10.5,9 H12.5 V11 H10.5 Z M13.5,9 H15.5 V11 H13.5 Z",

        // A brick wall.
        ["firewall"] = "M3.5,4 H16.5 A1,1 0 0 1 17.5,5 V15 A1,1 0 0 1 16.5,16 H3.5 A1,1 0 0 1 2.5,15 V5 A1,1 0 0 1 3.5,4 Z M2.5,8 H17.5 M2.5,12 H17.5 M10,4 V8 M6.5,8 V12 M13.5,8 V12 M10,12 V16",

        // A braced mast with waves either side.
        ["tower"] = "M10,7.5 L6,18 M10,7.5 L14,18 M7.7,13.5 H12.3 M6.8,16 L12.3,13.5 M10,5.2 A1.1,1.1 0 1 1 10,7.4 A1.1,1.1 0 1 1 10,5.2 Z M7,3.4 A4.2,4.2 0 0 0 7,9.2 M13,3.4 A4.2,4.2 0 0 1 13,9.2 M4.8,1.8 A7,7 0 0 0 4.8,10.8 M15.2,1.8 A7,7 0 0 1 15.2,10.8",

        // A dish on its stand, facing up and right.
        ["dish"] = "M4,4 A9,9 0 0 0 15.5,15.5 Z M9.8,9.8 L13.5,6.2 M13.9,4.6 A1.2,1.2 0 1 1 13.9,7 A1.2,1.2 0 1 1 13.9,4.6 Z M7,14.5 L5,18 M4,18 H11 M9.5,16.2 L10.5,18",
    };

    /// <summary>Every name this can draw, for checking it against the choices offered.</summary>
    public static IEnumerable<string> Names => Fluent.Keys.Concat(Drawn.Keys);

    /// <summary>A symbol in one colour, sharp at any size.</summary>
    public static IImage Create(string? stored, IBrush brush)
    {
        var name = CustomMapIcons.Resolve(stored);
        if (Fluent.TryGetValue(name, out var symbol))
        {
            return new SymbolImage { Symbol = symbol, Foreground = brush, FontSize = Grid };
        }

        var group = new DrawingGroup();

        // Holds the drawing to the whole grid, so it isn't stretched to the shape's own edges.
        group.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(0, 0, Grid, Grid)) });
        group.Children.Add(new GeometryDrawing
        {
            Geometry = StreamGeometry.Parse(Drawn[name]),
            Pen = new Pen(brush, 1.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
        });
        return new DrawingImage(group);
    }

    /// <summary>
    /// Draws a symbol to fill <paramref name="box"/>. Moved into place first:
    /// Avalonia scales a vector image's position along with its size, so one
    /// drawn straight into a box away from the corner lands outside it.
    /// </summary>
    public static void Draw(DrawingContext context, IImage symbol, Rect box)
    {
        var size = symbol.Size;
        using (context.PushTransform(Matrix.CreateScale(box.Width / size.Width, box.Height / size.Height) * Matrix.CreateTranslation(box.X, box.Y)))
        {
            context.DrawImage(symbol, new Rect(size));
        }
    }
}

/// <summary>One map symbol in the text colour around it - beside its name in the editor's Icon list.</summary>
public sealed class CustomMapSymbolView : Control
{
    public static readonly StyledProperty<string?> SymbolProperty =
        AvaloniaProperty.Register<CustomMapSymbolView, string?>(nameof(Symbol));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner<CustomMapSymbolView>();

    static CustomMapSymbolView() => AffectsRender<CustomMapSymbolView>(SymbolProperty, ForegroundProperty);

    public string? Symbol { get => GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext context) =>
        CustomMapSymbols.Draw(context, CustomMapSymbols.Create(Symbol, Foreground ?? Brushes.Gray), new Rect(Bounds.Size));
}
