using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;

namespace DesktopNMS.ViewModels;

public sealed partial class DashboardViewModel
{
    private readonly IDashboardIntelligence? _intelligence;
    private readonly IDeviceGroupMembershipService? _groups;
    private DashboardBuilderViewModel? _builder;
    internal WidgetLibrary Library { get => field ??= new(Path.Combine(AppPaths.DataDirectory, "widget-library.json")); init; }
    public RelayCommand OpenBuilderCommand { get; }
    public bool IsIntelligenceEnabled => _intelligence != null && _settings.Current.IntelligenceEnabled && IntelligenceConsent.IsCurrent(_settings.Current);
    public bool IsBuilderOpen => Builder != null;
    public event EventHandler? FirstLayoutApplied;
    public bool IsApplyingPreview { get; private set; }

    /// <summary>
    /// Full-canvas Scattered: only a whole-dashboard request before any change
    /// is known. Refinements and single widgets animate just their slots (#770, #771).
    /// </summary>
    public bool IsGenerating => Builder is { Busy: true, IsDashboard: true, HasDrafts: false };

    /// <summary>The centred dialog asks about a whole dashboard; once there's a proposal it moves beside the canvas so the preview shows.</summary>
    public bool ShowBuilderDialog => Builder is { IsDashboard: true, HasDrafts: false } && !IsGenerating;

    /// <summary>The builder docked beside the dashboard: single widgets from the start, whole-dashboard proposals during review.</summary>
    public bool ShowBuilderPanel => IsBuilderOpen && !ShowBuilderDialog && !IsGenerating;

    /// <summary>A whole-dashboard proposal is indexed against the current layout, so the canvas stays read-only while it's open. A single widget leaves it usable.</summary>
    public bool LocksDashboard => Builder?.IsDashboard == true;

    /// <summary>Pause animation, shared by every Scattered field; starts on when the system asks for reduced motion.</summary>
    public bool PauseAnimations { get; set => SetProperty(ref field, value); }

    /// <summary>A polite announcement after a request finishes, so a screen reader hears the result without focus jumping to each widget.</summary>
    public string? GenerationAnnouncement { get; private set => SetProperty(ref field, value); }
    public DashboardBuilderViewModel? Builder
    {
        get => _builder;
        private set
        {
            if (_builder != null) _builder.PropertyChanged -= BuilderChanged;
            SetProperty(ref _builder, value);
            if (_builder != null) _builder.PropertyChanged += BuilderChanged;
            OnPropertyChanged(nameof(IsBuilderOpen));
            OnPropertyChanged(nameof(LocksDashboard));
            UpdateBuilderVisibility();
            OnPropertyChanged(nameof(SetUpUnavailableReason));
            ToastSetUpCommand.RaiseCanExecuteChanged();
            foreach (var widget in Widgets) widget.SetUpAvailabilityChanged();
        }
    }

    /// <summary>The set-up panel shares the builder's side of the dashboard, so Set up… waits until the builder closes.</summary>
    public string? SetUpUnavailableReason => Builder == null ? null
        : Builder.IsDashboard ? "Apply or cancel the proposed changes to set up a widget."
        : "Add or discard the widget you're building to set up another widget.";

