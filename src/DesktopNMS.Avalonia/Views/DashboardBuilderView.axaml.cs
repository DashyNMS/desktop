using System;
using System.Collections.Generic;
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

    /// <summary>Docked beside the canvas (#771): one column, full height, so the dashboard stays in view and usable.</summary>
    public static readonly StyledProperty<bool> IsDockedProperty = AvaloniaProperty.Register<DashboardBuilderView, bool>(nameof(IsDocked));

    public bool IsDocked
    {
        get => GetValue(IsDockedProperty);
        set => SetValue(IsDockedProperty, value);
    }

    private DashboardBuilderViewModel? _builder;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty)
        {
            if (_builder != null) _builder.PropertyChanged -= OnBuilderPropertyChanged;
            _builder = DataContext as DashboardBuilderViewModel;
            if (_builder != null) _builder.PropertyChanged += OnBuilderPropertyChanged;
            UpdateBodyLayout();
            return;
        }

        if (change.Property != IsDockedProperty) return;
        DockScroll.VerticalScrollBarVisibility = IsDocked ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Overview.VerticalScrollBarVisibility = Editor.VerticalScrollBarVisibility = IsDocked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SurfaceBorder.Classes.Set("dialogSurface", !IsDocked);
        SurfaceBorder.Classes.Set("dockedSurface", IsDocked);
        UpdateBodyLayout();
    }

    private void UpdateBodyLayout()
    {
        var twoColumns = !IsDocked && _builder?.HasDrafts == true;
        Body.ColumnDefinitions = new ColumnDefinitions(twoColumns ? "*,*" : "*");
        Body.RowDefinitions = new RowDefinitions(twoColumns ? "*" : "Auto,Auto");
        Grid.SetColumn(Editor, twoColumns ? 1 : 0);
        Grid.SetRow(Editor, twoColumns ? 0 : 1);
        OverviewContent.Margin = twoColumns || IsDocked ? new Thickness(0, 0, 14, 0) : new Thickness(0);
    }

    private void OnBuilderPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DashboardBuilderViewModel.HasDrafts))
        {
            UpdateBodyLayout();
            return;
        }
        if (args.PropertyName != nameof(DashboardBuilderViewModel.ConfirmingSharing) || !IsEffectivelyVisible || _builder is null)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_builder?.ConfirmingSharing == true) AllowSharingButton.Focus();
            else FocusEditor();
        }, DispatcherPriority.Input);
    }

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
        if (DataContext is DashboardBuilderViewModel { CanAsk: true }) FocusRequest();
        else FocusSettings();
    }

    public void FocusRequest() => RequestBox.Focus();

    public void FocusSettings()
    {
        TitleBox.Focus();
        TitleBox.SelectAll();
    }
}

/// <summary>
/// Scattered: blue hexagon outlines that trace in and pulse while Intelligence
/// works. One covers the whole canvas for a new dashboard; smaller ones fill
/// only a slot for a replacement or a single widget (#770, #771). The timer
/// stops whenever the field is hidden, detached or paused.
/// </summary>
public sealed class GenerationField : Control
{
    public static readonly StyledProperty<bool> PausedProperty = AvaloniaProperty.Register<GenerationField, bool>(nameof(Paused));

    /// <summary>Stagger between surfaces when revealing a generated dashboard, capped so many widgets still finish within the budget.</summary>
    private const double RevealStagger = .07, RevealSpread = .36, RevealSurface = .22, RevealFade = .26, RevealMinimum = .35;

    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;
    private readonly StreamGeometry[] _paths = new StreamGeometry[13];
    private readonly (IBrush Fill, Pen Stroke)[] _palette = new (IBrush, Pen)[24];
    private double _radius;
    private IReadOnlyList<(Rect Bounds, string Title)>? _reveal;
    private double _revealStart;

