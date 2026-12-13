using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Data.Converters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class DashboardBuilderView : UserControl
{
    public static readonly FuncValueConverter<string?, string> Label = new(CustomWidgetDefinition.Label);

    public DashboardBuilderView()
    {
        InitializeComponent();
        Editor.AddHandler(TextBox.TextChangedEvent, OnEdited);
        Editor.AddHandler(SelectingItemsControl.SelectionChangedEvent, OnEdited);
        Editor.AddHandler(ToggleButton.IsCheckedChangedEvent, OnEdited);
        Editor.AddHandler(NumericUpDown.ValueChangedEvent, OnEdited);
    }

    private void OnEdited(object? sender, RoutedEventArgs args)
    {
        if (DataContext is DashboardBuilderViewModel builder) Dispatcher.UIThread.Post(builder.CheckPreview);
    }

    private void SelectChange(object? sender, RoutedEventArgs args)
    {
        if (sender is CheckBox { DataContext: WidgetDraft draft } && DataContext is DashboardBuilderViewModel builder)
            builder.Selected = draft;
    }

    public void FocusEditor()
    {
        if (DataContext is DashboardBuilderViewModel { CanAsk: true }) RequestBox.Focus();
        else
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        }
    }
}

public sealed class GenerationField : Control
{
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;
    private readonly StreamGeometry[] _paths = new StreamGeometry[13];
    private readonly (IBrush Fill, Pen Stroke)[] _palette = new (IBrush, Pen)[24];
    private double _radius;
    private double? _fadeStart;

    public GenerationField()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible) { StopMotion(); return; }
            if (_fadeStart is double start)
            {
                Opacity = Math.Pow(Math.Max(0, 1 - (_clock.Elapsed.TotalSeconds - start) / 1.1), 3);
                if (Opacity == 0) SetGenerating(false, false);
            }
            else InvalidateVisual();
        };
        DetachedFromVisualTree += (_, _) => StopMotion();
        AttachedToVisualTree += (_, _) => UpdatePalette();
        ActualThemeVariantChanged += (_, _) => UpdatePalette();
    }

    private void UpdatePalette()
    {
        var blue = ActualThemeVariant == ThemeVariant.Light ? Color.FromRgb(20, 88, 190) : Color.FromRgb(44, 122, 255);
        var peak = ActualThemeVariant == ThemeVariant.Light ? Color.FromRgb(0, 65, 176) : Color.FromRgb(109, 195, 255);
        for (var level = 0; level < _palette.Length; level++)
        {
            var glow = level / (double)(_palette.Length - 1);
            byte Mix(byte start, byte end) => (byte)(start + glow * (end - start));
            var stroke = new SolidColorBrush(Color.FromArgb(Mix(74, 255), Mix(blue.R, peak.R), Mix(blue.G, peak.G), Mix(blue.B, peak.B)));
            _palette[level] = (new SolidColorBrush(Color.FromArgb(Mix(6, 60), blue.R, blue.G, blue.B)), new Pen(stroke, 1 + glow * .75));
        }
        InvalidateVisual();
    }

    public bool Paused
    {
        get;
        set { field = value; if (value) StopMotion(); else StartMotion(); InvalidateVisual(); }
    }

    public void SetGenerating(bool active, bool reveal)
    {
        if (!active && reveal && IsVisible && !Paused && IsEffectivelyVisible)
        {
            _fadeStart = _clock.Elapsed.TotalSeconds;
            return;
        }
        StopMotion();
        _clock.Reset();
        _fadeStart = null;
        IsVisible = active;
        Opacity = 1;
        InvalidateVisual();
    }

    private void StartMotion()
    {
        if (Paused || !IsEffectivelyVisible || VisualRoot == null) return;
        _clock.Start();
        _timer.Start();
    }

    private void StopMotion()
    {
        _timer.Stop();
        _clock.Stop();
    }

    private void PreparePaths(double radius)
    {
        _radius = radius;
        for (var stage = 1; stage <= 12; stage++)
        {
            var path = _paths[stage] = new StreamGeometry();
            using var trace = path.Open();
            Point Vertex(int corner) => new(Math.Sin(corner * Math.PI / 3) * radius * .933, -Math.Cos(corner * Math.PI / 3) * radius * .933);
            trace.BeginFigure(Vertex(0), stage == 12);
            for (var step = 1; step <= stage; step++)
            {
                var first = Vertex(step / 2);
                trace.LineTo(step % 2 == 0 ? first : (first + Vertex(step / 2 + 1)) / 2);
            }
            trace.EndFigure(stage == 12);
        }
    }

    private static double Sample(int seed)
    {
        var value = Math.Sin(seed * 12.9898) * 43758.5453;
        return value - Math.Floor(value);
    }

    public override void Render(DrawingContext context)
    {
        if (!_timer.IsEnabled) StartMotion();
        if (this.TryFindResource("BackgroundBrush", ActualThemeVariant, out var background) && background is IBrush brush)
            context.FillRectangle(brush, new Rect(Bounds.Size));
        var radius = Math.Clamp(Bounds.Width / 27, 15, 25);
        if (_radius != radius) PreparePaths(radius);
        var pitch = Math.Sqrt(3) * radius;
        var time = Paused && _clock.Elapsed == TimeSpan.Zero ? 2.3 : _clock.Elapsed.TotalSeconds;
        for (var row = 0; row * 1.5 * radius < Bounds.Height + radius; row++)
        for (var column = 0; column * pitch < Bounds.Width + pitch; column++)
        {
            var seed = row * 1009 + column;
            var delay = Sample(row / 3 * 103 + column / 3) * .96 + Sample(seed + 22) * .64;
            var progress = Math.Clamp((time - delay) / .6, 0, 1);
            if (progress == 0) continue;
            var stage = (int)Math.Ceiling(12 * (1 - Math.Pow(1 - progress, 3)));
            var pulse = Math.Max(0, Math.Cos(time * (1.5 + Sample(seed + 42) * 1.5) + Sample(seed) * 22));
            var color = _palette[(int)(Math.Pow(pulse, 8) * (_palette.Length - 1))];
            using (context.PushTransform(Matrix.CreateTranslation((column - .5 * (row % 2)) * pitch, row * 1.5 * radius)))
                context.DrawGeometry(stage == 12 ? color.Fill : null, color.Stroke, _paths[stage]);
        }
    }
}
