using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #686: a location's coordinates read as a status, and a pin stacked on
/// another location's is flagged.
/// </summary>
public sealed class LocationListItemTests
{
    private static LocationListItemViewModel Item(double? lat, double? lon, bool locked = true) =>
        new(new Location { Id = 1, Name = "HQ-DC1", Latitude = lat, Longitude = lon, FixedCoordinates = locked }, _ => { }, _ => { }, _ => { }, _ => { });

    [Theory]
    [InlineData(51.5007, -0.1246, true, "Locked")]
    [InlineData(51.5007, -0.1246, false, "Not locked")]
    [InlineData(null, null, true, "No coordinates")]
    [InlineData(51.5007, null, true, "No coordinates")]
    public void Coordinates_read_as_a_status(double? lat, double? lon, bool locked, string expected)
    {
        Assert.Equal(expected, Item(lat, lon, locked).CoordinatesStatus);
    }

    [Fact]
    public void Missing_or_shared_coordinates_need_attention()
    {
        Assert.True(Item(null, null).NeedsAttention);

        var shared = Item(51.5007, -0.1246);
        Assert.False(shared.NeedsAttention);

        shared.SharedWith = ["HQ-Floor1", "HQ-Floor2", "HQ-Floor3", "HQ-Floor4"];
        Assert.True(shared.SharesCoordinates);
        Assert.True(shared.NeedsAttention);
        Assert.Equal("Same coordinates as HQ-Floor1, HQ-Floor2, HQ-Floor3 and 1 more: their pins stack on the geographical map.", shared.SharedToolTip);
    }

    [Fact]
    public void Row_actions_are_named_after_the_location()
    {
        var item = Item(1, 1);

        Assert.Equal("Edit HQ-DC1", item.EditName);
        Assert.Equal("More actions for HQ-DC1", item.MoreActionsName);
    }

    [Fact]
    public void The_missing_or_shared_view_keeps_shared_locations_after_a_load()
    {
        IReadOnlyList<Location> locations =
        [
            new() { Id = 1, Name = "HQ-DC1", Latitude = 51.5007, Longitude = -0.1246, FixedCoordinates = true },
            new() { Id = 2, Name = "HQ-Floor1", Latitude = 51.50071, Longitude = -0.12459, FixedCoordinates = true },
            new() { Id = 3, Name = "Branch-North", Latitude = 53.4808, Longitude = -2.2426, FixedCoordinates = true },
            new() { Id = 4, Name = "Lab-Annex" },

            // Both show 0.0313 / 1.0000, so both are Shared, whatever Math.Round's midpoint rule says.
            new() { Id = 5, Name = "Edge-A", Latitude = 0.03125, Longitude = 1, FixedCoordinates = true },
            new() { Id = 6, Name = "Edge-B", Latitude = 0.03126, Longitude = 1, FixedCoordinates = true },
        ];
        var locationsApi = Proxy<ILocationsApi>((method, _) => method.Name == nameof(ILocationsApi.ListAsync) ? Task.FromResult(locations) : null);
        var devicesApi = Proxy<IDevicesApi>((method, _) => method.Name == nameof(IDevicesApi.ListAsync) ? Task.FromResult<IReadOnlyList<Device>>([]) : null);
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Locations" => locationsApi,
            "get_Devices" => devicesApi,
            _ => null,
        });
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var store = Proxy<ISettingsStore>((_, _) => null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        using var monitor = new DeviceMonitor(client, session, store, cache, alerts, Proxy<IAppActivity>((_, _) => null), NullLogger<DeviceMonitor>.Instance);
        var vm = new LocationsViewModel(client, session, Proxy<IWindowService>((_, _) => null), monitor, NullLogger<LocationsViewModel>.Instance)
        {
            ShowOnlyNeedingAttention = true, // filtered before the load, as after an edit or refresh
        };

        vm.OnShown();

        Assert.Equal(["Edge-A", "Edge-B", "HQ-DC1", "HQ-Floor1", "Lab-Annex"], vm.LocationsView.Cast<LocationListItemViewModel>().Select(l => l.Name));
        Assert.Equal(5, vm.NeedsAttentionCount);
        Assert.Equal("6 locations · 1 without coordinates · 4 sharing coordinates", vm.SummaryText);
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
