using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views;

/// <summary>
/// A count that ticks through the values between when LibreNMS changes it
/// (#835). Only the drawing ticks: <see cref="TextBlock.Text"/> is the new
/// value from the start, so the layout is settled at once and a screen reader
/// only ever hears the real number.
/// </summary>
public sealed partial class CountText : TextBlock
{
    private readonly FrameLoop _loop;
    private TimeSpan _elapsed;
    private double _from;
    private double _to;
    private bool _isGrouped;
    private string? _shown;

    public CountText()
    {
        _loop = new FrameLoop(this, OnStep, () => Show(null));

        // The space is the new number's, and one on the way there may be wider. Centred, there's room either side.
        ClipToBounds = false;
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>What is drawn right now.</summary>
    internal string? ShownText => _shown ?? Text;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty)
        {
            return;
        }

        // Interrupted part-way, it carries on from the number on show.
        var (old, text) = (_shown ?? change.GetOldValue<string?>(), change.GetNewValue<string?>());
        var (from, to) = (Number(old), Number(text));
        _loop.Stop();
        if (from is not { } start || to is not { } end || start == end || Words(old!) != Words(text!)
            || !Motion.GetIsLive(this) || !Motion.CanMove(this) || !Motion.IsOnScreen(this))
        {
            return;
        }

        (_from, _to, _elapsed) = (start, end, TimeSpan.Zero);
        _isGrouped = !Digits().Match(old!).Value.All(char.IsDigit) || !Digits().Match(text!).Value.All(char.IsDigit);
        if (Fits(Format(start)))
        {
            Show(Format(start));
            _loop.Start();
        }
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (_shown is null)
        {
            base.RenderTextLayout(context, origin);
            return;
        }

        using var layout = new TextLayout(_shown, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
        var x = HorizontalAlignment == HorizontalAlignment.Center ? (TextLayout.Width - layout.Width) / 2 : 0;
        layout.Draw(context, origin + new Vector(x, 0));
    }

    private bool OnStep(TimeSpan step, TimeSpan now)
    {
        _elapsed += step;
        var text = Format(Math.Round(_from + ((_to - _from) * Motion.Progress(_elapsed, Motion.Change))));
        if (_elapsed >= Motion.Change || !Fits(text))
        {
            return false;
        }

        Show(text);
        return true;
    }

    /// <summary>
    /// Beside other text, a wider number would run into it, so the count goes
    /// straight to the new one and stays there: digits aren't all one width.
    /// Centred, there's room either side.
    /// </summary>
    private bool Fits(string text) => HorizontalAlignment == HorizontalAlignment.Center || WidthOf(text) <= WidthOf(Text) + 1;

    private double WidthOf(string? text)
    {
        using var layout = new TextLayout(text, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
        return layout.Width;
    }

    private void Show(string? text)
    {
        if (_shown != text)
        {
            _shown = text;
            InvalidateVisual();
        }
    }

    /// <summary>The number in the new text's own words and grouping: "3 critical", "1,204".</summary>
    private string Format(double value)
    {
        var text = Text ?? string.Empty;
        var match = Digits().Match(text);
        var number = value.ToString(_isGrouped ? "N0" : "0", CultureInfo.CurrentCulture);
        return string.Concat(text.AsSpan(0, match.Index), number, text.AsSpan(match.Index + match.Length));
    }

    /// <summary>What's around the number. When that changes too, as from "3 devices" to "1 device", the numbers between would read wrongly.</summary>
    private static string Words(string text) => Digits().Replace(text, string.Empty, 1);

    private static double? Number(string? text)
    {
        var match = Digits().Match(text ?? string.Empty);
        return match.Success && double.TryParse(string.Concat(match.Value.Where(char.IsDigit)), CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    [GeneratedRegex(@"\d+(\D\d{3})*(?!\d)")]
    private static partial Regex Digits();
}
