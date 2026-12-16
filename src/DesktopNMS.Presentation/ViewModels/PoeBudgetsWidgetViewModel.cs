using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The "PoE budgets" dashboard widget (#756): how much of its PoE budget each
/// switch is using, fullest first - one bar per stack unit or power supply.
/// It reads the sensors the Dashboard already polls (see
/// <see cref="PoeBudget.FromSensors"/>), so it adds no requests of its own.
/// A switch's budget only: LibreNMS keeps per-port watts as graph history,
/// which the port graphs show. Switches without PoE sensors are left out; a
/// budget with no total reads its watts without a bar. A Spotlight keeps it
/// to the switches it covers.
/// </summary>
public sealed class PoeBudgetsWidgetViewModel : DashboardWidgetViewModel
{
    /// <summary>The widget's <see cref="DashboardWidget.WidgetType"/>.</summary>
    public const string Kind = "PoeBudgets";

    /// <summary>The percentage above which a budget counts as nearly used - <see cref="ResourceSeverity"/>'s warning.</summary>
    private const double NearlyFull = 75;

    private readonly Action<int> _openDevice;
    private IReadOnlyList<Sensor> _sensors = Array.Empty<Sensor>();
    private Func<int, string> _deviceNameFor = id => $"device {id}";
    private bool _hasLoaded;
    private bool _scopeUnknown;
    private string? _errorMessage;
    private int _version;

    /// <param name="openDevice">Opens a switch's Device Details.</param>
    public PoeBudgetsWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, Action<int> openDevice, WidgetSpotlightServices? spotlight = null)
        : base(layout, model)
    {
        _openDevice = openDevice;
        Switches = new BatchObservableCollection<PoeSwitchItemViewModel>();
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is PoeSwitchItemViewModel item)
            {
                _openDevice(item.DeviceId);
            }
        });
        EnableSpotlight(model, spotlight, () => _ = ApplyAsync());
    }

    public BatchObservableCollection<PoeSwitchItemViewModel> Switches { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public bool HasSwitches => Switches.Count > 0;

    /// <summary>Only before the first poll - later ones update in place.</summary>
    public bool ShowLoading => !_hasLoaded;

    /// <summary>Not while a Spotlight can't be worked out: its own message says why, and the switches it covers aren't known.</summary>
    public bool ShowEmptyMessage => _hasLoaded && !HasSwitches && !HasError && !_scopeUnknown;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ShowEmptyMessage));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>"12 switches · 2 over 75%".</summary>
    public string SummaryText
    {
        get
        {
            var text = Switches.Count.ToString(CultureInfo.CurrentCulture) + (Switches.Count == 1 ? " switch" : " switches");
            var full = Switches.Count(s => s.Budgets.Any(b => b.Percent > NearlyFull));
            return full > 0 ? $"{text} · {full} over {NearlyFull:0}%" : text;
        }
    }

    /// <summary>The Dashboard's sensor poll: every sensor in the fleet, PoE power among them.</summary>
    public void ApplySensors(IReadOnlyList<Sensor> sensors, Func<int, string> deviceNameFor)
    {
        _sensors = sensors;
        _deviceNameFor = deviceNameFor;
        ErrorMessage = null;
        _ = ApplyAsync();
    }

    /// <summary>The sensor poll failed: the last budgets stay, with why underneath.</summary>
    public void ShowFailure(bool isPermissionDenied)
    {
        ErrorMessage = isPermissionDenied ? "This account can't read sensors, so PoE budgets can't be shown." : "Couldn't refresh PoE budgets.";
        if (!_hasLoaded)
        {
            _hasLoaded = true;
            RaiseStateChanged();
        }
    }

    private async Task ApplyAsync()
    {
        var version = ++_version;
        var scope = Spotlight is { } spotlight ? await spotlight.TryResolveAsync().ConfigureAwait(true) : Core.Spotlights.SpotlightScope.WholeNetwork;

        // A newer poll or Spotlight wins.
        if (version != _version)
        {
            return;
        }

        // A Spotlight that couldn't be worked out keeps the last rows, and stops loading.
        _scopeUnknown = scope is null;
        if (scope is null)
        {
            _hasLoaded = true;
            RaiseStateChanged();
            return;
        }

        var rows = _sensors
            .Where(s => scope.Includes(s.DeviceId))
            .GroupBy(s => s.DeviceId)
            .Select(g => (DeviceId: g.Key, Summary: PoeBudget.FromSensors(g)))
            .Where(x => x.Summary.Budgets.Count > 0)
            .Select(x => new PoeSwitchItemViewModel(x.DeviceId, _deviceNameFor(x.DeviceId), x.Summary))

            // Fullest first; a switch without a known total can't be ranked, so it goes last.
            .OrderByDescending(s => s.HighestPercent ?? -1)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        using (Switches.BeginBatch())
        {
            Switches.Clear();
            foreach (var row in rows)
            {
                Switches.Add(row);
            }
        }

        _hasLoaded = true;
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(HasSwitches));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        OnPropertyChanged(nameof(SummaryText));
    }
}

/// <summary>One switch on the PoE budgets widget: its name, then a bar per budget.</summary>
public sealed class PoeSwitchItemViewModel
{
    public PoeSwitchItemViewModel(int deviceId, string name, PoeSummary summary)
    {
        DeviceId = deviceId;
        Name = name;
        Budgets = summary.Budgets.Select(b => new PoeBudgetItemViewModel(b)).ToList();
        HighestPercent = summary.Budgets.Select(b => b.Percent).Where(p => p is not null).DefaultIfEmpty().Max();
        DevicesConnectedText = summary.DevicesConnected is { } n
            ? n.ToString(CultureInfo.CurrentCulture) + (n == 1 ? " powered device" : " powered devices")
            : null;
    }

    public int DeviceId { get; }

    public string Name { get; }

    /// <summary>One per stack unit or power supply; a single budget is the switch's own.</summary>
    public IReadOnlyList<PoeBudgetItemViewModel> Budgets { get; }

    /// <summary>Its fullest budget's use, or null when no budget has a total.</summary>
    public double? HighestPercent { get; }

    /// <summary>"14 powered devices", where the switch counts them.</summary>
    public string? DevicesConnectedText { get; }

    public bool HasDevicesConnected => DevicesConnectedText is not null;

    /// <summary>More than one budget: each is labelled with its unit.</summary>
    public bool HasSeveral => Budgets.Count > 1;

    /// <summary>"sw-access-01: PoE budget Unit 1 42% used, 312 W of 740 W; Unit 2 total not reported, 80 W used".</summary>
    public string AccessibleName => Name + ": PoE budget " + string.Join("; ", Budgets.Select(b =>
        (HasSeveral ? b.Label + " " : string.Empty) + (b.HasPercent ? b.PercentText + " used, " : b.MissingText.ToLowerInvariant() + ", ") + b.UsageText));
}
