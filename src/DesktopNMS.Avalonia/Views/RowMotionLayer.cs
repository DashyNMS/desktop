using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views;

/// <summary>
/// Shows a list changing (#832): new rows open into place and those below slide
/// down, rows that have gone fade and close up, rows that moved slide, and a tint
/// in the status colour sweeps across what's new. Lay it over the list, in the
/// same panel. It takes no clicks and holds no rows of its own.
/// </summary>
/// <remarks>
/// The list is always already in its final state. The real rows are only drawn
/// away from their places and eased back, so they can be clicked, focused and
/// selected throughout, and whatever ends it early leaves the list correct.
/// What's under way is kept by item, since a grid hands its rows to other items
/// as it scrolls. It also keeps the reader's place and the keyboard focus across
/// a refresh, whether or not anything is animated.
/// </remarks>
public sealed class RowMotionLayer : Control
{
    public static readonly StyledProperty<ListMotion?> ChangesProperty = AvaloniaProperty.Register<RowMotionLayer, ListMotion?>(nameof(Changes));

    /// <summary>The DataGrid, or the ScrollViewer around an ItemsControl.</summary>
    public static readonly StyledProperty<Control?> ListProperty = AvaloniaProperty.Register<RowMotionLayer, Control?>(nameof(List));

    /// <summary>Whether each row is a card with a list of rows inside it (the alerts grouped by rule).</summary>
    public static readonly StyledProperty<bool> HasNestedRowsProperty = AvaloniaProperty.Register<RowMotionLayer, bool>(nameof(HasNestedRows));

    /// <summary>The rows' own corner radius, for the tint to follow.</summary>
    public static readonly StyledProperty<double> RowRadiusProperty = AvaloniaProperty.Register<RowMotionLayer, double>(nameof(RowRadius));

    private const byte SweepAlpha = 0x55;
    private const byte StillAlpha = 0x33;

    private readonly FrameLoop _loop;
    private readonly DispatcherTimer _stillTimer;

    /// <summary>The rows to tint, by item: how long until each starts, when they're sweeping.</summary>
    private readonly Dictionary<object, Mark> _marks = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Control> _displaced = new();
    private readonly List<Moving> _moving = new();
    private readonly List<Ghost> _ghosts = new();
    private RenderTargetBitmap? _picture;
    private Snapshot? _before;
    private TimeSpan _elapsed;
    private bool _isStill;

