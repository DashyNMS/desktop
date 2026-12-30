using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #673: Dashboard page header and freshness line,
/// labelled Edit dashboard action, responsive widget column widths with 20 px
/// side gutters at 1280/1920/2560 px (rail collapsed and expanded), accessible
/// names on every icon/widget control, empty-state CTAs and >= 12 px typography.
/// </summary>
public sealed class DashboardViewTests
{
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(24)]
    [InlineData(100)]
    public void Honeycomb_fits_the_entire_page_and_scales_with_the_widget(int count)
    {
        var panel = new HoneycombPanel();
        for (var index = 0; index < count; index++) panel.Children.Add(new Border());
        double Fit(int width, int height)
        {
            panel.Measure(new Size(width, height));
            panel.Arrange(new Rect(0, 0, width, height));
            foreach (var child in panel.Children)
            {
                Assert.InRange(child.Bounds.Left, -0.01, width);
                Assert.InRange(child.Bounds.Top, -0.01, height);
                Assert.InRange(child.Bounds.Right, 0, width + 0.01);
                Assert.InRange(child.Bounds.Bottom, 0, height + 0.01);
            }
            return panel.Children[0].Bounds.Width;
        }
        var small = Fit(340, 320);
        Assert.True(small > 0);
        Assert.InRange(Fit(680, 640), small * 2 - 1, small * 2 + 1);
        Fit(800, 100);
        Fit(100, 800);
    }

    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, double width = 1280, double height = 800, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            Content = content,
        };
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return window;
    }

    [AvaloniaFact]
    public void Honeycomb_navigation_reaches_last_reading_without_scrolling()
    {
        var view = new CustomWidgetView();
        var rows = Enumerable.Range(1, 24).Select(id => new CustomWidgetRow($"Switch {id}", "Up", null, DeviceId: id)).ToArray();
        Assert.IsType<Grid>(view.Content).DataContext = new CustomWidgetDisplay("", "honeycomb", "devices", "status", rows.Length, rows);
        var window = HostWithTheme(view, 350, 320);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var panel = view.GetVisualDescendants().OfType<HoneycombPanel>().Single();
            Assert.Null(panel.FindAncestorOfType<ScrollViewer>());
            var buttons = panel.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(rows.Length, buttons.Length);
            using var harness = CreateDashboard(DemoWidgets());
            foreach (var button in buttons) button.Command = harness.ViewModel.OpenDeviceDetailsCommand;
            buttons.First().Focus();
            Assert.True(buttons.First().IsFocused);
            buttons.First().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
            Assert.True(buttons.Last().IsFocused);
            Assert.True(buttons.Last().IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Counts_rings_and_alert_rows_animate_a_change_but_not_the_first_load_or_while_paused()
    {
        ReducedMotion.Override = false;
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            harness.Poll(up: 3, down: 1, alerts: 2);
            Settle();
            var rows = view.GetVisualDescendants().OfType<RowMotionLayer>().Single();
            var rings = view.GetVisualDescendants().OfType<RingArc>().ToList();
            var counts = view.GetVisualDescendants().OfType<CountText>().ToList();
            Assert.NotEmpty(rings);
            Assert.False(rows.IsMoving);
            Assert.All(rings, r => Assert.Equal(r.Fraction, r.ShownFraction));
            Assert.All(counts, c => Assert.Equal(c.Text, c.ShownText));

            harness.Poll(up: 1, down: 3, alerts: 5);
            Settle();
            Assert.True(rows.IsMoving);
            Assert.Contains(rings, r => r.Fraction != r.ShownFraction);
            Assert.Contains(counts, c => c.Text != c.ShownText);

            for (var i = 0; i < 200 && rows.IsMoving; i++)
            {
                await Task.Delay(10);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }

            Assert.All(rings, r => Assert.Equal(r.Fraction, r.ShownFraction, 6));
            Assert.All(counts, c => Assert.Equal(c.Text, c.ShownText));

            harness.ViewModel.PauseAnimations = true;
            Settle();
            Assert.True(Motion.GetIsPaused(rows));
            harness.Poll(up: 4, down: 0, alerts: 1);
            Settle();
            Assert.False(rows.IsMoving);
            Assert.All(rings, r => Assert.Equal(r.Fraction, r.ShownFraction));
            Assert.All(counts, c => Assert.Equal(c.Text, c.ShownText));
        }
        finally { window.Close(); }

        void Settle()
        {
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
            window.UpdateLayout();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pause_the_system_asked_for_ends_with_it_but_a_chosen_one_stays(bool chosen)
    {
        ReducedMotion.Override = true;
        using var harness = CreateDashboard(DemoWidgets());
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1440, 900);
        var other = new Window();
        window.Show();
        try
        {
            Assert.True(vm.PauseAnimations);
            Assert.False(Motion.GetIsPaused(view));
            if (chosen)
            {
                vm.PauseAnimations = false;
                vm.PauseAnimations = true;
            }

            other.Show();
            other.Activate();
            ReducedMotion.Override = false;
            window.Activate();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(chosen, vm.PauseAnimations);
            Assert.Equal(chosen, Motion.GetIsPaused(view));
        }
        finally
        {
            ReducedMotion.Override = false;
            other.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Builder_opens_from_the_picker_and_cancel_keeps_the_layout()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1000, 720);
        window.Show();
        try
        {
            var before = vm.Widgets.ToArray();
            vm.EditCommand.Execute(null);
            vm.AddWidgetCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.FindControl<Button>("AskDashboardButton")!.IsEffectivelyVisible);
            var manual = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CreateWidgetButton");
            Assert.NotNull(manual.Command);
            manual.Command.Execute(manual.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            var builder = Assert.IsType<DashboardBuilderViewModel>(vm.Builder);
            Assert.False(builder.CanAsk);
            Assert.False(builder.CanSwitch);
            Assert.False(vm.IsWidgetPickerOpen);
            var title = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "TitleBox");
            Assert.True(title.IsEffectivelyVisible);
            title.Text = "Edge devices";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Edge devices", builder.Selected?.Title);
            Assert.True(builder.PreviewChanged);
            builder.RefreshPreviewCommand.Execute(null);
            Assert.False(builder.PreviewChanged);
            var controls = view.GetVisualDescendants().OfType<ComboBox>().Where(box => box.IsEffectivelyVisible).ToList();
            var field = controls.Single(box => box.SelectedItem as string == "status");
            var condition = controls.Single(box => box.SelectedItem as string == "any");
            field.SelectedItem = "uptime";
            Dispatcher.UIThread.RunJobs();
            condition.SelectedItem = ">";
            Assert.Equal(">", builder.Selected!.Operator);
            field.SelectedItem = "name";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("any", condition.SelectedItem);
            Assert.DoesNotContain(">", condition.Items.Cast<string>());
            builder.CloseCommand.Execute(null);
            Assert.False(vm.IsBuilderOpen);
            Assert.Equal(before, vm.Widgets.ToArray());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DashboardView_shows_page_header_freshness_and_labelled_edit_button()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var title = view.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(tb => tb.Classes.Contains("pageTitle"));
            Assert.NotNull(title);
            Assert.Equal("Dashboard", title.Text);

            var freshness = view.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "FreshnessTextBlock");
            Assert.Contains("refreshes every", freshness.Text);

            var editButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EditDashboardButton");
            Assert.Equal("Edit dashboard", AutomationProperties.GetName(editButton));
            Assert.Contains(
                editButton.GetVisualDescendants().OfType<TextBlock>(),
                tb => tb.Text == "Edit dashboard");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280 - 57, 800)]   // 1280x800, rail collapsed
    [InlineData(1280 - 208, 800)]  // 1280x800, rail expanded
    [InlineData(1920 - 57, 1080)]  // 1920x1080, rail collapsed
    [InlineData(1920 - 208, 1080)] // 1920x1080, rail expanded
    [InlineData(2560 - 57, 1440)]  // 2560x1440, rail collapsed
    [InlineData(2560 - 208, 1440)] // 2560x1440, rail expanded
    public void Dashboard_widgets_never_clip_and_keep_side_gutters_at_every_width(double viewWidth, double viewHeight)
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, viewWidth, viewHeight);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CanvasScroll");
            var host = view.GetVisualDescendants().OfType<ItemsControl>().Single(ic => ic.Name == "WidgetsHost");
            var canvas = Assert.IsType<Canvas>(host.ItemsPanelRoot);

            var maxRight = 0.0;
            var minLeft = double.MaxValue;
            foreach (var widget in harness.ViewModel.Widgets)
            {
                var container = host.ContainerFromItem(widget);
                Assert.NotNull(container);
                var left = Canvas.GetLeft(container);
                var right = left + container.Bounds.Width;
                minLeft = Math.Min(minLeft, left);
                maxRight = Math.Max(maxRight, right);
            }

            // Left/right border padding (14 px) + widget chrome margin (6 px) = 20 px visual gutter.
            // No widget may exceed the available viewport width inside the 14 px gutters.
            var availableWidth = scroll.Viewport.Width - 28;
            Assert.True(minLeft >= 0, $"Expected widgets to start at >= 0, got {minLeft:F1}.");
            Assert.True(maxRight <= availableWidth + 1.0,
                $"Rightmost widget edge ({maxRight:F1}) clipped past available width ({availableWidth:F1}) at view {viewWidth}x{viewHeight} (CellWidth={view.CellWidth:F2}).");
            Assert.True(canvas.Width <= availableWidth + 1.0,
                $"Canvas width ({canvas.Width:F1}) overflowed available width ({availableWidth:F1}) at view {viewWidth}x{viewHeight}.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Dashboard_title_switches_dashboards_and_renames_in_place()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var switcher = view.FindControl<Button>("DashboardSwitcherButton")!;
            var nameBox = view.FindControl<TextBox>("DashboardNameBox")!;
            var more = view.FindControl<Button>("DashboardMoreButton")!;
            Assert.Equal("Dashboard, switch dashboard", AutomationProperties.GetName(switcher));
            Assert.Equal("More for Dashboard", AutomationProperties.GetName(more));
            Assert.False(nameBox.IsEffectivelyVisible);

            harness.ViewModel.NewDashboardCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(nameBox.IsEffectivelyVisible);
            Assert.False(switcher.IsVisible);

            harness.ViewModel.FinishRenamingDashboard(keep: true);
            Dispatcher.UIThread.RunJobs();

            var title = switcher.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Classes.Contains("pageTitle"));
            Assert.Equal("Dashboard 2", title.Text);
            Assert.True(view.FindControl<EmptyState>("EmptyDashboardState")!.IsEffectivelyVisible);
            Assert.False(view.FindControl<Button>("DescribeDashboardButton")!.IsEffectivelyVisible);
            Assert.Equal(2, harness.ViewModel.DashboardChoices.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DashboardView_every_interactive_control_has_an_accessible_name()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                if (!button.IsEffectivelyVisible || button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed Button (Name='{button.Name}', Classes='{string.Join(" ", button.Classes)}') in DashboardView.");
            }

            foreach (var toggle in view.GetVisualDescendants().OfType<ToggleButton>())
            {
                if (!toggle.IsEffectivelyVisible)
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(toggle);
                Assert.False(string.IsNullOrWhiteSpace(autoName),
                    $"Unnamed ToggleButton (Name='{toggle.Name}', Classes='{string.Join(" ", toggle.Classes)}') in DashboardView.");
            }

            foreach (var combo in view.GetVisualDescendants().OfType<ComboBox>())
            {
                if (!combo.IsEffectivelyVisible)
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(combo);
                Assert.False(string.IsNullOrWhiteSpace(autoName),
                    $"Unnamed ComboBox (Name='{combo.Name}') in DashboardView.");
            }

            // Every widget More button is named "More for <widget>".
            var moreButtons = view.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("more")).ToList();
            Assert.Equal(harness.ViewModel.Widgets.Count, moreButtons.Count);
            foreach (var more in moreButtons)
            {
                var name = AutomationProperties.GetName(more);
                Assert.StartsWith("More for ", name);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EmptyState_renders_meta_and_invokes_single_action_command()
    {
        var clicked = false;
        var empty = new EmptyState
        {
            Title = "No pinned devices",
            Hint = "Pin a device from the Devices page to keep it here.",
            Meta = "Last checked 12:04:31",
            ActionText = "Go to Devices",
            ActionCommand = new RelayCommand(() => clicked = true),
        };

        var window = HostWithTheme(empty, 400, 300);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(empty.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "Last checked 12:04:31");
            var cta = empty.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Go to Devices"));
            Assert.True(cta.IsVisible);
            cta.Command!.Execute(null);
            Assert.True(clicked);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void DashboardView_and_EmptyState_xaml_contain_no_text_below_12px()
    {
        var viewsDir = FindViewsFolder();
        foreach (var file in new[] { "DashboardView.axaml", "EmptyState.axaml", "WidgetPickerDrawer.axaml" })
        {
            var doc = XDocument.Load(Path.Combine(viewsDir, file));
            var tooSmall = doc.Descendants()
                .Where(e => e.Name.LocalName is "TextBlock" or "Run" or "TextBox" or "Button" or "ToggleButton" or "RadioButton" or "CheckBox")
                .Where(e => double.TryParse((string?)e.Attribute("FontSize"), out var size) && size < 12)
                .ToList();
            Assert.Empty(tooSmall);
        }
    }

    [AvaloniaFact]
    public void EditMode_labels_all_toolbar_buttons_and_wraps_instruction_hint()
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1280 - 208, 800);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            foreach (var (name, expectedLabel) in new[]
            {
                ("AddWidgetsEditButton", "Add widgets"),
                ("ArrangeEditButton", "Arrange"),
                ("UndoEditButton", "Undo"),
            })
            {
                var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(button.IsEffectivelyVisible);
                Assert.Equal(expectedLabel, AutomationProperties.GetName(button));
                Assert.Contains(
                    button.GetVisualDescendants().OfType<TextBlock>(),
                    tb => tb.Text == expectedLabel);
            }

            var arrangeButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArrangeEditButton");
            var flyout = Assert.IsType<Flyout>(arrangeButton.Flyout);
            var menuContent = Assert.IsAssignableFrom<Panel>(flyout.Content);
            var menuButtons = menuContent.Children.OfType<Button>().ToArray();
            Assert.Equal(["TidyUpEditButton", "FitToCanvasEditButton"], menuButtons.Select(b => b.Name ?? "").ToArray());

            var hint = view.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "EditBannerHint");
            Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);
            Assert.Equal(600, hint.MaxWidth);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280 - 57, 800)]
    [InlineData(1280 - 208, 800)]
    [InlineData(1920 - 57, 1080)]
    [InlineData(1920 - 208, 1080)]
    public void WidgetPickerDrawer_sits_beside_grid_never_covering_it_and_resets_scroll(double viewWidth, double viewHeight)
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        harness.ViewModel.AddWidgetCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, viewWidth, viewHeight);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var canvasScroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CanvasScroll");
            var drawer = view.GetVisualDescendants().OfType<WidgetPickerDrawer>().Single();
            Assert.True(drawer.IsEffectivelyVisible);
            Assert.Equal(480, drawer.Bounds.Width, 1);

            // Drawer sits beside the grid in Grid.Column=1; it must not overlap CanvasScroll.
            var scrollOrigin = canvasScroll.TranslatePoint(default, view)!.Value;
            var drawerOrigin = drawer.TranslatePoint(default, view)!.Value;
            Assert.True(scrollOrigin.X + canvasScroll.Bounds.Width <= drawerOrigin.X + 0.5,
                $"Drawer (left={drawerOrigin.X:F1}) overlapped CanvasScroll (right={scrollOrigin.X + canvasScroll.Bounds.Width:F1}).");
            Assert.True(canvasScroll.Bounds.Width > 400,
                $"Expected grid to remain visible beside drawer, got width {canvasScroll.Bounds.Width:F1}.");

            // Scroll starts at the top and resets to 0 from a nonzero offset on filter change.
            var widgetList = drawer.GetVisualDescendants().OfType<ListBox>().Single(lb => lb.Name == "WidgetList");
            var listScroll = widgetList.Scroll as ScrollViewer ?? widgetList.FindDescendantOfType<ScrollViewer>();
            Assert.NotNull(listScroll);
            Assert.Equal(0, listScroll!.Offset.Y, 0.5);
            listScroll.Offset = new Vector(0, 120);
            harness.ViewModel.WidgetPicker!.SearchText = "top";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, listScroll.Offset.Y, 0.5);
            harness.ViewModel.WidgetPicker!.SearchText = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(harness.ViewModel.WidgetPicker!.Widgets.Count, widgetList.ItemCount);

            // Disabled cards must not dim with opacity.
            foreach (var item in widgetList.GetVisualDescendants().OfType<ListBoxItem>())
            {
                Assert.Equal(1.0, item.Opacity, 0.01);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WidgetPickerDrawer_slides_beside_the_grid_and_out_again_with_its_cards()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var vm = harness.ViewModel;
        vm.EditCommand.Execute(null);
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var canvas = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CanvasScroll");
            var panel = view.GetVisualDescendants().OfType<SlidingPanel>().Single(p => p.Name == "WidgetPickerPanel");
            var drawer = (WidgetPickerDrawer)panel.Child!;
            Assert.False(drawer.IsVisible);

            var part = await SlideAsync(() => vm.AddWidgetCommand.Execute(null), 480);
            Assert.InRange(part, 1, 479);
            Assert.True(drawer.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox").IsFocused);

            var picker = vm.WidgetPicker!;
            var create = drawer.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Create widget");
            Assert.True(create.IsEffectivelyEnabled);
            part = await SlideAsync(vm.CloseWidgetPicker, 0);
            Assert.False(create.IsEffectivelyEnabled);
            Assert.InRange(part, 1, 479);
            Assert.False(drawer.IsVisible);
            Assert.True(view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddWidgetsEditButton").IsFocused);

            // Quick toggling, here part-way through, ends where it was last asked to.
            vm.AddWidgetCommand.Execute(null);
            Assert.NotSame(picker, drawer.DataContext);
            await FrameAsync();
            await FrameAsync();
            vm.CloseWidgetPicker();
            await FrameAsync();
            await SlideAsync(() => vm.AddWidgetCommand.Execute(null), 480);
            Assert.Same(vm.WidgetPicker, drawer.DataContext);

            // Leaving edit mode closes it too.
            await SlideAsync(() => vm.DoneCommand.Execute(null), 0);

            async Task<double> SlideAsync(Action act, double end)
            {
                act();
                var between = 0d;
                for (var i = 0; i < 200 && (i < 2 || panel.Bounds.Width != end); i++)
                {
                    await FrameAsync();
                    if (panel.Bounds.Width is > 0 and < 480) between = panel.Bounds.Width;
                    if (panel.Bounds.Width > 0)
                    {
                        Assert.True(canvas.Bounds.Right <= panel.Bounds.X + 0.5, "The drawer covered the grid.");
                        Assert.NotNull(drawer.DataContext);
                        Assert.True(drawer.IsEffectivelyEnabled);
                    }
                }

                Assert.Equal(end, panel.Bounds.Width);
                return between;
            }

            async Task FrameAsync()
            {
                await Task.Delay(10);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                view.UpdateLayout();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WidgetPickerDrawer_opens_and_closes_at_once_with_reduced_motion()
    {
        ReducedMotion.Override = true;
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            var panel = view.GetVisualDescendants().OfType<SlidingPanel>().Single(p => p.Name == "WidgetPickerPanel");
            harness.ViewModel.AddWidgetCommand.Execute(null);
            view.UpdateLayout();
            Assert.Equal(480, panel.Bounds.Width);

            harness.ViewModel.CloseWidgetPicker();
            view.UpdateLayout();
            Assert.Equal(0, panel.Bounds.Width);
            Assert.False(panel.Child!.IsVisible);
        }
        finally
        {
            ReducedMotion.Override = false;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WidgetPickerDrawer_updates_count_aware_primary_button_and_accessible_names()
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        harness.ViewModel.AddWidgetCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var drawer = view.GetVisualDescendants().OfType<WidgetPickerDrawer>().Single();
            var addButton = drawer.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddButton");
            var chosenSummary = drawer.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "ChosenSummaryText");

            Assert.Equal("Add widgets", addButton.Content);
            Assert.Equal("Select widgets to add", chosenSummary.Text);
            Assert.False(addButton.IsEffectivelyEnabled);

            var picker = harness.ViewModel.WidgetPicker!;
            var available = picker.Widgets.Where(w => w.IsAvailable).Take(2).ToList();
            picker.Toggle(available[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Add 1 widget", addButton.Content);
            Assert.Equal("1 selected", chosenSummary.Text);
            Assert.True(addButton.IsEffectivelyEnabled);

            picker.Toggle(available[1]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Add 2 widgets", addButton.Content);
            Assert.Equal("2 selected", chosenSummary.Text);

            // Every visible button and search box in the drawer has an accessible name or label.
            foreach (var button in drawer.GetVisualDescendants().OfType<Button>())
            {
                if (!button.IsEffectivelyVisible || button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed Button (Name='{button.Name}') in WidgetPickerDrawer.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Single_widget_builder_docks_beside_a_usable_dashboard_and_animates_only_its_slot()
    {
        var reply = new PendingReply("""{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"Alert totals","width":12,"height":6}]}""");
        using var harness = CreateDashboard(DemoWidgets().Take(3).ToList(), reply);
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1600, 960);
        window.Show();
        try
        {
            vm.EditCommand.Execute(null);
            vm.OpenBuilderCommand.Execute("widget");
            Dispatcher.UIThread.RunJobs();
            var panel = view.FindControl<DashboardBuilderView>("BuilderPanel")!;
            var hexField = view.FindControl<GenerationField>("HexField")!;
            var widgets = view.FindControl<ItemsControl>("WidgetsHost")!;
            Assert.True(panel.IsEffectivelyVisible);
            Assert.False(view.FindControl<DashboardBuilderView>("BuilderView")!.IsEffectivelyVisible);
            Assert.True(widgets.IsEffectivelyEnabled);

            vm.Builder!.Request = "Alert totals";
            vm.Builder.AskCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(hexField.IsVisible);
            Assert.True(widgets.IsEffectivelyEnabled);
            var layer = view.FindControl<ItemsControl>("ProposalLayer")!;
            var slot = Assert.Single(layer.GetRealizedContainers());
            Assert.Contains(slot.GetVisualDescendants().OfType<GenerationField>(), field => field.IsEffectivelyVisible);
            Assert.True(panel.FindControl<TextBox>("RequestBox")!.IsEffectivelyEnabled);
            Assert.Equal("Stop request", panel.FindControl<Button>("CloseButton")!.Content);
            vm.PauseAnimations = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(slot.Transitions);
            Assert.True(panel.FindControl<Button>("CloseButton")!.IsEffectivelyVisible);

            reply.Pending.SetResult(reply.Json);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(slot.GetVisualDescendants().OfType<GenerationField>(), field => field.IsEffectivelyVisible);
            var actions = slot.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).Select(button => button.Content).OfType<string>().ToArray();
            Assert.Equal(new[] { "Refine", "Edit" }, actions);
            Assert.True(panel.FindControl<Button>("CloseButton")!.IsEffectivelyVisible);
            Assert.Equal("Add widget", panel.FindControl<Button>("ConfirmButton")!.Content);
            vm.PauseAnimations = false;
            Assert.NotNull(slot.Transitions);

            widgets.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.True(vm.IsBuilderOpen);
            panel.FindControl<TextBox>("RequestBox")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(vm.IsBuilderOpen);
            Assert.Equal(3, vm.Widgets.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void First_generation_reveals_at_the_real_widget_frames_or_shows_them_at_once_when_paused(bool paused)
    {
        var reply = new PendingReply("""{"mode":"edit","changes":[{"kind":"Alerts"},{"kind":"DeviceStatus"},{"kind":"AlertsGauge"}]}""");
        using var harness = CreateDashboard([], reply);
        var vm = harness.ViewModel;
        vm.PauseAnimations = paused;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1600, 960);
        window.Show();
        try
        {
            vm.OpenBuilderCommand.Execute("dashboard");
            vm.Builder!.Request = "Fleet overview";
            vm.Builder.AskCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var hexField = view.FindControl<GenerationField>("HexField")!;
            Assert.True(hexField.IsVisible);
            Assert.True(view.FindControl<Button>("StopGeneration")!.IsEffectivelyVisible);

            reply.Pending.SetResult(reply.Json);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, vm.Widgets.Count);
            Assert.Contains("Added 3 widgets", view.FindControl<TextBlock>("GenerationAnnouncement")!.Text);
            if (paused)
            {
                Assert.False(hexField.IsVisible);
                return;
            }

            Assert.True(hexField.IsRevealing);
            var host = view.FindControl<ItemsControl>("WidgetsHost")!;
            var expected = vm.Widgets.Select(widget =>
            {
                var chrome = host.ContainerFromItem(widget)!.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("chrome"));
                return (new Rect(chrome.TranslatePoint(default, hexField)!.Value, chrome.Bounds.Size), widget.Title);
            });
            Assert.Equal(expected, hexField.RevealFrames);
            vm.UndoCommand.Execute(null);
            Assert.Empty(vm.Widgets);
            Assert.False(hexField.IsRevealing);
            Assert.False(hexField.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Single_widget_builder_lets_tab_leave_keeps_its_own_mode_highlight_and_previews_built_ins_inertly()
    {
        var reply = new PendingReply("""{"mode":"edit","changes":[{"kind":"Alerts","title":"Alerts preview","width":12,"height":6}]}""");
        using var harness = CreateDashboard(DemoWidgets().Take(2).ToList(), reply);
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1600, 960);
        window.Show();
        try
        {
            vm.OpenBuilderCommand.Execute("widget");
            Dispatcher.UIThread.RunJobs();
            var dock = view.FindControl<Border>("BuilderDock")!;
            var panel = view.FindControl<DashboardBuilderView>("BuilderPanel")!;
            var dialog = view.FindControl<DashboardBuilderView>("BuilderView")!;
            Assert.Equal(KeyboardNavigationMode.Continue, KeyboardNavigation.GetTabNavigation(dock));
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation((InputElement)dialog.Parent!));
            Assert.Equal(460, dock.Width);

            // Both views are mounted on the same builder; each keeps its own highlighted mode.
            Assert.True(panel.FindControl<RadioButton>("DescribeMode")!.IsChecked);
            Assert.True(dialog.FindControl<RadioButton>("DescribeMode")!.IsChecked);
            vm.Builder!.BuildCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.FindControl<RadioButton>("BuildMode")!.IsChecked);
            Assert.False(panel.FindControl<RadioButton>("DescribeMode")!.IsChecked);
            vm.Builder.DescribeCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.FindControl<RadioButton>("DescribeMode")!.IsChecked);

            vm.Builder.Request = "Alerts";
            vm.Builder.AskCommand.Execute(null);
            reply.Pending.SetResult(reply.Json);
            Dispatcher.UIThread.RunJobs();
            var slot = Assert.Single(view.FindControl<ItemsControl>("ProposalLayer")!.GetRealizedContainers());
            var preview = slot.GetVisualDescendants().OfType<ContentControl>().Single(control => control.Classes.Contains("builtin"));
            Assert.All(preview.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.Focusable || button.IsHitTestVisible));

            window.Width = 900;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(360, dock.Width);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Replacement_actions_stay_in_view_when_the_widget_extends_below_the_viewport()
    {
        var target = new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "", 18).Create("Device states");
        (target.Row, target.ColumnSpan, target.RowSpan) = (8, 20, 8);
        using var harness = CreateDashboard([.. DemoWidgets().Take(3), target], new PendingReply("{}"));
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 900, 640);
        window.Show();
        try
        {
            vm.SetUp(vm.Widgets.Single(widget => widget.Title == "Device states"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.Builder!.PreviewOnCanvas);
            var panel = view.FindControl<DashboardBuilderView>("BuilderPanel")!;
            foreach (var name in new[] { "CloseButton", "ConfirmButton" })
            {
                var button = panel.FindControl<Button>(name)!;
                Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                var bounds = new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size);
                Assert.True(new Rect(window.ClientSize).Contains(bounds));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Applying_a_wider_widget_keeps_the_preview_scale_until_resize()
    {
        var target = new CustomWidgetDefinition("devices", "table", "status", "any", "", "", "", "", 10).Create("Devices");
        (target.ColumnSpan, target.RowSpan) = (12, 8);
        using var harness = CreateDashboard([target], new PendingReply("{}"));
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1000, 800);
        window.Show();
        try
        {
            vm.SetUp(Assert.Single(vm.Widgets));
            Dispatcher.UIThread.RunJobs();
            var scale = view.CellWidth;
            vm.Builder!.Selected!.Model.ColumnSpan = 60;
            vm.Builder.RefreshPreviewCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(60, Assert.Single(vm.Builder.Slots).ColumnSpan);
            Assert.Equal(scale, view.CellWidth);
            vm.Builder.ApplyCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(60, Assert.Single(vm.Widgets).ColumnSpan);
            Assert.Equal(scale, view.CellWidth);
            window.Width = 850;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.CellWidth < scale);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Review_slots_extend_the_canvas_without_moving_widgets_and_leave_the_editor_room()
    {
        var reply = new PendingReply("""{"mode":"edit","changes":[{"kind":"TopInterfaces","title":"Busiest ports","width":30,"height":16}]}""");
        using var harness = CreateDashboard(DemoWidgets(), reply);
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1600, 560);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var canvas = (Canvas)view.FindControl<ItemsControl>("WidgetsHost")!.ItemsPanelRoot!;
            var columns = vm.Widgets.Select(widget => widget.Column).ToArray();
            vm.EditCommand.Execute(null);
            vm.OpenBuilderCommand.Execute("dashboard");
            vm.Builder!.Request = "Totals";
            vm.Builder.AskCommand.Execute(null);
            reply.Pending.SetResult(reply.Json);
            Dispatcher.UIThread.RunJobs();

            var dock = view.FindControl<Border>("BuilderDock")!;
            Assert.True(dock.IsEffectivelyVisible);
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(dock));
            var slot = Assert.Single(vm.Builder.Slots);
            var cellWidth = view.CellWidth;
            var extended = canvas.Height;
            Assert.True(extended >= (slot.Row + slot.RowSpan) * DashboardWidget.CellSize);

            // Unchecking the change takes its slot, and the extra scroll room, away; widgets stay put throughout.
            vm.Builder.Drafts[0].Included = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.Builder.Slots);
            Assert.True(canvas.Height < extended);
            Assert.Equal(cellWidth, view.CellWidth);
            vm.Builder.Drafts[0].Included = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(extended, canvas.Height);
            Assert.Equal(columns, vm.Widgets.Select(widget => widget.Column));

            var panel = view.FindControl<DashboardBuilderView>("BuilderPanel")!;
            var scroll = panel.FindControl<ScrollViewer>("DockScroll")!;
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(panel.FindControl<ScrollViewer>("Editor")!.Bounds.Height > 0);
            Assert.True(panel.FindControl<Button>("ConfirmButton")!.IsEffectivelyVisible);

            vm.Builder.CloseCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(canvas.Height < extended);
            Assert.Equal(columns, vm.Widgets.Select(widget => widget.Column));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Ask_dialog_uses_standard_chrome_and_replaces_itself_with_one_time_sharing_confirmation()
    {
        var reply = new PendingReply("""{"mode":"edit","changes":[]}""");
        using var harness = CreateDashboard(DemoWidgets().Take(2).ToList(), reply, sharingAllowed: false);
        var vm = harness.ViewModel;
        var view = new DashboardView { DataContext = vm };
        var window = HostWithTheme(view, 1280, 800);
        window.Show();
        try
        {
            vm.OpenBuilderCommand.Execute("dashboard");
            Dispatcher.UIThread.RunJobs();
            var dialog = view.FindControl<DashboardBuilderView>("BuilderView")!;
            Assert.True(dialog.IsEffectivelyVisible);
            Assert.Equal(560, dialog.Width);
            Assert.Contains("dialogSurface", dialog.FindControl<Border>("SurfaceBorder")!.Classes);
            Assert.Contains("dialogHeader", dialog.FindControl<Border>("HeaderBorder")!.Classes);
            Assert.Contains("dialogFooter", dialog.FindControl<Border>("FooterBorder")!.Classes);
            Assert.True(dialog.FindControl<Button>("PrimaryAskButton")!.IsEffectivelyVisible);
            Assert.False(dialog.FindControl<StackPanel>("SharingConfirmPanel")!.IsVisible);
            var requestBox = dialog.FindControl<TextBox>("RequestBox")!;
            Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Top, requestBox.VerticalContentAlignment);

            vm.Builder!.Request = "Check for gaps";
            vm.Builder.AskCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.Builder.ConfirmingSharing);
            Assert.True(dialog.FindControl<StackPanel>("SharingConfirmPanel")!.IsVisible);
            Assert.False(dialog.FindControl<Grid>("BodyHost")!.IsVisible);
            Assert.True(dialog.FindControl<Button>("AllowSharingButton")!.IsEffectivelyVisible);
            Assert.True(dialog.FindControl<Button>("CancelSharingButton")!.IsEffectivelyVisible);

            // Escape returns to the request box without losing the typed prompt.
            dialog.FindControl<Button>("AllowSharingButton")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.Builder.ConfirmingSharing);
            Assert.True(dialog.FindControl<Grid>("BodyHost")!.IsVisible);
            Assert.Equal("Check for gaps", vm.Builder.Request);

            // Confirming once sends the request immediately and skips the prompt on future sessions.
            vm.Builder.AskCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            vm.Builder.ConfirmSharingCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.Builder.ConfirmingSharing);
            Assert.True(vm.IsGenerating);
            reply.Pending.SetResult(reply.Json);
            Dispatcher.UIThread.RunJobs();
            vm.Builder.CloseCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            vm.OpenBuilderCommand.Execute("dashboard");
            vm.Builder!.Request = "Second request";
            vm.Builder.AskCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.Builder.ConfirmingSharing);
            Assert.Equal("No changes suggested.", vm.Builder.Explanation);
            var overview = dialog.FindControl<ScrollViewer>("Overview")!;
            var bodyHost = dialog.FindControl<Grid>("BodyHost")!;
            Assert.True(overview.Bounds.Width >= bodyHost.Bounds.Width - 2);
        }
        finally { window.Close(); }
    }

    private sealed class PendingReply(string json) : IDashboardIntelligence
    {
        public TaskCompletionSource<string> Pending { get; } = new();
        public string Json { get; } = json;
        public Task<string> AskAsync(string instructions, string request, string dashboardContext, System.Threading.CancellationToken cancellationToken) => Pending.Task;
    }

    private static List<DashboardWidget> DemoWidgets() =>
    [
        new() { WidgetType = DashboardWidgetTypes.Alerts, Title = "Active alerts", Column = 0, Row = 0, ColumnSpan = 20, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.AlertsGauge, Title = "Alert totals", Column = 20, Row = 0, ColumnSpan = 12, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.DeviceStatus, Title = "Device status", Column = 32, Row = 0, ColumnSpan = 13, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.PinnedDevices, Title = "Pinned devices", Column = 32, Row = 8, ColumnSpan = 13, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.TopErrors, Title = "Top errors", Column = 0, Row = 8, ColumnSpan = 16, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.TopDevices, Title = "Top devices", Column = 16, Row = 8, ColumnSpan = 16, RowSpan = 8 },
    ];

    private static DashboardHarness CreateDashboard(List<DashboardWidget> widgets, IDashboardIntelligence? intelligence = null, bool sharingAllowed = true)
    {
        var settings = new AppSettings { PollIntervalSeconds = 15, DashboardWidgets = widgets, IntelligenceEnabled = intelligence != null };
        if (intelligence != null) IntelligenceConsent.Accept(settings);
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => Array.Empty<Device>(),
            "get_IsLoaded" => false,
            _ => null,
        });
        var windows = Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? true : null);
        var layout = new DashboardLayoutService(store);
        var fleetPorts = Proxy<IFleetPorts>((method, _) => method.Name == "GetAsync" ? Task.FromResult<IReadOnlyList<Port>>(Array.Empty<Port>()) : null);
        var graylog = Proxy<IGraylogApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var unimus = Proxy<IUnimusApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);

        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        var sensorMonitor = new SensorMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
        var sharingPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var vm = new DashboardViewModel(sensorMonitor, session, store, cache, windows, layout, alertMonitor, deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance, intelligence: intelligence, groups: Proxy<IDeviceGroupMembershipService>((_, _) => null))
        {
            SharingPreference = new DashboardSharingPreference(sharingPath, sharingAllowed),
        };

        return new DashboardHarness(vm, sensorMonitor, alertMonitor, deviceMonitor, sharingPath);
    }

    private sealed class DashboardHarness(
        DashboardViewModel viewModel,
        SensorMonitor sensorMonitor,
        AlertMonitor alertMonitor,
        DeviceMonitor deviceMonitor,
        string sharingPath) : IDisposable
    {
        public DashboardViewModel ViewModel { get; } = viewModel;

        /// <summary>The monitors poll on background loops, so their events are raised directly.</summary>
        public void Poll(int up, int down, int alerts)
        {
            Raise(deviceMonitor, new DevicePollResult
            {
                Succeeded = true,
                Devices = Enumerable.Range(1, up + down).Select(id => new Device { DeviceId = id, Hostname = $"switch-{id:000}.example.net", Status = id <= up }).ToList(),
                CompletedAt = DateTimeOffset.Now,
            });
            Raise(alertMonitor, new AlertPollResult
            {
                Succeeded = true,
                Alerts = Enumerable.Range(1, alerts).Select(id => new Alert { Id = id, DeviceId = id, RuleId = 1, Hostname = $"switch-{id:000}.example.net", RuleName = "Device down", SeverityText = "critical", StateValue = 1 }).ToList(),
                Changes = [],
                CompletedAt = DateTimeOffset.Now,
                IsFirstPoll = false,
            });
        }

        private static void Raise<T>(object monitor, T result)
        {
            var field = monitor.GetType().GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((EventHandler<T>?)field.GetValue(monitor))?.Invoke(monitor, result);
        }

        public void Dispose()
        {
            ViewModel.Dispose();
            if (File.Exists(sharingPath)) File.Delete(sharingPath);
            sensorMonitor.Dispose();
            alertMonitor.Dispose();
            deviceMonitor.Dispose();
        }
    }

    private static string FindViewsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var views = Path.Combine(dir.FullName, "src", "DesktopNMS.Avalonia", "Views");
            if (Directory.Exists(views))
            {
                return views;
            }
        }

        throw new DirectoryNotFoundException("Could not locate src/DesktopNMS.Avalonia/Views.");
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
