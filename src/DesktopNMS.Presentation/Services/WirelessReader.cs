using DesktopNMS.Core.Api;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services;

/// <summary>One device and the wireless readings LibreNMS still polls on it.</summary>
public sealed record DeviceWireless(Device Device, IReadOnlyList<WirelessSensor> Readings);

/// <summary>What a read of the network's wireless devices came back with.</summary>
/// <param name="Devices">Every device with a reading.</param>
/// <param name="Unread">Devices that should have readings but couldn't be asked.</param>
/// <param name="Error">Why there are no readings at all, when a failure may be the reason.</param>
/// <param name="IsUncertain">The error is only from some devices nobody knows to be wireless: there may be nothing to read.</param>
public sealed record WirelessFleetResult(IReadOnlyList<DeviceWireless> Devices, IReadOnlyList<Device> Unread, LibreNmsApiException? Error, bool IsUncertain);

/// <summary>
/// Reads the whole network's wireless readings, for the dashboard widget (#55)
/// and the Wireless page (#130), so the two always count the same devices.
/// LibreNMS only lists them per device, so which devices to ask is worked out
/// once (see <see cref="WirelessFleet"/>): one device of each OS first, then
/// only the devices of the OSes that answered with any. A device LibreNMS
/// itself calls wireless is asked whatever its OS said, as one of an OS whose
/// devices are all down could otherwise never be found.
/// </summary>
public sealed class WirelessReader
{
    private const int MaxConcurrentRequests = 4;
    private const string WirelessType = "wireless";

    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private HashSet<string> _probedOses = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _wirelessOses = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<int> _withoutReadings = [];

    public WirelessReader(ILibreNmsClient client, ILogger logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>Forgets which OSes and devices have readings: they were another server's.</summary>
    public void Forget()
    {
        // New sets rather than emptied ones: a read still running would add the old server's back to them.
        _probedOses = new(StringComparer.OrdinalIgnoreCase);
        _wirelessOses = new(StringComparer.OrdinalIgnoreCase);
        _withoutReadings = [];
    }

    /// <summary>Call on the UI thread, as what it learns about the network isn't locked.</summary>
    /// <param name="fleet">Every device, so an OS is learnt about whichever devices are wanted.</param>
    /// <param name="includes">Which devices are wanted; null for all of them.</param>
    public async Task<WirelessFleetResult> ReadAsync(IReadOnlyList<Device> fleet, Func<Device, bool>? includes = null)
    {
        var (probedOses, wirelessOses, withoutReadings) = (_probedOses, _wirelessOses, _withoutReadings);

        // Every OS the first time, then only ones that newly appear.
        var probes = WirelessFleet.ProbeCandidates(fleet, probedOses);
        var probed = await FetchAsync(probes).ConfigureAwait(true);

        // One that couldn't be asked is asked again next time.
        foreach (var probe in probes.Where(p => probed.Readings.ContainsKey(p.DeviceId)))
        {
            probedOses.Add(probe.Os!);
            if (probed.Readings[probe.DeviceId].Count > 0)
            {
                wirelessOses.Add(probe.Os!);
            }
            else
            {
                withoutReadings.Add(probe.DeviceId);
            }
        }

        var wanted = includes is null ? fleet : fleet.Where(includes).ToList();
        var known = WirelessFleet.DevicesToPoll(wanted, wirelessOses);
        var devices = known
            .Concat(wanted.Where(d => !d.Disabled && string.Equals(d.Type, WirelessType, StringComparison.OrdinalIgnoreCase) && !withoutReadings.Contains(d.DeviceId)))
            .DistinctBy(d => d.DeviceId)
            .ToList();

        // A probe has just answered for its own device.
        var rest = await FetchAsync(devices.Where(d => !probed.Readings.ContainsKey(d.DeviceId)).ToList()).ConfigureAwait(true);
        var readings = devices
            .Select(d => (Device: d, Readings: probed.Readings.GetValueOrDefault(d.DeviceId) ?? rest.Readings.GetValueOrDefault(d.DeviceId)))
            .ToList();
        var knownIds = known.Select(d => d.DeviceId).ToHashSet();
        foreach (var (device, _) in readings.Where(r => r.Readings is { Count: 0 } && !knownIds.Contains(r.Device.DeviceId)))
        {
            withoutReadings.Add(device.DeviceId);
        }

        var found = readings.Where(r => r.Readings is { Count: > 0 }).Select(r => new DeviceWireless(r.Device, r.Readings!)).ToList();
        var unread = readings.Where(r => r.Readings is null).Select(r => r.Device).ToList();
        return new(found, unread, found.Count == 0 ? rest.Error ?? probed.Error : null, IsUncertain: unread.Count == 0 && probed.Readings.Count > 0);
    }

    /// <summary>Each device's readings, a few requests at a time; one that fails is left out rather than failing the lot.</summary>
    private async Task<(Dictionary<int, IReadOnlyList<WirelessSensor>> Readings, LibreNmsApiException? Error)> FetchAsync(IReadOnlyList<Device> devices)
    {
        var results = new Dictionary<int, IReadOnlyList<WirelessSensor>>();
        LibreNmsApiException? error = null;
        using var gate = new SemaphoreSlim(MaxConcurrentRequests);

        async Task One(Device device)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var sensors = await _client.Devices.GetWirelessSensorsAsync(device.DeviceId).ConfigureAwait(false);
                lock (results)
                {
                    results[device.DeviceId] = sensors.Where(s => !s.Deleted).ToList();
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogDebug(ex, "Could not load wireless sensors for device {DeviceId}", device.DeviceId);
                lock (results)
                {
                    error ??= ex;
                }
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(devices.Select(One)).ConfigureAwait(true);
        return (results, error);
    }
}
