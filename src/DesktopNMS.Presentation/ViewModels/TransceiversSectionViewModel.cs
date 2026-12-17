using System;
using System.Collections.Generic;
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
/// Backs Device Details' Transceivers section (#754): the device's pluggable
/// optics from LibreNMS 26.12 (Core's <see cref="TransceiverModules"/>), each
/// joined to its port and its diagnostics by ENTITY-MIB index. Opening the
/// device costs one request; the ports and readings come from what the window
/// already loaded and the shared sensor poll. On a server without the route
/// the nav item stays hidden and Inventory carries on as before.
/// </summary>
public sealed class TransceiversSectionViewModel : ObservableObject
{
    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly CancellationToken _windowToken;
    private readonly Action<string> _showGraph;
    private readonly Func<string, bool> _hasGraph;
    private readonly Action<int> _showPort;

    private IReadOnlyList<Transceiver>? _transceivers;
    private IReadOnlyList<Port> _ports = Array.Empty<Port>();
    private IReadOnlyList<SensorItemViewModel> _sensors = Array.Empty<SensorItemViewModel>();
    private IReadOnlyList<TransceiverRowViewModel> _all = Array.Empty<TransceiverRowViewModel>();
    private IReadOnlySet<int> _ambiguous = new HashSet<int>();
    private bool _hasLoaded;
    private bool _isLoading;
    private string? _errorMessage;
    private string _searchText = string.Empty;
    private TransceiverRowViewModel? _selectedRow;
    private int? _indexToSelect;
    private CsvExport? _csv;

    /// <param name="showGraph">Opens a device graph by name in the Graphs section - a reading's history.</param>
    /// <param name="showPort">Opens the Ports section on a port.</param>
    /// <param name="hasGraph">Whether the server lists a device graph by that name - a reading's history button is off without it.</param>
    public TransceiversSectionViewModel(int deviceId, ILibreNmsClient client, ILogger logger, CancellationToken windowToken, Action<string> showGraph, Action<int> showPort, Func<string, bool>? hasGraph = null)
    {
        _hasGraph = hasGraph ?? (_ => true);
        _deviceId = deviceId;
        _client = client;
        _logger = logger;
        _windowToken = windowToken;
        _showGraph = showGraph;
        _showPort = showPort;

        Rows = new BatchObservableCollection<TransceiverRowViewModel>();
        Unmatched = new BatchObservableCollection<TransceiverReadingViewModel>();
        OpenPortCommand = new RelayCommand(
            p => { if ((p as TransceiverRowViewModel ?? SelectedRow)?.PortId is { } id) _showPort(id); },
            p => (p as TransceiverRowViewModel ?? SelectedRow)?.IsLinked == true);
        OpenGraphCommand = new RelayCommand(
            p => { if (p is TransceiverReadingViewModel r) _showGraph(r.GraphName); },
            p => p is TransceiverReadingViewModel r && _hasGraph(r.GraphName));
        CopySerialCommand = new RelayCommand(
            p => CopyText((p as TransceiverRowViewModel ?? SelectedRow)?.Serial),
            p => (p as TransceiverRowViewModel ?? SelectedRow)?.Serial is not null);
    }

    /// <summary>The modules matching the search, worst diagnostics first.</summary>
    public BatchObservableCollection<TransceiverRowViewModel> Rows { get; }

    /// <summary>Transceiver readings no single module claims - kept on screen rather than pinned on a guess.</summary>
    public BatchObservableCollection<TransceiverReadingViewModel> Unmatched { get; }

    public RelayCommand OpenPortCommand { get; }

    public RelayCommand OpenGraphCommand { get; }

    public RelayCommand CopySerialCommand { get; }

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

    /// <summary>The server has the transceivers route - false on LibreNMS before 26.x, where Inventory stands alone.</summary>
    public bool IsSupported => _transceivers is not null;

    public bool HasModules => _all.Count > 0;

    /// <summary>Shown while loading, then only when there's something to show or an error to read.</summary>
    public bool ShowNav => !_hasLoaded || HasModules || Unmatched.Count > 0 || HasError;

    public bool ShowEmptyMessage => _hasLoaded && !IsLoading && !HasError && Rows.Count == 0;

    public string EmptyMessageText => HasModules ? "No transceiver matches your search." : "LibreNMS lists no transceivers for this device.";

    public bool HasUnmatched => Unmatched.Count > 0;

