using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>One device on the Dependencies map, where the layout put it.</summary>
public sealed class DependencyMapNode(DependencyItemViewModel item)
{
    public DependencyItemViewModel Item { get; } = item;

    public int DeviceId => Item.DeviceId;

    /// <summary>The middle of its dot or card, in map units.</summary>
    public double X { get; init; }

    public double Y { get; init; }

    public int Level { get; init; }

    /// <summary>In a block of several rows, so its line runs down the gap to its left.</summary>
    public bool InBlock { get; init; }

    /// <summary>Outside the chosen group or location, and only here because something inside depends on it.</summary>
    public bool IsContext { get; init; }

    /// <summary>Something here depends on it, so it can be folded away.</summary>
    public bool HasChildren { get; init; }

    public bool IsCollapsed { get; init; }

    /// <summary>How many devices folding it hides.</summary>
    public int HiddenCount { get; init; }

    public string CardText => Item.CardText;
}

/// <summary>A line from a device to one that depends on it.</summary>
/// <param name="IsLoop">It leads back up to something the parent itself depends on.</param>
public sealed record DependencyMapEdge(DependencyMapNode Parent, DependencyMapNode Child, bool IsLoop);

/// <summary>
/// Maps → Dependencies (#308): what each device depends on, drawn from the
/// top down and laid out by itself. A device behind one that's down is shown
/// as unreachable rather than as another fault, and picking a device shows
/// everything it would take with it.
/// </summary>
public sealed class DependencyMapViewModel : ObservableObject, IDisposable
{
    private readonly IDependencies _dependencies;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly Dictionary<int, DependencyItemViewModel> _items = new();
    private readonly HashSet<int> _collapsed = new();

    /// <summary>What the drawing was last laid out from, so a refresh that changes only states doesn't lay it out again.</summary>
    private string _layoutKey = string.Empty;
    private IReadOnlyList<DependencyMapNode> _nodes = [];
    private IReadOnlyList<DependencyMapEdge> _edges = [];
    private IReadOnlyList<DependencyItemViewModel> _noParent = [];
    private IReadOnlySet<int> _dependents = new HashSet<int>();
    private IReadOnlySet<int> _dependsOn = new HashSet<int>();
    private DependencyItemViewModel? _selected;
    private string _searchText = string.Empty;
    private bool _showNoParent = true;
    private bool _isListView;
    private bool _isRefreshingList;
    private int _zoomPercent = 100;
    private int _hiddenLabels;
    private int _renderVersion;

