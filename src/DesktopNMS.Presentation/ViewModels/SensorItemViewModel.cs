using System;
using System.Globalization;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Sensors;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// What a sensor's reading amounts to, worst first, so a table can sort by it (#688).
/// A reading with nothing to judge it against is <see cref="NoLimits"/>, never
/// <see cref="NoData"/>: a missing limit is not a missing reading.
/// </summary>
public enum SensorStatus
{
    Critical,
    Warning,
    Ok,
    UnknownState,
    NoLimits,
    NoData,
}

/// <summary>One row in a Health tab category's sensor list.</summary>
public sealed class SensorItemViewModel : ObservableObject
{
    private readonly string _unitSuffix;

    private Sensor _sensor;
    private string _deviceName;
    private LibreNmsConnection? _connection;
    private AlertSeverity _severity;
    private AppSettings? _settings;
    private string _healthyRangeText = "–";
    private string? _healthyRangeTooltip;
    private string? _listName;

    public SensorItemViewModel(Sensor sensor, string deviceName, LibreNmsConnection? connection, IThresholdEvaluator thresholds, string unitSuffix, AppSettings? settings = null)
    {
        _sensor = sensor;
        _deviceName = deviceName;
        _connection = connection;
        _unitSuffix = unitSuffix;
        _settings = settings;
        _severity = sensor.StateDefinition?.Severity ?? thresholds.Evaluate(sensor.Current);
        RecomputeHealthyRange();
        RecomputeHeadroom();
    }

    /// <summary>The underlying reading, for code (e.g. pinning) that needs the raw sensor fields.</summary>
    public Sensor Model => _sensor;

    public int SensorId => _sensor.SensorId;

    public int DeviceId => _sensor.DeviceId;

    public string DeviceName => _deviceName;

    public string Description => string.IsNullOrWhiteSpace(_sensor.Description) ? "-" : _sensor.Description!;

    /// <summary>
    /// The Overview's line under a sensor's name (#687): what it measures and
    /// its reading - "Fan speed · 3240 RPM" - so a short name like "Fan 1"
    /// still says what it is.
    /// </summary>
    public string OverviewDetailText => ValueText.EndsWith(ClassDisplayText, StringComparison.OrdinalIgnoreCase)
        ? ValueText // "-3.3 dBm" rather than "dBm · -3.3 dBm"
        : $"{ClassDisplayText} · {ValueText}";

    public bool IsNotOk => Severity is AlertSeverity.Critical or AlertSeverity.Warning;

    /// <summary>The sensor class, translated to plain English where a translation is known - e.g. "fanspeed" reads as "Fan speed".</summary>
    public string ClassDisplayText => SensorClassDisplay.Resolve(_sensor.SensorClass);

    /// <summary>
    /// The component this sensor sits on, which a device's sensor list groups
    /// by - see <see cref="SensorGrouping"/> for how it is derived.
    /// </summary>
    public string GroupKey => SensorGrouping.ExtractGroupKey(Description);

    /// <summary>
    /// The name in Device Details' Sensors table, where no two sensors that
    /// measure the same thing may share one (#688). Set by
    /// <see cref="DeviceSensorList"/>: whether a description repeats depends on
    /// the device's other sensors.
    /// </summary>
    public string ListName
    {
        get => _listName ?? Description;
        internal set => SetProperty(ref _listName, value);
    }

    /// <summary>This sensor's place by name, with "Fan 2" before "Fan 10", for the Sensors table to sort by.</summary>
    public int NameOrder { get; internal set; }

    /// <summary>The Sensors table's group this sensor is under, while it is grouped.</summary>
    public DeviceSensorGroup? ListGroup { get; internal set; }

    public double? Value => _sensor.HasReading ? _sensor.Current : null;

    /// <summary>
    /// True when this row has no usable reading: either the sensor reported no
    /// value, or a known numeric category (dBm, signal, temperature, fan speed)
    /// classified a sentinel reading (such as -40 dBm on an unplugged optic) as
    /// No data (#672). Unclassified device-detail classes without limits keep
    /// their raw readings.
    /// </summary>
    public bool IsNoDataReading =>
        !_sensor.HasReading
        || (_severity == AlertSeverity.Unknown && SensorCategoryRegistry.Resolve(_sensor.SensorClass) is not null);

