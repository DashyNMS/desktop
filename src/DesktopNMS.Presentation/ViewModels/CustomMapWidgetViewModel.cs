using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// A saved custom map on the dashboard grid (#787), live: device status,
/// link traffic, tooltips and the map's right-click menu. A small diagram
/// with labels and legend off makes a status tile of its own design. The
/// map itself stays in the Custom maps store, so editing it updates every
/// widget showing it, and deleting it leaves a tile that says so.
/// </summary>
public sealed class CustomMapWidgetViewModel : DashboardWidgetViewModel, IDisposable
{
    private readonly CustomMapViewers _viewers;
    private bool _autoFit;
    private bool _showLegend;
    private bool _showLabels;
    private IReadOnlyList<CustomMapSummary> _maps;

    /// <param name="preview">A builder preview (#771): drawn live, but clicks and menus do nothing.</param>
    /// <param name="active">Whether the dashboard is on screen: a widget made while it's hidden reads no ports until it's shown.</param>
    public CustomMapWidgetViewModel(IDashboardLayoutService layout, DashboardWidget model, CustomMapViewers viewers, bool preview = false, bool active = true)
        : base(layout, model)
    {
        _viewers = viewers;
        _autoFit = model.CustomMapAutoFit;
        _showLegend = model.CustomMapShowLegend;
        _showLabels = model.CustomMapShowLabels;
        _maps = viewers.Maps;
        Viewer = viewers.Create(model.CustomMapId);
        Viewer.IsPreview = preview;
        Viewer.Live.ShowLabels = _showLabels;
        Viewer.AutoFit = _autoFit;
        Viewer.ShowLegend = _showLegend;
        Viewer.IsActive = active;
        Viewer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CustomMapViewerViewModel.Map) or nameof(CustomMapViewerViewModel.IsMissing))
            {
                OnPropertyChanged(nameof(SelectedMap));
                OnPropertyChanged(nameof(ShowSetupPrompt));
                OnPropertyChanged(nameof(MissingText));
            }
        };
        viewers.MapsChanged += OnMapsChanged;
    }

    public CustomMapViewerViewModel Viewer { get; }

    /// <summary>Every saved map, for the set-up panel's picker.</summary>
    public IReadOnlyList<CustomMapSummary> Maps
    {
        get => _maps;
        private set => SetProperty(ref _maps, value);
    }

    public bool HasMaps => _maps.Count > 0;

    public CustomMapSummary? SelectedMap
    {
        get => _maps.FirstOrDefault(m => m.Id == Viewer.MapId);
        set
        {
            if (value is null || value.Id == Viewer.MapId)
            {
                return;
            }

            // A title still at its default follows the map, so the tile says what it shows.
            var renamed = Title == WidgetCapability.For(DashboardWidgetTypes.CustomMap)?.Name || Title == Viewer.Name;
            Viewer.ShowMap(value.Id);
            Save();
            if (renamed)
            {
                Title = value.Name;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Refit the whole map whenever the tile is resized, rather than keeping a zoom someone set.</summary>
    public bool AutoFit
    {
        get => _autoFit;
        set
        {
            if (SetProperty(ref _autoFit, value))
            {
                Viewer.AutoFit = value;
                Save();
            }
        }
    }

    public bool ShowLegend
    {
        get => _showLegend;
        set
        {
            if (SetProperty(ref _showLegend, value))
            {
                Viewer.ShowLegend = value;
                Save();
            }
        }
    }

    /// <summary>Off leaves the coloured shapes only - a compact status tile.</summary>
    public bool ShowLabels
    {
        get => _showLabels;
        set
        {
            if (SetProperty(ref _showLabels, value))
            {
                Viewer.Live.ShowLabels = value;
                Save();
            }
        }
    }

    /// <summary>A new widget with no map chosen yet.</summary>
    public bool ShowSetupPrompt => Viewer.IsUnset;

    public string MissingText => "The map this widget showed has been deleted. Choose another in Set up…, or remove the widget.";

    public override void SyncFrom(DashboardWidget model)
    {
        base.SyncFrom(model);
        Viewer.ShowMap(model.CustomMapId);
        _autoFit = model.CustomMapAutoFit;
        _showLegend = model.CustomMapShowLegend;
        _showLabels = model.CustomMapShowLabels;
        Viewer.Live.ShowLabels = _showLabels;
        Viewer.AutoFit = _autoFit;
        Viewer.ShowLegend = _showLegend;
        OnPropertyChanged(nameof(AutoFit));
        OnPropertyChanged(nameof(ShowLegend));
        OnPropertyChanged(nameof(ShowLabels));
        OnPropertyChanged(nameof(SelectedMap));
    }

    private void Save() => Layout.SetCustomMap(Id, Viewer.MapId, _autoFit, _showLegend, _showLabels);

    private void OnMapsChanged(object? sender, EventArgs e) => Infrastructure.UiThread.Dispatcher.InvokeAsync(() =>
    {
        Maps = _viewers.Maps;
        OnPropertyChanged(nameof(HasMaps));
        OnPropertyChanged(nameof(SelectedMap));
    });

    public void Dispose()
    {
        _viewers.MapsChanged -= OnMapsChanged;
        Viewer.Dispose();
    }
}