    public DependencyMapViewModel(IDependencies dependencies, IDeviceGroupMembershipService membership, ISettingsStore settings, IWindowService windows)
    {
        _dependencies = dependencies;
        _membership = membership;
        _settings = settings;
        _windows = windows;
        Scope = new DeviceScope(membership, () => Rebuild(fit: true));
        ListView = new FilteredView(Listed)
        {
            Filter = item => item is DependencyItemViewModel device && (string.IsNullOrWhiteSpace(_searchText) || device.Matches(_searchText.Trim())),
            Sort = FilteredView.ThenBy(
                FilteredView.By<DependencyItemViewModel, int>(d => d.StateOrder),
                FilteredView.By<DependencyItemViewModel, string>(d => d.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };

        RefreshCommand = new RelayCommand(_dependencies.Refresh);
        ZoomInCommand = new RelayCommand(() => ZoomInRequested?.Invoke(this, EventArgs.Empty));
        ZoomOutCommand = new RelayCommand(() => ZoomOutRequested?.Invoke(this, EventArgs.Empty));
        FitToViewCommand = new RelayCommand(() => FitToViewRequested?.Invoke(this, true));
        ExpandAllCommand = new RelayCommand(ExpandAll, () => _collapsed.Count > 0);
        CollapseAllCommand = new RelayCommand(CollapseAll, () => _nodes.Any(n => n is { HasChildren: true, IsCollapsed: false, Level: > 0 }));
        ToggleSelectedCommand = new RelayCommand(() => ToggleCollapsed(_selected!.DeviceId), () => SelectedNode?.HasChildren == true);
        ClearSelectionCommand = new RelayCommand(() => Selected = null);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        SuggestParentsCommand = new RelayCommand(() => _windows.ShowSuggestParentsDialog(), () => _dependencies.HasLoaded && _dependencies.IsReported);
        ManageCommand = new RelayCommand(() => ManageRequested?.Invoke(this, _selected?.DeviceId));
        OpenSelectedCommand = new RelayCommand(() => _windows.ShowDeviceDetail(_selected!.DeviceId), () => _selected is not null);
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

        _dependencies.Changed += OnDependenciesChanged;
        _membership.Changed += OnMembershipChanged;
        Sync();
    }

    /// <summary>Fit the map: true for all of it whatever the zoom, false to stop where cards can still be read.</summary>
    public event EventHandler<bool>? FitToViewRequested;

    /// <summary>Asks for the Dependencies page, where parents are changed, on the chosen device if there is one.</summary>
    public event EventHandler<int?>? ManageRequested;

    public event EventHandler? ZoomInRequested;

    public event EventHandler? ZoomOutRequested;

    public event EventHandler<DependencyMapNode>? CenterOnRequested;

    public DeviceScope Scope { get; }

    public RelayCommand RefreshCommand { get; }

    public RelayCommand ManageCommand { get; }

    public RelayCommand ZoomInCommand { get; }

    public RelayCommand ZoomOutCommand { get; }

    public RelayCommand FitToViewCommand { get; }

    public RelayCommand ExpandAllCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    public RelayCommand ToggleSelectedCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand SuggestParentsCommand { get; }

    public RelayCommand OpenSelectedCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand ShowDeviceCommand { get; }

    public IReadOnlyList<DependencyMapNode> Nodes => _nodes;

    public IReadOnlyList<DependencyMapEdge> Edges => _edges;

    /// <summary>Goes up when names or states changed without the drawing being laid out again.</summary>
    public int RenderVersion
    {
        get => _renderVersion;
        private set => SetProperty(ref _renderVersion, value);
    }

    /// <summary>Devices nothing is set up for, kept to one side rather than scattered across the map.</summary>
    public IReadOnlyList<DependencyItemViewModel> NoParentDevices => _noParent;

    public int NoParentCount => _noParent.Count;

    public bool ShowNoParent
    {
        get => _showNoParent;
        set
        {
            if (SetProperty(ref _showNoParent, value))
            {
                OnPropertyChanged(nameof(ShowNoParentPane));
            }
        }
    }

    public bool ShowNoParentPane => _showNoParent && IsMapView && _noParent.Count > 0;

    /// <summary>Everything in the chosen group and location, for the List view.</summary>
    private BatchObservableCollection<DependencyItemViewModel> Listed { get; } = new();

    public FilteredView ListView { get; }

    public bool IsListView
    {
        get => _isListView;
        set
        {
            if (SetProperty(ref _isListView, value))
            {
                OnPropertyChanged(nameof(IsMapView));
                OnPropertyChanged(nameof(ShowNoParentPane));
                OnPropertyChanged(nameof(ShowSelectionCard));
                RaiseStates();
            }
        }
    }

    public bool IsMapView
    {
        get => !_isListView;
        set => IsListView = !value;
    }

    /// <summary>Cards rather than dots. The last one picked is what the map opens with, on every connection.</summary>
    public bool ShowsCards
    {
        get => _settings.Current.DependencyMapCards;
        set
        {
            if (value == ShowsCards)
            {
                return;
            }

            _settings.Current.DependencyMapCards = value;
            _settings.SaveQuietly();
            OnPropertyChanged(nameof(ShowsCards));
            OnPropertyChanged(nameof(ShowsDots));
            Rebuild(fit: true);
        }
    }

    public bool ShowsDots
    {
        get => !ShowsCards;
        set => ShowsCards = !value;
    }

    public DependencyItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if ((_isRefreshingList && value is null) || !SetProperty(ref _selected, value))
            {
                return;
            }

            RaiseSelected();
        }
    }

    public DependencyMapNode? SelectedNode
    {
        get => _selected is null ? null : _nodes.FirstOrDefault(n => n.DeviceId == _selected.DeviceId);
        set => Selected = value?.Item;
    }

    public bool ShowSelectionCard => _selected is not null && IsMapView;

    /// <summary>What depends on the picked device, directly or not.</summary>
    public IReadOnlySet<int> SelectedDependents => _dependents;

    /// <summary>What it depends on, directly or not.</summary>
    public IReadOnlySet<int> SelectedDependsOn => _dependsOn;

    /// <summary>"4 devices behind dist-sw-01".</summary>
    public string SelectedBehindText => _selected is null ? string.Empty : DependencyText.Behind(_selected.BehindCount, _selected.Name);

    public string CollapseText => SelectedNode is { IsCollapsed: true } ? "Show what's behind it" : "Hide what's behind it";

    public bool CanCollapseSelected => SelectedNode?.HasChildren == true;

