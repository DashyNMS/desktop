using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>Which devices the Dependencies page lists.</summary>
public enum DependencyFilter
{
    All,
    NoParent,
    InLoop,

    /// <summary>A parent is disabled, deleted or hidden from this account.</summary>
    BrokenParent,
}

/// <summary>
/// Devices → Dependencies (#306): what each device depends on in LibreNMS and
/// how many depend on it, with the gaps findable and the parents editable for
/// one device or many. LibreNMS holds back a device's alerts while everything
/// it depends on is down, so what's set up here decides which alerts are sent.
/// </summary>
public sealed class DependenciesViewModel : ObservableObject, IDisposable
{
    /// <summary>The side pane lists this many of the devices behind one; a core switch can have thousands.</summary>
    private const int MaxBehindListed = 100;

    private readonly IDependencies _dependencies;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly IWindowService _windows;
    private readonly Dictionary<int, DependencyItemViewModel> _items = new();

    private DependencyFilter _filter;
    private string _searchText = string.Empty;
    private DependencyItemViewModel? _selected;
    private IReadOnlyList<DependencyLink> _behind = [];
    private string? _saveError;
    private bool _isSaving;
    private bool _isRefreshingView;

    public DependenciesViewModel(IDependencies dependencies, IDeviceGroupMembershipService membership, IWindowService windows)
    {
        _dependencies = dependencies;
        _membership = membership;
        _windows = windows;
        Scope = new DependencyScope(membership, ApplyFilter);

        DevicesView = new FilteredView(Devices)
        {
            Filter = item => item is DependencyItemViewModel device && Matches(device),
            Sort = FilteredView.By<DependencyItemViewModel, string>(d => d.Name, comparer: StringComparer.CurrentCultureIgnoreCase),
        };

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        RefreshCommand = new RelayCommand(_dependencies.Refresh);
        ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll);
        ClearSelectionCommand = new RelayCommand(() => SelectOnly([]));
        SetParentsCommand = new RelayCommand(() => Edit(SelectedIds, ParentChangeKind.Set), () => SelectedCount > 0 && !IsSaving);
        AddParentCommand = new RelayCommand(() => Edit(SelectedIds, ParentChangeKind.Add), () => SelectedCount > 0 && !IsSaving);
        ClearParentsCommand = new AsyncRelayCommand(ClearParentsAsync, () => Devices.Any(d => d.IsSelected && d.HasParents) && !IsSaving);
        EditSelectedCommand = new RelayCommand(() => Edit([_selected!.DeviceId], ParentChangeKind.Set), () => _selected is not null);
        ShowOnMapCommand = new RelayCommand(() => ShowOnMapRequested?.Invoke(this, _selected!.DeviceId), () => _selected is not null);
        SuggestParentsCommand = new RelayCommand(() => _windows.ShowSuggestParentsDialog(), () => _dependencies.HasLoaded && _dependencies.IsReported);
        OpenDeviceCommand = new RelayCommand(p =>
        {
            if (p is DependencyItemViewModel item)
            {
                _windows.ShowDeviceDetail(item.DeviceId);
            }
        });
        ShowDeviceCommand = new RelayCommand(p =>
        {
            if (p is DependencyLink { IsMissing: false } link)
            {
                Show(link.DeviceId);
            }
        });

        Csv = new CsvExport("dependencies", ["State", "Device", "IP address", "Parents", "Devices behind it", "Problem", "Location"],
            () => DevicesView.OfItems<DependencyItemViewModel>().Select(d => CsvExport.Row(d.StateText, d.Name, d.Ip, d.ParentsText, d.BehindCount, d.ProblemText, d.Location)));

