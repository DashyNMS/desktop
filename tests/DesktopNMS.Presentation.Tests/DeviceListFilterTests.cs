using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Verifies the positive-selection filter popover draft, active filter counts
/// and DeviceItemViewModel presentation rules added for #667.
/// </summary>
public sealed class DeviceListFilterTests
{
    [Fact]
    public void Filter_popover_starts_unchecked_when_no_live_filter_is_active()
    {
        var type = CreateFacet(("network", "Network", 12), ("server", "Server", 5));
        var location = CreateFacet(("hq", "HQ-DC1", 10), ("branch", "Branch-North", 7));
        var group = CreateFacet(("core", "Core", 4));
        var appliedCount = 0;

        var popover = new DeviceFilterPopoverViewModel(type, location, group, () => appliedCount++);
        popover.Open();

        Assert.Equal(0, popover.TotalSelectedCount);
        Assert.All(popover.Type.Options, o => Assert.False(o.IsChecked));
        Assert.All(popover.Location.Options, o => Assert.False(o.IsChecked));
        Assert.All(popover.Group.Options, o => Assert.False(o.IsChecked));
        Assert.Equal("Type", popover.Type.HeaderText);
        Assert.Equal("Apply", popover.ApplyButtonText);
        Assert.False(popover.ResetCommand.CanExecute(null));
        Assert.Equal(0, appliedCount);
    }

    [Fact]
    public void Filter_popover_defers_changes_until_apply_and_resets_cleanly()
    {
        var type = CreateFacet(("network", "Network", 12), ("server", "Server", 5));
        var location = CreateFacet(("hq", "HQ-DC1", 10), ("branch", "Branch-North", 7));
        var group = CreateFacet(("core", "Core", 4));
        var appliedCount = 0;

        var popover = new DeviceFilterPopoverViewModel(type, location, group, () => appliedCount++);
        popover.Open();

        popover.Type.Options.Single(o => o.Key == "network").IsChecked = true;
        popover.Location.Options.Single(o => o.Key == "hq").IsChecked = true;

        // Live facets stay untouched until Apply is clicked.
        Assert.False(type.HasActiveFilter);
        Assert.False(location.HasActiveFilter);
        Assert.Equal(2, popover.TotalSelectedCount);
        Assert.Equal("Type (1)", popover.Type.HeaderText);
        Assert.Equal("Location (1)", popover.Location.HeaderText);
        Assert.Equal("Apply (2)", popover.ApplyButtonText);

        popover.ApplyCommand.Execute(null);

        Assert.Equal(1, appliedCount);
        Assert.True(type.HasActiveFilter);
        Assert.True(type.Allows("network"));
        Assert.False(type.Allows("server"));
        Assert.True(location.HasActiveFilter);
        Assert.True(location.Allows("hq"));
        Assert.False(location.Allows("branch"));
        Assert.False(group.HasActiveFilter);

        // Re-opening reflects the currently active positive selections.
        popover.Open();
        Assert.Equal(2, popover.TotalSelectedCount);
        Assert.True(popover.Type.Options.Single(o => o.Key == "network").IsChecked);
        Assert.False(popover.Type.Options.Single(o => o.Key == "server").IsChecked);
        Assert.True(popover.ResetCommand.CanExecute(null));

        // Reset clears both draft and live filters.
        popover.ResetCommand.Execute(null);

        Assert.Equal(2, appliedCount);
        Assert.Equal(0, popover.TotalSelectedCount);
        Assert.False(type.HasActiveFilter);
        Assert.False(location.HasActiveFilter);
        Assert.False(group.HasActiveFilter);
    }

    [Fact]
    public void Filter_popover_preserves_new_keys_in_untouched_facets_added_while_open()
    {
        var type = CreateFacet(("network", "Network", 10), ("server", "Server", 5));
        type.IsolateOne("network", notify: false);
        var location = CreateFacet(("hq", "HQ-DC1", 10), ("branch", "Branch-North", 5));
        var group = CreateFacet(("core", "Core", 4));

        var popover = new DeviceFilterPopoverViewModel(type, location, group, () => { });
        popover.Open();

        // A background poll adds a new type while the popover is open; FilterFacet.Apply includes it by default.
        type.Apply(new[] { ("network", "Network", 10), ("server", "Server", 5), ("wireless", "Wireless", 2) });
        Assert.True(type.Allows("wireless"));

        // User only edits Location and clicks Apply; untouched Type facet keeps the newly arrived key.
        popover.Location.Options.Single(o => o.Key == "hq").IsChecked = true;
        popover.ApplyCommand.Execute(null);

        Assert.True(type.Allows("network"));
        Assert.False(type.Allows("server"));
        Assert.True(type.Allows("wireless"));
        Assert.True(location.Allows("hq"));
        Assert.False(location.Allows("branch"));
    }

    [Fact]
    public void DeviceItemViewModel_builds_two_line_subtitle_and_detail_uptime_without_duplicating_ip()
    {
        var upDevice = new Device
        {
            DeviceId = 1,
            Hostname = "core-sw-01.example.net",
            Ip = "192.0.2.11",
            Status = true,
            Uptime = 90_000,
        };
        var upItem = new DeviceItemViewModel(upDevice, DeviceNameStyle.Hostname, _ => { });
        Assert.Equal("192.0.2.11", upItem.DeviceSubtitle);
        Assert.True(upItem.HasDeviceSubtitle);
        Assert.Equal("1d 1h", upItem.DetailUptimeText);
        Assert.Equal("Pin core-sw-01.example.net", upItem.PinButtonName);

        upItem.IsPinned = true;
        Assert.Equal("Unpin core-sw-01.example.net", upItem.PinButtonName);

        var ipNamedDownDevice = new Device
        {
            DeviceId = 2,
            Hostname = "198.51.100.14",
            Ip = "198.51.100.14",
            Status = false,
        };
        var downItem = new DeviceItemViewModel(ipNamedDownDevice, DeviceNameStyle.Hostname, _ => { });
        Assert.False(downItem.HasDeviceSubtitle);
        Assert.Equal("Unknown (device down)", downItem.DetailUptimeText);
        Assert.True(downItem.IsDown);

        var disabledDevice = new Device
        {
            DeviceId = 3,
            Hostname = "retired-01.example.net",
            Ip = "198.51.100.99",
            Disabled = true,
        };
        var disabledItem = new DeviceItemViewModel(disabledDevice, DeviceNameStyle.Hostname, _ => { });
        Assert.Equal("Not monitored", disabledItem.DetailUptimeText);
        Assert.True(disabledItem.IsDisabled);
    }

    private static FilterFacet CreateFacet(params (string Key, string Display, int Count)[] entries)
    {
        var facet = new FilterFacet(() => { });
        facet.Apply(entries);
        return facet;
    }
}
