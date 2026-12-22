using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Diagnostics;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #688: the Sensors table under each Group by, its
/// chips, menu, skeleton and accessible names, and the graph's skeleton and
/// error states.
/// </summary>
public sealed class DeviceSensorsAndGraphsViewTests
{
    [AvaloniaTheory]
    [InlineData(1280, 800, "Dark")]
    [InlineData(1920, 1080, "Light")]
    public void Every_grouping_shows_its_headings_and_columns(double width, double height, string theme)
    {
        var (vm, section, window) = Show(width, height, theme);

        try
        {
            Assert.Empty(Headers(section));
            Assert.True(Measures(section).IsVisible);

            Group(vm, SensorGroupingMode.Measurement);
            Assert.Contains("· 4 sensors · worst: Critical", Texts(section));
            Assert.Contains("Fan speed", Headers(section).SelectMany(Texts));
            Assert.False(Measures(section).IsVisible);

            Group(vm, SensorGroupingMode.Component);
            Assert.Contains("· 2 sensors · worst: Warning", Texts(section));
            Assert.True(Measures(section).IsVisible);

            Group(vm, SensorGroupingMode.None);
            Assert.Empty(Headers(section));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_group_folds_and_its_button_says_which()
    {
        var (vm, section, window) = Show();

        try
        {
            Group(vm, SensorGroupingMode.Measurement);
            var button = Headers(section).First(h => Texts(h).Contains("Fan speed"))
                .GetVisualDescendants().OfType<ToggleButton>().Single();
            Assert.Equal("Show or hide Fan speed, 4 sensors · worst: Critical", AutomationProperties.GetName(button));
            Assert.Contains("Fan · 2.1", Texts(section));

            button.IsChecked = false;
            Settle();

            Assert.DoesNotContain("Fan · 2.1", Texts(section));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Text_is_at_least_12_px_and_every_control_has_a_name()
    {
        var (vm, section, window) = Show();

        try
        {
            foreach (var grouping in Enum.GetValues<SensorGroupingMode>())
            {
                Group(vm, grouping);
                Assert.All(section.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)),
                    t => Assert.True(t.FontSize >= 12, $"\"{t.Text}\" is {t.FontSize} px"));
                Assert.All(section.GetVisualDescendants().OfType<Control>()
                        .Where(c => c.IsEffectivelyVisible && c is Button or ComboBox && c.TemplatedParent is null or DataGridRowGroupHeader),
                    c => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(c)), $"{c.GetType().Name} {c.Name} has no name"));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Clicking_a_chip_filters_and_clicking_it_again_shows_all()
    {
        var (vm, section, window) = Show();

        try
        {
            var chip = section.GetVisualDescendants().OfType<ToggleButton>()
                .Single(b => b.DataContext is SensorStatusFilter { Status: SensorStatus.Critical });
            var all = section.FindControl<ToggleButton>("AllChip")!;

            Click(chip);
            Assert.True(chip.IsChecked);
            Assert.False(all.IsChecked);
            Assert.Single(vm.SensorList.Rows);

            Click(all);
            Assert.True(all.IsChecked);
            Assert.False(chip.IsChecked);

            // Already on, so a click has nothing to turn off.
            Click(all);
            Assert.True(all.IsChecked);
            Assert.Equal(6, vm.SensorList.Rows.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Clicking_a_heading_sorts_inside_the_groups_and_shows_an_arrow()
    {
        DataGridSorting.Register();
        var (vm, section, window) = Show();

        try
        {
            Group(vm, SensorGroupingMode.Measurement);
            var grid = section.FindControl<DataGrid>("SensorsGrid")!;
            var column = grid.Columns.Single(c => Equals(c.Header, "Value"));
            column.Sort(System.ComponentModel.ListSortDirection.Descending);
            Settle();

            var header = section.GetVisualDescendants().OfType<DataGridColumnHeader>().Single(h => Equals(h.Content, "Value"));
            Assert.Contains(header.Classes, c => c is ":sortascending" or ":sortdescending");
            var values = grid.CollectionView.Cast<SensorItemViewModel>().Select(s => s.SensorId).ToList();
            Assert.Equal([3, 2, 4, 1, 5, 6], values);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(SensorGroupingMode.None)]
    [InlineData(SensorGroupingMode.Component)]
    public void A_poll_that_changes_readings_keeps_the_clicked_order(SensorGroupingMode grouping)
    {
        DataGridSorting.Register();
        var (vm, section, window) = Show();

        try
        {
            Group(vm, grouping);
            var grid = section.FindControl<DataGrid>("SensorsGrid")!;
            grid.Columns.Single(c => Equals(c.Header, "Value")).Sort(System.ComponentModel.ListSortDirection.Ascending);
            Settle();
            Assert.Equal([3, 2, 4, 1], Fans());

            // Fan 1.2 overtakes the others, and no status changes.
            Load(vm, secondFan: 3500);

            Assert.Equal([3, 4, 1, 2], Fans());

            List<int> Fans() => grid.CollectionView.Cast<SensorItemViewModel>().Select(s => s.SensorId).Where(id => id <= 4).ToList();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_table_skeleton_shows_until_the_first_readings()
    {
        var (vm, section, window) = Show(loaded: false);

        try
        {
            var skeleton = section.FindControl<Control>("SkeletonView")!;
            var top = skeleton.TranslatePoint(default, section)!.Value.Y;
            Assert.True(skeleton.IsVisible);

            Load(vm);

            Assert.False(skeleton.IsVisible);
            var grid = section.FindControl<DataGrid>("SensorsGrid")!;
            Assert.True(grid.IsVisible);
            Assert.Equal(top, grid.TranslatePoint(default, section)!.Value.Y, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Nothing_matching_offers_a_way_back()
    {
        var (vm, section, window) = Show();

        try
        {
            vm.SensorList.SearchText = "nothing like it";
            Settle();
            var state = section.FindControl<EmptyState>("NoMatches")!;
            Assert.True(state.IsVisible);

            Click(state.GetVisualDescendants().OfType<Button>().Single());

            Assert.False(state.IsVisible);
            Assert.Equal(6, vm.SensorList.Rows.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_graph_has_a_skeleton_then_an_error_with_a_way_to_try_again()
    {
        var reply = new TaskCompletionSource<IReadOnlyList<GraphType>>();
        var graphs = Proxy<IGraphsApi>((method, _) => method.Name switch
        {
            nameof(IGraphsApi.ListAsync) => reply.Task,
            nameof(IGraphsApi.ListHealthAsync) or nameof(IGraphsApi.ListWirelessAsync) => Task.FromResult<IReadOnlyList<GraphType>>([]),
            _ => null,
        });
        var ports = Proxy<IPortsApi>((_, _) => Task.FromResult<IReadOnlyList<Port>>([]));
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Graphs" => graphs,
            "get_Ports" => ports,
            _ => null,
        });
        var vm = new GraphsSectionViewModel(7, client, new Settings(), NullLogger.Instance);
        var explorer = new GraphExplorer { DataContext = vm };
        var window = Host(explorer, 1280, 800, "Dark");

        try
        {
            vm.EnsureLoaded();
            Settle();
            var skeleton = explorer.FindControl<Control>("GraphSkeleton")!;
            Assert.True(skeleton.IsVisible);
            Assert.True(explorer.FindControl<Control>("LegendSkeleton")!.IsEffectivelyVisible);
            Assert.Equal(1000d / 520, skeleton.Bounds.Width / skeleton.Bounds.Height, 1);

            var retried = reply;
            reply = new TaskCompletionSource<IReadOnlyList<GraphType>>();
            retried.SetException(new LibreNmsApiException("Timed out."));
            Settle();
            var error = explorer.FindControl<EmptyState>("GraphError")!;
            Assert.False(skeleton.IsVisible);
            Assert.True(error.IsVisible);

            Click(error.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Try again")));

            Assert.False(error.IsVisible);
            Assert.True(skeleton.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // --------------------------------------------------------------- set-up

    private static (DeviceDetailViewModel ViewModel, SensorsSection Section, Window Window) Show(
        double width = 1280, double height = 800, string theme = "Dark", bool loaded = true)
    {
        var vm = CreateDeviceDetail();
        var section = new SensorsSection { DataContext = vm };
        var window = Host(section, width, height, theme);
        if (loaded)
        {
            Load(vm);
        }
        else
        {
            // The monitor's own first poll, of a server that isn't there, has already come back.
            SetLoaded(vm, false);
        }

        return (vm, section, window);
    }

    /// <summary>The first poll, as the sensor monitor would report it.</summary>
    private static void Load(DeviceDetailViewModel vm, double secondFan = 3180)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        Sensor[] sensors =
        [
            Reading(1, "Fan", "fanspeed", 3240, "1.1"),
            Reading(2, "Fan", "fanspeed", secondFan, "1.2"),
            Reading(3, "Fan", "fanspeed", 0, "2.1"),
            Reading(4, "Fan", "fanspeed", 3210, "2.2"),
            Reading(5, "Slot 10 Card 10", "temperature", 62, "10"),
            Reading(6, "Slot 10 Card 10", "voltage", 11.98, "10"),
        ];
        typeof(DeviceDetailViewModel).GetMethod("ApplySensors", Private)!.Invoke(vm, [sensors]);
        SetLoaded(vm, true);
    }

    private static void SetLoaded(DeviceDetailViewModel vm, bool loaded)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(DeviceDetailViewModel).GetField("_hasLoadedSensors", Private)!.SetValue(vm, loaded);
        typeof(DeviceDetailViewModel).GetMethod("OnPropertyChanged", Private, [typeof(string)])!.Invoke(vm, [nameof(DeviceDetailViewModel.IsLoadingSensors)]);
        typeof(DeviceDetailViewModel).GetMethod("OnPropertyChanged", Private, [typeof(string)])!.Invoke(vm, [nameof(DeviceDetailViewModel.ShowSensorsEmptyMessage)]);
        Settle();
    }

    private static Sensor Reading(int id, string name, string sensorClass, double value, string index) => new()
    {
        SensorId = id,
        DeviceId = 42,
        Description = name,
        SensorClass = sensorClass,
        Current = value,
        Index = index,
        LastUpdate = new DateTime(2026, 12, 22, 9, 57, 0),
    };

    private static void Group(DeviceDetailViewModel vm, SensorGroupingMode mode)
    {
        vm.SensorList.SelectedGrouping = vm.SensorList.GroupingOptions.Single(o => o.Value == mode);
        Settle();
    }

    private static DataGridColumn Measures(SensorsSection section) =>
        section.FindControl<DataGrid>("SensorsGrid")!.Columns.Single(c => Equals(c.Header, "Measures"));

    private static List<DataGridRowGroupHeader> Headers(Visual root) =>
        root.GetVisualDescendants().OfType<DataGridRowGroupHeader>().Where(h => h.IsEffectivelyVisible).ToList();

    internal static List<string?> Texts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

    internal static void Click(Button button)
    {
        if (button is ToggleButton toggle)
        {
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, toggle.IsChecked != true);
        }

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (button.Command?.CanExecute(button.CommandParameter) == true)
        {
            button.Command.Execute(button.CommandParameter);
        }

        Settle();
    }

    /// <summary>Runs what is queued, and the layout passes that only a drawn frame would bring.</summary>
    internal static void Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    internal static Window Host(Control content, double width, double height, string theme)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark,
        };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));

        // After the styles: a control looks up its theme once, as it joins the window.
        window.Content = content;
        window.Show();
        Settle();
        return window;
    }

    internal static DeviceDetailViewModel CreateDeviceDetail()
    {
        var device = new Device { DeviceId = 42, Hostname = "198.51.100.14", SysName = "access-sw-14.example.net" };
        var graphs = Proxy<IGraphsApi>((method, _) => method.Name is nameof(IGraphsApi.ListAsync) or nameof(IGraphsApi.ListHealthAsync)
            ? Task.FromResult<IReadOnlyList<GraphType>>([new GraphType { Name = "device_fanspeed", Description = "Fan speed" }])
            : null);
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Graphs" ? graphs : null);
        var settings = new Settings();
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            nameof(IDeviceCache.Get) => device,
            "get_All" => new[] { device },
            _ => null,
        });
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>();
        var alertMonitor = new AlertMonitor(client, session, settings, Proxy<INotificationStateStore>(), cache, NullLogger<AlertMonitor>.Instance);
        var deviceMonitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);

        return new DeviceDetailViewModel(
            device.DeviceId,
            deviceMonitor,
            CreateSensorMonitor(client, session, settings, cache, alertMonitor, activity),
            alertMonitor,
            cache,
            client,
            Proxy<IAlertRuleCache>(),
            session,
            settings,
            Proxy<IWindowService>(),
            Proxy<IUnimusApi>(),
            Proxy<IUnimusDeviceResolver>(),
            Proxy<IGraylogApi>(),
            Proxy<IFleetLinks>(),
            NullLogger<DeviceDetailViewModel>.Instance,
            Proxy<IAppMetrics>());
    }

    private static SensorMonitor CreateSensorMonitor(
        ILibreNmsClient client,
        ISessionService session,
        ISettingsStore settings,
        IDeviceCache cache,
        AlertMonitor alertMonitor,
        IAppActivity activity)
    {
        var ctor = typeof(SensorMonitor).GetConstructors().OrderBy(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var pt = p.ParameterType;
            if (pt.IsInstanceOfType(client)) return (object?)client;
            if (pt.IsInstanceOfType(session)) return session;
            if (pt.IsInstanceOfType(settings)) return settings;
            if (pt.IsInstanceOfType(cache)) return cache;
            if (pt.IsInstanceOfType(alertMonitor)) return alertMonitor;
            if (pt.IsInstanceOfType(activity)) return activity;
            if (pt == typeof(Microsoft.Extensions.Logging.ILogger<SensorMonitor>)) return NullLogger<SensorMonitor>.Instance;
            if (pt.IsInterface)
            {
                return typeof(DeviceSensorsAndGraphsViewTests).GetMethod(nameof(Proxy), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(pt)
                    .Invoke(null, [null])!;
            }

            return pt.IsValueType ? Activator.CreateInstance(pt) : null;
        }).ToArray();

        return (SensorMonitor)ctor.Invoke(args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            if (Handler?.Invoke(targetMethod, args) is { } result) return result;
            var t = targetMethod.ReturnType;
            if (t == typeof(Task)) return Task.CompletedTask;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = t.GetGenericArguments()[0];
                var defaultValue = inner.IsValueType ? Activator.CreateInstance(inner) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [defaultValue]);
            }

            return t.IsValueType && t != typeof(void) ? Activator.CreateInstance(t) : null;
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings)
        {
            Current = settings;
            Save();
        }
    }
}