    public string ValueText => _sensor.StateDefinition?.Label ?? (IsNoDataReading ? "–" : RawValueText);

    /// <summary>Screen-reader name for the Value cell so "–" is announced as "No data" rather than "en dash".</summary>
    public string ValueAccessibleName => IsNoDataReading ? "No data" : ValueText;

    public string RawValueText => Value is { } value
        ? value.ToString("0.###", CultureInfo.InvariantCulture)
            + (string.IsNullOrWhiteSpace(_unitSuffix) && !string.IsNullOrWhiteSpace(_sensor.Unit) ? " " + _sensor.Unit.Trim() : _unitSuffix)
        : "–";

    public AlertSeverity Severity => _severity;

    /// <summary>Alerting-first sort rank: Critical (0), Warning (1), OK (2), No data / Unknown (3).</summary>
    public int SeverityRank => _severity switch
    {
        AlertSeverity.Critical => 0,
        AlertSeverity.Warning => 1,
        AlertSeverity.Ok => 2,
        _ => 3,
    };

    public bool IsCritical => _severity == AlertSeverity.Critical;

    public bool IsWarning => _severity == AlertSeverity.Warning;

    public bool IsOk => _severity == AlertSeverity.Ok;

    /// <summary>Formatted healthy (OK) band for this sensor from its effective limits and app thresholds (#672).</summary>
    public string HealthyRangeText => IsNoDataReading ? "–" : _healthyRangeText;

    /// <summary>Screen-reader name for the Healthy range cell so "–" is announced clearly.</summary>
    public string HealthyRangeAccessibleName => HealthyRangeText == "–" ? "No healthy range" : HealthyRangeText;

    /// <summary>Full warning and critical threshold details shown on hover.</summary>
    public string? HealthyRangeTooltip => _healthyRangeTooltip;

    /// <summary>
    /// Where the reading sits between its low and high limits, 0-1, for a bar;
    /// from zero to the high limit when there's no low one. Null without a
    /// high limit - there's nothing to measure against.
    /// </summary>
    public double? LimitFraction
    {
        get
        {
            if (Value is not { } value || _sensor.LimitHigh is not { } high || !double.IsFinite(high))
            {
                return null;
            }

            var low = _sensor.LimitLow is { } l && double.IsFinite(l) && l < high ? l : Math.Min(0, value);
            var span = high - low;
            var fraction = (value - low) / span;
            return span > 0 && double.IsFinite(span) && double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : null;
        }
    }

    public bool HasLimitFraction => !_sensor.HasClass("state") && LimitFraction is not null;

    public string ValueTooltip => _sensor.StateDefinition is { } state
        ? $"Raw value: {RawValueText}" + (state.DefinitionId is null ? " · " + ResolutionExplanation(state.Outcome) : $" · {state.DefinitionId} · catalogue {state.CatalogueVersion}")
        : _sensor.HasReading && IsNoDataReading
            ? $"Raw value: {RawValueText} (treated as no data)"
            : "Raw value: " + RawValueText;

    private static string ResolutionExplanation(SensorDefinitionOutcome outcome) => outcome switch
    {
        SensorDefinitionOutcome.NoReading => "No sensor reading is available",
        SensorDefinitionOutcome.InvalidReading => "The sensor reading is invalid",
        SensorDefinitionOutcome.MissingOperatingSystem => "The device operating system is not available",
        SensorDefinitionOutcome.MissingIdentity => "The sensor type or OID is missing or invalid",
        SensorDefinitionOutcome.CatalogueUnavailable => "Sensor definitions are unavailable",
        SensorDefinitionOutcome.UnsupportedOperatingSystem => "No definitions are available for this operating system",
        SensorDefinitionOutcome.ShardUnavailable => "Definitions for this operating system are not cached",
        SensorDefinitionOutcome.OidMismatch => "The sensor OID does not match the available definitions",
        SensorDefinitionOutcome.ContextUnavailable => "Device metadata needed to match this sensor is unavailable",
        SensorDefinitionOutcome.ContextMismatch => "Device metadata does not match the available definitions",
        SensorDefinitionOutcome.UnknownValue => "This value is not listed in the state definition",
        SensorDefinitionOutcome.Ambiguous => "Conflicting definitions; no state has been selected",
        _ => "No matching state definition",
    };

