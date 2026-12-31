using Avalonia.Controls;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// The menu that shows and hides a table's columns (#40), shared so every table that
/// offers it does so the same way. <see cref="GridLayoutMemory"/> remembers the choice.
/// </summary>
public static class ColumnsMenu
{
    /// <summary>Built fresh each time from the table's own columns; one with no heading, such as Devices' pin, isn't listed.</summary>
    public static void Open(DataGrid grid, Control anchor)
    {
        var named = grid.Columns.Where(c => c.Header is string { Length: > 0 }).ToList();
        var items = new List<MenuItem>();
        foreach (var column in named)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = (string)column.Header! },
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = column.IsVisible,
            };

            item.Click += (_, _) =>
            {
                // Never hide the last column showing.
                if (!column.IsVisible || named.Count(c => c.IsVisible) > 1)
                {
                    column.IsVisible = !column.IsVisible;
                }

                item.IsChecked = column.IsVisible;
            };

            items.Add(item);
        }

        new ContextMenu { ItemsSource = items }.Open(anchor);
    }
}
