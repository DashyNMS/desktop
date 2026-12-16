using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Several dashboards (#93): the switcher in the page title, and the
/// dashboard's own ⋯ menu - rename, duplicate, set as default, move, export
/// and delete - plus New and Import. Switching is only offered outside edit
/// mode, so Undo and Cancel never span two dashboards.
/// </summary>
public sealed partial class DashboardViewModel
{
    private const string DashboardFileFilter = "DashyNMS dashboards (*.dashboard)|*.dashboard|All files (*.*)|*.*";

    private readonly CustomMapViewers? _customMaps;
    private string? _shownDashboardId;
    private bool _isRenamingDashboard;
    private string _dashboardNameDraft = string.Empty;
    private bool _isPickingMap;
    private CustomMapViewerViewModel? _mapDashboard;

    /// <summary>Every dashboard, in switcher order, rebuilt whenever one changes.</summary>
    public ObservableCollection<DashboardChoiceViewModel> DashboardChoices { get; } = new();

    /// <summary>The page title: the shown dashboard's name.</summary>
    public string DashboardName => _layout.Current.Name;

    public bool IsDefaultDashboard => _layout.Current.Id == _layout.Default.Id;

    public bool HasSeveralDashboards => _layout.Dashboards.Count > 1;

    /// <summary>The page title is a text box while true: Enter or clicking away keeps the name, Esc puts it back.</summary>
    public bool IsRenamingDashboard
    {
        get => _isRenamingDashboard;
        private set => SetProperty(ref _isRenamingDashboard, value);
    }

    public string DashboardNameDraft
    {
        get => _dashboardNameDraft;
        set => SetProperty(ref _dashboardNameDraft, value ?? string.Empty);
    }

    public RelayCommand NewDashboardCommand { get; private set; } = null!;

    public RelayCommand ImportDashboardCommand { get; private set; } = null!;

    public RelayCommand RenameDashboardCommand { get; private set; } = null!;

    public RelayCommand DuplicateDashboardCommand { get; private set; } = null!;

    public RelayCommand SetDefaultDashboardCommand { get; private set; } = null!;

    public RelayCommand MoveDashboardUpCommand { get; private set; } = null!;

    public RelayCommand MoveDashboardDownCommand { get; private set; } = null!;

    public RelayCommand ExportDashboardCommand { get; private set; } = null!;

    public RelayCommand DeleteDashboardCommand { get; private set; } = null!;

    /// <summary>An empty dashboard's own button: straight into edit mode with the widget picker open.</summary>
    public RelayCommand StartAddingWidgetsCommand { get; private set; } = null!;

    /// <summary>The switcher's "From custom map…" (#788): lists the saved maps in place of the dashboards.</summary>
    public RelayCommand StartPickingMapCommand { get; private set; } = null!;

    public RelayCommand StopPickingMapCommand { get; private set; } = null!;

    /// <summary>Adds and opens a dashboard showing the given map full-page (#788).</summary>
    public RelayCommand NewMapDashboardCommand { get; private set; } = null!;


    /// <summary>The shown dashboard is a custom map, full-page, instead of a widget grid (#788).</summary>
    public bool IsMapDashboard => _layout.Current.IsCustomMap && _customMaps is not null;

    /// <summary>The live map a map dashboard shows; null for a grid dashboard.</summary>
    public CustomMapViewerViewModel? MapDashboard
    {
        get => _mapDashboard;
        private set => SetProperty(ref _mapDashboard, value);
    }

    /// <summary>True while the switcher lists maps to make a dashboard from, rather than the dashboards.</summary>
    public bool IsPickingMap
    {
        get => _isPickingMap;
        set
        {
            if (SetProperty(ref _isPickingMap, value) && value)
            {
                OnPropertyChanged(nameof(MapChoices));
                OnPropertyChanged(nameof(HasMapChoices));
            }
        }
    }

    /// <summary>Every saved custom map, each with its own command - the switcher's map list sits outside the view's tree (#788).</summary>
    public IReadOnlyList<DashboardMapChoice> MapChoices =>
        (_customMaps?.Maps ?? []).Select(map => new DashboardMapChoice(map, NewMapDashboardCommand)).ToList();

    public bool HasMapChoices => _customMaps?.Maps.Count > 0;

    /// <summary>A missing map's replacement picker: every saved map.</summary>
    public IReadOnlyList<CustomMapSummary> ReplacementMaps => _customMaps?.Maps ?? [];

    /// <summary>Picking one points the shown map dashboard at it (#788).</summary>
    public CustomMapSummary? ReplacementMap
    {
        get => null;
        set
        {
            if (value is not null && _layout.Current.IsCustomMap)
            {
                _layout.SetDashboardCustomMap(_layout.Current.Id, value.Id);
            }
        }
    }

    /// <summary>Custom maps exist in this build - hides "From custom map…" in tests and previews without them.</summary>
    public bool OffersMapDashboards => _customMaps is not null;

    private void InitialiseDashboards()
    {
        NewDashboardCommand = new RelayCommand(NewDashboard);
        ImportDashboardCommand = new RelayCommand(ImportDashboard);
        RenameDashboardCommand = new RelayCommand(StartRenamingDashboard);
        DuplicateDashboardCommand = new RelayCommand(DuplicateDashboard);
        // Always enabled: a greyed-out tick read as "can't", when it means "already is".
        SetDefaultDashboardCommand = new RelayCommand(() => _layout.SetDefaultDashboard(_layout.Current.Id));
        MoveDashboardUpCommand = new RelayCommand(() => MoveDashboard(-1), () => CurrentIndex > 0);
        MoveDashboardDownCommand = new RelayCommand(() => MoveDashboard(1), () => CurrentIndex < _layout.Dashboards.Count - 1);
        ExportDashboardCommand = new RelayCommand(ExportDashboard);
        DeleteDashboardCommand = new RelayCommand(DeleteDashboard, () => HasSeveralDashboards);
        StartAddingWidgetsCommand = new RelayCommand(() =>
        {
            IsEditMode = true;
            AddWidget();
        });
        StartPickingMapCommand = new RelayCommand(() => IsPickingMap = true);
        StopPickingMapCommand = new RelayCommand(() => IsPickingMap = false);
        NewMapDashboardCommand = new RelayCommand(p =>
        {
            if (p is CustomMapSummary map)
            {
                IsPickingMap = false;
                var created = _layout.CreateCustomMapDashboard(map.Name, map.Id);
                ShowDashboard(created.Id);
            }
        });
        if (_customMaps is not null)
        {
            _customMaps.MapsChanged += OnCustomMapsChanged;
        }

        UpdateMapDashboard();

        _shownDashboardId = _layout.Current.Id;
        RebuildDashboardChoices();
        _layout.DashboardsChanged += OnDashboardsChanged;
    }

    private int CurrentIndex => _layout.Dashboards.ToList().FindIndex(d => d.Id == _layout.Current.Id);

    /// <summary>Shows another dashboard - from the switcher. Ignored while editing, which keeps Undo and Cancel to one dashboard.</summary>
    public void ShowDashboard(string dashboardId)
    {
        if (IsEditMode)
        {
            return;
        }

        FinishRenamingDashboard(keep: false);
        _layout.Show(dashboardId);
    }

    /// <summary>
    /// Ends the title's rename box; <paramref name="keep"/> saves what was
    /// typed. A cleared box keeps the old name rather than falling back to
    /// "Dashboard", which would quietly lose a name someone chose.
    /// </summary>
    public void FinishRenamingDashboard(bool keep)
    {
        if (!IsRenamingDashboard)
        {
            return;
        }

        IsRenamingDashboard = false;
        if (keep && !string.IsNullOrWhiteSpace(DashboardNameDraft))
        {
            _layout.RenameDashboard(_layout.Current.Id, DashboardNameDraft);
        }
    }

    private void StartRenamingDashboard()
    {
        DashboardNameDraft = _layout.Current.Name;
        IsRenamingDashboard = true;
    }

    /// <summary>A new dashboard opens straight away, with its name ready to type over.</summary>
    private void NewDashboard()
    {
        var created = _layout.CreateDashboard(DashboardDefinition.DefaultName);
        ShowDashboard(created.Id);
        StartRenamingDashboard();
    }

    /// <summary>The copy opens with its name ready to type, which also makes plain that it's the copy on screen - its widgets look the same.</summary>
    private void DuplicateDashboard()
    {
        if (_layout.DuplicateDashboard(_layout.Current.Id) is { } copy)
        {
            ShowDashboard(copy.Id);
            StartRenamingDashboard();
        }
    }

    private void MoveDashboard(int by)
    {
        var index = CurrentIndex;
        if (index >= 0)
        {
            _layout.MoveDashboard(_layout.Current.Id, index + by);
        }
    }

    private void ExportDashboard()
    {
        var dashboard = _layout.Current;
        var path = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(
            Title: "Export dashboard",
            Filter: DashboardFileFilter,
            FileName: SafeFileName(dashboard.Name) + DashboardFile.Extension,
            DefaultExtension: DashboardFile.Extension));
        if (path is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(path, DashboardFile.Write(dashboard));
            ShowToast($"Exported \"{dashboard.Name}\" to {Path.GetFileName(path)}.", null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _windows.ShowError("Export failed", ex.Message);
        }
    }

    private void ImportDashboard()
    {
        var path = UiPlatform.FileDialogs.PickFileToOpen(new FileDialogOptions(Title: "Import dashboard", Filter: DashboardFileFilter));
        if (path is null)
        {
            return;
        }

        try
        {
            var imported = _layout.ImportDashboard(DashboardFile.Read(File.ReadAllText(path)));
            ShowDashboard(imported.Id);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            _windows.ShowError("Import failed", ex.Message);
        }
    }

    private void DeleteDashboard()
    {
        var dashboard = _layout.Current;
        var count = dashboard.Widgets.Count;
        var widgets = dashboard.IsCustomMap ? " (the map itself stays in Custom maps)"
            : count == 0 ? string.Empty : $" and its {count} {(count == 1 ? "widget" : "widgets")}";

        // Deleting the one that opens at start moves that to the first left - say which, rather than surprise them next launch.
        var nextDefault = IsDefaultDashboard ? _layout.Dashboards.FirstOrDefault(d => d.Id != dashboard.Id) : null;
        var opensInstead = nextDefault is null ? string.Empty : $" \"{nextDefault.Name}\" will open at start instead.";
        if (!_windows.Confirm(
                "Delete dashboard",
                $"Delete \"{dashboard.Name}\"{widgets}? {Confirmations.CannotBeUndone}{opensInstead} Export it first if you might want it back.",
                "Delete dashboard",
                destructive: true))
        {
            return;
        }

        _layout.DeleteDashboard(dashboard.Id);
    }

    /// <summary>
    /// Makes, keeps or drops the live map for the shown dashboard (#788):
    /// one viewer while a map dashboard is shown, following its map if it's
    /// pointed at another, and none for a grid dashboard.
    /// </summary>
    private void UpdateMapDashboard()
    {
        var mapId = _customMaps is not null && _layout.Current.IsCustomMap ? _layout.Current.CustomMapId : null;
        if (mapId is null)
        {
            if (MapDashboard is { } old)
            {
                MapDashboard = null;
                old.Dispose();
            }
        }
        else if (MapDashboard is { } viewer)
        {
            viewer.ShowMap(mapId);
        }
        else
        {
            MapDashboard = _customMaps!.Create(mapId);
            MapDashboard.IsActive = _mapsActive;
        }

        OnPropertyChanged(nameof(IsMapDashboard));
        OnPropertyChanged(nameof(ShowWelcome));
        EditCommand.RaiseCanExecuteChanged();
    }

    private void OnCustomMapsChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        OnPropertyChanged(nameof(MapChoices));
        OnPropertyChanged(nameof(HasMapChoices));
        OnPropertyChanged(nameof(ReplacementMaps));
    });

    private void OnDashboardsChanged(object? sender, EventArgs e)
    {
        RebuildDashboardChoices();
        OnPropertyChanged(nameof(DashboardName));
        OnPropertyChanged(nameof(IsDefaultDashboard));
        OnPropertyChanged(nameof(HasSeveralDashboards));
        OnPropertyChanged(nameof(ShowWelcome));
        MoveDashboardUpCommand.RaiseCanExecuteChanged();
        MoveDashboardDownCommand.RaiseCanExecuteChanged();
        DeleteDashboardCommand.RaiseCanExecuteChanged();
    }

    private void RebuildDashboardChoices()
    {
        var currentId = _layout.Current.Id;
        var defaultId = _layout.Default.Id;
        DashboardChoices.Clear();
        foreach (var dashboard in _layout.Dashboards)
        {
            DashboardChoices.Add(new DashboardChoiceViewModel(dashboard.Id, dashboard.Name, dashboard.Id == currentId, dashboard.Id == defaultId, ShowDashboard, dashboard.IsCustomMap));
        }
    }

    /// <summary>
    /// Another dashboard is shown: its widgets replace these, and Undo starts
    /// again rather than offering steps from the one left behind. Nothing
    /// flashes - every widget is new, so none of them stands out.
    /// </summary>
    private void ShowedAnotherDashboard()
    {
        _shownDashboardId = _layout.Current.Id;
        UpdateMapDashboard();
        // A builder belongs to the dashboard it was opened on: switching stops its request and drops its preview (#771).
        CloseBuilder();
        SetUpWidget = null;
        CloseWidgetPicker();
        DismissToast();
        SelectedWidget = null;

        SyncWidgets();
        _undo.Clear();
        _current = _layout.Snapshot();
        RaiseUndoChanged();

        OnPropertyChanged(nameof(ShowAddSpace));
        OnPropertyChanged(nameof(AddSpaceColumn));
        OnPropertyChanged(nameof(AddSpaceLeft));
        OnPropertyChanged(nameof(AddSpaceTop));
        OnPropertyChanged(nameof(ShowWelcome));
        TidyUpCommand.RaiseCanExecuteChanged();
        FitToCanvasCommand.RaiseCanExecuteChanged();
        LayoutUpdated?.Invoke(this, EventArgs.Empty);

        foreach (var widget in Widgets.OfType<SensorWidgetViewModel>())
        {
            widget.ApplyFleet(_lastFleet, _lastDeviceNameFor, _session.Connection, _settings.Current);
        }

        if (_hasLoadedOnce && !HasError)
        {
            DescribeWidgets();
        }

        ReloadGraphWidgets();
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(safe) ? "dashboard" : safe;
    }
}

/// <summary>A saved map in the switcher's "From custom map…" list, carrying the command that makes its dashboard.</summary>
public sealed record DashboardMapChoice(CustomMapSummary Map, RelayCommand Command)
{
    public string Name => Map.Name;

    /// <summary>"12 nodes" - enough to tell two similarly named maps apart.</summary>
    public string Detail => Map.NodeCount == 1 ? "1 node" : $"{Map.NodeCount} nodes";
}
