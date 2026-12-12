using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace DesktopNMS.Views;

/// <summary>
/// Single-line text block that truncates in the middle ("access-sw-14…example.net")
/// when the available width is narrower than <see cref="FullText"/>, keeping both
/// the leading host name and trailing domain visible (#671). Screen readers still
/// receive the full text via <see cref="AutomationProperties.NameProperty"/>.
/// </summary>
public sealed class MiddleEllipsisTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> FullTextProperty =
        AvaloniaProperty.Register<MiddleEllipsisTextBlock, string?>(nameof(FullText));

    private double _lastMeasuredWidth = double.NaN;
    private string? _lastFullText;

    static MiddleEllipsisTextBlock()
    {
        FullTextProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((control, _) => control.OnFullTextChanged());
        FontFamilyProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((control, _) => control.InvalidateTrimCache());
        FontSizeProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((control, _) => control.InvalidateTrimCache());
        FontWeightProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((control, _) => control.InvalidateTrimCache());
        FontStyleProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((control, _) => control.InvalidateTrimCache());
    }

    public MiddleEllipsisTextBlock()
    {
        TextWrapping = TextWrapping.NoWrap;
        TextTrimming = TextTrimming.None;
    }

    /// <summary>The full, untruncated text (such as a device FQDN).</summary>
    public string? FullText
    {
        get => GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    /// <summary>
    /// Formats <paramref name="value"/> to at most <paramref name="maxLength"/>
    /// characters by replacing its middle with a single horizontal ellipsis.
    /// </summary>
    public static string FormatMiddleEllipsis(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || maxLength <= 0)
        {
            return string.Empty;
        }

        if (value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength <= 2)
        {
            return value[..1] + "…";
        }

        var available = maxLength - 1;
        var headLength = (int)Math.Ceiling(available * 0.55);
        var tailLength = available - headLength;
        if (tailLength < 1)
        {
            tailLength = 1;
            headLength = available - 1;
        }

        return string.Concat(value.AsSpan(0, headLength), "…", value.AsSpan(value.Length - tailLength));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateTrimmedText(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    private void OnFullTextChanged()
    {
        var full = FullText ?? string.Empty;
        AutomationProperties.SetName(this, full);
        InvalidateTrimCache();
        Text = full;
        InvalidateMeasure();
    }

    private void InvalidateTrimCache()
    {
        _lastMeasuredWidth = double.NaN;
        _lastFullText = null;
    }

    private void UpdateTrimmedText(double availableWidth)
    {
        var full = FullText ?? string.Empty;
        if (string.IsNullOrEmpty(full) || double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
        {
            if (!string.Equals(Text, full, StringComparison.Ordinal))
            {
                Text = full;
            }

            return;
        }

        if (string.Equals(_lastFullText, full, StringComparison.Ordinal)
            && !double.IsNaN(_lastMeasuredWidth)
            && Math.Abs(_lastMeasuredWidth - availableWidth) < 0.5)
        {
            return;
        }

        _lastFullText = full;
        _lastMeasuredWidth = availableWidth;

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        if (MeasureWidth(full, typeface) <= availableWidth)
        {
            if (!string.Equals(Text, full, StringComparison.Ordinal))
            {
                Text = full;
            }

            return;
        }

        var low = 2;
        var high = full.Length - 1;
        var best = FormatMiddleEllipsis(full, 2);

        while (low <= high)
        {
            var mid = (low + high) / 2;
            var candidate = FormatMiddleEllipsis(full, mid);
            if (MeasureWidth(candidate, typeface) <= availableWidth)
            {
                best = candidate;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (!string.Equals(Text, best, StringComparison.Ordinal))
        {
            Text = best;
        }
    }

    private double MeasureWidth(string sample, Typeface typeface)
    {
        var formatted = new FormattedText(
            sample,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            FontSize,
            Brushes.Transparent);
        return formatted.WidthIncludingTrailingWhitespace;
    }
}
