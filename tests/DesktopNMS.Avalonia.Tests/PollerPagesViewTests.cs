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

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Poller_status_opens_on_the_silent_poller_with_its_explanation(string theme)
    {
        var vm = new PollerStatusViewModel(Client(), Session(), Settings(), NullLogger<PollerStatusViewModel>.Instance);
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
            : Task.FromResult<IReadOnlyList<DevicePoll>>((bool)args![0]! ? [late] : [late, onTime]));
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
