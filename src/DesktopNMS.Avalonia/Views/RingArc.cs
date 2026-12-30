using Avalonia;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views;

/// <summary>A gauge's ring, which sweeps to its new share when LibreNMS changes it (#835).</summary>
public sealed class RingArc : Shape
{
    public static readonly StyledProperty<double> FractionProperty = AvaloniaProperty.Register<RingArc, double>(nameof(Fraction));

    private readonly FrameLoop _loop;
    private TimeSpan _elapsed;
    private double _from;

    public RingArc() => _loop = new FrameLoop(this, OnStep, () => Show(Fraction));

    /// <summary>From 0 to 1, clockwise from twelve o'clock.</summary>
    public double Fraction
    {
        get => GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    /// <summary>How much is drawn right now.</summary>
    internal double ShownFraction { get; private set; }

    protected override Geometry? CreateDefiningGeometry() => Converters.Arc(ShownFraction);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != FractionProperty)
        {
            return;
        }

        if (Motion.GetIsLive(this) && Motion.CanMove(this) && Motion.IsOnScreen(this))
        {
            (_from, _elapsed) = (ShownFraction, TimeSpan.Zero);
            _loop.Start();
        }
        else
        {
            _loop.Stop();
            Show(Fraction);
        }
    }

    private bool OnStep(TimeSpan step, TimeSpan now)
    {
        _elapsed += step;
        Show(_from + ((Fraction - _from) * Motion.Progress(_elapsed, Motion.Change)));
        return _elapsed < Motion.Change;
    }

    private void Show(double fraction)
    {
        ShownFraction = fraction;
        InvalidateGeometry();
    }
}
