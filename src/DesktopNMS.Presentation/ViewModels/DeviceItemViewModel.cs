using System;
using System.Globalization;
using DesktopNMS.Core;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>A device going down, recovering, or entering or leaving maintenance, for its indicators to show happening (#834).</summary>
public sealed class DeviceStateChange(string fromText, DeviceState from, DeviceState to) : StateChange(fromText)
{
    public DeviceState From { get; } = from;

    public DeviceState To { get; } = to;

    /// <summary>The status colour the device's row is tinted in.</summary>
    internal static MotionTone ToneOf(DeviceState state) => state switch
    {
        DeviceState.Up => MotionTone.Ok,
        DeviceState.Down => MotionTone.Critical,
        DeviceState.Maintenance => MotionTone.Maintenance,
        _ => MotionTone.Neutral,
    };

    /// <summary>What to show after a refresh: nothing when the state is the same or this isn't news, otherwise the change.</summary>
    internal static DeviceStateChange? Between(DeviceState from, DeviceState to, bool isNews, DeviceStateChange? current) =>
        from == to ? current : isNews ? new DeviceStateChange(from.ToDisplayString(), from, to) : null;
}

/// <summary>One row in the device list.</summary>
public sealed class DeviceItemViewModel : ObservableObject
{
    private Device _device;
    private DeviceNameStyle _nameStyle;
    private bool _isUnderMaintenance;
    private bool _isPinned;
    private bool _serverTimestampsAreUtc;

    public DeviceItemViewModel(Device device, DeviceNameStyle nameStyle, Action<int> onTogglePin)
    {
        _device = device;
        _nameStyle = nameStyle;
        TogglePinCommand = new RelayCommand(() => onTogglePin(DeviceId));
    }

    public int DeviceId => _device.DeviceId;

    public Device Model => _device;

    /// <summary>
    /// True while this device is pinned to the top of the Devices tab (see
    /// DeviceListViewModel.TogglePin). Kept in step with AppSettings.PinnedDevices
    /// rather than owning the fact itself, the same relationship
    /// <see cref="IsUnderMaintenance"/> has with its own source of truth.
    /// </summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (SetProperty(ref _isPinned, value))
            {
                OnPropertyChanged(nameof(PinButtonName));
            }
        }
    }

    /// <summary>State-aware accessible name for the row pin button (#666).</summary>
    public string PinButtonName => IsPinned ? $"Unpin {Name}" : $"Pin {Name}";

    public RelayCommand TogglePinCommand { get; }

    /// <summary>
    /// True when LibreNMS reports this device inside an active maintenance
    /// window. Set separately from <see cref="Update"/>: it comes from its own
    /// per-device API call, not the device list response, and is on its own
    /// refresh cycle (see <c>DeviceListViewModel</c>).
    /// </summary>
    public bool IsUnderMaintenance
    {
        get => _isUnderMaintenance;
        set
        {
            if (SetProperty(ref _isUnderMaintenance, value))
            {
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(IsUp));
                OnPropertyChanged(nameof(IsDown));
                OnPropertyChanged(nameof(IsMaintenance));
                OnPropertyChanged(nameof(IsDisabled));
                OnPropertyChanged(nameof(DetailUptimeText));
            }
        }
    }

    /// <summary>
    /// The state to show. Maintenance overrides whatever LibreNMS's raw
    /// status/disabled/ignore flags say - a device that is deliberately
    /// offline for maintenance should read as "Maintenance", not "Down".
    /// </summary>
    public DeviceState State => _isUnderMaintenance ? DeviceState.Maintenance : _device.State;

    public string StateText => State.ToDisplayString();

    private DeviceStateChange? _stateChange;

    /// <summary>The last change of status, while it's fresh enough to animate.</summary>
    public DeviceStateChange? StateChange
    {
        get => _stateChange;
        private set => SetProperty(ref _stateChange, value);
    }

    /// <summary>
    /// Takes a poll's device and maintenance together: they arrive as one, so
    /// a device going down into maintenance is one change, not two (#834).
    /// </summary>
    /// <returns>Whether its status changed.</returns>
    internal bool Refresh(Device device, DeviceNameStyle nameStyle, bool isUnderMaintenance)
    {
        var from = State;
        Update(device, nameStyle);
        IsUnderMaintenance = isUnderMaintenance;
        StateChange = DeviceStateChange.Between(from, State, isNews: true, StateChange);
        return State != from;
    }

    public bool IsUp => State == DeviceState.Up;

    public bool IsDown => State == DeviceState.Down;

    public bool IsMaintenance => State == DeviceState.Maintenance;

    public bool IsDisabled => State is DeviceState.Disabled or DeviceState.Ignored;

    /// <summary>The device name, following the same hostname/sysName/display preference as the alert list.</summary>
    public string Name => _nameStyle.Resolve(_device, _device.Hostname);

    /// <summary>The other name, shown as a subtitle. Null when it would just repeat <see cref="Name"/>.</summary>
    public string? AlternateName => _nameStyle.ResolveSecondary(_device, _device.Hostname, Name);

    public bool HasAlternateName => AlternateName is not null;

    /// <summary>
    /// Second line in the two-line Device table cell (#667): shows the IP address
    /// (plus the alternate name when both differ from the primary name), omitting
    /// anything that would simply repeat <see cref="Name"/>.
    /// </summary>
    public string? DeviceSubtitle
    {
        get
        {
            var hasDistinctIp = Ip != "-" && !string.Equals(Ip, Name, StringComparison.OrdinalIgnoreCase);
            var hasDistinctAlt = HasAlternateName && !string.Equals(AlternateName, Ip, StringComparison.OrdinalIgnoreCase);

            if (hasDistinctIp && hasDistinctAlt)
            {
                return $"{Ip} · {AlternateName}";
            }

            if (hasDistinctIp)
            {
                return Ip;
            }

            return AlternateName;
        }
    }

    public bool HasDeviceSubtitle => !string.IsNullOrWhiteSpace(DeviceSubtitle);

    public string Ip => Blank(_device.Ip);

    public string Os => Blank(_device.Os);

    public string Hardware => Blank(_device.Hardware);

    public string Location => Blank(_device.Location);

    /// <summary>LibreNMS's own type values are lowercase ("network", "wireless", ...) - capitalised here, same as the Devices tab's type filter and Device Details' own Overview card.</summary>
    public string Type => TitleCase(_device.Type);

    public string Contact => Blank(_device.Contact);

    public string Serial => Blank(_device.Serial);

    /// <summary>Optional grid column (issue #40) - an absolute timestamp rather than a "X ago" style, since a sortable column reads better as a fixed value than one that keeps re-rendering as time passes.</summary>
    public string LastDiscoveredText => _device.LastDiscovered is { } t
        ? ServerTime.ToLocal(t, ServerTimestampsAreUtc).ToString("dd MMM HH:mm", CultureInfo.InvariantCulture)
        : "-";

    /// <summary>Settings' "server stores timestamps in UTC" - see <see cref="ServerTime"/> (#150).</summary>
    public bool ServerTimestampsAreUtc
    {
        get => _serverTimestampsAreUtc;
        set
        {
            if (SetProperty(ref _serverTimestampsAreUtc, value))
            {
                OnPropertyChanged(nameof(LastDiscoveredText));
            }
        }
    }

    public string UptimeText => _device.State == DeviceState.Up ? FormatUptime(_device.Uptime) : "-";

    /// <summary>Plain-English uptime shown in the detail pane so down or disabled devices explain why there is no duration (#667).</summary>
    public string DetailUptimeText => State switch
    {
        DeviceState.Down => "Unknown (device down)",
        DeviceState.Disabled or DeviceState.Ignored => "Not monitored",
        _ => UptimeText,
    };

    /// <summary>Everything a search box should match against.</summary>
    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (AlternateName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || Ip.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Os.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Hardware.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Location.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Type.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Contact.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Serial.Contains(term, StringComparison.OrdinalIgnoreCase)
        || DeviceId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal);

    /// <summary>Replaces the underlying device in place so the selection survives a refresh.</summary>
    public void Update(Device device, DeviceNameStyle nameStyle)
    {
        _device = device;
        _nameStyle = nameStyle;
        RaiseAllChanged();
    }

    /// <summary>Re-evaluates the name only, e.g. after the naming preference changed in Settings.</summary>
    public void ApplyNameStyle(DeviceNameStyle nameStyle)
    {
        _nameStyle = nameStyle;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(PinButtonName));
        OnPropertyChanged(nameof(AlternateName));
        OnPropertyChanged(nameof(HasAlternateName));
        OnPropertyChanged(nameof(DeviceSubtitle));
        OnPropertyChanged(nameof(HasDeviceSubtitle));
    }

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value!;

    private static string TitleCase(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "-" : char.ToUpperInvariant(value[0]) + value[1..];

    private static string FormatUptime(long seconds)
    {
        if (seconds <= 0)
        {
            return "-";
        }

        var span = TimeSpan.FromSeconds(seconds);

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        return $"{Math.Max(1, (int)span.TotalMinutes)}m";
    }

    private void RaiseAllChanged()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(IsDown));
        OnPropertyChanged(nameof(IsMaintenance));
        OnPropertyChanged(nameof(IsDisabled));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(PinButtonName));
        OnPropertyChanged(nameof(AlternateName));
        OnPropertyChanged(nameof(HasAlternateName));
        OnPropertyChanged(nameof(DeviceSubtitle));
        OnPropertyChanged(nameof(HasDeviceSubtitle));
        OnPropertyChanged(nameof(Ip));
        OnPropertyChanged(nameof(Os));
        OnPropertyChanged(nameof(Hardware));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(Contact));
        OnPropertyChanged(nameof(Serial));
        OnPropertyChanged(nameof(LastDiscoveredText));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(DetailUptimeText));
    }
}