        _dependencies.Changed += OnDependenciesChanged;
        _membership.Changed += OnMembershipChanged;
        Sync();
    }

    /// <summary>Asks for the Dependencies map with a device picked out.</summary>
    public event EventHandler<int>? ShowOnMapRequested;

    /// <summary>Asks the view to bring a row into sight, after a parent's link was followed.</summary>
    public event EventHandler<DependencyItemViewModel>? ScrollRequested;

    public BatchObservableCollection<DependencyItemViewModel> Devices { get; } = new();

    public FilteredView DevicesView { get; }

    public DependencyScope Scope { get; }

    public ListLoadState LoadState { get; } = new();

    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand RefreshCommand { get; }

    public RelayCommand ToggleSelectAllCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand SetParentsCommand { get; }

    public RelayCommand AddParentCommand { get; }

    public AsyncRelayCommand ClearParentsCommand { get; }

    public RelayCommand EditSelectedCommand { get; }

    public RelayCommand ShowOnMapCommand { get; }

    public RelayCommand SuggestParentsCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand ShowDeviceCommand { get; }

    public DependencyFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                OnPropertyChanged(nameof(ShowsAll));
                OnPropertyChanged(nameof(ShowsNoParent));
                OnPropertyChanged(nameof(ShowsLoops));
                OnPropertyChanged(nameof(ShowsBroken));
                ApplyFilter();
            }
        }
    }

    public bool ShowsAll => _filter == DependencyFilter.All;

    public bool ShowsNoParent => _filter == DependencyFilter.NoParent;

    public bool ShowsLoops => _filter == DependencyFilter.InLoop;

    public bool ShowsBroken => _filter == DependencyFilter.BrokenParent;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public bool HasAnyFilterApplied => _filter != DependencyFilter.All || Scope.IsActive || !string.IsNullOrWhiteSpace(_searchText);

    // Counted within the group and location, so each chip says how many rows it would show.
    public int AllCount => InScope.Count();

    public int NoParentCount => InScope.Count(d => d.HasNoParent);

    public int LoopCount => InScope.Count(d => d.IsInLoop);

    public int BrokenCount => InScope.Count(d => d.HasBrokenParent);

    /// <summary>"24 devices · 1 root · 7 with no parent · 0 loops": the whole network, whatever the filters.</summary>
    public string SummaryText
    {
        get
        {
            if (Devices.Count == 0 || !_dependencies.IsReported)
            {
                return "Which devices depend on which, so one fault doesn't raise an alert for everything behind it";
            }

            var roots = _dependencies.Tree.Roots.Count;
            var loops = _dependencies.Tree.Loops.Count;
            return $"{DependencyText.Devices(Devices.Count)} · {roots:N0} {(roots == 1 ? "root" : "roots")} · {Devices.Count(d => d.HasNoParent):N0} with no parent · {loops:N0} {(loops == 1 ? "loop" : "loops")}";
        }
    }

    public string LastUpdatedText => _dependencies.LastUpdated is { } at ? at.LocalDateTime.ToString("HH:mm:ss") : "never";

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => LoadState.IsLoading ? string.Empty
        : DevicesView.Count == Devices.Count ? $"{Devices.Count:N0} shown"
        : $"{DevicesView.Count:N0} of {Devices.Count:N0} shown";

    /// <summary>What went wrong with the last save, or with the last refresh.</summary>
    public string? ErrorMessage => _saveError ?? (_dependencies.HasLoaded && _dependencies.ErrorMessage is { } stale
        ? $"Not refreshed: this is what DashyNMS last read. {stale}"
        : null);

    public bool HasError => ErrorMessage is not null;

    public bool ShowFailed => !_dependencies.HasLoaded && _dependencies.ErrorMessage is not null;

    public string? LoadError => _dependencies.ErrorMessage;

    /// <summary>LibreNMS sent devices without saying what any depends on: not the same as none having a parent.</summary>
    public bool ShowNotReported => _dependencies.HasLoaded && !_dependencies.IsReported;

    public bool ShowTable => LoadState.HasVisibleItems && !ShowNotReported;

    public bool ShowNoMatches => LoadState.IsNoMatches && !ShowNotReported;

    /// <summary>The row whose details the side pane shows.</summary>
    public DependencyItemViewModel? Selected
    {
        get => _selected;
        set
        {
            // The grid drops its selection when its rows are read again; that isn't the user's doing.
            if ((_isRefreshingView && value is null) || !SetProperty(ref _selected, value))
            {
                return;
            }

            RaiseSelected();
        }
    }

    public bool HasSelection => _selected is not null;

    public IReadOnlyList<DependencyLink> Behind => _behind;

    public string BehindText => _selected is null ? string.Empty : DependencyText.Behind(_selected.BehindCount);

    /// <summary>"and 1,204 more", when there are too many to list.</summary>
    public string? MoreBehindText => _selected is { } s && s.BehindCount > _behind.Count ? $"and {s.BehindCount - _behind.Count:N0} more" : null;

    public int SelectedCount => Devices.Count(d => d.IsSelected);

    public string SelectedCountText => $"{SelectedCount:N0} selected";

    public bool ShowBulkBar => SelectedCount > 0;

    /// <summary>The header's box: ticked, empty, or a dash for some of the rows showing.</summary>
    public bool? SelectAllState => SelectedCount == 0 ? false : SelectedCount == DevicesView.Count ? true : null;

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                RaiseSelection();
            }
        }
    }

    private IEnumerable<DependencyItemViewModel> InScope => Devices.Where(Scope.Includes);

    private IReadOnlyList<int> SelectedIds => Devices.Where(d => d.IsSelected).Select(d => d.DeviceId).ToList();

    public void OnShown()
    {
        _dependencies.EnsureStarted();
        _membership.EnsureStarted();
    }

    /// <summary>Ticks or unticks one row.</summary>
    public void ToggleSelection(DependencyItemViewModel item)
    {
        item.IsSelected = !item.IsSelected;
        RaiseSelection();
    }

    /// <summary>Picks a device out, clearing any filter that hides it.</summary>
    public void Show(int deviceId)
    {
        if (!_items.TryGetValue(deviceId, out var item))
        {
            return;
        }

        if (!Matches(item))
        {
            ClearFilters();
        }

        Selected = item;
        ScrollRequested?.Invoke(this, item);
    }

    public void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
        Filter = DependencyFilter.All;
    }

    public void Dispose()
    {
        _dependencies.Changed -= OnDependenciesChanged;
        _membership.Changed -= OnMembershipChanged;
    }

    private void Edit(IReadOnlyList<int> deviceIds, ParentChangeKind kind)
    {
        SetSaveError(null);
        if (_windows.ShowEditParentsDialog(deviceIds, kind) && deviceIds.Count > 1)
        {
            SelectOnly([]);
        }
    }

    private async Task ClearParentsAsync()
    {
        var devices = Devices.Where(d => d.IsSelected && d.HasParents).ToList();

        // As they are on screen now: one added since by someone else isn't among those being agreed to.
        var server = _dependencies.Server;
        var changes = devices.Select(d => new ParentChange(d.DeviceId, ParentChangeKind.Set, [], _dependencies.Find(d.DeviceId)?.ParentIds)).ToList();
        var what = devices.Count == 1 ? $"\"{devices[0].Name}\"" : DependencyText.Devices(devices.Count);
        if (!_windows.Confirm("Clear parents", $"Removes every parent of {what}. LibreNMS will then send {(devices.Count == 1 ? "its" : "their")} alerts whatever else is down. {Confirmations.CannotBeUndone}", "Clear parents", destructive: true))
        {
            return;
        }

        SetSaveError(null);
        IsSaving = true;
        try
        {
            var result = await _dependencies.ApplyAsync(changes, server).ConfigureAwait(true);
            SelectOnly(result.Failures.Select(f => f.DeviceId).ToHashSet());
            SetSaveError(result.Succeeded ? null : DependencyText.Failures(_dependencies, result));
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void OnMembershipChanged(object? sender, EventArgs e) => Sync();

    private void OnDependenciesChanged(object? sender, EventArgs e) => Sync();

    private void Sync()
    {
        var changed = DependencyItemViewModel.Sync(_items, _dependencies);
        var wasNarrowed = Scope.IsActive;
        Scope.Sync(_dependencies.Devices);
        if (_selected is not null && !_items.ContainsKey(_selected.DeviceId))
        {
            Selected = null;
        }

        if (Devices.Count != _items.Count || Devices.Any(d => !_items.ContainsKey(d.DeviceId)))
        {
            KeepingSelection(() => Devices.ReplaceAll(_items.Values));
        }
        else if (changed || (wasNarrowed && !DevicesView.OfItems<DependencyItemViewModel>().ToHashSet().SetEquals(Devices.Where(Matches))))
        {
            KeepingSelection(DevicesView.Refresh);
        }

        if (_dependencies.HasLoaded || _dependencies.ErrorMessage is not null)
        {
            LoadState.CompleteLoad(Devices.Count, DevicesView.Count);
        }
        else
        {
            LoadState.BeginLoad();
        }

        Untick();
        RaiseCounts();
        RaiseSelected();
        SuggestParentsCommand.RaiseCanExecuteChanged();
    }

    private void KeepingSelection(Action refresh)
    {
        var selected = _selected;
        _isRefreshingView = true;
        try
        {
            refresh();
        }
        finally
        {
            _isRefreshingView = false;
        }

        if (selected is not null && DevicesView.Contains(selected))
        {
            // Set again so the grid highlights the row it has just read afresh.
            _selected = selected;
            OnPropertyChanged(nameof(Selected));
        }
    }

    private void ApplyFilter()
    {
        KeepingSelection(DevicesView.Refresh);
        if (_dependencies.HasLoaded)
        {
            LoadState.UpdateVisibleCount(DevicesView.Count);
        }

        Untick();
        RaiseCounts();
    }

    /// <summary>A row the filters hide is unticked: a bulk change never reaches a device that isn't in sight.</summary>
    private void Untick()
    {
        foreach (var item in Devices.Where(d => d.IsSelected && !Matches(d)))
        {
            item.IsSelected = false;
        }

        RaiseSelection();
    }

    private void ToggleSelectAll()
    {
        var all = SelectAllState != true;
        foreach (var item in DevicesView.OfItems<DependencyItemViewModel>())
        {
            item.IsSelected = all;
        }

        RaiseSelection();
    }

    private void SelectOnly(IReadOnlySet<int> deviceIds)
    {
        foreach (var item in Devices)
        {
            item.IsSelected = deviceIds.Contains(item.DeviceId) && Matches(item);
        }

        RaiseSelection();
    }

    private void SelectOnly(int[] deviceIds) => SelectOnly(deviceIds.ToHashSet());

    private bool Matches(DependencyItemViewModel item) =>
        Scope.Includes(item)
        && _filter switch
        {
            DependencyFilter.NoParent => item.HasNoParent,
            DependencyFilter.InLoop => item.IsInLoop,
            DependencyFilter.BrokenParent => item.HasBrokenParent,
            _ => true,
        }
        && (string.IsNullOrWhiteSpace(_searchText) || item.Matches(_searchText.Trim()));

    private void SetSaveError(string? message)
    {
        _saveError = message;
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
    }

    private void RaiseSelected()
    {
        IReadOnlyList<DependencyLink> behind = _selected is { } selected
            ? DependencyItemViewModel.Links(_dependencies, _dependencies.Tree.DependentsOf(selected.DeviceId)).Take(MaxBehindListed).ToList()
            : [];

        // Only when they differ, so a refresh doesn't take the keyboard's place away.
        if (!_behind.SequenceEqual(behind))
        {
            _behind = behind;
            OnPropertyChanged(nameof(Behind));
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(BehindText));
        OnPropertyChanged(nameof(MoreBehindText));
        EditSelectedCommand.RaiseCanExecuteChanged();
        ShowOnMapCommand.RaiseCanExecuteChanged();
    }

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(ShowBulkBar));
        OnPropertyChanged(nameof(SelectAllState));
        SetParentsCommand.RaiseCanExecuteChanged();
        AddParentCommand.RaiseCanExecuteChanged();
        ClearParentsCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(HasAnyFilterApplied));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(NoParentCount));
        OnPropertyChanged(nameof(LoopCount));
        OnPropertyChanged(nameof(BrokenCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(LoadError));
        OnPropertyChanged(nameof(ShowNotReported));
        OnPropertyChanged(nameof(ShowTable));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
