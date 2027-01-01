using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Edits a condition tree, given its root <see cref="RuleConditionGroupViewModel"/> as the data context.</summary>
public partial class RuleConditionEditor : UserControl
{
    /// <summary>Height of a group's header strip: a drop on it means "into this group, at the top", not "beside it".</summary>
    private const double GroupHeaderHeight = 36;

    /// <summary>How far the pointer moves before a press on a grip becomes a drag, so a plain click does nothing.</summary>
    private const double DragThreshold = 4;

    private object? _dragged;
    private Point _dragOrigin;
    private bool _dragging;
    private Control? _hovered;

    public RuleConditionEditor()
    {
        InitializeComponent();
        AddHandler(PointerMovedEvent, OnEditorPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnEditorPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Tunnel);
    }

    // Drag to reorder (#22): a condition's or group's grip picks it up, and
    // it drops onto whichever condition or group the pointer is released over -
    // in the app, not through the OS's drag and drop.

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: { } item } grip && e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
        {
            _dragged = item;
            _dragOrigin = e.GetPosition(this);
            _dragging = false;
            e.Pointer.Capture(grip);
            e.Handled = true;
        }
    }

    private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (!_dragging)
        {
            var moved = position - _dragOrigin;
            if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
            {
                return;
            }

            _dragging = true;
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }

        var target = DropTargetAt(position);
        if (!ReferenceEquals(target, _hovered))
        {
            _hovered?.Classes.Remove("dropHover");
            _hovered = target;
            _hovered?.Classes.Add("dropHover");
        }
    }

    private void OnEditorPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Only a release that ends a grip's press: every other button in the
        // editor needs to keep the pointer until it's up, or its click is lost.
        if (_dragged is not { } dragged)
        {
            return;
        }

        if (_dragging && DropTargetAt(e.GetPosition(this)) is { DataContext: { } target } element
            && !ReferenceEquals(target, dragged))
        {
            var position = e.GetPosition(element);
            var intoGroup = target is RuleConditionGroupViewModel && position.Y < GroupHeaderHeight;
            var placeAfter = position.Y > element.Bounds.Height / 2;
            (DataContext as RuleConditionGroupViewModel)?.Move(dragged, target, placeAfter, intoGroup);
        }

        e.Pointer.Capture(null);
        EndDrag();
    }

    /// <summary>The innermost condition or group under the pointer.</summary>
    private Control? DropTargetAt(Point position)
        => this.GetVisualsAt(position)
            .SelectMany(v => v.GetSelfAndVisualAncestors())
            .OfType<Control>()
            .FirstOrDefault(c => c.Classes.Contains("dropTarget"));

    private void EndDrag()
    {
        _dragged = null;
        _dragging = false;
        _hovered?.Classes.Remove("dropHover");
        _hovered = null;
        Cursor = null;
    }
}