    /// <summary><see cref="LimitFraction"/> as a percentage, for PercentToStarWidth bars.</summary>
    public double LimitPercent => (LimitFraction ?? 0) * 100;

    /// <summary>
    /// For an optical power reading with the app's settings: how many dB it is
    /// inside its nearest warning limit, negative once past it (#755) - see
    /// <see cref="Core.Devices.OpticalFleet"/>. Null for other classes, without
    /// a reading, or with no limit to measure against.
    /// </summary>
    public double? Headroom { get; private set; }

    /// <summary>"2.2 dB to limit", "0.7 dB past limit", or "–".</summary>
    public string HeadroomText => Headroom switch
    {
        null => "–",
        >= 0 and var h => h.ToString("0.0", CultureInfo.CurrentCulture) + " dB to limit",
        var h => (-h.Value).ToString("0.0", CultureInfo.CurrentCulture) + " dB past limit",
    };

    /// <summary>"No margin" is announced rather than an en dash.</summary>
    public string HeadroomAccessibleName => Headroom is null ? "No margin" : HeadroomText;

    /// <summary>Sorts least margin first; readings without one after every reading that has one.</summary>
    public double HeadroomSortKey => Headroom ?? double.MaxValue;

    /// <summary>What the reading amounts to, including why there is no severity when there is none.</summary>
    public SensorStatus Status => _severity switch
    {
        AlertSeverity.Critical => SensorStatus.Critical,
        AlertSeverity.Warning => SensorStatus.Warning,
        AlertSeverity.Ok => SensorStatus.Ok,
        _ when IsNoDataReading => SensorStatus.NoData,
        _ when _sensor.HasClass("state") => SensorStatus.UnknownState,
        _ => SensorStatus.NoLimits,
    };

    public string SeverityText => Status switch
    {
        SensorStatus.UnknownState => "Unknown state",
        SensorStatus.NoLimits => "No limits",
        SensorStatus.NoData => "No data",
        _ => Severity.ToDisplayString(),
    };

    public DateTime? LastUpdate => _sensor.LastUpdate;

    // Not converted from server time: LibreNMS's own local/UTC ambiguity is
    // only resolved for alert timestamps (see AlertDisplayContext), and a
    // sensor's staleness is what matters here, not the exact clock time.
    public string LastUpdateText => _sensor.LastUpdate is { } lastUpdate
        ? lastUpdate.ToString("dd MMM HH:mm:ss", CultureInfo.InvariantCulture)
        : "-";

    public Uri? DeviceUrl => _connection?.DeviceUrl(DeviceId);