    /// <summary>Picks out the first device with this in its name, or narrows the list.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? string.Empty))
            {
                return;
            }

            RefreshList();
            RaiseStates();
            if (IsMapView && !string.IsNullOrWhiteSpace(_searchText)
                && ListView.OfItems<DependencyItemViewModel>().OrderByDescending(d => d.Name.Contains(_searchText.Trim(), StringComparison.OrdinalIgnoreCase)).FirstOrDefault() is { } match)
            {
                Show(match.DeviceId);
            }
        }
    }

    /// <summary>"24 devices · 1 down · 1 unreachable · 7 with no parent", of the devices in the chosen group and location.</summary>
    public string SummaryText
    {
        get
        {
            if (Listed.Count == 0)
            {
                return "What each device depends on, from the top down";
            }

            var parts = new List<string> { DependencyText.Devices(Listed.Count) };
            var down = Listed.Count(d => d.IsDown);
            var unreachable = Listed.Count(d => d.IsUnreachable);
            if (down > 0)
            {
                parts.Add($"{down:N0} down");
            }

            if (unreachable > 0)
            {
                parts.Add($"{unreachable:N0} unreachable");
            }

            if (_noParent.Count > 0)
            {
                parts.Add($"{_noParent.Count:N0} with no parent");
            }

            return string.Join(" · ", parts);
        }
    }

    public string? LoadingText =>
        !_dependencies.HasLoaded ? (_dependencies.ErrorMessage is null ? "Loading devices…" : null)
        : Scope.IsWaitingForGroups ? "Loading device groups…"
        : null;

    public bool ShowLoading => LoadingText is not null;

    public string? ErrorMessage => _dependencies.HasLoaded && _dependencies.ErrorMessage is { } stale ? $"Not refreshed: this is what DashyNMS last read. {stale}" : null;

    public bool HasError => ErrorMessage is not null;

    public bool ShowFailed => !_dependencies.HasLoaded && _dependencies.ErrorMessage is not null;

    public string? LoadError => _dependencies.ErrorMessage;

    public bool ShowNotReported => _dependencies.HasLoaded && !_dependencies.IsReported;

    private bool IsReady => _dependencies.HasLoaded && _dependencies.IsReported && !ShowLoading;

    /// <summary>Nothing here depends on anything, so there's nothing to draw yet.</summary>
    public bool ShowNothingSet => IsReady && IsMapView && _nodes.Count == 0 && Listed.Count > 0;

    public bool ShowNoDevices => IsReady && Listed.Count == 0;

    public string NoDevicesHint => Scope.ActiveCount switch
    {
        0 => "LibreNMS has no devices, or this account can't see any.",
        1 => Scope.SelectedGroup.GroupName is null ? "No device is in this location." : "No device is in this group.",
        _ => "No device is in both this group and this location.",
    };

    public string? NoDevicesAction => Scope.IsActive ? "Clear filters" : null;

    public bool ShowNoMatches => IsReady && IsListView && Listed.Count > 0 && ListView.Count == 0;

    public bool ShowNotFound => IsReady && IsMapView && _nodes.Count > 0 && !string.IsNullOrWhiteSpace(_searchText) && ListView.Count == 0;

    public string ZoomText => $"{_zoomPercent}%";

    public string LastUpdatedText => _dependencies.LastUpdated is { } at ? at.LocalDateTime.ToString("HH:mm:ss") : "never";

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => IsListView
        ? $"{ListView.Count:N0} of {Listed.Count:N0} shown · Enter or double-click to open"
        : $"Zoom {ZoomText}{(_hiddenLabels > 0 ? $" · {_hiddenLabels:N0} {(_hiddenLabels == 1 ? "name" : "names")} hidden" : string.Empty)} · Scroll to zoom · drag to pan · arrows to select · Space to fold";

    public void OnShown()
    {
        _dependencies.EnsureStarted();
        _membership.EnsureStarted();
    }

    /// <summary>The canvas zoomed, or hid names that would overlap.</summary>
    public void UpdateZoomState(double scale, int hiddenLabels)
    {
        var percent = Math.Max(1, (int)Math.Round(scale * 100));
        if (percent == _zoomPercent && hiddenLabels == _hiddenLabels)
        {
            return;
        }

        _zoomPercent = percent;
        _hiddenLabels = hiddenLabels;
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(StatusBarText));
    }

    public void OpenDevice(DependencyItemViewModel item) => _windows.ShowDeviceDetail(item.DeviceId);

    /// <summary>Folds away what's behind a device, or brings it back.</summary>
    public void ToggleCollapsed(int deviceId)
    {
        if (!_collapsed.Remove(deviceId))
        {
            _collapsed.Add(deviceId);
        }

        Rebuild(fit: false);
    }

    /// <summary>Picks a device out and brings it into view, unfolding whatever hides it.</summary>
    public void Show(int deviceId)
    {
        if (!_items.TryGetValue(deviceId, out var item))
        {
            return;
        }

        var above = _dependencies.Tree.DependsOn(deviceId);
        var unfolded = _collapsed.RemoveWhere(id => id != deviceId && above.Contains(id)) > 0;
        if (!Scope.Includes(item) && _nodes.All(n => n.DeviceId != deviceId))
        {
            Scope.Reset();
        }
        else if (unfolded)
        {
            Rebuild(fit: false);
        }

        IsListView = false;
        if (!string.IsNullOrWhiteSpace(_searchText) && !item.Matches(_searchText.Trim()))
        {
            SearchText = string.Empty;
        }

        Selected = item;
        if (SelectedNode is { } node)
        {
            CenterOnRequested?.Invoke(this, node);
        }
        else if (item.HasNoParent)
        {
            ShowNoParent = true;
        }
    }

    public void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
    }

    public void Dispose()
    {
        _dependencies.Changed -= OnDependenciesChanged;
        _membership.Changed -= OnMembershipChanged;
    }

    private void OnMembershipChanged(object? sender, EventArgs e) => Sync();

    private void OnDependenciesChanged(object? sender, EventArgs e) => Sync();

    private void Sync()
    {
        var changed = DependencyItemViewModel.Sync(_items, _dependencies);
        Scope.Sync(_dependencies.Devices);
        _collapsed.RemoveWhere(id => !_items.ContainsKey(id));
        if (_selected is not null && !_items.ContainsKey(_selected.DeviceId))
        {
            _selected = null;
            OnPropertyChanged(nameof(Selected));
        }

        Rebuild(fit: _nodes.Count == 0, listChanged: changed);
    }

    private void ExpandAll()
    {
        _collapsed.Clear();
        Rebuild(fit: true);
    }

    /// <summary>Leaves the first two rows: what the network starts from, and what's directly behind it.</summary>
    private void CollapseAll()
    {
        _collapsed.UnionWith(_nodes.Where(n => n is { HasChildren: true, Level: > 0 }).Select(n => n.DeviceId));
        Rebuild(fit: true);
    }

    private void Rebuild(bool fit, bool listChanged = false)
    {
        var tree = _dependencies.Tree;
        var inScope = _items.Values.Where(Scope.Includes).ToList();
        if (listChanged || !Listed.SequenceEqual(inScope))
        {
            _isRefreshingList = true;
            Listed.ReplaceAll(inScope);
            _isRefreshingList = false;
        }

        var noParent = inScope.Where(d => d.HasNoParent).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        // Only when they differ, so a refresh doesn't take the keyboard's place away.
        if (!_noParent.SequenceEqual(noParent))
        {
            _noParent = noParent;
            OnPropertyChanged(nameof(NoParentDevices));
        }

        // Whatever the devices in scope depend on is drawn too, faded, or a
        // branch office would have nothing to hang from.
        var members = inScope.Where(d => !d.HasNoParent).Select(d => d.DeviceId).ToHashSet();
        var drawn = Scope.IsActive
            ? members.Concat(members.SelectMany(tree.DependsOn)).Where(_items.ContainsKey).ToHashSet()
            : members;
        var visible = Unfolded(drawn);

        int HiddenBehind(int id) => _collapsed.Contains(id) ? tree.DependentsOf(id).Count(d => drawn.Contains(d) && !visible.Contains(d)) : 0;
        var cards = ShowsCards;
        var key = string.Join(';', visible.Order().Select(id => $"{id}:{_items[id].Name}:{string.Join(',', tree.ParentsOf(id))}:{members.Contains(id)}:{_collapsed.Contains(id)}:{HiddenBehind(id)}:{tree.ChildrenOf(id).Count(drawn.Contains)}"));
        key = $"{cards}|{drawn.Count}|{key}";
        if (key != _layoutKey)
        {
            _layoutKey = key;
            var byName = Comparer<int>.Create((a, b) =>
            {
                var names = StringComparer.CurrentCultureIgnoreCase.Compare(_items[a].Name, _items[b].Name);
                return names != 0 ? names : a.CompareTo(b);
            });
            var spots = DependencyMapLayout.Place(visible, tree.ParentsOf, byName, cards ? DependencyMapSizes.Cards : DependencyMapSizes.Dots, out var loops);
            var nodes = spots.ToDictionary(s => s.Key, s => new DependencyMapNode(_items[s.Key])
            {
                X = s.Value.X,
                Y = s.Value.Y,
                Level = s.Value.Level,
                InBlock = s.Value.InBlock,
                IsContext = !members.Contains(s.Key),
                HasChildren = tree.ChildrenOf(s.Key).Any(c => c != s.Key && drawn.Contains(c)),
                IsCollapsed = _collapsed.Contains(s.Key),
                HiddenCount = HiddenBehind(s.Key),
            });
            _nodes = nodes.Values.ToList();
            _edges = _nodes.SelectMany(child => tree.ParentsOf(child.DeviceId).Distinct().Where(nodes.ContainsKey)
                .Select(parent => new DependencyMapEdge(nodes[parent], child, loops.Contains((parent, child.DeviceId)) || parent == child.DeviceId))).ToList();
            OnPropertyChanged(nameof(Edges));
            OnPropertyChanged(nameof(Nodes));
        }

        RaiseSelected();
        RenderVersion++;
        OnPropertyChanged(nameof(NoParentCount));
        OnPropertyChanged(nameof(ShowNoParentPane));
        ExpandAllCommand.RaiseCanExecuteChanged();
        CollapseAllCommand.RaiseCanExecuteChanged();
        SuggestParentsCommand.RaiseCanExecuteChanged();
        RaiseStates();
        if (fit)
        {
            FitToViewRequested?.Invoke(this, false);
        }
    }

    /// <summary>Everything that can be reached from the top without passing through a folded device.</summary>
    private HashSet<int> Unfolded(HashSet<int> drawn)
    {
        if (_collapsed.Count == 0)
        {
            return drawn;
        }

        var tree = _dependencies.Tree;
        var seen = new HashSet<int>();
        void Walk(int from)
        {
            var queue = new Queue<int>();
            if (seen.Add(from))
            {
                queue.Enqueue(from);
            }

            while (queue.TryDequeue(out var id))
            {
                foreach (var child in _collapsed.Contains(id) ? [] : tree.ChildrenOf(id))
                {
                    if (drawn.Contains(child) && seen.Add(child))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        foreach (var top in drawn.Where(id => !tree.ParentsOf(id).Any(p => p != id && drawn.Contains(p))).Order())
        {
            Walk(top);
        }

        // A loop has no top, so it's entered at its first device - unless a folded one above hides it.
        foreach (var loop in tree.Loops)
        {
            var above = loop.SelectMany(tree.DependsOn).ToHashSet();
            if (loop.Any(drawn.Contains) && !loop.Any(seen.Contains) && above.All(id => loop.Contains(id) || !drawn.Contains(id)))
            {
                Walk(loop.FirstOrDefault(id => drawn.Contains(id) && _collapsed.Contains(id), loop.First(drawn.Contains)));
            }
        }

        return seen;
    }

    private void RefreshList()
    {
        _isRefreshingList = true;
        ListView.Refresh();
        _isRefreshingList = false;
        OnPropertyChanged(nameof(Selected));
    }

    private void RaiseSelected()
    {
        _dependents = _selected is null ? new HashSet<int>() : _dependencies.Tree.DependentsOf(_selected.DeviceId);
        _dependsOn = _selected is null ? new HashSet<int>() : _dependencies.Tree.DependsOn(_selected.DeviceId);
        OnPropertyChanged(nameof(SelectedDependents));
        OnPropertyChanged(nameof(SelectedDependsOn));
        OnPropertyChanged(nameof(SelectedNode));
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(ShowSelectionCard));
        OnPropertyChanged(nameof(SelectedBehindText));
        OnPropertyChanged(nameof(CollapseText));
        OnPropertyChanged(nameof(CanCollapseSelected));
        OpenSelectedCommand.RaiseCanExecuteChanged();
        ToggleSelectedCommand.RaiseCanExecuteChanged();
    }

    private void RaiseStates()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(LoadingText));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(LoadError));
        OnPropertyChanged(nameof(ShowNotReported));
        OnPropertyChanged(nameof(ShowNothingSet));
        OnPropertyChanged(nameof(ShowNoDevices));
        OnPropertyChanged(nameof(NoDevicesHint));
        OnPropertyChanged(nameof(NoDevicesAction));
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(ShowNotFound));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(StatusBarText));
    }
}
