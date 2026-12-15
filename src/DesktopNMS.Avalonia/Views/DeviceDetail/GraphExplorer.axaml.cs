using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>One graph to explore, with its legend - Device Details' Graphs and its full screen (#749) - and what happened to the device marked along it (#753).</summary>
public partial class GraphExplorer : UserControl
{
    private GraphEventsViewModel? _events;

    public GraphExplorer()
    {
        InitializeComponent();

        // Tunnelling, so a shift-click on a legend entry is seen before it toggles.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);

        // The markers follow the plot wherever the image is laid out: a resize, full screen, a new graph.
        GraphImage.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
            {
                PlaceEvents();
            }
        };
        EventStrip.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty || e.Property == IsVisibleProperty)
            {
                PlaceEvents();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
            {
                PlaceEvents();
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_events is not null)
        {
            _events.PropertyChanged -= OnEventsPropertyChanged;
        }

        _events = (DataContext as GraphsSectionViewModel)?.Events;
        if (_events is not null)
        {
            _events.PropertyChanged += OnEventsPropertyChanged;
        }

        PlaceEvents();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_events is not null)
        {
            _events.PropertyChanged -= OnEventsPropertyChanged;
            _events = null;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_events is null && (DataContext as GraphsSectionViewModel)?.Events is { } events)
        {
            _events = events;
            _events.PropertyChanged += OnEventsPropertyChanged;
        }

        PlaceEvents();
    }

    private void OnEventsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GraphEventsViewModel.PlotArea))
        {
            PlaceEvents();
        }
    }

    /// <summary>
    /// Where the plot runs, measured from the image as it's drawn, for the markers
    /// under it and the guide line over it. Only the explorer on screen says: the
    /// one hidden behind a full screen would report a graph nobody sees.
    /// </summary>
    private void PlaceEvents()
    {
        if (_events is not { } events || !IsEffectivelyVisible || GraphImage.Bounds.Width <= 0)
        {
            return;
        }

        var area = events.PlotArea;
        var width = GraphImage.Bounds.Width * (area.Right - area.Left);
        foreach (var layer in new Control[] { EventStrip, EventGuide })
        {
            if (GraphImage.TranslatePoint(default, layer) is { } origin)
            {
                GraphEventPanel.SetPlotLeft(layer, origin.X + (GraphImage.Bounds.Width * area.Left));
                GraphEventPanel.SetPlotWidth(layer, width);
            }
        }

        events.PlotWidth = width;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Esc closes a marker's details first, then the list and notes - once nothing nearer has used it.
        if (!e.Handled && e.Key == Key.Escape && _events is { } events)
        {
            if (events.HasSelection)
            {
                events.SelectedMarker = null;
                e.Handled = true;
            }
            else if (events.CanClosePanel)
            {
                events.ClosePanelCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    /// <summary>Shift-clicking a legend entry shows only that series, as the severity pills do.</summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Shift
            && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { DataContext: GraphLegendItemViewModel item } button
            && button.Classes.Contains("legendItem"))
        {
            item.OnlyCommand.Execute(null);
            e.Handled = true;
        }
    }
}
