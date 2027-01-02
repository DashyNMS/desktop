using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Verifies the navigation rail default-expansion, persistence and Alerts accessible-name
/// formatting introduced for #669.
/// </summary>
public sealed class NavRailAndStatusBarTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dashy-nav-rail-" + Guid.NewGuid().ToString("N"));

    public NavRailAndStatusBarTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(false, null, 1280, true)]
    [InlineData(false, null, 1920, true)]
    [InlineData(false, null, 1279, false)]
    [InlineData(false, null, 1024, false)]
    [InlineData(false, false, 1920, false)]
    [InlineData(true, false, 1920, false)]
    [InlineData(false, true, 1024, true)]
    [InlineData(true, null, 1024, true)]
    public void Initial_nav_state_defaults_expanded_on_wide_windows_and_honours_explicit_choice(
        bool settingsNavExpanded, bool? savedPreference, double windowWidth, bool expected)
    {
        Assert.Equal(expected, NavRailPreference.ResolveInitial(settingsNavExpanded, savedPreference, windowWidth));
    }

    [Fact]
    public void Nav_preference_round_trips_both_states_and_handles_missing_or_corrupt_files()
    {
        var file = Path.Combine(_root, "nav-rail.json");
        Assert.Null(NavRailPreference.Load(file));

        NavRailPreference.Save(expanded: false, file);
        Assert.False(NavRailPreference.Load(file));

        NavRailPreference.Save(expanded: true, file);
        Assert.True(NavRailPreference.Load(file));

        File.WriteAllText(file, "not-json");
        Assert.Null(NavRailPreference.Load(file));
    }

    [Theory]
    [InlineData(false, 10, 5, "10", "Alerts")]
    [InlineData(true, 0, 0, "0", "Alerts")]
    [InlineData(true, 18, 18, "18", "Alerts, 18 critical")]
    [InlineData(true, 120, 120, "99+", "Alerts, 99+ critical")]
    [InlineData(true, 120, 105, "99+", "Alerts, 99+ alerts, 99+ critical")]
    [InlineData(true, 18, 5, "18", "Alerts, 18 alerts, 5 critical")]
    [InlineData(true, 1, 0, "1", "Alerts, 1 alert")]
    [InlineData(true, 7, 0, "7", "Alerts, 7 alerts")]
    public void Alerts_nav_accessible_name_includes_badge_count_and_severity(
        bool showBadge, int totalCount, int criticalCount, string badgeText, string expected)
    {
        Assert.Equal(expected, MainViewModel.FormatAlertsNavAccessibleName(showBadge, totalCount, criticalCount, badgeText));
    }

    [Theory]
    [InlineData(MainTab.Dashboard, "All widgets up to date.", "10 devices", 5, "OK.", 10, 10, "All widgets up to date")]
    [InlineData(MainTab.Devices, "Dash", "12 of 20 devices shown.", 5, "OK.", 10, 10, "12 of 20 devices shown")]
    [InlineData(MainTab.Health, "Dash", "Devices", 12, "3 critical.", 10, 10, "12 shown · 3 critical")]
    [InlineData(MainTab.Health, "Dash", "Devices", 12, "", 10, 10, "12 shown")]
    [InlineData(MainTab.Alerts, "Dash", "Devices", 12, "OK", 10, 10, "10 shown")]
    [InlineData(MainTab.Alerts, "Dash", "Devices", 12, "OK", 4, 10, "4 of 10 shown")]
    [InlineData(MainTab.Groups, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.Locations, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.Neighbours, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.MapsNetwork, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.MapsGeographical, "Dash", "Devices", 12, "OK", 10, 10, GeoMapViewModel.StatusBarHint)]
    [InlineData(MainTab.LogsEvents, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.Rules, "Dash", "Devices", 12, "OK", 10, 10, "")]
    [InlineData(MainTab.Templates, "Dash", "Devices", 12, "OK", 10, 10, "")]
    public void Status_bar_summary_describes_only_the_active_tab(
        MainTab tab, string dashboardStatus, string devicesSummary, int healthVisible, string healthStatus,
        int alertsVisible, int alertsTotal, string expected)
    {
        Assert.Equal(expected, MainViewModel.FormatStatusBarSummary(
            tab, dashboardStatus, devicesSummary, healthVisible, healthStatus, alertsVisible, alertsTotal));
    }

    [Theory]
    [InlineData(MainTab.Ports, "Ports")]
    [InlineData(MainTab.PortGroups, "Ports")]
    [InlineData(MainTab.Neighbours, "Ports")]
    [InlineData(MainTab.RoutingBgp, "Routing")]
    [InlineData(MainTab.RoutingOspf, "Routing")]
    [InlineData(MainTab.RoutingVrfs, "Routing")]
    [InlineData(MainTab.Health, "Health")]
    [InlineData(MainTab.Wireless, "Health")]
    [InlineData(MainTab.Dependencies, "Devices")]
    [InlineData(MainTab.MapsDependencies, "Maps")]
    public void A_page_opens_exactly_one_section_of_the_sidebar(MainTab tab, string section)
    {
        using var host = new AlertListTestHost();

        // Set underneath: the other pages here are stand-ins, which can't be shown.
        typeof(MainViewModel).GetField("_selectedTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(host.Main, tab);

        var open = new (string Name, bool IsOpen)[]
        {
            ("Alerts", host.Main.IsAlertsFamilyTabSelected), ("Devices", host.Main.IsDevicesFamilyTabSelected), ("Ports", host.Main.IsPortsFamilyTabSelected),
            ("Routing", host.Main.IsRoutingFamilyTabSelected), ("Health", host.Main.IsHealthFamilyTabSelected), ("Maps", host.Main.IsMapsFamilyTabSelected), ("Logs", host.Main.IsLogsFamilyTabSelected),
        };
        Assert.Equal(section, Assert.Single(open, s => s.IsOpen).Name);
    }

    [Theory]
    [InlineData("Zoom 100% · all labels shown · Scroll to zoom.", "Zoom 100% · all labels shown · Scroll to zoom")]
    [InlineData("", "")]
    public void Status_bar_summary_includes_network_map_zoom_and_navigation_hint(string mapStatus, string expected)
    {
        Assert.Equal(expected, MainViewModel.FormatStatusBarSummary(
            MainTab.MapsNetwork, "Dash", "Devices", 12, "OK", 10, 10, mapStatus));
    }

    [Theory]
    [InlineData("never", "52s", "Not updated yet · next refresh in 52s")]
    [InlineData("11:04:28", "52s", "Updated 11:04:28 · next refresh in 52s")]
    public void Status_bar_freshness_handles_first_poll_and_timestamps(string updated, string next, string expected)
    {
        Assert.Equal(expected, MainViewModel.FormatFreshness(updated, next));
    }
}
