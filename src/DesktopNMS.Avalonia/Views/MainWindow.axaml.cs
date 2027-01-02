using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel? _viewModel;
    private readonly List<Flyout> _sectionFlyouts = new();

    /// <summary>For the designer.</summary>
    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainViewModel viewModel, ISettingsStore settings)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        WindowPlacementMemory.Attach(this, settings);
        ClampInitialSizeToWorkArea(settings);
        ApplyInitialNavState(viewModel);
        Opened += (_, _) =>
        {
            ClampInitialSizeToWorkArea(settings);
            ApplyInitialNavState(viewModel);
        };
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        // In the tray or minimised, the pages that refresh themselves stop until it's back.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty)
            {
                viewModel.OnWindowVisibilityChanged(IsVisible && WindowState != WindowState.Minimized);
            }
        };

        TitleBarFit.Attach(this, TitleBarContent, left: 19);

        // The menu bar's Help menu on macOS. Windows and Linux have no menu
        // bar here: Help is in the sidebar and the tray's menu.
        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, MacAppMenu.CreateHelpMenu(
                viewModel.SelectHelpTabCommand,
                viewModel.HelpForTabCommand));
        }

        // Ctrl+F (Cmd+F on a Mac) to the showing tab's search box - tunnelling,
        // so it's seen before a focused text box treats it as typing.
        AddHandler(KeyDownEvent, OnFindKeyDown, RoutingStrategies.Tunnel);

        // Narrow, a section's sub-pages open in a flyout to its right on hover (#118).
        foreach (var section in new[] { AlertsSection, DevicesSection, PortsSection, RoutingSection, HealthSection, MapsSection, LogsSection, ServerSection })
        {
            if (FlyoutBase.GetAttachedFlyout(section) is not Flyout flyout)
            {
                continue;
            }

            // The sidebar stays live under an open flyout: the section keeps its
            // highlight and opens its page on a click, and the next section can
            // open its own flyout. A click anywhere else closes it and still acts.
            flyout.OverlayInputPassThroughElement = Rail;
            flyout.OverlayDismissEventPassThrough = true;
            _sectionFlyouts.Add(flyout);

            section.PointerEntered += (_, _) =>
            {
                if (_viewModel is { IsNavExpanded: false } && !flyout.IsOpen)
                {
                    HideSectionFlyouts();
                    flyout.ShowMode = FlyoutShowMode.TransientWithDismissOnPointerMoveAway;
                    FlyoutBase.ShowAttachedFlyout(section);
                }
            };
            section.KeyDown += (_, e) =>
            {
                if (_viewModel is not { IsNavExpanded: false })
                {
                    return;
                }

                if (e.Key is Avalonia.Input.Key.Right or Avalonia.Input.Key.Apps
                    || (e.Key == Avalonia.Input.Key.F10 && e.KeyModifiers == Avalonia.Input.KeyModifiers.Shift))
                {
                    OpenFlyoutForKeyboard(section, flyout);
                    e.Handled = true;
                }
            };
            section.Click += (_, _) => HideSectionFlyouts();

            // Picking a page from the flyout closes it - once the click is done:
            // a button's Click comes before its Command, and closing the flyout
            // there takes the button out of the window, unbinding the Command
            // before it runs.
            if (flyout.Content is Control content)
            {
                content.AddHandler(Button.ClickEvent, (_, _) => Dispatcher.UIThread.Post(flyout.Hide), RoutingStrategies.Bubble);
                content.AddHandler(KeyDownEvent, (_, e) => OnFlyoutKeyDown(section, flyout, content, e), RoutingStrategies.Tunnel);
            }
        }
    }

    private void OnFindKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        // Ctrl+Shift+F (Cmd+Shift+F on macOS): Network Search from anywhere (#57).
        // Ctrl/Cmd+F alone still filters the page you're on.
        if (e.Key == Avalonia.Input.Key.F
            && (e.KeyModifiers == (Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift)
                || e.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift))
            && _viewModel is { ShowNetworkSearchTab: true } searchHost)
        {
            searchHost.OpenNetworkSearch();
            e.Handled = true;
            return;
        }

        if (e.Key != Avalonia.Input.Key.F
            || (e.KeyModifiers != Avalonia.Input.KeyModifiers.Control && e.KeyModifiers != Avalonia.Input.KeyModifiers.Meta)
            || _viewModel is not { } viewModel)
        {
            return;
        }

        Action? focus = viewModel switch
        {
            { IsDevicesTabSelected: true } => DevicesViewControl.FocusSearch,
            { IsHealthTabSelected: true } => HealthViewControl.FocusSearch,
            { IsAlertsTabSelected: true } => AlertsViewControl.FocusSearch,
            { IsGroupsTabSelected: true } => GroupsViewControl.FocusSearch,
            { IsLocationsTabSelected: true } => LocationsViewControl.FocusSearch,
            { IsPortsTabSelected: true } => PortsViewControl.FocusSearch,
            { IsPortGroupsTabSelected: true } => PortGroupsViewControl.FocusSearch,
            { IsBgpTabSelected: true } => BgpViewControl.FocusSearch,
            { IsOspfTabSelected: true } => OspfViewControl.FocusSearch,
            { IsVrfsTabSelected: true } => VrfsViewControl.FocusSearch,
            { IsWirelessTabSelected: true } => WirelessViewControl.FocusSearch,
            { IsBackupsTabSelected: true } => BackupsViewControl.FocusSearch,
            { IsDependenciesTabSelected: true } => DependenciesViewControl.FocusSearch,
            { IsPollerPerformanceTabSelected: true } => PollerPerformanceViewControl.FocusSearch,
            { IsNeighboursTabSelected: true } => NeighboursViewControl.FocusSearch,
            { IsNetworkMapTabSelected: true } => NetworkMapViewControl.FocusSearch,
            { IsGeoMapTabSelected: true } => GeoMapViewControl.FocusSearch,
            { IsDependencyMapTabSelected: true } => DependencyMapViewControl.FocusSearch,
            { IsLogsFamilyTabSelected: true } => LogsViewControl.FocusSearch,
            { IsNetworkSearchTabSelected: true } => NetworkSearchViewControl.FocusPageFilter,
            { IsHelpTabSelected: true } => HelpViewControl.FocusSearch,

            // The Dashboard has no search box yet.
            _ => null,
        };

        if (focus is not null)
        {
            focus();
            e.Handled = true;
        }
    }

    private void ClampInitialSizeToWorkArea(ISettingsStore settings)
    {
        if (WindowState == WindowState.Maximized || settings.Current.WindowPlacements.ContainsKey(nameof(MainWindow)))
        {
            return;
        }

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.Scaling <= 0)
        {
            return;
        }

        var maxW = Math.Max(MinWidth, screen.WorkingArea.Width / screen.Scaling);
        var maxH = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling);
        if (Width > maxW)
        {
            Width = maxW;
        }

        if (Height > maxH)
        {
            Height = maxH;
        }
    }

    private void ApplyInitialNavState(MainViewModel viewModel)
    {
        var effectiveWidth = Bounds.Width > 0
            ? Bounds.Width
            : WindowState == WindowState.Maximized
              && (Screens.ScreenFromWindow(this) ?? Screens.Primary) is { Scaling: > 0 } screen
                ? screen.WorkingArea.Width / screen.Scaling
                : Width;
        viewModel.ApplyInitialNavState(effectiveWidth);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsNavExpanded) && _viewModel is { IsNavExpanded: true })
        {
            HideSectionFlyouts();
        }
    }

    private void OpenFlyoutForKeyboard(Button section, Flyout flyout)
    {
        HideSectionFlyouts();
        flyout.ShowMode = FlyoutShowMode.Standard;
        FlyoutBase.ShowAttachedFlyout(section);

        if (flyout.Content is Control content)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var first = content.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
                first?.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private static void OnFlyoutKeyDown(Button section, Flyout flyout, Control content, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.Left)
        {
            flyout.Hide();
            section.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key is Avalonia.Input.Key.Down or Avalonia.Input.Key.Up)
        {
            var buttons = content.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled)
                .ToList();
            if (buttons.Count == 0)
            {
                return;
            }

            var currentIndex = buttons.FindIndex(b => b.IsFocused);
            var delta = e.Key == Avalonia.Input.Key.Down ? 1 : -1;
            var nextIndex = currentIndex < 0
                ? (delta > 0 ? 0 : buttons.Count - 1)
                : (currentIndex + delta + buttons.Count) % buttons.Count;
            buttons[nextIndex].Focus();
            e.Handled = true;
        }
    }

    private void HideSectionFlyouts()
    {
        foreach (var flyout in _sectionFlyouts.Where(f => f.IsOpen))
        {
            flyout.Hide();
        }
    }
}
