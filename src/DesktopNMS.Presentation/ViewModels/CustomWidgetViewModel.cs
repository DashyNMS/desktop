using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

public sealed class CustomWidgetViewModel : DashboardWidgetViewModel, IDisposable
{
    private readonly DeviceMonitor _deviceMonitor;
    private readonly AlertMonitor _alertMonitor;
    private readonly SensorMonitor _sensorMonitor;
    private readonly IDeviceCache _devices;
    private readonly IFleetPorts _fleetPorts;
    private readonly IDeviceGroupMembershipService _groups;
    private readonly ILogger _logger;
    private readonly ISettingsStore _settings;
    private IReadOnlySet<int>? _maintenance;
    private readonly IUiDispatcher _dispatcher = UiThread.Dispatcher;
    private IReadOnlyList<Alert>? _alerts;
    private IReadOnlyList<Sensor>? _sensors;
    private IReadOnlyList<Port>? _ports;
    private CancellationTokenSource? _loading;
    private string? _error;
    private bool _devicePollFailed;
    private bool _disposed;
    private int _page;
    private readonly bool _preview;
    private CustomWidgetDisplay _display = new("Loading…");
    private CustomWidgetDefinition? _shown;

    public CustomWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, DeviceMonitor deviceMonitor,
        AlertMonitor alertMonitor, SensorMonitor sensorMonitor, IDeviceCache devices, IFleetPorts fleetPorts,
        IDeviceGroupMembershipService groups, ILogger logger, ISettingsStore settings, bool preview = false) : base(layout, model)
    {
        _deviceMonitor = deviceMonitor;
        _alertMonitor = alertMonitor;
        _sensorMonitor = sensorMonitor;
        _devices = devices;
        _fleetPorts = fleetPorts;
        _groups = groups;
        _logger = logger;
        _settings = settings;
        _preview = preview;
        PreviousPageCommand = new RelayCommand(() => { _page--; Render(); }, () => Display.Page > 0);
        NextPageCommand = new RelayCommand(() => { _page++; Render(); }, () => Display.Page + 1 < Display.Pages);
        _settings.Changed += OnSettingsChanged;
        _deviceMonitor.Polled += OnDevices;
        _deviceMonitor.Start();
        Configure(CustomWidgetDefinition.Read(model));
    }

    public CustomWidgetDefinition? Definition { get; private set; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }

    public CustomWidgetDisplay Display
    {
        get => _display;
        private set
        {
            if (!SetProperty(ref _display, value)) return;
            PreviousPageCommand.RaiseCanExecuteChanged();
            NextPageCommand.RaiseCanExecuteChanged();
        }
    }

    public override void SyncFrom(DashboardWidget model)
    {
        base.SyncFrom(model);
        var next = CustomWidgetDefinition.Read(model);
        if (!_disposed && next != Definition) Configure(next);
    }

    private void Configure(CustomWidgetDefinition? next)
    {
        var changed = next?.Source != Definition?.Source;
        _page = 0;
        Definition = next;
        OnPropertyChanged(nameof(Definition));
        _groups.Changed -= OnGroups;
        if (next?.Group.Length > 0 || next?.Location.Length > 0)
        {
            _groups.Changed += OnGroups;
        }
        if (changed)
        {
            UnsubscribeSource();
            _alerts = null;
            _sensors = null;
            _ports = null;
            _error = null;
            switch (next?.Source)
            {
                case "alerts":
                    _alertMonitor.Polled += OnAlerts;
                    if (_alertMonitor.IsRunning) _alertMonitor.RequestRefresh();
                    break;
                case "sensors":
                    _sensorMonitor.Polled += OnSensors;
                    if (_sensorMonitor.IsRunning) _sensorMonitor.RequestRefresh();
                    break;
                case "ports":
                    _ = LoadPortsAsync(false);
                    break;
            }
        }
        Render();
    }

    public void Reload()
    {
        if (_disposed || Definition is not { } definition) return;
        if (NeedsGroups(definition, out _)) _ = _groups.RefreshAsync();
        switch (definition.Source)
        {
            case "devices": _deviceMonitor.RequestRefresh(); break;
            case "alerts": _alertMonitor.RequestRefresh(); break;
            case "ports": _ = LoadPortsAsync(true); break;
        }
    }

    private void OnDevices(object? sender, DevicePollResult result) => _dispatcher.Post(() =>
    {
        if (_disposed) return;
        _devicePollFailed = !result.Succeeded;
        if (result.Succeeded) _maintenance = result.DeviceIdsUnderMaintenance.ToHashSet();
        if (result.Succeeded && Definition?.Source == "ports") _ = LoadPortsAsync(false);
        else Render();
    });

    private void OnAlerts(object? sender, AlertPollResult result) => _dispatcher.Post(() =>
    {
        if (_disposed || Definition?.Source != "alerts") return;
        _error = result.Succeeded ? null : "Could not refresh alerts.";
        if (result.Succeeded) _alerts = result.Alerts;
        Render();
    });

    private void OnSensors(object? sender, SensorPollResult result) => _dispatcher.Post(() =>
    {
        if (_disposed || Definition?.Source != "sensors") return;
        _error = result.Succeeded ? null : result.IsPermissionDenied ? "Sensor access denied." : "Could not refresh sensors.";
        if (result.Succeeded) _sensors = result.Sensors;
        Render();
    });

    private void OnGroups(object? sender, EventArgs args) => Render();
    private void OnSettingsChanged(object? sender, AppSettings settings) => Render();

    private async Task LoadPortsAsync(bool refresh)
    {
        if (_loading != null) return;
        using var request = new CancellationTokenSource();
        _loading = request;
        try
        {
            var ports = await _fleetPorts.GetAsync(refresh, request.Token).ConfigureAwait(true);
            if (request.IsCancellationRequested) return;
            _ports = ports;
            _error = null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (Exception exception)
        {
            if (request.IsCancellationRequested) return;
            _logger.LogWarning(exception, "Could not refresh custom widget ports");
            _error = "Could not refresh ports.";
        }
        finally
        {
            if (_loading == request) _loading = null;
        }
        Render();
    }

    private bool NeedsGroups(CustomWidgetDefinition definition, out IReadOnlySet<string>? knownLocations)
    {
        var location = definition.Location.Trim();
        knownLocations = location.Length > 0 && _devices.IsLoaded ? CustomWidgetFields.KnownLocations(_devices) : null;
        return !string.IsNullOrWhiteSpace(definition.Group) || knownLocations?.Contains(location) == false;
    }

    private void Render()
    {
        if (_disposed) return;
        if (Definition is not { } definition)
        {
            Display = new("Set up this widget to choose its data.");
            return;
        }
        var ready = definition.Source switch
        {
            "devices" => _devices.IsLoaded,
            "alerts" => _alerts != null,
            "sensors" => _sensors != null,
            "ports" => _ports != null,
            _ => false,
        };
        var needsDevices = definition.Source == "devices" || definition.Location.Length > 0 || definition.Devices.Length > 0;
        if (needsDevices && _devicePollFailed && (definition.Source == "devices" || !_devices.IsLoaded))
        {
            Display = new("Could not refresh devices.");
            return;
        }
        var needsGroups = NeedsGroups(definition, out var knownLocations);
        if (needsGroups) _groups.EnsureStarted();
        if (needsGroups && _groups.LastRefreshFailed)
        {
            Display = new("Could not refresh device groups.");
            return;
        }
        if (_error != null || !ready || (needsGroups && !_groups.HasLoaded) || (needsDevices && !_devices.IsLoaded))
        {
            Display = new(_error ?? "Loading…");
            return;
        }
        var result = CustomWidgetFields.Query(definition, _devices, _groups, _alerts ?? [], _sensors ?? [], _ports ?? [], _settings.Current, _maintenance, _page, knownLocations);
        _page = result.Page;
        var rows = _preview ? result.Rows.Select(row => row with { DeviceId = 0 }).ToArray() : result.Rows;
        // A count follows its data, but one that has just been set up or redesigned isn't news.
        AnimatesValues = Display.IsStat && _shown == definition;
        _shown = definition;
        Display = definition.Visual != "stat" && result.Rows.Count == 0
            ? new($"No matching {definition.Source}.")
            : new(string.Empty, definition.Visual, definition.Source, definition.Field, result.Count, rows, result.Summary, result.Page, result.Pages);
    }

    private void UnsubscribeSource()
    {
        _alertMonitor.Polled -= OnAlerts;
        _sensorMonitor.Polled -= OnSensors;
        _loading?.Cancel();
        _loading = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        _deviceMonitor.Polled -= OnDevices;
        _groups.Changed -= OnGroups;
        UnsubscribeSource();
    }
}

