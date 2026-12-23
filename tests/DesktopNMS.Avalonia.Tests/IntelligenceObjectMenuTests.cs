using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Intelligence;
using FluentIcons.Avalonia;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(DesktopNMS.Avalonia.Tests.TestApplication))]

namespace DesktopNMS.Avalonia.Tests;

public sealed class TestApplication : Application
{
    public override void Initialize()
    {
        // Not the setting of whichever machine runs the tests.
        DesktopNMS.Infrastructure.ReducedMotion.Override = false;
        Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApplication>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class IntelligenceObjectMenuTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void First_right_click_opens_a_new_or_existing_menu_and_targets_the_clicked_interface(bool existing)
    {
        var row = new TopRowViewModel(12, 42, "Switch", "Ethernet1", "", "", 0, null);
        var label = new TextBlock { Text = "Interface" };
        var button = new Button { Content = label, DataContext = row, Width = 200, Height = 60 };
        if (existing) button.ContextMenu = new ContextMenu { Items = { new MenuItem { Header = "Open device" } } };
        var window = new Window { Content = button, Width = 300, Height = 150 };
        IntelligenceChatRequest? opened = null;
        Attach(window, request => opened = request);
        window.Show();
        try
        {
            window.MouseDown(new Point(100, 50), MouseButton.Right);
            window.MouseUp(new Point(100, 50), MouseButton.Right);
            var menu = button.GetVisualDescendants().OfType<Control>().Prepend(button).Select(control => control.ContextMenu).FirstOrDefault(menu => menu is not null);
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            var item = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.Equal("Ask Intelligence", item.Header);
            Assert.IsType<SymbolIcon>(item.Icon);
            item.Command!.Execute(null);
            Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("port", 42, 12), opened!.Target!.Identity);
            menu.Close();
            button.DataContext = new TopRowViewModel(13, 43, "Other switch", "Ethernet2", "", "", 0, null);
            window.MouseDown(new Point(100, 50), MouseButton.Right);
            window.MouseUp(new Point(100, 50), MouseButton.Right);
            Assert.True(menu.IsOpen);
            Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Ask Intelligence"));
            item.Command!.Execute(null);
            Assert.Equal(43, opened!.Target!.Id);
            menu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Keyboard_request_opens_a_fresh_menu_but_busy_actions_are_disabled()
    {
        var button = new Button { Content = "Device", DataContext = new DevicePickerItem(12, "Switch") };
        var window = new Window { Content = button };
        IntelligenceObjectMenu.Attach(window, Host((_, _, _) => throw new InvalidOperationException("Busy action must not run")) with { CanStart = () => false });
        window.Show();
        try
        {
            button.RaiseEvent(new ContextRequestedEventArgs());
            var menu = Assert.IsType<ContextMenu>(button.ContextMenu);
            Assert.True(menu.IsOpen);
            var item = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.False(item.Command!.CanExecute(null));
            Assert.False(item.IsEffectivelyEnabled);
            menu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Unknown_objects_keep_their_existing_menu_without_an_intelligence_action()
    {
        var button = new Button { Content = "Unknown", DataContext = new object(), ContextMenu = new ContextMenu { Items = { new MenuItem { Header = "Existing" } } } };
        var window = new Window { Content = button };
        Attach(window, _ => throw new InvalidOperationException("Unknown object must not open a chat"));
        window.Show();
        try
        {
            button.RaiseEvent(new ContextRequestedEventArgs());
            Assert.True(button.ContextMenu.IsOpen);
            Assert.Equal("Existing", Assert.IsType<MenuItem>(Assert.Single(button.ContextMenu.Items)).Header);
            button.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void An_open_conversation_offers_a_new_chat_or_itself_by_name()
    {
        var button = new Button { Content = "Device", DataContext = new DevicePickerItem(12, "Switch") };
        var window = new Window { Content = button };
        var opened = new List<bool>();
        IntelligenceObjectMenu.Attach(window, Host((_, current, _) => opened.Add(current)) with { CurrentChat = () => "core_switch uptime" });
        window.Show();
        try
        {
            button.RaiseEvent(new ContextRequestedEventArgs());
            var item = Assert.IsType<MenuItem>(button.ContextMenu!.Items[0]);
            Assert.Null(item.Command);
            var choices = item.Items.Cast<MenuItem>().ToArray();
            Assert.Equal("In a new chat", choices[0].Header);
            Assert.Equal("In “core_switch uptime”", Assert.IsType<TextBlock>(choices[1].Header).Text);
            choices[0].Command!.Execute(null);
            choices[1].Command!.Execute(null);
            Assert.Equal([false, true], opened);
            button.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_action_is_hidden_and_an_empty_menu_stays_closed_once_nothing_can_answer()
    {
        var button = new Button { Content = "Device", DataContext = new DevicePickerItem(12, "Switch") };
        var window = new Window { Content = button };
        var available = true;
        IntelligenceObjectMenu.Attach(window, Host((_, _, _) => { }) with { IsAvailable = () => available });
        window.Show();
        try
        {
            button.RaiseEvent(new ContextRequestedEventArgs());
            button.ContextMenu!.Close();
            available = false;
            button.RaiseEvent(new ContextRequestedEventArgs());
            Assert.False(button.ContextMenu.IsOpen);
            Assert.False(Assert.IsType<MenuItem>(button.ContextMenu.Items[0]).IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_log_line_in_a_devices_window_is_asked_about_with_that_device()
    {
        var entry = new DesktopNMS.Core.Models.EventLogEntry { Id = 5, DeviceId = 12, Message = "ifOperStatus: up -> down", Type = "interface" };
        var row = new Button { Content = "Line", DataContext = new EventLogItemViewModel(entry, serverTimestampsAreUtc: true) };
        var window = new Window { Content = new Border { DataContext = new DevicePickerItem(12, "Switch"), Child = row } };
        IntelligenceChatRequest? opened = null;
        Attach(window, request => opened = request);
        window.Show();
        try
        {
            row.RaiseEvent(new ContextRequestedEventArgs());
            Assert.IsType<MenuItem>(row.ContextMenu!.Items[0]).Command!.Execute(null);
            Assert.Equal(12, opened!.Target!.Id);
            Assert.Equal("ifOperStatus: up -> down", opened.Attachment!.Fields["message"]);
            row.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void What_a_panel_says_it_shows_comes_before_the_device_everything_in_it_inherits()
    {
        var text = new Button { Content = "Backup text" };
        var backup = new IntelligenceSubject(null, new("Config backup", "Backup", new Dictionary<string, string> { ["backup_id"] = "8" }));
        var panel = new Border { Tag = backup, Child = text };
        var window = new Window { Content = new Border { DataContext = new DevicePickerItem(12, "Switch"), Child = panel } };
        IntelligenceChatRequest? opened = null;
        Attach(window, request => opened = request);
        window.Show();
        try
        {
            void Ask()
            {
                text.RaiseEvent(new ContextRequestedEventArgs());
                Assert.IsType<MenuItem>(text.ContextMenu!.Items[0]).Command!.Execute(null);
                text.ContextMenu.Close();
            }

            Ask();
            Assert.Equal("8", opened!.Attachment!.Fields["backup_id"]);
            Assert.Equal(12, opened.Target!.Id);

            panel.Tag = null;
            Ask();
            Assert.Null(opened!.Attachment);
            Assert.Equal(12, opened.Target!.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_map_answers_for_the_node_or_link_under_the_pointer()
    {
        var a = new MapNode(1) { Name = "edge-01", X = 100, Y = 100 };
        var b = new MapNode(2) { Name = "edge-02", X = 300, Y = 100 };
        var link = new MapEdge(a, b, new DesktopNMS.Core.Topology.TopologyEdge(1, 2, []));
        var canvas = new DesktopNMS.Views.Maps.NetworkMapCanvas { Nodes = [a, b], Edges = [link] };
        var window = new Window { Content = canvas, Width = 500, Height = 300 };
        window.Show();
        try
        {
            var source = (IIntelligenceTargetSource)canvas;
            var points = Enumerable.Range(0, 100).SelectMany(x => Enumerable.Range(0, 60).Select(y => new Point(x * 5, y * 5))).ToArray();
            var hits = points.Select(p => source.IntelligenceTarget(p)).Where(h => h is not null).Distinct().ToArray();
            Assert.Equal(3, hits.Length);
            Assert.Contains(link, hits);
            Assert.Null(source.IntelligenceTarget(null));
            canvas.SelectedNode = b;
            Assert.Same(b, source.IntelligenceTarget(null));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Explain_this_graph_asks_with_the_question_ready_and_hides_when_unavailable()
    {
        var button = new ExplainGraphButton { DataContext = new IntelligenceSubject(null, new("Graph", "Traffic", new Dictionary<string, string> { ["graph_type"] = "port_bits" })) };
        var window = new Window { Content = button };
        (IntelligenceChatRequest Request, string? Draft)? asked = null;
        IntelligenceObjectMenu.Attach(window, Host((request, _, draft) => asked = (request, draft)));
        window.Show();
        try
        {
            Assert.True(button.IsVisible);
            button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window.MouseDown(new Point(10, 10), MouseButton.Left);
            button.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal("Explain this graph", asked!.Value.Draft);
            Assert.Equal("port_bits", asked.Value.Request.Attachment!.Fields["graph_type"]);
        }
        finally { window.Close(); }

        // With only one chat kept, a new one would end it.
        var single = new ExplainGraphButton { DataContext = button.DataContext };
        var singleWindow = new Window { Content = single };
        bool? joined = null;
        IntelligenceObjectMenu.Attach(singleWindow, Host((_, current, _) => joined = current) with { EndsCurrentChat = () => true });
        singleWindow.Show();
        single.Focus();
        singleWindow.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(joined);
        singleWindow.Close();

        var plain = new ExplainGraphButton();
        var without = new Window { Content = plain };
        without.Show();
        Assert.False(plain.IsVisible);
        without.Close();
    }

    private static void Attach(Window window, Action<IntelligenceChatRequest> open)
        => IntelligenceObjectMenu.Attach(window, Host((request, _, _) => open(request)));

    private static IntelligenceMenuHost Host(Action<IntelligenceChatRequest, bool, string?> start) => new(
        value => IntelligenceObjectTargets.Subject(value) is { } subject ? new(subject.Target, "https://nms.example.net", "account") { Attachment = subject.Attachment } : null,
        () => true, () => true, () => null, () => false,
        (request, current, draft) => { start(request, current, draft); return Task.CompletedTask; });
}