    /// <summary>"12 transceivers · 1 critical · 2 without diagnostics".</summary>
    public string SummaryText
    {
        get
        {
            if (!HasModules)
            {
                return string.Empty;
            }

            var parts = new List<string> { Count(_all.Count, "transceiver", "transceivers") };
            var critical = _all.Count(r => r.Severity == AlertSeverity.Critical);
            var warning = _all.Count(r => r.Severity == AlertSeverity.Warning);
            var bare = _all.Count(r => !r.HasReadings);
            var unlinked = _all.Count(r => !r.IsLinked);
            if (critical > 0) parts.Add($"{critical} critical");
            if (warning > 0) parts.Add(Count(warning, "warning", "warnings"));
            if (unlinked > 0) parts.Add($"{unlinked} not linked to a port");
            if (bare > 0) parts.Add($"{bare} without diagnostics");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Filters by port, vendor, model, serial or type.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                RebuildRows();
            }
        }
    }

    public TransceiverRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedRow));
                OpenPortCommand.RaiseCanExecuteChanged();
                CopySerialCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedRow => _selectedRow is not null;

    /// <summary>Copy or save the modules showing now, after the search.</summary>
    public CsvExport Csv => _csv ??= new CsvExport(
        () => $"device-{_deviceId}-transceivers",
        TransceiverRowViewModel.CsvHeaders,
        () => Rows.Select(r => r.CsvRow()));

    public async Task LoadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            _transceivers = await _client.Devices.GetTransceiversAsync(_deviceId, _windowToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load transceivers for device {DeviceId}", _deviceId);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            _hasLoaded = true;
            IsLoading = false;
        }

        Rebuild();
    }

    /// <summary>The device's ports as the Ports section loaded them - each module's port and its link state.</summary>
    public void OnPortsLoaded(IReadOnlyList<Port> ports)
    {
        _ports = ports;
        Rebuild();
    }

    /// <summary>The device's readings from the shared sensor poll, already classified as the Sensors section shows them.</summary>
    public void OnSensors(IReadOnlyList<SensorItemViewModel> sensors)
    {
        _sensors = sensors;
        Rebuild();
    }

    /// <summary>Shows the module at <paramref name="entityPhysicalIndex"/> - now if loaded, otherwise once it is.</summary>
    public void Select(int entityPhysicalIndex)
    {
        // A search could hide the module asked for.
        _indexToSelect = entityPhysicalIndex;
        SearchText = string.Empty;
        SelectPending();
    }

    private void Rebuild()
    {
        if (_transceivers is null)
        {
            _all = Array.Empty<TransceiverRowViewModel>();
            ReplaceUnmatched(Array.Empty<TransceiverReadingViewModel>());
            RebuildRows();
            return;
        }

        var items = _sensors.ToDictionary(s => s.SensorId);
        var match = TransceiverModules.Match(_deviceId, _transceivers, _sensors.Select(s => s.Model), _ports);
        _ambiguous = match.AmbiguousIndices;

        TransceiverReadingViewModel Reading(TransceiverReading r) => new(r, items.GetValueOrDefault(r.Sensor.SensorId));

        // The same module keeps its row, updated in place, so a sensor poll
        // doesn't reset the grid's selection and scroll position.
        var previous = _all
            .GroupBy(r => (r.Module.Transceiver.Id, r.EntityPhysicalIndex))
            .ToDictionary(g => g.Key, g => g.First());

        _all = match.Modules
            .Select(m =>
            {
                var readings = m.Readings.Select(Reading).ToList();
                if (previous.TryGetValue((m.Transceiver.Id, m.Transceiver.EntityPhysicalIndex), out var row))
                {
                    row.Update(m, readings);
                    return row;
                }

                return new TransceiverRowViewModel(m, readings);
            })
            .OrderBy(r => r.SeverityRank)
            .ThenBy(r => r.PortSortKey)
            .ToList();
        ReplaceUnmatched(match.Unmatched.Select(Reading).ToList());
        RebuildRows();
    }

    private void ReplaceUnmatched(IReadOnlyList<TransceiverReadingViewModel> readings)
    {
        static string Key(TransceiverReadingViewModel r) => r.Sensor.SensorId + "=" + r.ValueText + "/" + r.Severity;
        if (readings.Select(Key).SequenceEqual(Unmatched.Select(Key)))
        {
            return;
        }

        using (Unmatched.BeginBatch())
        {
            Unmatched.Clear();
            foreach (var reading in readings)
            {
                Unmatched.Add(reading);
            }
        }

        OnPropertyChanged(nameof(HasUnmatched));
    }

    private void RebuildRows()
    {
        var term = SearchText.Trim();
        // Rows are reused across polls, so the selected one is kept as itself - a module without an index included.
        var keep = SelectedRow;
        var visible = _all.Where(r => term.Length == 0 || r.Matches(term)).ToList();

        // The same rows in the same order were updated in place: nothing to reset.
        if (!visible.SequenceEqual(Rows))
        {
            using (Rows.BeginBatch())
            {
                Rows.Clear();
                foreach (var row in visible)
                {
                    Rows.Add(row);
                }
            }

            SelectedRow = keep is not null && Rows.Contains(keep) ? keep : null;
        }

        SelectPending();
        RaiseStateChanged();
    }

    private void SelectPending()
    {
        if (_indexToSelect is not { } index)
        {
            return;
        }

        // Several modules share the index, so none of them owns the reading: pick none.
        if (_ambiguous.Contains(index))
        {
            _indexToSelect = null;
            return;
        }

        if (Rows.FirstOrDefault(r => r.EntityPhysicalIndex == index) is { } row)
        {
            SelectedRow = row;
            _indexToSelect = null;
        }
        else if (_hasLoaded && !IsLoading && _all.All(r => r.EntityPhysicalIndex != index))
        {
            // No module here has it (its reading may be unmatched): drop the
            // request rather than take over a later choice.
            _indexToSelect = null;
        }
    }

    private static void CopyText(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            UiPlatform.Clipboard.SetText(text);
        }
    }

    private static string Count(int n, string one, string many) => n.ToString(CultureInfo.CurrentCulture) + " " + (n == 1 ? one : many);

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(IsSupported));
        OnPropertyChanged(nameof(HasModules));
        OnPropertyChanged(nameof(ShowNav));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        OnPropertyChanged(nameof(EmptyMessageText));
        OnPropertyChanged(nameof(SummaryText));
    }
}

