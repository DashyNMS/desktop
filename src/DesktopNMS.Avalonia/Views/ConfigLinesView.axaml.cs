using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>
/// The line viewer Device Details' backups (#115) and the Backups page's
/// comparisons (#870) share: one configuration, or the differences between
/// two, with jumping to changes and the overview ruler beside it.
/// </summary>
public partial class ConfigLinesView : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<UnimusDiffLineViewModel>?> LinesProperty =
        AvaloniaProperty.Register<ConfigLinesView, IReadOnlyList<UnimusDiffLineViewModel>?>(nameof(Lines));

    public static readonly StyledProperty<bool> IsComparisonProperty =
        AvaloniaProperty.Register<ConfigLinesView, bool>(nameof(IsComparison));

    public static readonly StyledProperty<ICommand?> ExpandCommandProperty =
        AvaloniaProperty.Register<ConfigLinesView, ICommand?>(nameof(ExpandCommand));

    public static readonly StyledProperty<string?> LinesNameProperty =
        AvaloniaProperty.Register<ConfigLinesView, string?>(nameof(LinesName), "Configuration");

    /// <summary>Rows left above a change when jumping to it, so it doesn't sit against the top edge.</summary>
    private const int JumpContext = 3;

    private double _previousOffset;
    private double? _pendingOffset;
    private int? _pendingRow;

    public ConfigLinesView()
    {
        InitializeComponent();
        LinesScroll.ScrollChanged += (_, _) => UpdateRuler();
        LinesScroll.KeyDown += OnScrollKeyDown;
        DiffRuler.NavigateRequested += (_, fraction) =>
        {
            // Centre the clicked point rather than putting it at the top edge.
            var target = (fraction * LinesScroll.Extent.Height) - (LinesScroll.Viewport.Height / 2);
            LinesScroll.Offset = new Vector(LinesScroll.Offset.X, Math.Max(0, target));
        };
    }

    public IReadOnlyList<UnimusDiffLineViewModel>? Lines
    {
        get => GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>Two configurations' differences rather than one configuration: shows both line numbers and the ruler.</summary>
    public bool IsComparison
    {
        get => GetValue(IsComparisonProperty);
        set => SetValue(IsComparisonProperty, value);
    }

    /// <summary>Runs with a collapsed run's line when it's clicked.</summary>
    public ICommand? ExpandCommand
    {
        get => GetValue(ExpandCommandProperty);
        set => SetValue(ExpandCommandProperty, value);
    }

    /// <summary>What a screen reader calls the lines.</summary>
    public string? LinesName
    {
        get => GetValue(LinesNameProperty);
        set => SetValue(LinesNameProperty, value);
    }

    /// <summary>A change to jump to (a row), or null to put the view back where it was (a hidden run expanded).</summary>
    public void ScrollTo(int? row)
    {
        if (row is not { } target)
        {
            ScheduleScroll(_previousOffset);
            return;
        }

        ScheduleScroll(0, byRow: target);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // New lines start at the top - unless the view model jumps straight on to a change, or puts the view back where it was.
        if (change.Property == LinesProperty)
        {
            _previousOffset = LinesScroll.Offset.Y;
            ScheduleScroll(0);
        }
    }

    /// <summary>
    /// Scrolls once the new rows are laid out - straight away would act on the
    /// old lines. Requests in one pass collapse into the last, so "back to the
    /// top" for new lines gives way to a jump to their first change.
    /// </summary>
    private void ScheduleScroll(double offset, int? byRow = null)
    {
        var alreadyScheduled = _pendingOffset is not null;
        _pendingOffset = offset;
        _pendingRow = byRow;
        if (alreadyScheduled)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingOffset is { } target)
            {
                // A row's offset is worked out here, with the new lines' extent known: rows are
                // all one height but for the odd collapsed run, so it's the row's share of the whole.
                if (_pendingRow is { } row && Lines is { Count: > 0 } lines)
                {
                    target = Math.Max(0, row - JumpContext) * LinesScroll.Extent.Height / lines.Count;
                }

                LinesScroll.Offset = new Vector(0, target);
            }

            _pendingOffset = null;
            _pendingRow = null;
        }, DispatcherPriority.Loaded);
    }

    private void UpdateRuler()
    {
        var extent = LinesScroll.Extent.Height;
        if (extent > 0)
        {
            DiffRuler.ViewportStart = LinesScroll.Offset.Y / extent;
            DiffRuler.ViewportSize = LinesScroll.Viewport.Height / extent;
        }
    }

    /// <summary>Home and End, for thousands of lines: the arrows and Page Up and Down already scroll.</summary>
    private void OnScrollKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Home or Key.End))
        {
            LinesScroll.Offset = LinesScroll.Offset.WithY(e.Key == Key.Home ? 0 : LinesScroll.Extent.Height);
            e.Handled = true;
        }
    }

    /// <summary>The same from the row's button. The button goes with the row, so the keyboard stays with the lines.</summary>
    private void OnHiddenLinesClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: UnimusDiffLineViewModel line })
        {
            LinesScroll.Focus();
            ExpandCommand?.Execute(line);
        }
    }

    /// <summary>A collapsed "N unchanged lines hidden" row expands when clicked; other rows ignore it.</summary>
    private void OnLinePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Control { DataContext: UnimusDiffLineViewModel { IsHidden: true } line })
        {
            ExpandCommand?.Execute(line);
        }
    }
}
