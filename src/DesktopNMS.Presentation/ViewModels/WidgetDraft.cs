using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

public sealed class WidgetDraft : ObservableObject
{
    private string _title;
    private string _source;
    private string _field;
    private string _operator = "any";
    private string _visual = "table";
    private bool _included = true;
    private string? _issue;
    private string? _note;

    internal WidgetDraft(DashboardWidget model, DashboardWidget? target = null, bool remove = false, string? reason = null)
    {
        Model = model.Clone();
        Model.Id = Guid.NewGuid().ToString("N");
        Target = target;
        Remove = remove;
        Reason = reason;
        _title = model.Title;
        var custom = CustomWidgetDefinition.Read(model);
        _source = custom?.Source ?? "devices";
        _field = custom?.Field ?? "status";
        Visual = custom?.Visual ?? "table";
        Operator = custom?.Operator ?? "any";
        Value = custom?.Value ?? "";
        Devices = custom?.Devices ?? "";
        Group = custom?.Group ?? "";
        Location = custom?.Location ?? "";
        SensorClass = custom?.SensorClass ?? "";
        Limit = custom?.Limit ?? 10;
        SensorIds = string.Join(", ", model.Sensors.Select(pin => pin.SensorId));
        Range = model.GraphTimeRangePreset.ToString();
        Ranges = model.GraphTimeRangePreset == GraphTimeRangePreset.Custom
            ? Enum.GetNames<GraphTimeRangePreset>() : ["Hour", "Day", "Week", "Month", "Year"];
        DeviceId = model.GraphDeviceId?.ToString() ?? "";
    }

    internal DashboardWidget? Target { get; }
    public DashboardWidget Model { get; }
    public bool Remove { get; }
    public string? Reason { get; }
    public bool Included { get => _included; set => SetProperty(ref _included, value); }

    /// <summary>
    /// Why this change can't be applied as proposed (#768): an ID LibreNMS
    /// doesn't have, or a Spotlight that couldn't be checked. Such a change
    /// starts unselected and is shown, never silently dropped or widened.
    /// </summary>
    public string? Issue
    {
        get => _issue;
        internal set
        {
            if (SetProperty(ref _issue, value))
            {
                OnPropertyChanged(nameof(HasIssue));
            }
        }
    }

    public bool HasIssue => _issue is not null;