    public GenerationField()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible) { FinishReveal(); StopMotion(); return; }
            if (_reveal != null && RevealProgress() >= 1) FinishReveal();
            else
            {
                if (_reveal != null) Opacity = 1 - Math.Clamp((RevealElapsed - (RevealDuration - RevealFade)) / RevealFade, 0, 1);
                InvalidateVisual();
            }
        };
        DetachedFromVisualTree += (_, _) => { FinishReveal(); StopMotion(); };
        AttachedToVisualTree += (_, _) => UpdatePalette();
        ActualThemeVariantChanged += (_, _) => UpdatePalette();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PausedProperty)
        {
            if (Paused) { FinishReveal(); StopMotion(); }
            else StartMotion();
            InvalidateVisual();
        }
        else if (change.Property == IsVisibleProperty && IsVisible) InvalidateVisual();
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
        get => GetValue(PausedProperty);
        set => SetValue(PausedProperty, value);
    }

    /// <summary>True from the end of a request until the reveal has faded into the real widgets.</summary>
    public bool IsRevealing => _reveal != null;

    /// <summary>The frames being revealed, in this field's coordinates; empty when not revealing.</summary>
    public IReadOnlyList<(Rect Bounds, string Title)> RevealFrames => _reveal ?? [];

    public void SetGenerating(bool active)
    {
        FinishReveal();
        StopMotion();
        _clock.Reset();
        IsVisible = active;
        InvalidateVisual();
    }

    /// <summary>
    /// Turns the canvas-wide field into the generated dashboard (#770): each
    /// widget's surface and heading appear at its final bounds in a short
    /// stagger, then the field fades into the real widgets underneath, which
    /// have the same bounds, so nothing jumps. About 600–900 ms in all, with
    /// no wait before it starts. Paused or hidden, the widgets show at once.
    /// </summary>
    public void Reveal(IReadOnlyList<(Rect Bounds, string Title)> widgets)
    {
        FinishReveal();
        if (widgets.Count == 0 || Paused || !IsEffectivelyVisible || VisualRoot == null)
        {
            SetGenerating(false);
            return;
        }
        _reveal = widgets;
        _clock.Start();
        _revealStart = _clock.Elapsed.TotalSeconds;
        _timer.Start();
        InvalidateVisual();
    }

    private double RevealStep => Math.Min(RevealStagger, RevealSpread / Math.Max(1, _reveal!.Count - 1));
    private double RevealDuration => Math.Max(RevealMinimum, RevealStep * (_reveal!.Count - 1) + RevealSurface) + RevealFade;
    private double RevealElapsed => _clock.Elapsed.TotalSeconds - _revealStart;
    private double RevealProgress() => RevealElapsed / RevealDuration;

    private void FinishReveal()
    {
        if (_reveal == null) return;
        _reveal = null;
        Opacity = 1;
        SetGenerating(false);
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

    private IBrush? Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;

    public override void Render(DrawingContext context)
    {
        if (!_timer.IsEnabled) StartMotion();
        if (Resource("BackgroundBrush") is { } brush)
            context.FillRectangle(brush, new Rect(Bounds.Size));
        if (_reveal == null) RenderField(context);
        else RenderReveal(context);
    }

    /// <summary>The field dims under the surfaces as they arrive, then everything fades out over the real widgets.</summary>
    internal double TitleInset { get; set; } = 12;

    private void RenderReveal(DrawingContext context)
    {
        var elapsed = RevealElapsed;
        var fadeStart = RevealDuration - RevealFade;
        using (context.PushOpacity(Math.Max(0, 1 - elapsed / fadeStart)))
            RenderField(context);
        var surface = Resource("SurfaceBrush") ?? Brushes.White;
        var border = new Pen(Resource("BorderBrush") ?? Brushes.Gray, 1);
        var accent = new Pen(Resource("AccentBrush") ?? Brushes.DodgerBlue, 1.5);
        var text = Resource("TextPrimaryBrush") ?? Brushes.Black;
        for (var index = 0; index < _reveal!.Count; index++)
        {
            var (bounds, title) = _reveal[index];
            var progress = Math.Clamp((elapsed - index * RevealStep) / RevealSurface, 0, 1);
            if (progress == 0) continue;
            var eased = 1 - Math.Pow(1 - progress, 3);
            using (context.PushOpacity(eased))
            {
                var box = new RoundedRect(bounds, 8);
                context.DrawRectangle(surface, progress < 1 ? accent : border, box);
                context.DrawLine(border, new Point(bounds.Left, bounds.Top + 44), new Point(bounds.Right, bounds.Top + 44));
                var heading = new FormattedText(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 14, text)
                { MaxTextWidth = Math.Max(1, bounds.Width - 48), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                using (context.PushClip(bounds))
                    context.DrawText(heading, new Point(bounds.Left + TitleInset, bounds.Top + 22 - heading.Height / 2));
            }
        }
    }

    private void RenderField(DrawingContext context)
    {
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