    /// <summary>Everything a search box should match against.</summary>
    public bool Matches(string term) =>
        DeviceName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(term, StringComparison.OrdinalIgnoreCase)
        || ListName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || SensorId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal);

    /// <summary>Replaces the underlying reading in place so the selection survives a refresh.</summary>
    public void Update(Sensor sensor, string deviceName, LibreNmsConnection? connection, IThresholdEvaluator thresholds, AppSettings? settings = null)
    {
        _sensor = sensor;
        _deviceName = deviceName;
        _connection = connection;
        if (settings is not null)
        {
            _settings = settings;
        }

        ApplyThresholds(thresholds, _settings);

        OnPropertyChanged(nameof(DeviceName));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(IsNoDataReading));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(ValueAccessibleName));
        OnPropertyChanged(nameof(RawValueText));
        OnPropertyChanged(nameof(ValueTooltip));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(SeverityText));
        OnPropertyChanged(nameof(HealthyRangeText));
        OnPropertyChanged(nameof(HealthyRangeAccessibleName));
        OnPropertyChanged(nameof(HealthyRangeTooltip));
        OnPropertyChanged(nameof(LimitFraction));
        OnPropertyChanged(nameof(HasLimitFraction));
        OnPropertyChanged(nameof(LimitPercent));
        OnPropertyChanged(nameof(LastUpdate));
        OnPropertyChanged(nameof(LastUpdateText));
        OnPropertyChanged(nameof(DeviceUrl));
    }

    /// <summary>Re-evaluates severity and healthy range, e.g. after the thresholds changed in Settings.</summary>
    public void ApplyThresholds(IThresholdEvaluator thresholds, AppSettings? settings = null)
    {
        if (settings is not null)
        {
            _settings = settings;
        }

        var severity = _sensor.StateDefinition?.Severity ?? thresholds.Evaluate(_sensor.Current);
        var severityChanged = severity != _severity;
        _severity = severity;

        var previousRange = _healthyRangeText;
        var previousTooltip = _healthyRangeTooltip;
        RecomputeHealthyRange();
        var previousHeadroom = Headroom;
        RecomputeHeadroom();
        if (previousHeadroom != Headroom)
        {
            OnPropertyChanged(nameof(Headroom));
            OnPropertyChanged(nameof(HeadroomText));
            OnPropertyChanged(nameof(HeadroomAccessibleName));
            OnPropertyChanged(nameof(HeadroomSortKey));
        }

        if (severityChanged)
        {
            OnPropertyChanged(nameof(Severity));
            OnPropertyChanged(nameof(SeverityRank));
            OnPropertyChanged(nameof(IsCritical));
            OnPropertyChanged(nameof(IsWarning));
            OnPropertyChanged(nameof(IsOk));
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(SeverityText));
            OnPropertyChanged(nameof(IsNoDataReading));
            OnPropertyChanged(nameof(ValueText));
            OnPropertyChanged(nameof(ValueAccessibleName));
            OnPropertyChanged(nameof(ValueTooltip));
            OnPropertyChanged(nameof(HealthyRangeText));
            OnPropertyChanged(nameof(HealthyRangeAccessibleName));
        }
        else if (previousRange != _healthyRangeText)
        {
            OnPropertyChanged(nameof(HealthyRangeText));
            OnPropertyChanged(nameof(HealthyRangeAccessibleName));
        }

        if (previousTooltip != _healthyRangeTooltip)
        {
            OnPropertyChanged(nameof(HealthyRangeTooltip));
        }
    }

    private void RecomputeHeadroom()
    {
        Headroom = _settings is not null && _sensor.IsDbm && _sensor.StateDefinition is null
            ? Core.Devices.OpticalFleet.Evaluate(_sensor, _settings).Headroom
            : null;
    }

    private void RecomputeHealthyRange()
    {
        if (_sensor.HasClass("state"))
        {
            _healthyRangeText = "–";
            _healthyRangeTooltip = null;
            return;
        }

        var effectiveUnit = string.IsNullOrWhiteSpace(_unitSuffix) && !string.IsNullOrWhiteSpace(_sensor.Unit)
            ? " " + _sensor.Unit.Trim()
            : _unitSuffix;

        var appBounds = ResolveAppBounds(_sensor.SensorClass, _settings);
        var overrideWithApp = _settings?.OverrideSensorLimitsWithAppThresholds ?? false;

        static double? Merge(double? sensorBound, double? appBound, bool useAppOnly) =>
            !useAppOnly && sensorBound is { } v && double.IsFinite(v) ? v : appBound;

        var lowCritical = Merge(_sensor.LimitLow, appBounds?.LowCritical, overrideWithApp);
        var lowWarning = Merge(_sensor.LimitLowWarn, appBounds?.LowWarning, overrideWithApp);
        var highWarning = Merge(_sensor.LimitHighWarn, appBounds?.HighWarning, overrideWithApp);
        var highCritical = Merge(_sensor.LimitHigh, appBounds?.HighCritical, overrideWithApp);

        // Intersect warning and critical non-alerting bounds so a stricter
        // critical limit (e.g. sensor LimitHigh = 50 with app HighWarning = 60)
        // remains authoritative rather than advertising a critical value as healthy.
        var healthyLow = (lowWarning, lowCritical) switch
        {
            ({ } w, { } c) => Math.Max(w, c),
            ({ } w, null) => w,
            (null, { } c) => c,
            _ => (double?)null,
        };
        var healthyHigh = (highWarning, highCritical) switch
        {
            ({ } w, { } c) => Math.Min(w, c),
            ({ } w, null) => w,
            (null, { } c) => c,
            _ => (double?)null,
        };

        var hasEmptyBand = healthyLow is { } loBound && healthyHigh is { } hiBound && loBound >= hiBound;

        static string FormatNum(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        _healthyRangeText = hasEmptyBand
            ? "–"
            : (healthyLow, healthyHigh) switch
            {
                ({ } lo, { } hi) => $"{FormatNum(lo)} to {FormatNum(hi)}{effectiveUnit}",
                ({ } lo, null) => $"> {FormatNum(lo)}{effectiveUnit}",
                (null, { } hi) => $"< {FormatNum(hi)}{effectiveUnit}",
                _ => "–",
            };

        if (healthyLow is null && healthyHigh is null)
        {
            _healthyRangeTooltip = null;
            return;
        }

        var parts = new System.Collections.Generic.List<string>(4)
        {
            hasEmptyBand ? "Healthy: none (overlapping limits)" : $"Healthy: {_healthyRangeText}",
        };

        var warnParts = new System.Collections.Generic.List<string>(2);
        if (lowWarning is { } lw) warnParts.Add($"≤ {FormatNum(lw)}{effectiveUnit}");
        if (highWarning is { } hw) warnParts.Add($"≥ {FormatNum(hw)}{effectiveUnit}");
        if (warnParts.Count > 0) parts.Add("Warning: " + string.Join(" or ", warnParts));

        var critParts = new System.Collections.Generic.List<string>(2);
        if (lowCritical is { } lc) critParts.Add($"≤ {FormatNum(lc)}{effectiveUnit}");
        if (highCritical is { } hc) critParts.Add($"≥ {FormatNum(hc)}{effectiveUnit}");
        if (critParts.Count > 0) parts.Add("Critical: " + string.Join(" or ", critParts));

        var hasSensorLimit = !overrideWithApp && (
            (_sensor.LimitLow is { } sl && double.IsFinite(sl))
            || (_sensor.LimitLowWarn is { } slw && double.IsFinite(slw))
            || (_sensor.LimitHighWarn is { } shw && double.IsFinite(shw))
            || (_sensor.LimitHigh is { } sh && double.IsFinite(sh)));

        parts.Add(hasSensorLimit ? "Source: sensor limits with app fallback" : "Source: app thresholds");
        _healthyRangeTooltip = string.Join(" · ", parts);
    }

    private static ThresholdBounds? ResolveAppBounds(string? sensorClass, AppSettings? settings)
    {
        if (settings is null || string.IsNullOrWhiteSpace(sensorClass))
        {
            return null;
        }

        return sensorClass.ToLowerInvariant() switch
        {
            "dbm" => settings.DbmThresholds.ToBounds(),
            "signal" => settings.SignalThresholds.ToBounds(),
            "temperature" => settings.TemperatureThresholds.ToBounds(),
            "fanspeed" => settings.FanSpeedThresholds.ToBounds(),
            _ => null,
        };
    }
}

/// <summary>
/// Plain-English names for LibreNMS sensor classes beyond the four with
/// configured thresholds (see <see cref="SensorCategoryRegistry"/>) - mainly
/// so a device's full sensor list (which shows every class, not just those
/// four) does not read as raw database enum values.
/// </summary>
file static class SensorClassDisplay
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dbm"] = "dBm",
        ["signal"] = "Signal",
        ["temperature"] = "Temperature",
        ["fanspeed"] = "Fan speed",
        ["voltage"] = "Voltage",
        ["current"] = "Current",
        ["power"] = "Power",
        ["frequency"] = "Frequency",
        ["humidity"] = "Humidity",
        ["state"] = "State",
        ["runtime"] = "Runtime",
        ["storage"] = "Storage",
        ["count"] = "Count",
        ["load"] = "Load",
        ["charge"] = "Charge",
        ["waterflow"] = "Water flow",
    };

    public static string Resolve(string? sensorClass) =>
        string.IsNullOrWhiteSpace(sensorClass) ? "-" : Names.GetValueOrDefault(sensorClass, sensorClass);
}
