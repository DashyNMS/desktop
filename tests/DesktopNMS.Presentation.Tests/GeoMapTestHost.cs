using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// A Geographical map view model over made-up locations and devices (#689).
/// Shared with the headless UI tests, so the view is tested on the real one.
/// </summary>
internal sealed class GeoMapTestHost : IDisposable
{
    private readonly AlertMonitor _alerts;
    private readonly DeviceMonitor _devices;

    public GeoMapTestHost()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var locations = Proxy<ILocationsApi>((method, _) =>
        {
            if (method.Name != nameof(ILocationsApi.ListAsync))
            {
                return null;
            }

            LocationLoads++;
            return Task.FromResult<IReadOnlyList<Location>>(Locations);
        });
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Locations" ? locations : null);
        var membership = Proxy<IDeviceGroupMembershipService>((method, _) => method.Name == "get_GroupNames" ? Array.Empty<string>() : null);
        var windows = Proxy<IWindowService>((method, args) =>
        {
            WindowCalls.Add((method.Name, args?.FirstOrDefault()));
            return null;
        });

        _alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        _devices = new DeviceMonitor(client, session, store, cache, _alerts, activity, NullLogger<DeviceMonitor>.Instance);
        Map = new GeoMapViewModel(_devices, client, membership, Proxy<IMapTiles>((_, _) => null), session, store, windows, NullLogger<GeoMapViewModel>.Instance);
    }

    public GeoMapViewModel Map { get; }

    public List<Location> Locations { get; } =
    [
        new Location { Id = 1, Name = "HQ-DC1", Latitude = 51.5, Longitude = -0.12 },
        new Location { Id = 2, Name = "Branch-North", Latitude = 53.8, Longitude = -1.55 },
        new Location { Id = 3, Name = "Warehouse-1", Latitude = 53.48, Longitude = -2.24 },
        new Location { Id = 4, Name = "Store-Room" },
    ];

    public List<Device> Fleet { get; } =
    [
        At(1, "hq-core-01", 1), At(2, "hq-core-02", 1),
        At(3, "north-core-01", 2), At(4, "north-edge-02", 2, up: false),
        At(5, "warehouse-sw-01", 3),
    ];

    public int LocationLoads { get; private set; }

    public List<(string Name, object? Argument)> WindowCalls { get; } = [];

    public static Device At(int id, string hostname, int? locationId, bool up = true) =>
        new() { DeviceId = id, Hostname = hostname, LocationId = locationId, Status = up };

    /// <summary>Loads the locations, then polls the devices. The monitor polls on a background loop, so its event is raised directly.</summary>
    public void Load()
    {
        Map.RefreshCommand.Execute(null);
        Poll();
    }

    public void Poll()
    {
        var field = typeof(DeviceMonitor).GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = new DevicePollResult { Succeeded = true, Devices = Fleet.ToList(), CompletedAt = DateTimeOffset.Now };
        ((EventHandler<DevicePollResult>?)field.GetValue(_devices))?.Invoke(_devices, result);
    }

    public void Dispose()
    {
        Map.Dispose();
        _devices.Dispose();
        _alerts.Dispose();
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Handler(targetMethod!, args);
            return result is null && targetMethod!.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : result ?? (targetMethod!.ReturnType == typeof(Task) ? Task.CompletedTask : null);
        }
    }
}
