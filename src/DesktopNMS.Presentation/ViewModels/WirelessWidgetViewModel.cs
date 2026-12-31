using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The "Wireless" dashboard widget (#55): one line per wireless controller -
/// its AP and client counts, coloured by its own LibreNMS limits (an AP
/// count dropping below its low limit goes red), down ones included - and
/// the fleet's client total, from the few devices that have any (see
/// <see cref="WirelessReader"/>). APs aren't totalled: a clustered pair of
/// controllers both report the same APs.
/// Refreshes with each device poll, on showing the Dashboard and on its
/// refresh button. A Spotlight (#762) keeps it to the controllers among the
/// devices it covers; only those are asked for their readings.
/// </summary>
public sealed class WirelessWidgetViewModel : DashboardWidgetViewModel, IDisposable
{
    private readonly DeviceMonitor _deviceMonitor;
    private readonly WirelessReader _reader;
    private readonly Action<int> _openDevice;
    private readonly IUiDispatcher _dispatcher;

    private IReadOnlyList<Device> _fleet = Array.Empty<Device>();
    private bool _isLoading;
    private bool _hasLoaded;
    private bool _hasCounted;
    private string? _errorMessage;
    private int _loadVersion;

    /// <param name="openDevice">Opens a device's Device Details on its Wireless section.</param>
    public WirelessWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, DeviceMonitor deviceMonitor, ILibreNmsClient client, ILogger logger, Action<int> openDevice,
        WidgetSpotlightServices? spotlight = null)
        : base(layout, model)
    {
        EnableSpotlight(model, spotlight, () =>
        {
            // The old scope's controllers would be wrong for the new one; show none until it's worked out.
            _hasCounted = false;
            Apply(Array.Empty<(Device, WirelessControllerSummary)>());
            Reload();
        });
        _deviceMonitor = deviceMonitor;
        _reader = new WirelessReader(client, logger);
        _openDevice = openDevice;
        _dispatcher = UiThread.Dispatcher;

        Controllers = new BatchObservableCollection<WirelessControllerItemViewModel>();
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is WirelessControllerItemViewModel item)
            {
                _openDevice(item.DeviceId);
            }
        });

        // The device list says which OSes there are - see the class remarks.
        // DeviceMonitor is lazily started, and this may be the only thing on
        // the Dashboard asking for it.
        _deviceMonitor.Polled += OnDevicesPolled;
        _deviceMonitor.Start();
        _deviceMonitor.RequestRefresh();
    }

    public BatchObservableCollection<WirelessControllerItemViewModel> Controllers { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseStateChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool HasControllers => Controllers.Count > 0;

    /// <summary>Only before the first result - later refreshes update in place.</summary>
    public bool ShowLoading => IsLoading && !_hasLoaded;

    public bool ShowEmptyMessage => _hasLoaded && !IsLoading && !HasControllers && !HasError;

    public string TotalClientsText => Controllers.Where(c => c.Clients is not null).Sum(c => c.Clients!.Value).ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>"3 controllers", "3 controllers, 1 down".</summary>
    public string ControllersText
    {
        get
        {
            var down = Controllers.Count(c => c.IsDown);
            var text = Controllers.Count.ToString(CultureInfo.CurrentCulture) + (Controllers.Count == 1 ? " controller" : " controllers");
            return down > 0 ? $"{text}, {down} down" : text;
        }
    }

    /// <summary>Re-reads every controller's counts - the Dashboard calls this when it's shown and on its refresh button.</summary>
    public void Reload()
    {
        if (_fleet.Count > 0)
        {
            _ = LoadAsync();
        }
    }

    private void OnDevicesPolled(object? sender, DevicePollResult result)
    {
        if (!result.Succeeded)
        {
            return;
        }

        _dispatcher.InvokeAsync(() =>
        {
            _fleet = result.Devices;
            _ = LoadAsync();
        });
    }

    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;

        try
        {
            var scope = Spotlight is { } spotlight ? await spotlight.TryResolveAsync().ConfigureAwait(true) : Core.Spotlights.SpotlightScope.WholeNetwork;

            // A Spotlight that couldn't be worked out keeps the last rows rather than asking every controller.
            if (scope is null)
            {
                return;
            }

            var result = await _reader.ReadAsync(_fleet, device => scope.Includes(device.DeviceId)).ConfigureAwait(true);

            if (version != _loadVersion)
            {
                return;
            }

            ErrorMessage = result is { Error: not null, IsUncertain: false } ? "Couldn't reach LibreNMS for wireless data." : null;

            Apply(result.Devices
                .Select(d => (d.Device, Summary: WirelessFleet.Summarise(d.Device.DeviceId, d.Readings)))
                .Where(x => x.Summary.HasAny)
                .ToList());
            _hasCounted = true;
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
            }
        }
    }

    private void Apply(IReadOnlyList<(Device Device, WirelessControllerSummary Summary)> rows)
    {
        // Down first, then worst state, then by name - what needs a look
        // comes to the top.
        var ordered = rows
            .Select(r => new WirelessControllerItemViewModel(r.Device, r.Summary))
            .OrderByDescending(c => c.IsDown)
            .ThenByDescending(c => c.Severity)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        using (Controllers.BeginBatch())
        {
            Controllers.Clear();
            foreach (var item in ordered)
            {
                Controllers.Add(item);
            }
        }

        AnimatesValues = _hasCounted;
        OnPropertyChanged(nameof(TotalClientsText));
        OnPropertyChanged(nameof(ControllersText));
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(HasControllers));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowEmptyMessage));
    }

    public void Dispose() => _deviceMonitor.Polled -= OnDevicesPolled;
}

/// <summary>One controller's line on the Wireless widget.</summary>
public sealed class WirelessControllerItemViewModel
{
    public WirelessControllerItemViewModel(Device device, WirelessControllerSummary summary)
    {
        DeviceId = device.DeviceId;
        Name = device.BestName;
        IsDown = !device.Status;
        ApCount = summary.ApCount;
        Clients = summary.Clients;
        Severity = IsDown ? AlertSeverity.Critical : summary.Severity;
    }

    public int DeviceId { get; }

    public string Name { get; }

    public bool IsDown { get; }

    public double? ApCount { get; }

    public double? Clients { get; }

    /// <summary>Critical while the controller is down; otherwise the worst of its readings against their LibreNMS limits.</summary>
    public AlertSeverity Severity { get; }

    public string ApText => WirelessSensorClasses.Format(WirelessSensorClasses.ApCount, ApCount);

    public string ClientsText => WirelessSensorClasses.Format(WirelessSensorClasses.Clients, Clients);

    /// <summary>A down controller's counts are its last before it went down.</summary>
    public string ToolTip => IsDown ? $"{Name} is down - these are its last counts." : Name;
}
