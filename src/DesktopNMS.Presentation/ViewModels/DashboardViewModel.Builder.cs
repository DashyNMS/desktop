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
    public bool IsGenerating => Builder?.Busy == true;
    public bool ShowBuilderDialog => IsBuilderOpen && !IsGenerating;
    public DashboardBuilderViewModel? Builder
    {
        get => _builder;
        private set
        {
            if (_builder != null) _builder.PropertyChanged -= BuilderChanged;
            SetProperty(ref _builder, value);
            if (_builder != null) _builder.PropertyChanged += BuilderChanged;
            OnPropertyChanged(nameof(IsBuilderOpen));
            UpdateBuilderVisibility();
        }
    }

    private void BuilderChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DashboardBuilderViewModel.Busy)) UpdateBuilderVisibility();
    }

    private void UpdateBuilderVisibility()
    {
        OnPropertyChanged(nameof(IsGenerating));
        OnPropertyChanged(nameof(ShowBuilderDialog));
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
        var context = new WidgetPickerContext([], _settings.Current.EnablePinnedDevices, 0, _graylog.IsConfigured);
        var catalog = WidgetPickerViewModel.DefaultCatalog(context).Where(entry => entry.IsAvailable).ToArray();
        Builder = new DashboardBuilderViewModel(mode, target, _layout, Library, IsIntelligenceEnabled ? _intelligence : null, catalog, _lastFleet,
            PreviewWidget, CloseBuilder, ApplyProposal, _sensorObservations, ConfirmDashboardSharing);
    }

    private bool ConfirmDashboardSharing() => _windows.Confirm("Share dashboard data with Intelligence?",
        "For this builder session, your provider will receive your requests, drafts, dashboard layout, saved widget definitions and a network sample. The sample can include device and group names, sensor details, alert rules and recent alerts. Cancel to keep editing without sending anything.",
        "Allow and send");

    private int _canvasColumns = DashboardGrid.ScanColumns;
    private int _canvasRows = 16;

    public void UpdateCanvasCapacity(int columns, int rows)
    {
        if (columns <= 0 || rows <= 0) return;
        _canvasColumns = Math.Clamp(columns, 6, DashboardGrid.ScanColumns);
        if (_canvasRows == Math.Max(rows, 4)) return;
        _canvasRows = Math.Max(rows, 4);
        OnPropertyChanged(nameof(ShowAddSpace));
    }

    private void FitToCanvas()
    {
        var widgets = _layout.Snapshot();
        GeneratedDashboardLayout.Fit(widgets, _canvasColumns, _canvasRows);
        _layout.Restore(widgets);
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
        if (Builder?.FirstLayout == true) GeneratedDashboardLayout.Fit(widgets, _canvasColumns, _canvasRows);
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
        CloseBuilder();
        OnLayoutChanged(_layout, EventArgs.Empty);
        var previousIds = previous.Select(widget => widget.Id).ToHashSet();
        if (Widgets.FirstOrDefault(widget => !previousIds.Contains(widget.Id)) is { } added) WidgetAdded?.Invoke(this, added);
        DescribeWidgets();
    }
}
