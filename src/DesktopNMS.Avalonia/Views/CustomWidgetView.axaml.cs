using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace DesktopNMS.Views;

public partial class CustomWidgetView : UserControl
{
    public CustomWidgetView() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (args.Handled || args.Source is not Button button || !button.Classes.Contains("reading") ||
            button.FindAncestorOfType<ItemsControl>() is not { } items) return;
        var cells = items.GetVisualDescendants().OfType<Button>().Where(cell => cell.Focusable).ToArray();
        var index = Array.IndexOf(cells, button);
        var next = args.Key switch
        {
            Key.Home => 0,
            Key.End => cells.Length - 1,
            Key.Left or Key.Up => index - 1,
            Key.Right or Key.Down => index + 1,
            _ => -1,
        };
        if (next >= 0 && next < cells.Length) args.Handled = cells[next].Focus(NavigationMethod.Directional);
    }
}

public sealed class HoneycombPanel : Panel
{
    public HoneycombPanel() => UseLayoutRounding = false;

    private const double CellWidth = 122;
    private const double CellHeight = 110;

    private readonly record struct RowPair(int Capacity)
    {
        public int First => (Capacity + 1) / 2;
        public double Width => (Capacity + 1) / 2d;
        public double Pitch => Capacity == 1 ? 1 : 0.76;

        public double Height(int count)
        {
            if (Capacity == 1) return count;
            var remainder = count % Capacity;
            var rows = count / Capacity * 2 + (remainder == 0 ? 0 : remainder <= First ? 1 : 2);
            return 1 + (rows - 1) * Pitch;
        }
    }

    private Size Layout(Size bounds, bool arrange)
    {
        if (Children.Count == 0) return default;
        var pair = new RowPair(1);
        var scale = -1d;
        var height = 0d;
        for (var capacity = 1; capacity < Children.Count * 2; capacity++)
        {
            var candidate = new RowPair(capacity);
            var naturalHeight = CellHeight * candidate.Height(Children.Count);
            var fit = Math.Min(bounds.Width / (candidate.Width * CellWidth), bounds.Height / naturalHeight);
            if (fit <= scale) continue;
            scale = double.IsFinite(fit) ? fit : 1;
            pair = candidate;
            height = naturalHeight * scale;
        }
        var cell = new Size(CellWidth * scale, CellHeight * scale);
        var width = pair.Width * cell.Width;
        if (!arrange)
        {
            foreach (var child in Children) child.Measure(cell);
            return new Size(width, height);
        }
        var left = (bounds.Width - width) / 2;
        var top = (bounds.Height - height) / 2;
        var index = 0;
        for (var row = 0; index < Children.Count; row++)
        {
            var inset = pair.Capacity > 1 && row % 2 == 1;
            var slots = inset ? pair.Capacity - pair.First : pair.First;
            for (var column = 0; column < slots && index < Children.Count; column++)
                Children[index++].Arrange(new Rect(left + (column + (inset ? 0.5 : 0)) * cell.Width, top, cell.Width, cell.Height));
            top += cell.Height * pair.Pitch;
        }
        return bounds;
    }

    protected override Size MeasureOverride(Size availableSize) => Layout(availableSize, false);
    protected override Size ArrangeOverride(Size finalSize) => Layout(finalSize, true);
}