    /// <summary>Worth knowing but not blocking: a built-in used instead of a custom table, a library widget reused, an empty group, a size corrected (#764, #768).</summary>
    public string? Note
    {
        get => _note;
        internal set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
            }
        }
    }

    public bool HasNote => _note is not null;

    /// <summary>How the layout should treat it (#767): 1 is the primary objective, 3 supporting.</summary>
    internal int Priority { get; init; } = 2;

    /// <summary>Widgets sharing a group are placed together.</summary>
    internal string? LayoutGroup { get; init; }

    internal string? Shape { get; init; }

    internal string? Size { get; init; }

    /// <summary>A position asked for on an arranged dashboard ("move alerts right").</summary>
    internal int? Column { get; init; }

    internal int? Row { get; init; }

    /// <summary>The width or height was given in cells, so the layout keeps it rather than sizing by content.</summary>
    internal bool HasExplicitSize { get; init; }

    /// <summary>A priority, shape or size was given, so an existing widget is resized to match ("make optical readings prominent").</summary>
    internal bool HasLayoutHint { get; init; }

    /// <summary>Why Intelligence chose a custom widget although a built-in looked equivalent (#764).</summary>
    internal string? CustomReason { get; init; }

    /// <summary>
    /// Set when a refinement revised one of several pending widgets of this kind
    /// without saying which or giving a Spotlight, so their scope couldn't be
    /// carried over. Held back rather than widened to the whole network (#768).
    /// </summary>
    internal string? ScopeQuestion { get; set; }

    /// <summary>"North site (group)" - what a built-in will be kept to, shown in the review.</summary>
    public string? SpotlightText => Model.Spotlight.Count == 0 ? null : SpotlightScope.Describe(Model.Spotlight);

    public bool HasSpotlight => Model.Spotlight.Count > 0;

    internal void SpotlightChanged() => OnPropertyChanged(nameof(SpotlightText));

    /// <summary>The same change made with another widget - a built-in or a library one (#764) - keeping its target, size and layout hints.</summary>
    internal WidgetDraft Rebase(DashboardWidget model, string title, string note)
    {
        var copy = model.Clone();
        copy.Title = title;
        (copy.ColumnSpan, copy.RowSpan) = (Model.ColumnSpan, Model.RowSpan);
        return new WidgetDraft(copy, Target, false, Reason)
        {
            Priority = Priority, LayoutGroup = LayoutGroup, Shape = Shape, Size = Size, Column = Column, Row = Row,
            HasExplicitSize = HasExplicitSize, HasLayoutHint = HasLayoutHint, Note = note,
        };
    }
    public string Action => Remove ? "Remove" : Target == null ? "Add" : "Replace " + Target.Title;
    public string Title { get => _title; set { if (SetProperty(ref _title, value)) OnPropertyChanged(nameof(ChangeLabel)); } }
    public string ChangeLabel => $"{Action}: {Title}";
    public override string ToString() => ChangeLabel;
    public bool IsCustom => Model.WidgetType == CustomWidgetDefinition.Kind;
    public bool IsTop => Model.WidgetType is "TopDevices" or "TopInterfaces" or "TopErrors";
    public bool IsLog => Model.WidgetType is "EventLog" or "Graylog";
    public bool IsAlerts => Model.WidgetType == "Alerts";
    public bool IsSensors => Model.WidgetType == "Sensors";
    public bool IsGraph => Model.WidgetType == "Graph";
    public IReadOnlyList<string> Sources => CustomWidgetDefinition.Sources;
    public IReadOnlyList<string> Visuals => CustomWidgetDefinition.Visuals;
    public IReadOnlyList<string> Operators => CustomWidgetFields.IsNumeric(Field) ? CustomWidgetDefinition.Operators : CustomWidgetDefinition.TextOperators;
    public string[] Fields => CustomWidgetFields.For(Source);
    public string Source
    {
        get => _source;
        set
        {
            if (!Sources.Contains(value) || !SetProperty(ref _source, value)) return;
            OnPropertyChanged(nameof(IsSensorSource));
            OnPropertyChanged(nameof(Fields));
            Field = IsSensorSource ? "current" : Fields.Contains("status") ? "status" : Fields[0];
            OnPropertyChanged(nameof(Field));
        }
    }
    public string Field
    {
        get => _field;
        set
        {
            if (!Fields.Contains(value) || !SetProperty(ref _field, value)) return;
            if (!Operators.Contains(Operator)) Operator = "any";
            OnPropertyChanged(nameof(Operators));
            OnPropertyChanged(nameof(Operator));
        }
    }
    public bool UsesLimit => Visual != "stat";
    public string LimitLabel => Visual == "honeycomb" ? "Cells per page" : "Row limit";
    public string[] SensorClasses { get; internal set; } = [];
    public bool IsSensorSource => Source == "sensors";
    public string SensorClass { get; set; }
    public bool UsesValue => Operator != "any";
    public string Visual
    {
        get => _visual;
        set
        {
            if (!Visuals.Contains(value) || !SetProperty(ref _visual, value)) return;
            OnPropertyChanged(nameof(UsesLimit));
            OnPropertyChanged(nameof(LimitLabel));
        }
    }
    public string Operator
    {
        get => _operator;
        set { if (Operators.Contains(value) && SetProperty(ref _operator, value)) OnPropertyChanged(nameof(UsesValue)); }
    }
    public string Value { get; set; }
    public string Devices { get; set; }
    public string Group { get; set; }
    public string Location { get; set; }
    public int Limit { get; set; }
    public string SensorIds { get; set; }
    public string Range { get; set; }
    public string DeviceId { get; set; }
    public string[] Ranges { get; }
    public int MaxSpan => DashboardWidget.MaxSpan;
    public string[] Rankings { get; } = Enum.GetNames<RankBy>();
    public IReadOnlyList<int> TopCounts => TopWidgetViewModel.CountChoices;
    public IReadOnlyList<int> LogCounts => LogFeedWidgetViewModel.CountChoices;

    internal static GraphTimeRangePreset ParseRange(string range) =>
        Enum.TryParse<GraphTimeRangePreset>(range, out var preset) && Enum.IsDefined(preset) && preset != GraphTimeRangePreset.Custom
            ? preset : throw new FormatException("Choose a graph time range.");

    internal DashboardWidget Build(IReadOnlyList<Sensor> sensors)
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) throw new FormatException("Enter a widget title up to 100 characters.");
        if (Model.ColumnSpan is < DashboardWidget.MinColumnSpan or > DashboardWidget.MaxSpan ||
            Model.RowSpan is < DashboardWidget.MinRowSpan or > DashboardWidget.MaxSpan)
            throw new FormatException($"Use {DashboardWidget.MinColumnSpan}–{MaxSpan} columns and {DashboardWidget.MinRowSpan}–{MaxSpan} rows.");
        var widget = Model.Clone();
        widget.Title = Title.Trim();
        if (IsCustom)
        {
            var definition = new CustomWidgetDefinition(Source, Visual, Field, Operator, UsesValue ? Value : "", Devices, Group, Location, Limit,
                IsSensorSource ? SensorClass?.Trim() ?? "" : "");
            widget.Extra = definition.Create(widget.Title).Extra;
        }
        if (IsAlerts && !widget.AlertsShowCritical && !widget.AlertsShowWarning)
            throw new FormatException("Choose at least one alert severity.");
        if (IsTop && (!TopCounts.Contains(widget.TopCount) || !Rankings.Contains(widget.TopRankByName)))
            throw new FormatException("Choose a supported ranking and count.");
        if (IsLog && (!LogCounts.Contains(widget.LogCount) || widget.LogSearch?.Length > 500))
            throw new FormatException("Check the log count and search length.");
        if (IsGraph)
        {
            if (!int.TryParse(DeviceId, out var device) || device <= 0 || string.IsNullOrWhiteSpace(widget.GraphName)
                || widget.GraphName.Length > 100 || widget.GraphName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))
                || widget.GraphPortIfName?.Length > 200) throw new FormatException("Enter a device ID and a valid graph name.");
            widget.GraphDeviceId = device;
            if (Range != nameof(GraphTimeRangePreset.Custom) || widget.GraphTimeRangePreset != GraphTimeRangePreset.Custom)
            {
                widget.GraphTimeRangePreset = ParseRange(Range);
                widget.GraphCustomFrom = null;
                widget.GraphCustomTo = null;
            }
            if (string.IsNullOrWhiteSpace(widget.GraphPortIfName)) widget.GraphPortIfName = null;
        }
        if (IsSensors)
        {
            widget.Sensors.Clear();
            foreach (var text in SensorIds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct())
            {
                if (!int.TryParse(text, out var id) || sensors.FirstOrDefault(sensor => sensor.SensorId == id) is not { } reading)
                    throw new FormatException("Choose sensor IDs from the latest Health readings.");
                widget.Sensors.Add(new PinnedSensor { SensorId = id, DeviceId = reading.DeviceId, SensorClass = reading.SensorClass ?? "", Description = reading.Description });
            }
            // A Spotlight follows readings by class (#762), so it needs no IDs of its own.
            if (widget.Sensors.Count > 100 || (widget.Sensors.Count == 0 && widget.Spotlight.Count == 0))
                throw new FormatException("Choose between 1 and 100 sensor IDs, or a Spotlight to follow.");
        }
        return widget;
    }
}
