using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>The list in a flyout to choose a comparison's device from - see <see cref="BackupDevicePickerViewModel"/>.</summary>
public partial class BackupDevicePicker : UserControl
{
    public BackupDevicePicker()
    {
        InitializeComponent();
        DevicesList.AddHandler(TappedEvent, OnTapped);
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>A device was chosen, so the flyout can close.</summary>
    public event EventHandler? Chosen;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as BackupDevicePickerViewModel)?.Refresh();
        Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Loaded);
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is BackupItemViewModel device)
        {
            Choose(device);
        }
    }

    /// <summary>Enter takes the highlighted device, or the only one left; Down moves from the search into the list.</summary>
    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not BackupDevicePickerViewModel picker)
        {
            return;
        }

        if (e.Key == Key.Enter && (DevicesList.SelectedItem as BackupItemViewModel ?? (picker.Devices.Count == 1 ? picker.Devices[0] : null)) is { } device)
        {
            e.Handled = true;
            Choose(device);
        }
        else if (e.Key == Key.Down && SearchBox.IsFocused && picker.Devices.Count > 0)
        {
            e.Handled = true;
            DevicesList.SelectedIndex = 0;
            DevicesList.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional);
        }
    }

    private void Choose(BackupItemViewModel device)
    {
        // Closed first, so the keyboard goes back to the button before what's under it changes.
        // Closing takes the data context away, so it's kept.
        var picker = DataContext as BackupDevicePickerViewModel;
        Chosen?.Invoke(this, EventArgs.Empty);
        picker?.Choose(device);
    }
}