    public RowMotionLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _loop = new FrameLoop(this, OnStep, Settle);
        _stillTimer = new DispatcherTimer { Interval = Motion.StillTint };
        _stillTimer.Tick += (_, _) => ClearMarks();
    }

    /// <summary>What the view model says about the list changing.</summary>
    public ListMotion? Changes
    {
        get => GetValue(ChangesProperty);
        set => SetValue(ChangesProperty, value);
    }

    [ResolveByName]
    public Control? List
    {
        get => GetValue(ListProperty);
        set => SetValue(ListProperty, value);
    }

    public bool HasNestedRows
    {
        get => GetValue(HasNestedRowsProperty);
        set => SetValue(HasNestedRowsProperty, value);
    }

    public double RowRadius
    {
        get => GetValue(RowRadiusProperty);
        set => SetValue(RowRadiusProperty, value);
    }

    /// <summary>Whether rows or tints are moving.</summary>
    internal bool IsMoving => _loop.IsRunning;

    /// <summary>Whether tints are being shown without movement.</summary>
    internal bool IsStill => _isStill && _marks.Count > 0;

    internal IReadOnlyCollection<object> Tinted => _marks.Keys;

    /// <summary>How long a burst adds before the last of its rows starts.</summary>
    internal TimeSpan LastDelay => _marks.Count == 0 ? TimeSpan.Zero : _marks.Values.Max(m => m.Delay);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChangesProperty)
        {
            Unsubscribe(change.GetOldValue<ListMotion?>());
            End();
            if (this.IsAttachedToVisualTree())
            {
                Subscribe(Changes);
            }
        }
        else if (change.Property == ListProperty && this.IsAttachedToVisualTree())
        {
            if (change.GetOldValue<Control?>() is { } old)
            {
                Unwatch(old);
            }

            if (List is { } list)
            {
                Watch(list);
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe(Changes);
        if (List is { } list)
        {
            Watch(list);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unsubscribe(Changes);
        if (List is { } list)
        {
            Unwatch(list);
        }

        End();
    }

    private void Watch(Control list)
    {
        list.LayoutUpdated += OnListLayout;
        if (list is DataGrid grid)
        {
            grid.Sorting += OnSorting;
        }
    }

    private void Unwatch(Control list)
    {
        list.LayoutUpdated -= OnListLayout;
        if (list is DataGrid grid)
        {
            grid.Sorting -= OnSorting;
        }
    }

    /// <summary>A click on a column heading is the person's own doing, and only the grid hears about it.</summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e) => End();

    private void Subscribe(ListMotion? motion)
    {
        if (motion is not null)
        {
            motion.Changing += OnChanging;
            motion.Changed += OnChanged;
            motion.Interrupted += End;
        }
    }

    private void Unsubscribe(ListMotion? motion)
    {
        if (motion is not null)
        {
            motion.Changing -= OnChanging;
            motion.Changed -= OnChanged;
            motion.Interrupted -= End;
        }
    }

    // ---------------------------------------------------------------- the change

    private void OnChanging()
    {
        _before = null;
        if (List is not { } list || !Motion.CanBeSeen(this))
        {
            return;
        }

        if (!list.IsEffectivelyVisible || Viewport() is not { Height: > 0 } viewport)
        {
            // A list with nothing in it is hidden, and may be about to show its first row.
            Release();
            _before = new Snapshot([], default, false, null, wasHidden: true);
            return;
        }

        // Where the rows are seen to be, so one already moving carries on from there.
        var rows = Rows().Where(r => Seen(r.Element).Intersects(viewport)).Select(r => (r.Item, Bounds: Seen(r.Element), r.Parent)).ToList();
        _before = new Snapshot(rows, viewport, IsScrolled(), Focused());

        Release();
        if (Motion.CanMove(this) && Motion.IsOnScreen(this) && list.Bounds is { Width: > 0, Height: > 0 } bounds)
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            _picture = new RenderTargetBitmap(PixelSize.FromSize(bounds.Size, scaling), new Vector(96, 96) * scaling);
            _picture.Render(list);
        }
    }

    private void OnChanged(ListChange change)
    {
        if (_before is not { } before || List is not { } list)
        {
            End();
            return;
        }

        _before = null;
        PutBack();
        list.UpdateLayout();
        if (before.WasHidden)
        {
            if (!list.IsEffectivelyVisible || Viewport() is not { } opened)
            {
                End();
                return;
            }

            before = new Snapshot([], opened, false, null);
        }

        if (before.IsScrolled && change.MovesRows)
        {
            KeepPlace(before, change);
        }

        RestoreFocus(before, change);
        if (change.IsEmpty)
        {
            Release();
            return;
        }

        if (!Motion.CanBeSeen(this) || !Motion.IsOnScreen(this))
        {
            End();
            return;
        }

        var canMove = Motion.CanMove(this);
        var shown = Viewport() is { } viewport ? Rows().Where(r => Seen(r.Element).Intersects(viewport)).ToList() : [];
        var tints = new List<(object Item, MotionTone Tone)>();
        foreach (var row in shown)
        {
            if (change.Tints.TryGetValue(row.Item, out var tone))
            {
                tints.Add((row.Item, tone));
            }
            else if (change.Moved.Contains(row.Item) && (!canMove || !before.Has(row.Item)))
            {
                // It can't be seen sliding from where it was, so it's pointed out instead.
                tints.Add((row.Item, change.ToneOf(row.Item)));
            }
        }

        AddMarks(tints, canMove);
        if (canMove && change.MovesRows)
        {
            Plan(before, change);
        }

        if (!canMove)
        {
            _loop.Stop();
            Release();
            InvalidateVisual();
        }
        else if (_moving.Count > 0 || _ghosts.Count > 0 || _marks.Count > 0)
        {
            _elapsed = TimeSpan.Zero;
            Place();
            _loop.Start();
        }
        else
        {
            Release();
        }
    }

    private void AddMarks(List<(object Item, MotionTone Tone)> tints, bool canMove)
    {
        if (_isStill == canMove)
        {
            ClearMarks();
        }

        _isStill = !canMove;
        if (tints.Count == 0)
        {
            return;
        }

        var gap = tints.Count < 2 ? TimeSpan.Zero : Min(Motion.Stagger, Motion.LongestStagger / (tints.Count - 1));
        for (var i = 0; i < tints.Count; i++)
        {
            _marks[tints[i].Item] = new Mark(tints[i].Tone, canMove ? gap * i : TimeSpan.Zero);
        }

        if (_isStill)
        {
            _stillTimer.Stop();
            _stillTimer.Start();
        }
    }

    /// <summary>
    /// Works out, for each row, how far from its place it starts. New rows push
    /// what's below them as they open; the rest of the way is a plain slide.
    /// </summary>
    private void Plan(Snapshot before, ListChange change)
    {
        var opened = 0.0;
        var slide = 0.0;
        var viewport = before.Viewport;
        var newCards = new HashSet<Control>();
        var order = 0;
        var arriving = Rows().Count(r => change.Added.Contains(r.Item) && Seen(r.Element).Intersects(viewport));
        var gap = arriving < 2 ? TimeSpan.Zero : Min(Motion.Stagger, Motion.LongestStagger / (arriving - 1));

        foreach (var row in Rows())
        {
            var bounds = Seen(row.Element);
            var was = before.BoundsOf(row.Item);
            if (was is null && !bounds.Intersects(viewport))
            {
                continue;
            }

            if (row.Parent is { } parent && newCards.Contains(parent))
            {
                // It arrives as part of its card.
                continue;
            }

            if (change.Added.Contains(row.Item))
            {
                newCards.Add(row.Element);
                _moving.Add(new Moving(row, bounds.Height, 0, gap * order++, true));
                opened += bounds.Height;
                continue;
            }

            if (was is { } old)
            {
                slide = old.Y - bounds.Y + opened;
            }

            _moving.Add(new Moving(row, bounds.Height, slide, TimeSpan.Zero, false));
        }

        var stillShown = _moving.Select(m => m.Row.Item).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var (item, bounds, parent) in before.Rows)
        {
            if (stillShown.Contains(item) || (parent is not null && change.Removed.Contains(parent)))
            {
                continue;
            }

            if (change.Removed.Contains(item))
            {
                _ghosts.Add(new Ghost(bounds, IsLeaving: true));
            }
            else if (!change.Moved.Contains(item) && opened > 0)
            {
                _ghosts.Add(new Ghost(bounds, IsLeaving: false));
            }
        }

        // Nothing goes anywhere: an alert changed state where it stands.
        if (_ghosts.Count == 0 && _moving.All(m => !m.IsNew && Math.Abs(m.Slide) < 0.5))
        {
            _moving.Clear();
        }
    }

    // ---------------------------------------------------------------- each frame

    private bool OnStep(TimeSpan step, TimeSpan now)
    {
        _elapsed += step;
        foreach (var mark in _marks.Values)
        {
            mark.Elapsed += step;
        }

        foreach (var item in _marks.Where(m => m.Value.Elapsed >= m.Value.Delay + Motion.Tint).Select(m => m.Key).ToList())
        {
            _marks.Remove(item);
        }

        var rowsMoving = _elapsed < Motion.Change + Motion.LongestStagger;
        if (rowsMoving)
        {
            Place();
        }
        else if (_moving.Count > 0 || _ghosts.Count > 0)
        {
            PutBack();
            Release();
        }

        InvalidateVisual();
        return _marks.Count > 0 || _moving.Count > 0 || _ghosts.Count > 0;
    }

    private void Place()
    {
        // Scrolled meanwhile, the grid has given its rows to other items: they go straight to their places.
        if (_moving.Any(m => !ReferenceEquals(m.Row.Element.DataContext, m.Row.Item)))
        {
            PutBack();
            Release();
            return;
        }

        var unopened = 0.0;
        var slid = 1 - Motion.Progress(_elapsed, Motion.Change);
        var offsets = new Dictionary<Control, double>();
        foreach (var moving in _moving)
        {
            double offset;
            if (moving.IsNew)
            {
                offset = -unopened;
                var open = moving.Height * Motion.Progress(_elapsed - moving.Delay, Motion.Change);
                unopened += moving.Height - open;
                moving.Row.Element.Clip = new RectangleGeometry(new Rect(0, 0, moving.Row.Element.Bounds.Width, open));
            }
            else
            {
                offset = (moving.Slide * slid) - unopened;
            }

            offsets[moving.Row.Element] = offset;

            // A row inside a card is carried by the card, so only adds what's its own.
            var own = offset - (moving.Row.Parent is { } card ? offsets.GetValueOrDefault(card) : 0);
            moving.Row.Element.RenderTransform = Math.Abs(own) < 0.01 ? null : new TranslateTransform(0, own);
            _displaced.Add(moving.Row.Element);
        }

        _pushed = _moving.Where(m => m.IsNew).Sum(m => m.Height) - unopened;
    }

    /// <summary>How far the opening rows have pushed what's below them.</summary>
    private double _pushed;

    private void PutBack()
    {
        foreach (var row in _displaced)
        {
            row.RenderTransform = null;
            row.Clip = null;
        }

        _displaced.Clear();
        _moving.Clear();
        _ghosts.Clear();
    }

    private void Release()
    {
        _picture?.Dispose();
        _picture = null;
        _ghosts.Clear();
    }

    /// <summary>However the movement ended, every row is in its place.</summary>
    private void Settle()
    {
        PutBack();
        Release();
        if (!_isStill)
        {
            _marks.Clear();
        }

        InvalidateVisual();
    }

    private void ClearMarks()
    {
        _stillTimer.Stop();
        _marks.Clear();
        InvalidateVisual();
    }

    private void End()
    {
        _before = null;
        _loop.Stop();
        PutBack();
        Release();
        ClearMarks();
    }

    /// <summary>Tints follow their rows as the list scrolls. A list taken away takes its tints with it.</summary>
    private void OnListLayout(object? sender, EventArgs e)
    {
        if (_marks.Count > 0)
        {
            if (List is not { IsEffectivelyVisible: true })
            {
                End();
            }
            else
            {
                InvalidateVisual();
            }
        }
    }

    // ---------------------------------------------------------------- drawing

    public override void Render(DrawingContext context)
    {
        if ((_marks.Count == 0 && _ghosts.Count == 0) || Viewport() is not { } viewport || List is not { } list)
        {
            return;
        }

        using var clip = context.PushClip(viewport);
        if (_picture is { } picture && list.TranslatePoint(default, this) is { } corner)
        {
            // A picture is cut up by its pixels, of which a sharp screen has several to each unit.
            var toPixels = Matrix.CreateTranslation(-corner.X, -corner.Y) * Matrix.CreateScale(picture.PixelSize.Width / picture.Size.Width, picture.PixelSize.Height / picture.Size.Height);
            foreach (var ghost in _ghosts)
            {
                var gone = Motion.Progress(_elapsed, Motion.Change);
                var bounds = ghost.IsLeaving ? ghost.Bounds.WithHeight(ghost.Bounds.Height * (1 - gone)) : ghost.Bounds;
                using (context.PushOpacity(ghost.IsLeaving ? 1 - gone : 1))
                {
                    context.DrawImage(picture, bounds.TransformToAABB(toPixels), ghost.IsLeaving ? bounds : bounds.Translate(new Vector(0, _pushed)));
                }
            }
        }

        if (_marks.Count == 0)
        {
            return;
        }

        foreach (var row in Rows())
        {
            if (_marks.TryGetValue(row.Item, out var mark))
            {
                using (row.Parent is { } card ? context.PushClip(new RoundedRect(Seen(Surface(card)), RowRadius)) : default(DrawingContext.PushedState?))
                {
                    DrawTint(context, mark, Seen(Surface(row.Element)), row.Element.Clip, row.Parent is null ? RowRadius : 0);
                }
            }
        }
    }

    private void DrawTint(DrawingContext context, Mark mark, Rect bounds, Geometry? opening, double radius)
    {
        if (opening is RectangleGeometry { Rect: var open })
        {
            bounds = bounds.WithHeight(Math.Min(bounds.Height, open.Height));
        }

        var colour = Colour(mark.Tone);
        using var clip = context.PushClip(new RoundedRect(bounds, radius));
        if (_isStill)
        {
            context.FillRectangle(new SolidColorBrush(colour, StillAlpha / 255.0), bounds);
            return;
        }

        // In from the left until it covers the row, then out to the right as it fades.
        var elapsed = mark.Elapsed - mark.Delay;
        var half = Motion.Tint / 2;
        var arriving = Motion.Progress(elapsed, half);
        var leaving = Motion.Progress(elapsed - half, half);
        if (elapsed <= TimeSpan.Zero)
        {
            return;
        }

        var solid = new Color(SweepAlpha, colour.R, colour.G, colour.B);
        var clear = new Color(0, colour.R, colour.G, colour.B);
        var band = bounds.Translate(new Vector(bounds.Width * (arriving - 1 + leaving), 0));
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(clear, 0), new GradientStop(solid, 0.33), new GradientStop(solid, 0.67), new GradientStop(clear, 1) },
        };
        using (context.PushOpacity(1 - leaving))
        {
            context.FillRectangle(brush, band);
        }
    }

    private Color Colour(MotionTone tone)
    {
        var key = tone switch
        {
            MotionTone.Critical => "CriticalBrush",
            MotionTone.Warning => "WarningBrush",
            MotionTone.Ok => "OkBrush",
            MotionTone.Maintenance => "MaintenanceBrush",
            _ => "TextSecondaryBrush",
        };
        return this.TryFindResource(key, ActualThemeVariant, out var brush) && brush is ISolidColorBrush solid ? solid.Color : Colors.Gray;
    }

    // ---------------------------------------------------------------- the list

    /// <summary>The rows there are controls for, from the top, a card before the rows inside it.</summary>
    private IEnumerable<Row> Rows()
    {
        if (List is DataGrid grid)
        {
            return GridRows(grid);
        }

        return List?.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault() is { } items ? Containers(items, null) : [];
    }

    private static IEnumerable<Row> GridRows(DataGrid grid) =>
        Presenter(grid) is { } presenter
            ? presenter.Children.OfType<DataGridRow>()
                .Where(r => r is { IsVisible: true, DataContext: not null, Index: >= 0 })
                .OrderBy(r => r.Index)
                .Select(r => new Row(r.DataContext!, r, null))
            : [];

    private IEnumerable<Row> Containers(ItemsControl items, Control? parent)
    {
        for (var i = 0; i < items.ItemCount; i++)
        {
            if (items.ContainerFromIndex(i) is not { DataContext: { } item } container)
            {
                continue;
            }

            yield return new Row(item, container, parent);
            if (HasNestedRows && parent is null
                && container.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault() is { IsVisible: true } nested)
            {
                foreach (var row in Containers(nested, container))
                {
                    yield return row;
                }
            }
        }
    }

    private static DataGridRowsPresenter? Presenter(DataGrid grid) => grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();

    /// <summary>A row's own box, without the gap its container leaves below it.</summary>
    private static Control Surface(Control row) => row is ContentPresenter { Child: { } child } ? child : row;

    /// <summary>Where it's drawn, in this layer's coordinates.</summary>
    private Rect Seen(Control control) =>
        control.TransformToVisual(this) is { } transform ? new Rect(control.Bounds.Size).TransformToAABB(transform) : default;

    private Rect? Viewport() => List switch
    {
        DataGrid grid => Presenter(grid) is { } presenter ? Seen(presenter) : null,
        ScrollViewer scroller => scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault() is { } presenter ? Seen(presenter) : null,
        _ => null,
    };

    private bool IsScrolled() => List switch
    {
        DataGrid grid => GridRows(grid).FirstOrDefault() is { Element: DataGridRow first } && (first.Index > 0 || first.Bounds.Y < -0.5),
        ScrollViewer scroller => scroller.Offset.Y > 0.5,
        _ => false,
    };

    /// <summary>
    /// Scrolled down, the first row being read stays where it is on screen, and
    /// what's new above it is found by scrolling up.
    /// </summary>
    private void KeepPlace(Snapshot before, ListChange change)
    {
        var anchor = before.Rows.FirstOrDefault(r => r.Bounds.Y >= before.Viewport.Y - 0.5 && !change.Removed.Contains(r.Item) && !change.Moved.Contains(r.Item));
        if (anchor.Item is null)
        {
            return;
        }

        if (List is DataGrid grid)
        {
            if (!GridRows(grid).Any(r => ReferenceEquals(r.Item, anchor.Item)))
            {
                grid.ScrollIntoView(anchor.Item, null);
                grid.UpdateLayout();
            }

            if (GridRows(grid).FirstOrDefault(r => ReferenceEquals(r.Item, anchor.Item)) is { Element: { } row } && Seen(row).Y - anchor.Bounds.Y is var moved && Math.Abs(moved) > 0.5)
            {
                UpdateScroll(grid, new Vector(0, -moved));
                grid.UpdateLayout();
            }
        }
        else if (List is ScrollViewer scroller && Rows().FirstOrDefault(r => ReferenceEquals(r.Item, anchor.Item)) is { Element: { } row })
        {
            scroller.Offset += new Vector(0, Seen(row).Y - anchor.Bounds.Y);
            scroller.UpdateLayout();
        }
    }

    /// <summary>The grid scrolls its rows by an amount only from inside: its public ScrollIntoView stops at whichever edge is nearest.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateScroll")]
    private static extern bool UpdateScroll(DataGrid grid, Vector delta);

    // ---------------------------------------------------------------- keyboard focus

    /// <summary>What has the keyboard focus, as "the second button in this item's row": the control itself may belong to another row afterwards.</summary>
    private Focus? Focused()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement() is not Control focused || List?.IsVisualAncestorOf(focused) != true)
        {
            return null;
        }

        var row = Rows().LastOrDefault(r => r.Element.IsVisualAncestorOf(focused));
        return row.Element is null
            ? new Focus(null, focused, 0, 0)
            : new Focus(row.Item, focused, Stops(row.Element).IndexOf(focused), Rows().TakeWhile(r => !ReferenceEquals(r.Item, row.Item)).Count());
    }

    private void RestoreFocus(Snapshot before, ListChange change)
    {
        if (before.Focus is not { Item: { } item } focus || List is not { } list)
        {
            return;
        }

        var rows = Rows().ToList();
        var row = rows.FirstOrDefault(r => ReferenceEquals(r.Item, item));
        if (focus.Control.IsFocused && row.Element?.IsVisualAncestorOf(focus.Control) == true)
        {
            // Never lost. Counting to it again could land beside it, where the row has gained a button.
            return;
        }

        if (row.Element is null && change.Removed.Contains(item) && rows.Count > 0)
        {
            // Its row has gone; the one that took its place is the nearest thing to where they were.
            row = rows[Math.Min(focus.RowIndex, rows.Count - 1)];
        }

        var stops = row.Element is null ? [] : Stops(row.Element);
        var target = stops.Count == 0 ? list as DataGrid : stops[Math.Clamp(focus.Stop, 0, stops.Count - 1)];
        if (target is { IsFocused: false })
        {
            target.Focus(focus.WasVisible ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
    }

    private static List<Control> Stops(Control row) => row.GetVisualDescendants().OfType<Control>().Where(c => c is { Focusable: true, IsEffectivelyVisible: true }).ToList();

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private readonly record struct Row(object Item, Control Element, Control? Parent);

    private sealed record Moving(Row Row, double Height, double Slide, TimeSpan Delay, bool IsNew);

    /// <summary>A row the list no longer has a control for, drawn from the picture taken before the change.</summary>
    private sealed record Ghost(Rect Bounds, bool IsLeaving);

    private sealed class Mark(MotionTone tone, TimeSpan delay)
    {
        public MotionTone Tone { get; } = tone;

        public TimeSpan Delay { get; } = delay;

        public TimeSpan Elapsed { get; set; }
    }

    private sealed record Focus(object? Item, Control Control, int Stop, int RowIndex)
    {
        public bool WasVisible { get; } = Control.Classes.Contains(":focus-visible");
    }

    private sealed class Snapshot(List<(object Item, Rect Bounds, Control? Parent)> rows, Rect viewport, bool isScrolled, Focus? focus, bool wasHidden = false)
    {
        private readonly Dictionary<object, Rect> _bounds = rows.ToDictionary(r => r.Item, r => r.Bounds, (IEqualityComparer<object>)ReferenceEqualityComparer.Instance);

        public List<(object Item, Rect Bounds, object? Parent)> Rows { get; } = rows.ConvertAll(r => (r.Item, r.Bounds, r.Parent?.DataContext));

        public Rect Viewport { get; } = viewport;

        /// <summary>The list wasn't showing, so there's nothing to compare with.</summary>
        public bool WasHidden { get; } = wasHidden;

        public bool IsScrolled { get; } = isScrolled;

        public Focus? Focus { get; } = focus;

        public bool Has(object item) => _bounds.ContainsKey(item);

        public Rect? BoundsOf(object item) => _bounds.TryGetValue(item, out var bounds) ? bounds : null;
    }
}
