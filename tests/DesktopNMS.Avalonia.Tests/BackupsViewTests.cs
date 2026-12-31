using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Backups;
using DesktopNMS.Presentation.Tests;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for Devices → Backups and its comparisons (#870).</summary>
public sealed class BackupsViewTests : BackupTestHost
{
    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void A_row_shows_its_details_and_what_can_be_done_with_it(string theme)
    {
        LoadFleet();
        var vm = Create();
        Show(vm, theme, (view, window) =>
        {
            var grid = view.FindControl<DataGrid>("DevicesGrid")!;
            Assert.True(grid.IsEffectivelyVisible);
            var back = view.FindControl<Button>("BackUpButton")!;
            Assert.False(back.IsEffectivelyVisible);

            grid.SelectedItem = Row(vm, "core-a");
            Settle(window);
            Assert.True(back.IsEffectivelyVisible);
            Assert.Contains("Text, can be compared", Texts(view.FindControl<Border>("DetailPane")!));

            // One the backup server doesn't know has nothing to start.
            grid.SelectedItem = Row(vm, "missing");
            Settle(window);
            Assert.False(back.IsEffectivelyVisible);
            Assert.Contains("No device on the backup server has this device's address or name", Texts(view.FindControl<Border>("DetailPane")!));
        });
    }

    [AvaloniaFact]
    public void Every_control_has_a_name_and_the_header_box_can_be_seen()
    {
        LoadFleet();
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            var chips = view.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.Classes.Contains("statusFilter")).Select(AutomationProperties.GetName);
            Assert.Equal(["All, 7", "Failed, 1", "Overdue, 1", "No backup, 1", "Unmatched, 2", "OK, 2"], chips);
            var boxes = view.GetVisualDescendants().OfType<CheckBox>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.Contains("Select failed, Failed", boxes.Select(AutomationProperties.GetName));
            var all = boxes.Single(b => AutomationProperties.GetName(b) == "Select every device shown");
            Assert.True(all.Bounds.Width >= 18, $"{all.Bounds.Width} wide");

            vm.ToggleSelectAllCommand.Execute(null);
            Settle(window);
            Assert.True(all.IsChecked);
            Assert.True(view.FindControl<Border>("BulkBar")!.IsEffectivelyVisible);
            Assert.All(view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("icon")),
                b => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(b))));
        });
    }

    [AvaloniaFact]
    public void A_chip_filters_and_stays_checked_when_clicked_again()
    {
        LoadFleet();
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            var failed = view.GetVisualDescendants().OfType<ToggleButton>().Single(t => Equals(t.Tag, BackupFilter.Failed));
            for (var click = 0; click < 2; click++)
            {
                failed.IsChecked = !failed.IsChecked;
                failed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle(window);
                Assert.True(failed.IsChecked);
                Assert.Equal(1, vm.DevicesView.Count);
            }
        });
    }

    [AvaloniaFact]
    public void Only_one_message_shows_at_a_time()
    {
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            Assert.Equal(["LibreNMS has no devices yet"], Messages(view));
            vm.ShowsChanges = true;
            Settle(window);
            Assert.Equal(["LibreNMS has no devices yet"], Messages(view));

            LoadFleet();
            Refresh(vm);
            Settle(window);
            Assert.Equal(["No configuration has changed"], Messages(view));

            _source.ChangesError = new ConfigBackupException("Took too long.");
            Refresh(vm);
            Settle(window);
            Assert.Equal(["Couldn't load recent changes"], Messages(view));

            vm.ShowsDevices = true;
            vm.SearchText = "nothing like it";
            Settle(window);
            Assert.Equal(["Nothing matches"], Messages(view));

            vm.ClearFiltersCommand.Execute(null);
            _source.ReadError = new ConfigBackupException("No answer.");
            Refresh(vm);
            Settle(window);
            Assert.Empty(Messages(view));
            Assert.Contains("Not refreshed: this is what DashyNMS last read. No answer.", Texts(view));
        });
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void A_comparison_names_both_sides_and_colours_what_differs(string theme)
    {
        LoadFleet();
        var vm = Create();
        Show(vm, theme, (view, window) =>
        {
            vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b"), Row(vm, "failed")]);
            Wait(window, () => vm.Compare.HasLines && vm.Compare.Others.All(o => !o.IsComparing));

            var compare = view.FindControl<BackupCompareView>("CompareView")!;
            Assert.True(compare.IsEffectivelyVisible);
            Assert.False(view.FindControl<DataGrid>("DevicesGrid")!.IsEffectivelyVisible);
            var header = Texts(compare.FindControl<Border>("SidesHeader")!);
            Assert.Contains("core-a", header);
            Assert.Contains("core-b", header);
            Assert.Equal(2, header.Count(t => t.Contains("(latest)")));

            var rows = compare.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("diffRow")).ToList();
            Assert.True(Colour(rows.Single(r => r.Classes.Contains("removed"))) is { A: > 0, R: > 200 });
            Assert.True(Colour(rows.Single(r => r.Classes.Contains("added"))) is { A: > 0, G: > 100 });
            Assert.Equal(0, Colour(rows.First(r => !r.Classes.Contains("added") && !r.Classes.Contains("removed"))).A);

            vm.Compare.Selected = vm.Compare.Others[1];
            Settle(window);
            Assert.Equal(["Can't be compared"], Messages(view));
        });

        static Color Colour(Border row) => ((ISolidColorBrush)row.Background!).Color;
    }

    [AvaloniaFact]
    public void A_comparison_works_from_the_keyboard()
    {
        LoadFleet();
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            view.FindControl<Button>("CompareButton")!.Focus();
            vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
            Wait(window, () => vm.Compare.HasLines);
            var compare = view.FindControl<BackupCompareView>("CompareView")!;
            Assert.True(compare.FindControl<Button>("BackButton")!.IsFocused);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle(window);

            Assert.False(vm.Compare.IsOpen);
            Assert.True(view.FindControl<Button>("CompareButton")!.IsFocused);
        });
    }

    [AvaloniaFact]
    public void Removing_a_device_keeps_the_keyboard_on_the_page()
    {
        LoadFleet();
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b"), Row(vm, "overdue")]);
            Wait(window, () => vm.Compare.Others.All(o => !o.IsComparing));
            var compare = view.FindControl<BackupCompareView>("CompareView")!;

            Remove("core-b");
            Assert.True(compare.FindControl<ListBox>("OthersList")!.ContainerFromIndex(0)!.IsFocused);
            Remove("overdue");
            Assert.True(compare.FindControl<Button>("AddButton")!.IsFocused);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle(window);
            Assert.False(vm.Compare.IsOpen);

            void Remove(string name)
            {
                compare.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"Stop comparing {name}").Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Settle(window);
            }
        });
    }

    [AvaloniaFact]
    public void A_device_to_compare_with_is_typed_and_chosen_with_enter()
    {
        LoadFleet();
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            vm.Compare.Open([Row(vm, "core-a")]);
            Settle(window);
            Settle(window);
            var add = view.FindControl<BackupCompareView>("CompareView")!.FindControl<Button>("AddButton")!;
            var picker = (BackupDevicePicker)((Flyout)add.Flyout!).Content!;
            Assert.True(((Flyout)add.Flyout).IsOpen);

            vm.Compare.AddPicker.SearchText = "core";
            Settle(window);
            picker.FindControl<TextBox>("SearchBox")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Wait(window, () => vm.Compare.HasLines);

            Assert.False(((Flyout)add.Flyout).IsOpen);
            Assert.Equal("core-b", vm.Compare.Selected!.Name);
        });
    }

    [AvaloniaFact]
    public void Enter_on_a_change_opens_what_it_did()
    {
        LoadFleet();
        _source.Changes = [new(6, "u6", Backup("6-new", 2, 0, "a", "b"), Backup("6-old", 30, 3, "a"))];
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            vm.ShowsChanges = true;
            Settle(window);
            var grid = view.FindControl<DataGrid>("ChangesGrid")!;
            Assert.True(grid.IsEffectivelyVisible);
            grid.SelectedItem = vm.ChangesView[0];

            grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Wait(window, () => vm.Compare.HasLines);

            Assert.Contains("What changed on core-a", Texts(view));
        });
    }

    [AvaloniaFact]
    public void Long_configurations_scroll_from_the_keyboard()
    {
        var lines = Enumerable.Range(1, 5000).Select(i => new UnimusDiffLineViewModel(new ConfigDiffRow(ConfigDiffRowKind.Common, i, i, $"line {i}"))).ToList();
        var view = new ConfigLinesView { Lines = lines, IsComparison = true };
        Show(view, "Dark", window =>
        {
            Settle(window);
            var scroll = view.FindControl<ScrollViewer>("LinesScroll")!;

            // Only what's in sight is laid out.
            Assert.InRange(view.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("diffRow")), 1, 200);
            scroll.Focus();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Settle(window);
            Assert.True(scroll.Offset.Y > 0);
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            Settle(window);
            Assert.True(scroll.Offset.Y > 10_000);
            window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
            Settle(window);
            Assert.Equal(0, scroll.Offset.Y);
        });
    }

    [AvaloniaFact]
    public void Hidden_lines_open_from_the_keyboard()
    {
        LoadFleet();
        _source.Configs["6"] = [.. Enumerable.Range(1, 40).Select(i => $"line {i}"), "a"];
        _source.Configs["7"] = [.. Enumerable.Range(1, 40).Select(i => $"line {i}"), "b"];
        var vm = Create();
        Show(vm, "Dark", (view, window) =>
        {
            vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
            Wait(window, () => vm.Compare.HasLines);
            var hidden = view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("hiddenLines") && b.IsEffectivelyVisible);
            Assert.Contains("unchanged lines hidden", AutomationProperties.GetName(hidden));
            var before = vm.Compare.Lines!.Count;

            hidden.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Settle(window);

            Assert.True(vm.Compare.Lines!.Count > before);
            Assert.DoesNotContain(vm.Compare.Lines, l => l.IsHidden);
            Assert.True(view.FindControl<BackupCompareView>("CompareView")!.FindControl<ConfigLinesView>("LinesView")!.FindControl<ScrollViewer>("LinesScroll")!.IsFocused);
        });
    }

    private static List<string?> Messages(Control view) =>
        view.GetVisualDescendants().OfType<EmptyState>().Where(e => e.IsEffectivelyVisible).Select(e => e.Title).ToList();

    private static List<string> Texts(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty).ToList();

    private static void Show(BackupsViewModel vm, string theme, Action<BackupsView, Window> test)
    {
        var view = new BackupsView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            test(view, window);
        });
    }

    private static void Show(Control view, string theme, Action<Window> test)
    {
        var window = new Window { Width = 1072, Height = 700, Content = view, RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));

        // After the styles: a control looks up its theme once, as it joins the window.
        window.Content = null;
        window.Content = view;
        window.Show();
        try
        {
            test(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Differences are worked out off the UI thread, so they take a moment.</summary>
    private static void Wait(Window window, Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, "It never happened");
            Thread.Sleep(10);
            Settle(window);
        }

        Settle(window);
    }
}
