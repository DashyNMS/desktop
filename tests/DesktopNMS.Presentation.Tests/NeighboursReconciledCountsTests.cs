using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #679: reconciled header and chip counts across multi-link
/// neighbours, hidden counts before the first snapshot arrives, single-line
/// description collapsing with inline expansion, and MAC copy accessibility.
/// </summary>
public sealed class NeighboursReconciledCountsTests
{
    [Fact]
    public void Hides_counts_before_first_snapshot_arrives()
    {
        var tcs = new TaskCompletionSource<NeighbourSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = CreateViewModel(tcs.Task);

        Assert.False(vm.HasLoadedSnapshot);
        Assert.Equal("Loading LLDP and CDP neighbours…", vm.SubtitleText);
        Assert.Equal(string.Empty, Assert.Single(vm.Neighbourhoods).CountText);
    }

    [Fact]
    public async Task Reconciles_all_chip_and_state_totals_when_neighbour_has_multiple_links()
    {
        // One neighbour (same MAC) seen on two live switch ports -> 2 links, 1 unique neighbour.
        var n1 = new Neighbour(Name: "ap-lobby", Description: "Vendor OS\nLine 2\nLine 3", RemotePort: "eth0", Mac: "aa:bb:cc:dd:ee:01", Protocol: "lldp", SwitchDeviceId: 1, SwitchPortId: 10, RemoteDeviceId: null, Active: true);
        var n2 = new Neighbour(Name: "ap-lobby", Description: "Vendor OS\nLine 2\nLine 3", RemotePort: "eth1", Mac: "aa:bb:cc:dd:ee:01", Protocol: "lldp", SwitchDeviceId: 2, SwitchPortId: 20, RemoteDeviceId: null, Active: true);
        var n3 = new Neighbour(Name: "ap-office", Description: "Short banner", RemotePort: "eth0", Mac: "aa:bb:cc:dd:ee:02", Protocol: "lldp", SwitchDeviceId: 1, SwitchPortId: 11, RemoteDeviceId: null, Active: true);

        var ports = new Dictionary<int, Port>
        {
            [10] = new Port { PortId = 10, DeviceId = 1, IfName = "Gi1/0/1", IfOperStatus = "up", IfAdminStatus = "up" },
            [20] = new Port { PortId = 20, DeviceId = 2, IfName = "Gi1/0/2", IfOperStatus = "up", IfAdminStatus = "up" },
            [11] = new Port { PortId = 11, DeviceId = 1, IfName = "Gi1/0/3", IfOperStatus = "down", IfAdminStatus = "up" },
        };

        var snapshot = new NeighbourSnapshot(
            new[] { n1, n2, n3 },
            ports,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            DateTimeOffset.UtcNow);

        using var vm = CreateViewModel(Task.FromResult(snapshot));
        vm.OnShown();
        await Task.Delay(50);

        Assert.True(vm.HasLoadedSnapshot);
        Assert.Equal(3, vm.Items.Count);
        Assert.Equal(2, vm.UniqueNeighbourCount);
        Assert.Equal(2, vm.UpCount);
        Assert.Equal(1, vm.DownCount);
        Assert.Equal(0, vm.OtherCount);

        // All chip count reconciles with Up + Down + Other.
        var allChip = Assert.Single(vm.Neighbourhoods);
        Assert.Equal(vm.UpCount + vm.DownCount + vm.OtherCount, allChip.Count);
        Assert.Equal("3 links (2 neighbours) · 2 up · 1 down", vm.SubtitleText);
    }

