using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs Device Details' Network, Wireless section (#55): the device's
/// wireless readings - a controller's AP and client counts, a radio link's
/// signal, noise, rate, ... - one card per class, each with its LibreNMS
/// limits and a link to its graph. Loaded when the window opens, since the
/// nav item only shows for a device that has any.
/// </summary>
public sealed class WirelessSectionViewModel : ObservableObject
{
    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly CancellationToken _windowToken;
    private readonly Action<string> _showGraph;

    private bool _hasLoaded;
    private bool _isLoading;
    private string? _errorMessage;

    /// <param name="showGraph">Opens the Graphs section on a graph, by name.</param>
    public WirelessSectionViewModel(int deviceId, ILibreNmsClient client, ILogger logger, CancellationToken windowToken, Action<string> showGraph)
    {
        _deviceId = deviceId;
        _client = client;
        _logger = logger;
        _windowToken = windowToken;
        _showGraph = showGraph;

        Classes = new BatchObservableCollection<WirelessClassViewModel>();
        ShowGraphCommand = new RelayCommand(parameter =>
        {
            if (parameter is WirelessClassViewModel item)
            {
                _showGraph(item.GraphName);
            }
        });
    }

    public BatchObservableCollection<WirelessClassViewModel> Classes { get; }

    public RelayCommand ShowGraphCommand { get; }

    public bool HasAny => Classes.Count > 0;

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
                RaiseStateChanged();
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Shows while loading and once there's something to show (or an error to see) - most devices have no radio.</summary>
    public bool ShowNav => !_hasLoaded || HasAny || HasError;

    public bool ShowEmptyMessage => _hasLoaded && !IsLoading && !HasAny && !HasError;

    /// <summary>"29 APs - 131 clients", or the number of readings for a device without either.</summary>
    public string SummaryText
    {
        get
        {
            var parts = new List<string>();
            foreach (var cls in new[] { WirelessSensorClasses.ApCount, WirelessSensorClasses.Clients })
            {
                if (Classes.FirstOrDefault(c => c.SensorClass == cls) is { Total: { } total })
                {
                    var noun = cls == WirelessSensorClasses.ApCount ? "AP" : "client";
                    parts.Add(total.ToString("N0", CultureInfo.CurrentCulture) + " " + noun + (Math.Abs(total - 1) < 0.0001 ? string.Empty : "s"));
                }
            }

            if (parts.Count == 0 && HasAny)
            {
                var readings = Classes.Sum(c => c.Readings.Count);
                parts.Add(readings.ToString(CultureInfo.CurrentCulture) + (readings == 1 ? " reading" : " readings"));
            }

            return string.Join(" - ", parts);
        }
    }

    public async Task LoadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var sensors = await _client.Devices.GetWirelessSensorsAsync(_deviceId, _windowToken).ConfigureAwait(true);

            using (Classes.BeginBatch())
            {
                Classes.Clear();
                foreach (var item in WirelessClassViewModel.Group(sensors))
                {
                    Classes.Add(item);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load wireless sensors for device {DeviceId}", _deviceId);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            _hasLoaded = true;
            IsLoading = false;
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(HasAny));
        OnPropertyChanged(nameof(ShowNav));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        OnPropertyChanged(nameof(SummaryText));
    }
}

/// <summary>One card in the Wireless section: every reading of one class ("Clients", "SNR", ...) on the device.</summary>
public sealed class WirelessClassViewModel
{
    public WirelessClassViewModel(string sensorClass, IReadOnlyList<WirelessSensor> sensors)
    {
        SensorClass = sensorClass;
        Readings = sensors.Select(s => new WirelessReadingViewModel(s)).ToList();

        // Counts add up across readings (a controller may report clients per
        // band); a signal or a rate doesn't, so only counts get a total.
        var isCount = sensorClass is WirelessSensorClasses.ApCount or WirelessSensorClasses.Clients;
        var values = sensors.Where(s => s.Current is not null).Select(s => s.Current!.Value).ToList();
        Total = isCount && values.Count > 0 ? values.Sum() : null;
    }

    /// <summary>A device's readings as cards: counts first, then in LibreNMS's own order.</summary>
    public static IReadOnlyList<WirelessClassViewModel> Group(IEnumerable<WirelessSensor> sensors) => sensors
        .Where(s => !s.Deleted && !string.IsNullOrWhiteSpace(s.SensorClass))
        .GroupBy(s => s.SensorClass!.Trim().ToLowerInvariant())
        .OrderBy(g => WirelessSensorClasses.SortRank(g.Key))
        .ThenBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new WirelessClassViewModel(g.Key, g.OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase).ToList()))
        .ToList();

    public string SensorClass { get; }

    public string Name => WirelessSensorClasses.NameOf(SensorClass);

    public string HeaderText => Readings.Count > 1 ? $"{Name} ({Readings.Count})" : Name;

    public string GraphName => WirelessSensorClasses.GraphName(SensorClass);

    public IReadOnlyList<WirelessReadingViewModel> Readings { get; }

    /// <summary>The sum of a count class's readings, shown in the header when there's more than one; null otherwise.</summary>
    public double? Total { get; }

    public string? TotalText => Total is { } total && Readings.Count > 1 ? "Total " + WirelessSensorClasses.Format(SensorClass, total) : null;
}

/// <summary>One wireless reading row.</summary>
public sealed class WirelessReadingViewModel
{
    public WirelessReadingViewModel(WirelessSensor sensor)
    {
        Sensor = sensor;
        Severity = WirelessFleet.Evaluate(sensor);
    }

    public WirelessSensor Sensor { get; }

    public string Description => string.IsNullOrWhiteSpace(Sensor.Description) ? WirelessSensorClasses.NameOf(Sensor.SensorClass) : Sensor.Description.Trim();

    public string ValueText => WirelessSensorClasses.Format(Sensor.SensorClass, Sensor.Current);

    public AlertSeverity Severity { get; }

    public bool IsOutsideLimits => Severity is AlertSeverity.Critical or AlertSeverity.Warning;

    /// <summary>"Alerts below 22", "Alerts outside 10 - 40", or empty with no limits set.</summary>
    public string LimitsText
    {
        get
        {
            string F(double v) => WirelessSensorClasses.Format(Sensor.SensorClass, v);

            return (Sensor.LimitLow, Sensor.LimitHigh) switch
            {
                ({ } low, { } high) => $"Alerts outside {F(low)} - {F(high)}",
                ({ } low, null) => $"Alerts below {F(low)}",
                (null, { } high) => $"Alerts above {F(high)}",
                _ => string.Empty,
            };
        }
    }
}
