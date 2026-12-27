using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopNMS.Views;

/// <summary>
/// Wrapped text held to a few lines until it's expanded (#693). It says whether
/// it has more to show, which only layout knows, so a Show more button appears
/// just on the text that needs one.
/// </summary>
public sealed class ClampedTextBlock : TextBlock
{
    public static readonly StyledProperty<int> ClampLinesProperty =
        AvaloniaProperty.Register<ClampedTextBlock, int>(nameof(ClampLines), 4);

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<ClampedTextBlock, bool>(nameof(IsExpanded));

    public static readonly DirectProperty<ClampedTextBlock, bool> CanExpandProperty =
        AvaloniaProperty.RegisterDirect<ClampedTextBlock, bool>(nameof(CanExpand), o => o.CanExpand);

    private bool _canExpand;

    public ClampedTextBlock()
    {
        TextWrapping = TextWrapping.Wrap;
        TextTrimming = TextTrimming.CharacterEllipsis;
        MaxLines = ClampLines;
    }

    /// <summary>Lines shown until it's expanded.</summary>
    public int ClampLines
    {
        get => GetValue(ClampLinesProperty);
        set => SetValue(ClampLinesProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    /// <summary>The text is longer than <see cref="ClampLines"/> at this width.</summary>
    public bool CanExpand
    {
        get => _canExpand;
        private set => SetAndRaise(CanExpandProperty, ref _canExpand, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty || change.Property == ClampLinesProperty)
        {
            MaxLines = IsExpanded ? 0 : ClampLines;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        var lines = TextLayout.TextLines;
        CanExpand = IsExpanded ? lines.Count > ClampLines : lines.Any(line => line.HasCollapsed);
        return size;
    }
}