    private void BuilderChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DashboardBuilderViewModel.Busy) or nameof(DashboardBuilderViewModel.HasDrafts)) UpdateBuilderVisibility();
    }

    private void UpdateBuilderVisibility()
    {
        OnPropertyChanged(nameof(IsGenerating));
        OnPropertyChanged(nameof(ShowBuilderDialog));
        OnPropertyChanged(nameof(ShowBuilderPanel));
    }

    private IReadOnlyList<WidgetCatalogEntry> WidgetCatalog(WidgetPickerContext context)
    {
        var catalog = WidgetPickerViewModel.DefaultCatalog(context).ToList();
        try
        {
            foreach (var saved in Library.Load())
            {
                var definition = CustomWidgetDefinition.Read(saved)!;
                var preview = definition.Visual switch
                {
                    "bars" => WidgetPreviewKind.Ranked,
                    "tiles" or "stat" or "honeycomb" => WidgetPreviewKind.Tiles,
                    _ => WidgetPreviewKind.List,
                };
                var description = string.Join(" · ", CustomWidgetDefinition.Label(definition.Source), CustomWidgetDefinition.Label(definition.Visual), CustomWidgetDefinition.Label(definition.Field));
                if (definition.Operator != "any") description += $" {CustomWidgetDefinition.Label(definition.Operator)} {definition.Value}";
                catalog.Add(new WidgetCatalogEntry(saved.WidgetType, saved.Title, description, "Library", preview, allowsSeveral: true) { Template = saved });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            ShowToast("Couldn't read the widget library.", null);
        }
        return catalog;
    }

    private void OpenBuilder(string mode, DashboardWidget? target = null)
    {
        if (Builder != null || !_session.IsConnected) return;
        if (mode == "dashboard")
        {
            if (!IsIntelligenceEnabled) return;
            FinishRenamingDashboard(keep: true);
            IsEditMode = true;
        }
        CloseWidgetPicker();
        SetUpWidget = null;
        DismissToast();
        GenerationAnnouncement = null;
        // Only what this app can offer now: Graylog when it's set up, pinned devices when they're on (#763).
        var capabilities = WidgetCapability.Available(_graylog.IsConfigured, _settings.Current.EnablePinnedDevices).ToArray();
        var checks = new ProposalChecks(
            targets => _spotlight.ResolveAsync(targets, _devices.All),
            deviceId => _devices.IsLoaded ? _devices.Get(deviceId) is not null : null);
        Builder = new DashboardBuilderViewModel(mode, target, _layout, Library, IsIntelligenceEnabled ? _intelligence : null, capabilities, _lastFleet,
            PreviewWidget, CloseBuilder, ApplyProposal, _sensorObservations, ConfirmDashboardSharing, () => (_canvasColumns, _canvasRows), checks);
    }

    private bool ConfirmDashboardSharing() => _windows.Confirm("Share dashboard data with Intelligence?",
        "For this builder session, your provider will receive your requests, drafts, dashboard layout, saved widget definitions and a network sample. The sample can include device and group names, sensor details, alert rules and recent alerts. Cancel to keep editing without sending anything.",
        "Allow and send");

    private int _canvasColumns = DashboardGrid.ScanColumns;
    private int _canvasRows = 16;

    /// <summary>
    /// The usable dashboard area in whole cells, measured by the view after
    /// navigation, header, toolbar, gutters and system scaling (#765). No upper
    /// limit: a wide screen gets a wide layout. Nothing already placed moves
    /// when it changes - layouts are only rearranged on request.
    /// </summary>
    public void UpdateCanvasCapacity(int columns, int rows)
    {
        if (columns <= 0 || rows <= 0) return;
        var previous = (_canvasColumns, _canvasRows);
        _canvasColumns = Math.Max(columns, DashboardWidget.MinColumnSpan);
        _canvasRows = Math.Max(rows, DashboardWidget.MinRowSpan);
        if (previous == (_canvasColumns, _canvasRows)) return;
        Builder?.LayoutChanged();
        OnPropertyChanged(nameof(ShowAddSpace));
    }

    /// <summary>
    /// Fit to canvas: the generation layout engine over the widgets already
    /// here, in reading order (#766). One Undo step. When they can't all stay
    /// readable on one screen, they keep readable sizes and the toast says so.
    /// </summary>
    private void FitToCanvas()
    {
        var widgets = _layout.Snapshot().OrderBy(widget => widget.Row).ThenBy(widget => widget.Column).ToList();
        var result = DashboardLayoutEngine.Arrange(
            widgets.Select(widget => new LayoutRequest(widget.Id, WidgetCapability.SizingOf(widget))).ToList(), _canvasColumns, _canvasRows);
        foreach (var (widget, bounds) in widgets.Zip(result.Items))
            (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) = (bounds.Column, bounds.Row, bounds.ColumnSpan, bounds.RowSpan);
        _layout.Restore(widgets);
        if (result.Explanation is { } overflow) ShowToast(overflow, null);
    }

    private DashboardWidgetViewModel PreviewWidget(DashboardWidget model)
    {
        var preview = CreateWidgetViewModel(model, preview: true);
        if (preview is SensorWidgetViewModel sensors)
            sensors.ApplyFleet(_lastFleet, _lastDeviceNameFor, _session.Connection, _settings.Current);
        return preview;
    }

    private void CloseBuilder()
    {
        Builder?.Dispose();
        Builder = null;
    }

    private void ApplyProposal(List<DashboardWidget> widgets)
    {
        var firstLayout = Builder?.FirstLayout == true;
        var single = Builder?.IsDashboard == false;
        var dashboard = _layout.Current;
        var previous = dashboard.Widgets;
        dashboard.Widgets = widgets;
        var saved = false;
        try
        {
            if (_settings is ICheckedSettingsStore store)
            {
                if (!store.TrySave()) throw new IOException("Could not save the dashboard.");
            }
            else _settings.Save();
            saved = true;
        }
        finally
        {
            if (!saved) dashboard.Widgets = previous;
        }
        IsApplyingPreview = !firstLayout && Builder?.Slots.Count > 0;
        try
        {
            CloseBuilder();
            OnLayoutChanged(_layout, EventArgs.Empty);
        }
        finally { IsApplyingPreview = false; }
        var previousIds = previous.Select(widget => widget.Id).ToHashSet();
        var added = Widgets.Where(widget => !previousIds.Contains(widget.Id)).ToList();
        if (added.Count != 0) WidgetAdded?.Invoke(this, added[0]);
        DescribeWidgets();
        GenerationAnnouncement = firstLayout
            ? $"Added {added.Count} {(added.Count == 1 ? "widget" : "widgets")} to {DashboardName}. Undo removes them."
            : single && added.Count == 1 ? $"{added[0].Title} is on the dashboard."
            : "Applied the selected changes.";
        if (firstLayout)
        {
            FirstLayoutApplied?.Invoke(this, EventArgs.Empty);
            ShowToast(GenerationAnnouncement, null);
        }
    }
}