/// <summary>One module in the Transceivers section - see <see cref="TransceiversSectionViewModel"/>.</summary>
public sealed class TransceiverRowViewModel : ObservableObject
{
    public static IReadOnlyList<string> CsvHeaders { get; } = new[]
    {
        "Port", "Link", "Status", "Type", "Vendor", "Model", "Serial number", "Wavelength (nm)", "Reach (m)", "Connector", "Lanes", "Diagnostics", "Receive power (dBm)", "Transmit power (dBm)",
    };

    public TransceiverRowViewModel(TransceiverModule module, IReadOnlyList<TransceiverReadingViewModel> readings)
    {
        Load(module, readings);
    }

    /// <summary>A newer poll or port list for the same module: every field may have changed.</summary>
    public void Update(TransceiverModule module, IReadOnlyList<TransceiverReadingViewModel> readings)
    {
        Load(module, readings);
        OnPropertyChanged(string.Empty);
    }

    private void Load(TransceiverModule module, IReadOnlyList<TransceiverReadingViewModel> readings)
    {
        Module = module;
        Readings = readings;
        Lanes = readings
            .GroupBy(r => r.Lane)
            .OrderBy(g => g.Key ?? 0)
            .Select(g => new TransceiverLaneViewModel(g.Key, g.ToList(), readings.Any(r => r.Lane is not null)))
            .ToList();

        Severity = readings.Select(r => r.Severity).Where(s => s is AlertSeverity.Critical or AlertSeverity.Warning or AlertSeverity.Ok)
            .DefaultIfEmpty(AlertSeverity.Unknown)
            .OrderBy(Rank)
            .First();

        Receive = Power(readings, receive: true);
        Transmit = Power(readings, receive: false);
    }

    public TransceiverModule Module { get; private set; } = null!;

    public IReadOnlyList<TransceiverReadingViewModel> Readings { get; private set; } = Array.Empty<TransceiverReadingViewModel>();

    /// <summary>Readings by lane - one group for a single-lane module.</summary>
    public IReadOnlyList<TransceiverLaneViewModel> Lanes { get; private set; } = Array.Empty<TransceiverLaneViewModel>();

    public int? EntityPhysicalIndex => Module.Transceiver.EntityPhysicalIndex;

    public int? PortId => Module.Port?.PortId;

    public bool IsLinked => Module.IsLinked;

    /// <summary>The port's name, or why there isn't one.</summary>
    public string PortText => Module.Port?.DisplayName ?? (Module.Transceiver.PortId is { } id ? $"Port {id.ToString(CultureInfo.InvariantCulture)} (not found)" : "Not in a port");

    /// <summary>The port's ifIndex, as the Ports section orders them; unlinked modules last.</summary>
    public int PortSortKey => Module.Port?.IfIndex ?? int.MaxValue;