public sealed record CustomWidgetDisplay(string Message, string Visual = "", string Source = "", string Field = "",
    int Count = 0, IReadOnlyList<CustomWidgetRow>? Rows = null, string Summary = "", int Page = 0, int Pages = 1)
{
    public bool HasMessage => Message.Length > 0;
    public bool IsStat => Visual == "stat";
    public bool IsTiles => Visual == "tiles";
    public bool IsHoneycomb => Visual == "honeycomb";
    public bool HasPages => Pages > 1;
    public string PageText => $"{Page + 1} / {Pages}";
    public string SourceLabel => CustomWidgetDefinition.Label(Source);
    public bool IsList => Visual is "table" or "bars";
    public bool IsBars => Visual == "bars";
    public bool IsGrouped => IsBars && !CustomWidgetFields.IsNumeric(Field);
    public string LabelHeading => IsGrouped ? FieldHeading : Source == "devices" || Field == "name" ? "Device" : Source switch
    {
        "alerts" => "Device · rule",
        "sensors" => "Device · sensor",
        "ports" => "Device · port",
        _ => string.Empty,
    };
    public string Heading => IsGrouped ? "Count" : FieldHeading;
    private string FieldHeading => Field switch
    {
        "uptime" => "Uptime (s)",
        "inbps" => "In (bps)",
        "outbps" => "Out (bps)",
        "errors" => "Errors/s",
        "speed" => "Speed (bps)",
        "id" => "ID",
        "os" => "OS",
        _ when Field.Length > 0 => char.ToUpperInvariant(Field[0]) + Field[1..],
        _ => string.Empty,
    };
}
