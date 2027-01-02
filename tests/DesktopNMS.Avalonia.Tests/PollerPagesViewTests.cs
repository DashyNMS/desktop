using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for Server → Poller Status and Poller Performance (#49).</summary>
public sealed class PollerPagesViewTests
{
    private LibreNmsApiException? _error;
    private bool _noneOverdue;

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Poller_status_opens_on_the_silent_poller_with_its_explanation(string theme)
    {
        var vm = Status();
        var view = new PollerStatusView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);

            var grid = view.FindControl<DataGrid>("PollersGrid")!;
            Assert.Same(vm.Pollers[0], grid.SelectedItem);
            Assert.Equal("poller-b", vm.Selected!.Name);
            Assert.True(view.FindControl<Border>("PollerNotice")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<Button>("ShowOverdueButton")!.IsEffectivelyVisible);

            // The state is in words, not only a colour. The table draws no cells here, so its template is built by hand.
            var status = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "Status");
            Assert.Equal(["Not reporting", "Reporting"], vm.Pollers.Select(p =>
            {
                var cell = status.CellTemplate!.Build(p)!;
                cell.DataContext = p;
                Show(cell, theme, Settle);
                return cell.GetLogicalDescendants().OfType<Border>().Where(b => b.IsVisible)
                    .SelectMany(b => b.GetLogicalDescendants().OfType<TextBlock>()).Single(t => !string.IsNullOrEmpty(t.Text)).Text;
            }));

            // A refresh replaces every row; the table must follow the selection to its new one.
            vm.Selected = vm.Pollers[1];
            Settle(window);
            vm.RefreshCommand.Execute(null);
            Settle(window);
            Assert.Equal("poller-a", vm.Selected!.Name);
            Assert.Same(vm.Selected, grid.SelectedItem);
        });
    }

    [AvaloniaFact]
    public void Choosing_the_chip_in_use_keeps_it_checked()
    {
        var vm = Performance();
        var view = new PollerPerformanceView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            var overdue = view.GetVisualDescendants().OfType<ToggleButton>().Single(t => Equals(t.Tag, DevicePollFilter.Overdue));

            for (var click = 0; click < 2; click++)
            {
                overdue.IsChecked = !overdue.IsChecked;
                overdue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle(window);

                Assert.True(overdue.IsChecked);
                Assert.Equal(1, vm.DevicesView.Count);
            }

            Assert.Equal("Overdue, 1", AutomationProperties.GetName(overdue));
        });
    }

    [AvaloniaTheory]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "Your API token can't read device polling")]
    [InlineData(System.Net.HttpStatusCode.NotFound, "This page needs LibreNMS 26.4 or later")]
    [InlineData(System.Net.HttpStatusCode.InternalServerError, "Couldn't load device polling")]
    public void Exactly_one_message_says_why_there_is_nothing(System.Net.HttpStatusCode code, string expected)
    {
        _error = new LibreNmsApiException("no", code);
        var vm = Performance();
        var view = new PollerPerformanceView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);

            Assert.Equal(expected, Assert.Single(view.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible).Title);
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
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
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

    /// <summary>#882, #881: the cards' controls work from the keyboard and say what they're for, and a refresh doesn't lose the place.</summary>
    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Grouped_cards_say_what_is_wrong_and_keep_the_keyboard_focus(string theme)
    {
        var vm = Status();
        var view = new PollerStatusView { DataContext = vm };
        Show(view, theme, window =>
        {
            vm.OnShown();
            Settle(window);
            view.FindControl<RadioButton>("GroupedRadio")!.IsChecked = true;
            Settle(window);

            Assert.False(view.FindControl<DataGrid>("PollersGrid")!.IsVisible);
            var buttons = view.FindControl<ItemsControl>("GroupsList")!.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.Equal(
                [
                    "Collapse Branch, All pollers off, 0 of 1 poller reporting · 1 device overdue",
                    "Put Branch's devices into maintenance",
                    "poller-b, Not reporting, last contact 20m ago, selected",
                    "Open b-sw-01.example.net, overdue, last polled 20m ago",
                    "Expand General, All reporting, 1 of 1 poller reporting · no devices overdue",
                ],
                buttons.Select(AutomationProperties.GetName));
            Assert.All(buttons.Where(b => b.IsEffectivelyEnabled), b => Assert.True(b.Focusable));

            buttons[1].Focus(global::Avalonia.Input.NavigationMethod.Tab);
            vm.RefreshCommand.Execute(null);
            Settle(window);
            var focused = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
            Assert.Equal("Put Branch's devices into maintenance", AutomationProperties.GetName(focused));

            // A device that's been polled leaves the card, whose heading takes over.
            var device = view.FindControl<ItemsControl>("GroupsList")!.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is PollerGroupDeviceViewModel);
            Assert.True(device.Focus(global::Avalonia.Input.NavigationMethod.Tab));
            _noneOverdue = true;
            vm.RefreshCommand.Execute(null);
            Settle(window);
            focused = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
            Assert.StartsWith("Collapse Branch", AutomationProperties.GetName(focused));
        });
    }

    /// <summary>#881: Stop acknowledging goes once it's chosen, so the keyboard moves on to the card's heading.</summary>
    [AvaloniaFact]
    public void Stopping_moves_the_keyboard_focus_to_the_cards_heading()
    {
        var run = new PollerGroupMaintenanceRun
        {
            Server = string.Empty, GroupId = 2, GroupName = "Branch", EndsAt = DateTimeOffset.Now.AddHours(1),
            Request = new DeviceMaintenanceRequest { Duration = "1:00" }, Note = "Example", IsAcknowledging = true, DeviceIds = [1],
        };
        var vm = Status(run);
        var view = new PollerStatusView { DataContext = vm };
        Show(view, "Dark", window =>
        {
            vm.OnShown();
            Settle(window);
            view.FindControl<RadioButton>("GroupedRadio")!.IsChecked = true;
            Settle(window);

            var stop = view.FindControl<ItemsControl>("GroupsList")!.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("stopAcknowledging"));
            stop.Focus(global::Avalonia.Input.NavigationMethod.Tab);
            stop.Command!.Execute(null);
            Settle(window);

            Assert.False(stop.IsEffectivelyVisible);
            Assert.StartsWith("Collapse Branch", AutomationProperties.GetName(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement())));
        });
    }

    private PollerStatusViewModel Status(params PollerGroupMaintenanceRun[] runs)
    {
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => new[] { new Device { DeviceId = 1, Hostname = "b-sw-01.example.net" } },
            nameof(IDeviceCache.EnsureCurrentAsync) => Task.CompletedTask,
            _ => null,
        });
        var store = Proxy<IPollerGroupMaintenanceStore>((method, _) => method.Name == nameof(IPollerGroupMaintenanceStore.Load) ? runs : null);
        return new(Client(), Session(), Settings(), cache, Proxy<IWindowService>((_, _) => null),
            new PollerGroupMaintenance(Client(), Settings(), store, NullLogger<PollerGroupMaintenance>.Instance),
            NullLogger<PollerStatusViewModel>.Instance, loadGrouped: () => false, saveGrouped: _ => { });
    }

    private PollerPerformanceViewModel Performance()
    {
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => Array.Empty<Device>(),
            nameof(IDeviceCache.EnsureCurrentAsync) => Task.CompletedTask,
            _ => null,
        });
        return new(Client(), Session(), Settings(), cache, Proxy<IWindowService>((_, _) => null), NullLogger<PollerPerformanceViewModel>.Instance);
    }

    private ILibreNmsClient Client()
    {
        IReadOnlyList<Poller> pollers = [Node(1, "poller-a", "0", 1), Node(2, "poller-b", "2", 20)];
        DevicePoll late = new() { Hostname = "b-sw-01.example.net", PollerGroup = "Branch", PollerGroupId = 2, LastPolled = DateTime.UtcNow.AddMinutes(-20), TimeTakenSeconds = 3 };
        DevicePoll onTime = new() { Hostname = "a-sw-01.example.net", PollerGroup = "General", LastPolled = DateTime.UtcNow, TimeTakenSeconds = 3 };
        var api = Proxy<IPollersApi>((method, args) => _error is { } error
            ? method.Name == nameof(IPollersApi.ListAsync) ? Task.FromException<IReadOnlyList<Poller>>(error) : Task.FromException<IReadOnlyList<DevicePoll>>(error)
            : method.Name == nameof(IPollersApi.ListAsync) ? Task.FromResult(pollers)
            : Task.FromResult<IReadOnlyList<DevicePoll>>((bool)args![0]! ? (_noneOverdue ? [] : [late]) : [late, onTime]));
        var groups = Proxy<IPollerGroupsApi>((_, _) => Task.FromResult<IReadOnlyList<PollerGroup>>([new PollerGroup { Id = 2, GroupName = "Branch" }]));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Pollers" => api,
            "get_PollerGroups" => groups,
            _ => null,
        });
    }

    private static Poller Node(int id, string name, string groups, int minutesAgo) => new()
    {
        Id = id,
        Name = name,
        NodeId = $"node-{id}",
        Groups = groups,
        LastReport = DateTime.UtcNow.AddMinutes(-minutesAgo),
        Jobs = [new PollerJob { Type = "poller", Devices = 4, Workers = 4, FrequencySeconds = 300, WorkerSeconds = 400 }],
    };

    private static ISessionService Session() => Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings { ServerTimestampsAreUtc = true };
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