    /// <summary>The port's operational state - "Up", "Down" - or blank when unlinked.</summary>
    public string LinkText => Module.Port?.IfOperStatus is { Length: > 0 } status ? char.ToUpperInvariant(status[0]) + status[1..] : "–";

    public string LinkAccessibleName => Module.Port is null ? "No port" : LinkText == "–" ? "Link state unknown" : "Link " + LinkText;

    public bool IsLinkUp => Module.Port?.IsUp == true;

    public bool IsLinkDown => Module.Port is { } p && !string.IsNullOrWhiteSpace(p.IfOperStatus) && !p.IsUp;

    public string TypeText => Module.Transceiver.Type ?? "–";

    public string VendorText => Module.Transceiver.Vendor ?? "–";

    public string ModelText => Module.Transceiver.Model ?? "–";

    public string? Serial => Module.Transceiver.Serial;

    public string SerialText => Serial ?? "–";

    public string WavelengthText => Module.Transceiver.Wavelength is { } nm ? nm.ToString(CultureInfo.CurrentCulture) + " nm" : "–";

    /// <summary>"300 m", "10 km".</summary>
    public string ReachText => Module.Transceiver.Distance switch
    {
        null => "–",
        >= 1000 and var m when m % 1000 == 0 => (m / 1000).ToString(CultureInfo.CurrentCulture) + " km",
        >= 1000 and var m => (m / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " km",
        var m => m.Value.ToString(CultureInfo.CurrentCulture) + " m",
    };

    public string ConnectorText => Module.Transceiver.Connector ?? "–";

    public string LanesText => Module.Transceiver.Channels?.ToString(CultureInfo.CurrentCulture) ?? "–";

    /// <summary>Whether DDM is supported, as the module says; unknown isn't "no".</summary>
    public string DiagnosticsText => Module.Transceiver.Ddm switch
    {
        true => "Supported",
        false => "Not supported",
        null => HasReadings ? "Reported" : "Unknown",
    };

    public bool HasReadings => Readings.Count > 0;

    /// <summary>The worst of the module's readings; Unknown with none.</summary>
    public AlertSeverity Severity { get; private set; }

    public int SeverityRank => Rank(Severity);

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    public bool IsOk => Severity == AlertSeverity.Ok;

    public string StatusText => HasReadings ? (Severity == AlertSeverity.Unknown ? "No data" : Severity.ToDisplayString()) : "No diagnostics";

    /// <summary>Receive power at a glance: the one reading, or the weakest lane's.</summary>
    public string ReceiveText => Receive?.ValueText ?? "–";

    public string TransmitText => Transmit?.ValueText ?? "–";

    public string ReceiveAccessibleName => Receive?.ValueAccessibleName ?? "No receive reading";

    public string TransmitAccessibleName => Transmit?.ValueAccessibleName ?? "No transmit reading";

    private TransceiverReadingViewModel? Receive { get; set; }

    private TransceiverReadingViewModel? Transmit { get; set; }

    public string AccessibleName => $"{PortText}: {TypeText}, {StatusText}" + (Receive is null ? string.Empty : $", receive {ReceiveText}");

    public bool Matches(string term) =>
        Contains(Module.Port?.DisplayName, term) || Contains(Module.Port?.IfAlias, term) || Contains(Module.Transceiver.Vendor, term)
        || Contains(Module.Transceiver.Model, term) || Contains(Module.Transceiver.Serial, term) || Contains(Module.Transceiver.Type, term);

    public IReadOnlyList<string> CsvRow() => CsvExport.Row(
        Module.Port?.DisplayName ?? string.Empty,
        Module.Port?.IfOperStatus,
        StatusText,
        Module.Transceiver.Type,
        Module.Transceiver.Vendor,
        Module.Transceiver.Model,
        Module.Transceiver.Serial,
        Module.Transceiver.Wavelength?.ToString(CultureInfo.InvariantCulture),
        Module.Transceiver.Distance?.ToString(CultureInfo.InvariantCulture),
        Module.Transceiver.Connector,
        Module.Transceiver.Channels?.ToString(CultureInfo.InvariantCulture),
        DiagnosticsText,
        Receive?.RawValue,
        Transmit?.RawValue);

    /// <summary>
    /// The receive or transmit power reading - its description says which, as
    /// LibreNMS words it ("RX Power", "Receive Power", "Tx power") - taking the
    /// worst lane, then the weakest, for a multi-lane module.
    /// </summary>
    private static TransceiverReadingViewModel? Power(IReadOnlyList<TransceiverReadingViewModel> readings, bool receive) => readings
        .Where(r => r.IsDbm && r.IsReceive == receive && r.IsTransmit != receive)
        .OrderBy(r => Rank(r.Severity))
        .ThenBy(r => r.Item?.Value ?? double.MaxValue)
        .FirstOrDefault();

    private static int Rank(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => 0,
        AlertSeverity.Warning => 1,
        AlertSeverity.Ok => 2,
        _ => 3,
    };

    private static bool Contains(string? value, string term) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>One lane's readings under a module - or the module's own, when it has one lane.</summary>
public sealed class TransceiverLaneViewModel
{
    public TransceiverLaneViewModel(int? lane, IReadOnlyList<TransceiverReadingViewModel> readings, bool moduleHasLanes)
    {
        Lane = lane;
        Readings = readings;
        Title = lane is { } n ? $"Lane {n.ToString(CultureInfo.CurrentCulture)}" : moduleHasLanes ? "Module" : string.Empty;
    }

    public int? Lane { get; }

    /// <summary>"Lane 2", "Module" for the readings of a multi-lane module that aren't per lane, or blank for a single-lane one.</summary>
    public string Title { get; }

    public bool HasTitle => Title.Length > 0;

    public IReadOnlyList<TransceiverReadingViewModel> Readings { get; }
}

/// <summary>
/// One diagnostic reading on a module, shown with the same value, status and
/// healthy range as the Sensors section, from the same classified row.
/// </summary>
public sealed class TransceiverReadingViewModel
{
    public TransceiverReadingViewModel(TransceiverReading reading, SensorItemViewModel? item)
    {
        Reading = reading;
        Item = item;
    }

    public TransceiverReading Reading { get; }

    /// <summary>The Sensors section's row for this reading; null only if the poll and the match disagree for a moment.</summary>
    public SensorItemViewModel? Item { get; }

    public Sensor Sensor => Reading.Sensor;

    public int? Lane => Reading.Lane;

    public bool IsDbm => Sensor.IsDbm;

    public bool IsReceive => Mentions("rx") || Mentions("receive");

    public bool IsTransmit => Mentions("tx") || Mentions("transmit");

    /// <summary>What it measures: "Receive power", "Bias current", "Temperature".</summary>
    public string Measurement => Sensor.SensorClass?.ToLowerInvariant() switch
    {
        "dbm" when IsReceive && !IsTransmit => "Receive power",
        "dbm" when IsTransmit && !IsReceive => "Transmit power",
        "dbm" => "Optical power",
        "current" => "Bias current",
        "temperature" => "Temperature",
        "voltage" => "Supply voltage",
        _ => Item?.ClassDisplayText ?? Sensor.SensorClass ?? "Reading",
    };

    public string Description => Item?.Description ?? Sensor.Description ?? "–";

    public string ValueText => Item?.ValueText ?? "–";

    public string ValueAccessibleName => Item?.ValueAccessibleName ?? "No data";

    public string? ValueTooltip => Item?.ValueTooltip;

    /// <summary>The raw value for CSV, invariant and unformatted - signed dBm stays signed.</summary>
    public string? RawValue => Sensor.HasReading ? Sensor.Current!.Value.ToString(CultureInfo.InvariantCulture) : null;

    public AlertSeverity Severity => Item?.Severity ?? AlertSeverity.Unknown;

    public string SeverityText => Item?.SeverityText ?? "No data";

    public bool IsCritical => Severity == AlertSeverity.Critical;

    public bool IsWarning => Severity == AlertSeverity.Warning;

    public bool IsOk => Severity == AlertSeverity.Ok;

    public string HealthyRangeText => Item?.HealthyRangeText ?? "–";

    public string HealthyRangeAccessibleName => Item?.HealthyRangeAccessibleName ?? "No healthy range";

    public string? HealthyRangeTooltip => Item?.HealthyRangeTooltip;

    /// <summary>LibreNMS's graph of the device's readings of this class, which includes this one.</summary>
    public string GraphName => "device_" + (Sensor.SensorClass ?? string.Empty).ToLowerInvariant();

    public string GraphAccessibleName => $"Open the device's {ClassName} graph";

    /// <summary>LibreNMS graphs a device's readings by class, so this opens every reading of the kind, this one among them.</summary>
    public string GraphTooltip => $"Open the device's {ClassName} graph, which includes this reading";

    private string ClassName => Sensor.IsDbm ? "dBm" : (Item?.ClassDisplayText ?? Sensor.SensorClass ?? "sensor").ToLowerInvariant();

    private bool Mentions(string word) =>
        Sensor.Description is { } text
        && System.Text.RegularExpressions.Regex.IsMatch(text, $@"(?<![A-Za-z]){word}(?![A-Za-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
