using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The "Device status" dashboard widget: ring gauges for up, down,
/// maintenance and disabled/ignored device counts, mirroring the Alerts
/// gauge widget. Unlike the Alerts widgets, <see cref="DeviceMonitor"/> is
/// lazily started (only the Devices tab used to start it), so this widget
/// starts it itself - it may be the only thing on the Dashboard asking for
/// device data at all. With a Spotlight (#762) it counts only the devices
/// the Spotlight covers, filtered from the same shared poll.
/// </summary>
public sealed class DeviceStatusWidgetViewModel : DashboardWidgetViewModel, IDisposable
{
    private readonly DeviceMonitor _monitor;
    private readonly IUiDispatcher _dispatcher;

    private int _upCount;
    private int _downCount;
    private int _maintenanceCount;
    private int _disabledCount;
    private int _totalCount;
    private DevicePollResult? _last;
    private int _applyVersion;
    private bool _hasCounted;

    public DeviceStatusWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, DeviceMonitor monitor, IWindowService windows,
        WidgetSpotlightServices? spotlight = null)
        : base(layout, model)
    {
        _monitor = monitor;
        EnableSpotlight(model, spotlight, () =>
        {
            // Counts for the old scope would be wrong for the new one; show none until it's worked out.
            Count(Array.Empty<Device>(), ImmutableHashSet<int>.Empty, live: false);
            _hasCounted = false;
            _ = ApplyAsync();
        });

        // Each count opens the Devices tab showing just those devices (#212).
        OpenUpCommand = new RelayCommand(() => windows.ShowDevicesWithState(DeviceState.Up));
        OpenDownCommand = new RelayCommand(() => windows.ShowDevicesWithState(DeviceState.Down));
        OpenMaintenanceCommand = new RelayCommand(() => windows.ShowDevicesWithState(DeviceState.Maintenance));
        OpenDisabledCommand = new RelayCommand(() => windows.ShowDevicesWithState(DeviceState.Disabled));
        _dispatcher = UiThread.Dispatcher;

        _monitor.Polled += OnPolled;

        // Lazily started, unlike AlertMonitor - a Dashboard-only user who
        // never opens the Devices tab still needs this running.
        _monitor.Start();
        _monitor.RequestRefresh();
    }

    /// <summary>Drives the loading/empty split on this widget (issue #16) - there is no search/filter on a widget's own display, so IsNoMatches never applies here.</summary>
    public ListLoadState LoadState { get; } = new();

    public int UpCount => _upCount;

    public int DownCount => _downCount;

    public int MaintenanceCount => _maintenanceCount;

    /// <summary>Covers both Disabled and Ignored, same as the Devices tab's own grouping.</summary>
    public int DisabledCount => _disabledCount;

    public int TotalCount => _totalCount;

    /// <summary>"1 device", "154 devices".</summary>
    public string TotalText => _totalCount == 1 ? "1 device" : _totalCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " devices";

    public RelayCommand OpenUpCommand { get; }

    public RelayCommand OpenDownCommand { get; }

    public RelayCommand OpenMaintenanceCommand { get; }

    public RelayCommand OpenDisabledCommand { get; }

    public double UpFraction => _totalCount > 0 ? (double)_upCount / _totalCount : 0;

    public double DownFraction => _totalCount > 0 ? (double)_downCount / _totalCount : 0;

    public double MaintenanceFraction => _totalCount > 0 ? (double)_maintenanceCount / _totalCount : 0;

    public double DisabledFraction => _totalCount > 0 ? (double)_disabledCount / _totalCount : 0;

    private void OnPolled(object? sender, DevicePollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        _dispatcher.InvokeAsync(() =>
        {
            _last = result;
            _ = ApplyAsync();
        });
    }

    /// <summary>The dashboard's refresh button: work the Spotlight out again against the last poll.</summary>
    public void Reload() => _ = ApplyAsync();

    private async Task ApplyAsync()
    {
        if (_last is not { } result)
        {
            return;
        }

        var version = ++_applyVersion;
        var scope = Spotlight is { } spotlight ? await spotlight.TryResolveAsync().ConfigureAwait(true) : Core.Spotlights.SpotlightScope.WholeNetwork;

        // A Spotlight that couldn't be worked out keeps the last counts rather than showing the whole network.
        if (scope is null || version != _applyVersion)
        {
            return;
        }

        Count(result.Devices.Where(device => scope.Includes(device.DeviceId)).ToList(), result.DeviceIdsUnderMaintenance, live: _hasCounted);
        _hasCounted = true;
    }

    private void Count(IReadOnlyList<Device> devices, IReadOnlySet<int> maintenanceIds, bool live)
    {
        AnimatesValues = live;
        var up = 0;
        var down = 0;
        var maintenance = 0;
        var disabled = 0;

        foreach (var device in devices)
        {
            if (maintenanceIds.Contains(device.DeviceId))
            {
                maintenance++;
                continue;
            }

            switch (device.State)
            {
                case DeviceState.Up:
                    up++;
                    break;
                case DeviceState.Down:
                    down++;
                    break;
                default:
                    disabled++;
                    break;
            }
        }

        _upCount = up;
        _downCount = down;
        _maintenanceCount = maintenance;
        _disabledCount = disabled;
        _totalCount = devices.Count;

        OnPropertyChanged(nameof(UpCount));
        OnPropertyChanged(nameof(DownCount));
        OnPropertyChanged(nameof(MaintenanceCount));
        OnPropertyChanged(nameof(DisabledCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(UpFraction));
        OnPropertyChanged(nameof(DownFraction));
        OnPropertyChanged(nameof(MaintenanceFraction));
        OnPropertyChanged(nameof(DisabledFraction));
        LoadState.CompleteLoad(_totalCount, _totalCount);
    }

    public void Dispose() => _monitor.Polled -= OnPolled;
}
