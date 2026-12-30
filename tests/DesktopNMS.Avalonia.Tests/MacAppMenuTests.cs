using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using DesktopNMS.Infrastructure;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

public sealed class MacAppMenuTests
{
    [AvaloniaFact]
    public void Create_builds_about_updates_and_settings_items_without_avalonia_branding()
    {
        var calls = new List<string>();
        var menu = MacAppMenu.Create(
            about: () => calls.Add("about"),
            checkForUpdates: () => calls.Add("updates"),
            settings: () => calls.Add("settings"));

        Assert.Equal(4, menu.Items.Count);
        var about = Assert.IsType<NativeMenuItem>(menu.Items[0]);
        var updates = Assert.IsType<NativeMenuItem>(menu.Items[1]);
        Assert.IsType<NativeMenuItemSeparator>(menu.Items[2]);
        var settings = Assert.IsType<NativeMenuItem>(menu.Items[3]);

        Assert.Equal("About DashyNMS", about.Header);
        Assert.Equal("Check for Updates…", updates.Header);
        Assert.Equal("Settings…", settings.Header);
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Meta), settings.Gesture);
        Assert.DoesNotContain(menu.Items.OfType<NativeMenuItem>(),
            i => i.Header?.Contains("Avalonia", StringComparison.OrdinalIgnoreCase) == true);

        ((INativeMenuItemExporterEventsImplBridge)about).RaiseClicked();
        ((INativeMenuItemExporterEventsImplBridge)updates).RaiseClicked();
        ((INativeMenuItemExporterEventsImplBridge)settings).RaiseClicked();

        Assert.Equal(["about", "updates", "settings"], calls);
    }

    [AvaloniaFact]
    public void FixStandardItems_corrects_hide_others_shortcut_and_quit_header_idempotently()
    {
        var menu = MacAppMenu.Create(() => { }, () => { }, () => { });

        // Simulate the standard macOS items AvaloniaNativeMenuExporter appends.
        var services = new NativeMenuItem("Services") { Menu = new NativeMenu() };
        var hide = new NativeMenuItem("Hide DashyNMS") { Gesture = new KeyGesture(Key.H, KeyModifiers.Meta) };
        var hideOthers = new NativeMenuItem("Hide Others") { Gesture = new KeyGesture(Key.Q, KeyModifiers.Meta | KeyModifiers.Alt) };
        var showAll = new NativeMenuItem("Show All");
        var quit = new NativeMenuItem("Quit") { Gesture = new KeyGesture(Key.Q, KeyModifiers.Meta) };

        menu.Add(new NativeMenuItemSeparator());
        menu.Add(services);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(hide);
        menu.Add(hideOthers);
        menu.Add(showAll);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(quit);

        MacAppMenu.FixStandardItems(menu, "DashyNMS");
        MacAppMenu.FixStandardItems(menu, "DashyNMS");

        Assert.Equal("Services", services.Header);
        Assert.Equal("Hide DashyNMS", hide.Header);
        Assert.Equal(new KeyGesture(Key.H, KeyModifiers.Meta), hide.Gesture);
        Assert.Equal("Hide Others", hideOthers.Header);
        Assert.Equal(new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt), hideOthers.Gesture);
        Assert.Equal("Show All", showAll.Header);
        Assert.Equal("Quit DashyNMS", quit.Header);
        Assert.Equal(new KeyGesture(Key.Q, KeyModifiers.Meta), quit.Gesture);
        Assert.Equal(1, menu.Items.OfType<NativeMenuItem>().Count(i => i.Header == "Quit DashyNMS"));
        Assert.Equal(1, menu.Items.OfType<NativeMenuItem>().Count(i => i.Header == "Hide Others"));
    }

    [AvaloniaFact]
    public void CreateHelpMenu_builds_help_submenu_with_expected_commands()
    {
        var help = new DesktopNMS.Infrastructure.RelayCommand(() => { });
        var helpForPage = new DesktopNMS.Infrastructure.RelayCommand(() => { });

        var menu = MacAppMenu.CreateHelpMenu(help, helpForPage);

        var helpRoot = Assert.IsType<NativeMenuItem>(Assert.Single(menu.Items));
        Assert.Equal("Help", helpRoot.Header);
        Assert.NotNull(helpRoot.Menu);
        Assert.Equal(2, helpRoot.Menu.Items.Count);
        var homeItem = Assert.IsType<NativeMenuItem>(helpRoot.Menu.Items[0]);
        var pageItem = Assert.IsType<NativeMenuItem>(helpRoot.Menu.Items[1]);
        Assert.Equal("DashyNMS Help", homeItem.Header);
        Assert.Same(help, homeItem.Command);
        Assert.Equal("Help with This Page", pageItem.Header);
        Assert.Same(helpForPage, pageItem.Command);
    }
}
