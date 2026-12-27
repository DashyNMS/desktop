using Avalonia.Controls;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Intelligence;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// Opens a custom map's right-click menu (#784) from the data the view model
/// supplies, so every place a map is shown gets the same themed menu: a
/// node's or link's actions, or the map's own (fit, zoom and Edit map) on
/// empty space.
/// </summary>
public static class CustomMapMenus
{
    /// <param name="subject">What was hit, for "Ask Intelligence" (#331); null for empty space.</param>
    /// <param name="editMap">"Edit map" for the map's own menu; null where the map can't be edited from there.</param>
    public static void Open(CustomMapCanvas canvas, CustomMapHit hit, IReadOnlyList<CustomMapMenuItem> items, Action? editMap, object? subject = null)
    {
        if (hit.IsEmpty)
        {
            var own = new List<CustomMapMenuItem>
            {
                new("Fit map", () => canvas.FitToView()),
                new("Zoom in", () => canvas.ZoomBy(1.25)),
                new("Zoom out", () => canvas.ZoomBy(0.8)),
                new("Actual size", canvas.ActualSize),
            };

            if (editMap is not null)
            {
                own.Add(CustomMapMenuItem.Separator);
                own.Add(new("Edit map", editMap));
            }

            items = own;
        }

        var ask = IntelligenceObjectMenu.ItemFor(canvas, subject);
        if (items.Count == 0 && ask is null)
        {
            return;
        }

        var menu = new ContextMenu();
        if (ask is not null) menu.Items.Add(ask);
        foreach (var item in items)
        {
            if (item.IsSeparator)
            {
                menu.Items.Add(new Separator());
                continue;
            }

            var run = item.Run!;
            var entry = new MenuItem { Header = item.Header };
            entry.Click += (_, _) => run();
            menu.Items.Add(entry);
        }

        // Dropped once closed, so the next right-click builds a fresh one for whatever's under it.
        menu.Closed += (_, _) => canvas.ContextMenu = null;
        canvas.ContextMenu = menu;
        menu.Open(canvas);
    }
}