    [Fact]
    public async Task A_link_from_all_ports_chooses_that_ports_row_even_before_the_first_load()
    {
        Neighbour On(int port, bool active = true) => new("ap-lobby", null, "eth0", "aa:bb:cc:dd:ee:01", "lldp", 1, port, null, active);
        var ports = new[] { 10, 11, 12 }.ToDictionary(id => id, id => new Port { PortId = id, DeviceId = 1, IfName = $"Gi{id}", IfOperStatus = id == 12 ? "down" : "up", IfAdminStatus = "up" });
        var loading = new TaskCompletionSource<NeighbourSnapshot>();
        using var vm = CreateViewModel(loading.Task);
        vm.OnShown();
        vm.SearchText = "nothing";
        NeighbourItemViewModel? scrolledTo = null;
        vm.ScrollRequested += (_, item) => scrolledTo = item;

        vm.Show(On(11));
        loading.SetResult(new NeighbourSnapshot([On(10), On(11), On(12)], ports, new Dictionary<string, string>(), DateTimeOffset.Now));
        await Task.Delay(50);

        Assert.Equal(11, vm.SelectedItem?.Neighbour.SwitchPortId);
        Assert.Same(vm.SelectedItem, scrolledTo);
        Assert.Equal(string.Empty, vm.SearchText);

        // Port 12's link is an old one the table leaves out: the neighbour is shown where it is now.
        vm.Show(On(12));
        Assert.Equal(10, vm.SelectedItem?.Neighbour.SwitchPortId);
    }

    [Fact]
    public void Collapses_multiline_description_to_one_line_and_supports_inline_expansion()
    {
        var neighbour = new Neighbour(
            Name: "core-ap-01",
            Description: "Cisco IOS Software\r\nVersion 17.9.4\nCopyright (c) Example Corp\nTechnical Support",
            RemotePort: "eth0",
            Mac: "aa:bb:cc:dd:ee:ff",
            Protocol: "lldp",
            SwitchDeviceId: 1,
            SwitchPortId: 10,
            RemoteDeviceId: null,
            Active: true);

        var row = new NeighbourItemViewModel(neighbour, null, null, null);

        Assert.DoesNotContain("\n", row.DescriptionText);
        Assert.DoesNotContain("\r", row.DescriptionText);
        Assert.Equal("Cisco IOS Software Version 17.9.4 Copyright (c) Example Corp Technical Support", row.DescriptionText);
        Assert.Contains("\n", row.FullDescriptionText);
        Assert.True(row.HasExpandableDescription);
        Assert.False(row.IsDescriptionExpanded);
        Assert.True(row.ToggleDescriptionExpandedCommand.CanExecute(null));

        row.ToggleDescriptionExpandedCommand.Execute(null);
        Assert.True(row.IsDescriptionExpanded);
        Assert.Contains("Hide full description", row.DescriptionExpandAccessibleName);

        Assert.True(row.HasMac);
        Assert.Equal("Copy MAC address aa:bb:cc:dd:ee:ff for core-ap-01", row.CopyMacAccessibleName);
        Assert.Equal("Copy aa:bb:cc:dd:ee:ff", row.CopyMacToolTip);
        row.IsMacCopied = true;
        Assert.Equal("Copied aa:bb:cc:dd:ee:ff", row.CopyMacToolTip);
    }

    [Fact]
    public async Task Shows_error_subtitle_instead_of_loading_when_initial_fetch_fails()
    {
        var failed = Task.FromException<NeighbourSnapshot>(new LibreNmsApiException("Server unreachable", null));
        using var vm = CreateViewModel(failed);
        vm.OnShown();
        await Task.Delay(50);

        Assert.False(vm.HasLoadedSnapshot);
        Assert.True(vm.HasError);
        Assert.Equal("Couldn't load neighbours", vm.SubtitleText);
    }

    private static NeighboursViewModel CreateViewModel(Task<NeighbourSnapshot> snapshotTask)
    {
        var directory = Proxy<INeighbourDirectory>((method, _) =>
            method.Name == nameof(INeighbourDirectory.GetAsync) ? snapshotTask : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var appSettings = new AppSettings();
        var settings = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? appSettings : null);
        var devices = Proxy<IDeviceCache>((_, _) => null);
        var windows = Proxy<IWindowService>((_, _) => null);

        return new NeighboursViewModel(directory, client, session, settings, devices, windows, NullLogger<NeighboursViewModel>.Instance);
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
