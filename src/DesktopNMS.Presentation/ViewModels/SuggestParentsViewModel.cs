using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A device to call a root: where the network starts.</summary>
public sealed class RootOptionViewModel(int deviceId, string name, int linkCount, bool isChecked, Action changed) : ObservableObject
{
    private bool _isChecked = isChecked;

    public int DeviceId { get; } = deviceId;

    public string Name { get; } = name;

    public int LinkCount { get; } = linkCount;

    public string LinksText => LinkCount == 1 ? "1 link" : $"{LinkCount:N0} links";

    public string AccessibleName => $"{Name}, {LinksText}";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                changed();
            }
        }
    }
}

/// <summary>A device to pick as the parent instead.</summary>
/// <param name="ForDeviceId">
/// Whose parent it would be. A table row reused for another device writes the
/// last one's choice to it on the way, and this is how that's told from the user's.
/// </param>
public sealed record ParentChoice(int ForDeviceId, int DeviceId, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One suggested parent, to accept, change or skip.</summary>
public sealed class ParentSuggestionItemViewModel : ObservableObject
{
    private readonly Func<ParentSuggestionItemViewModel, IReadOnlyList<ParentChoice>> _choices;
    private readonly Action<ParentSuggestionItemViewModel> _changed;
    private readonly string _why;
    private IReadOnlyList<ParentChoice>? _listed;
    private ParentChoice _choice;
    private bool _isSelected;

    internal ParentSuggestionItemViewModel(ParentSuggestion source, IDependencies dependencies,
        Func<ParentSuggestionItemViewModel, IReadOnlyList<ParentChoice>> choices, Action<ParentSuggestionItemViewModel> changed)
    {
        Source = source;
        Name = dependencies.NameOf(source.DeviceId);
        Suggested = new ParentChoice(source.DeviceId, source.ParentId, dependencies.NameOf(source.ParentId));
        _choice = Suggested;
        _choices = choices;
        _changed = changed;
        _why = Why(source, dependencies);
        MovesRoot = !source.ReplacesExisting && dependencies.Tree.ChildrenOf(source.DeviceId).Count > 0;
        NowText = source.ReplacesExisting ? "Replaces " + string.Join(", ", source.CurrentParentIds.Select(dependencies.NameOf)) : MovesRoot ? "Root" : "None";

        // A guess, or one that would rearrange what someone set by hand, is only made when it's asked for.
        _isSelected = source is { ReplacesExisting: false, Confidence: not SuggestionConfidence.Low } && !MovesRoot;
    }

    public ParentSuggestion Source { get; }

    public int DeviceId => Source.DeviceId;

    public string Name { get; }

    public ParentChoice Suggested { get; }

    /// <summary>The suggested device, the others that fit, then every other one. Built when its drop-down is first shown: there can be thousands of rows.</summary>
    public IReadOnlyList<ParentChoice> Choices => _listed ??= _choices(this);

    public ParentChoice Choice
    {
        get => _choice;
        set
        {
            // A drop-down writes null, or the other device's choice, while its row is reused.
            if (value is null || value.ForDeviceId != DeviceId || value == _choice)
            {
                return;
            }

            _choice = value;
            _isSelected = true;
            RaiseAll();
            _changed(this);
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _changed(this);
            }
        }
    }

    public bool IsOwnChoice => _choice != Suggested;

    public string WhyText => IsOwnChoice ? "Chosen by you" : _why;

    public string MatchText => IsOwnChoice ? "–" : Source.Confidence.ToString();

    public string MatchToolTip => IsOwnChoice ? "You picked this parent" : Source.Confidence switch
    {
        SuggestionConfidence.High => "The only linked device that is closer to a root",
        SuggestionConfidence.Medium => "Several linked devices would do; this one shares its location or subnet",
        _ => "A guess: check it before setting it",
    };

    /// <summary>High first, for sorting the Match column.</summary>
    public int MatchOrder => IsOwnChoice ? -1 : 2 - (int)Source.Confidence;

    public string NowText { get; }

    public bool ReplacesExisting => Source.ReplacesExisting;

    /// <summary>It's where a tree already set up starts, and would take the whole of it along behind the new parent.</summary>
    public bool MovesRoot { get; }

    public string SelectAccessibleName => $"Set {Choice.Name} as the parent of {Name}";

    public string ChoiceAccessibleName => $"Parent for {Name}";

    /// <summary>Puts back what was chosen before the suggestions were worked out again.</summary>
    internal void Restore(ParentChoice? choice, bool isSelected)
    {
        _choice = choice ?? _choice;
        _isSelected = isSelected;
        RaiseAll();
    }

    /// <summary>Ticks it without announcing it, for a caller changing many.</summary>
    internal void SetSelected(bool isSelected)
    {
        _isSelected = isSelected;
        OnPropertyChanged(nameof(IsSelected));
    }

    private void RaiseAll() => OnPropertyChanged(string.Empty);

    /// <summary>"Seen on core-sw-01 port 1/1/1", and why this one when others would do.</summary>
    private static string Why(ParentSuggestion source, IDependencies dependencies)
    {
        var parent = dependencies.NameOf(source.ParentId);
        var place = (source.Reasons.HasFlag(SuggestionReasons.SameLocation), source.Reasons.HasFlag(SuggestionReasons.SameSubnet)) switch
        {
            (true, true) => "same location and subnet",
            (true, false) => "same location",
            (false, true) => "same subnet",
            _ => null,
        };
        var others = source.Alternatives.Count switch
        {
            0 => null,
            1 => $"{dependencies.NameOf(source.Alternatives[0])} {(source.Confidence == SuggestionConfidence.Medium ? "is linked too" : "fits as well")}",
            var n => $"{n:N0} others {(source.Confidence == SuggestionConfidence.Medium ? "are linked too" : "fit as well")}",
        };

        var parts = new List<string>();
        if (source.Reasons.HasFlag(SuggestionReasons.Linked))
        {
            parts.Add(source.ParentPort is { } port ? $"Seen on {parent} port {port}" : $"Linked to {parent}");
            if (source.Alternatives.Count > 0 && place is not null)
            {
                parts.Add(place);
            }
        }
        else
        {
            parts.Add("No link found" + (place is null ? string.Empty : ": " + place));
        }

        if (others is not null)
        {
            parts.Add(others);
        }

        return string.Join("; ", parts);
    }
}

/// <summary>
/// Suggest parents (#307): works out what each device depends on from the
/// links LibreNMS discovered and the devices called roots, and saves only the
/// suggestions ticked. Opening it again lists only what still differs.
/// </summary>
public sealed class SuggestParentsViewModel : ObservableObject
{
    private readonly IDependencies _dependencies;
    private readonly IFleetLinks _fleetLinks;
    private readonly ILibreNmsClient _client;
    private readonly IWindowService _windows;
    private readonly ILogger<SuggestParentsViewModel> _logger;

    /// <summary>What the user changed, by device, so choosing another root doesn't undo it.</summary>
    private readonly Dictionary<int, (ParentChoice? Choice, bool IsSelected)> _touched = new();

    private IReadOnlyList<NetworkLink> _links = [];
    private IReadOnlyDictionary<int, string>? _portNames;
    private IReadOnlyList<(int DeviceId, string Name)> _everyDevice = [];

    /// <summary>The server the suggestions are for.</summary>
    private object _server = new();
    private int _unmatched;
    private int _version;
    private string _rootSearch = string.Empty;
    private string? _errorMessage;
    private bool _isLoading = true;
    private bool _hasLoaded;
    private bool _isWorking;
    private bool _isSaving;

    public SuggestParentsViewModel(IDependencies dependencies, IFleetLinks fleetLinks, ILibreNmsClient client, IWindowService windows, ILogger<SuggestParentsViewModel> logger)
    {
        _dependencies = dependencies;
        _fleetLinks = fleetLinks;
        _client = client;
        _windows = windows;
        _logger = logger;
        RootsView = new FilteredView(Roots)
        {
            Filter = item => item is RootOptionViewModel root && root.Name.Contains(_rootSearch.Trim(), StringComparison.OrdinalIgnoreCase),
        };
        SelectHighCommand = new RelayCommand(SelectHigh, () => !IsSaving && Suggestions.Any(s => IsHigh(s) && !s.IsSelected));
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => SelectedCount > 0 && !_isWorking && !IsLoading && !IsSaving);
        RetryCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading);
    }

    public event EventHandler<bool>? RequestClose;

    /// <summary>Ticked ones first, then the ones with the most links.</summary>
    public BatchObservableCollection<RootOptionViewModel> Roots { get; } = new();

    public FilteredView RootsView { get; }

    public BatchObservableCollection<ParentSuggestionItemViewModel> Suggestions { get; } = new();

    public RelayCommand SelectHighCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand RetryCommand { get; }

    public string RootSearch
    {
        get => _rootSearch;
        set
        {
            if (SetProperty(ref _rootSearch, value ?? string.Empty))
            {
                RootsView.Refresh();
            }
        }
    }

    public int SelectedCount => Suggestions.Count(s => s.IsSelected);

    /// <summary>"7 suggestions · 6 selected · 1 replaces a parent already set".</summary>
    public string SummaryText
    {
        get
        {
            var parts = new List<string>
            {
                Suggestions.Count == 1 ? "1 suggestion" : $"{Suggestions.Count:N0} suggestions",
                $"{SelectedCount:N0} selected",
            };
            var replacing = Suggestions.Count(s => s.ReplacesExisting);
            if (replacing > 0)
            {
                parts.Add(replacing == 1 ? "1 replaces a parent already set" : $"{replacing:N0} replace a parent already set");
            }

            if (_unmatched > 0)
            {
                parts.Add($"{DependencyText.Devices(_unmatched)} with no parent and nothing to go on");
            }

            return string.Join(" · ", parts);
        }
    }

    public string SaveText => SelectedCount == 1 ? "Set 1 parent" : $"Set {SelectedCount:N0} parents";

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RetryCommand.RaiseCanExecuteChanged();
                RaiseStates();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                SaveCommand.RaiseCanExecuteChanged();
                SelectHighCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Off during a save: what's changed meanwhile wouldn't be in it, and is lost as the dialog closes.</summary>
    public bool CanEdit => !IsSaving;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                RaiseStates();
            }
        }
    }

    /// <summary>Something went wrong with the suggestions still there to try again.</summary>
    public bool ShowError => _errorMessage is not null && _hasLoaded;

    public bool ShowFailed => _errorMessage is not null && !_hasLoaded;

    public bool HasSuggestions => _hasLoaded && Suggestions.Count > 0;

    public bool ShowNone => _hasLoaded && !_isWorking && !IsLoading && Suggestions.Count == 0;

    public string NoneTitle => Roots.Any(r => r.IsChecked) ? "Nothing to suggest" : "Choose at least one root";

    public string NoneHint => !Roots.Any(r => r.IsChecked) ? "Tick the devices everything else hangs off."
        : _links.Count == 0 ? "LibreNMS hasn't found any links between these devices, so there's nothing to go on."
        : "Every device LibreNMS sees a link for already has a parent that fits these roots.";

    /// <summary>The load or recalculation now under way, for tests to wait on.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>Called right after resolving this from DI, before the dialog is shown.</summary>
    public void Initialize() => Work = LoadAsync();

    private async Task LoadAsync()
    {
        ErrorMessage = null;
        IsLoading = true;
        _server = _dependencies.Server;
        try
        {
            var ports = LoadPortNamesAsync();
            _links = await _fleetLinks.GetAsync(refresh: true).ConfigureAwait(true);
            _portNames = await ports.ConfigureAwait(true);
            _hasLoaded = true;
            BuildRoots();
            await SuggestAsync().ConfigureAwait(true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load network links to suggest parents from");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Only for wording a reason, so doing without them isn't worth failing over.</summary>
    private async Task<IReadOnlyDictionary<int, string>?> LoadPortNamesAsync()
    {
        try
        {
            var names = new Dictionary<int, string>();
            foreach (var port in await _client.Ports.ListAllNamesAsync().ConfigureAwait(false))
            {
                if (PortLabels.ForPort(port) is { } name)
                {
                    names[port.PortId] = name;
                }
            }

            return names;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load port names; suggested parents won't say which port");
            return null;
        }
    }

    private void BuildRoots()
    {
        var known = _dependencies.Devices.Where(d => !d.Disabled).ToDictionary(d => d.DeviceId);
        var neighbours = known.Keys.ToDictionary(id => id, _ => new HashSet<int>());
        foreach (var edge in NetworkTopology.Build(known.Keys, _links.Where(l => l.Active)).Edges)
        {
            neighbours[edge.DeviceA].Add(edge.DeviceB);
            neighbours[edge.DeviceB].Add(edge.DeviceA);
        }

        var chosen = LikelyRoots(neighbours);

        _everyDevice = _dependencies.Devices.Select(d => (d.DeviceId, Name: _dependencies.NameOf(d.DeviceId)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Roots.ReplaceAll(known.Keys
            .Select(id => new RootOptionViewModel(id, _dependencies.NameOf(id), neighbours[id].Count, chosen.Contains(id), OnRootsChanged))
            .OrderByDescending(r => r.IsChecked).ThenByDescending(r => r.LinkCount).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// For each part of the network that's linked together: what it hangs off
    /// already, once most of it has been given a place, and its best-connected
    /// devices until then. With one access switch set up so far, the switch
    /// above it isn't where the network starts; with everything set up, a busy
    /// new switch isn't either.
    /// </summary>
    private HashSet<int> LikelyRoots(IReadOnlyDictionary<int, HashSet<int>> neighbours)
    {
        var tree = _dependencies.Tree;
        var set = tree.Roots.Where(neighbours.ContainsKey).ToHashSet();
        var busiest = ParentSuggester.SuggestRoots(_dependencies.Devices, _links).ToHashSet();
        var roots = new HashSet<int>();
        var seen = new HashSet<int>();
        foreach (var start in neighbours.Keys)
        {
            if (!seen.Add(start))
            {
                continue;
            }

            var part = new List<int> { start };
            for (var i = 0; i < part.Count; i++)
            {
                part.AddRange(neighbours[part[i]].Where(seen.Add));
            }

            bool HasPlace(int id) => set.Contains(id) || tree.ParentsOf(id).Count > 0;
            var guesses = part.Where(busiest.Contains).ToList();
            var already = part.Where(set.Contains).ToList();

            // Only what links others together counts, or a new switch's access points would outvote the rest.
            var between = part.Where(id => neighbours[id].Count > 1).ToList();
            var isSetUp = guesses.All(HasPlace) || between.Count(HasPlace) * 2 > between.Count;
            roots.UnionWith(already.Count > 0 && isSetUp ? already : guesses);
        }

        return roots;
    }

    private void OnRootsChanged() => Work = SuggestAsync();

    /// <summary>Off the UI thread, as a large network takes a moment. An answer for roots since changed is dropped.</summary>
    private async Task SuggestAsync()
    {
        var version = ++_version;
        var roots = Roots.Where(r => r.IsChecked).Select(r => r.DeviceId).ToList();
        var (devices, links, ports) = (_dependencies.Devices, _links, _portNames);
        _isWorking = true;
        SaveCommand.RaiseCanExecuteChanged();

        var found = roots.Count == 0
            ? new ParentSuggestions([], [])
            : await Task.Run(() => ParentSuggester.Suggest(devices, links, roots, ports)).ConfigureAwait(true);
        if (version != _version)
        {
            return;
        }

        _isWorking = false;
        _unmatched = found.Unmatched.Count;
        Suggestions.ReplaceAll(found.Suggestions
            .Select(s => new ParentSuggestionItemViewModel(s, _dependencies, ChoicesFor, OnSuggestionChanged))
            .Select(item =>
            {
                if (_touched.TryGetValue(item.DeviceId, out var touched))
                {
                    item.Restore(touched.Choice, touched.IsSelected);
                }

                return item;
            })
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase));
        RaiseCounts();
        RaiseStates();
    }

    private IReadOnlyList<ParentChoice> ChoicesFor(ParentSuggestionItemViewModel item)
    {
        var first = new[] { item.Source.ParentId }.Concat(item.Source.Alternatives).ToList();
        var skip = first.Append(item.DeviceId).ToHashSet();
        return first.Select(id => (DeviceId: id, Name: _dependencies.NameOf(id)))
            .Concat(_everyDevice.Where(d => !skip.Contains(d.DeviceId)))
            .Select(d => new ParentChoice(item.DeviceId, d.DeviceId, d.Name)).ToList();
    }

    private void OnSuggestionChanged(ParentSuggestionItemViewModel item)
    {
        _touched[item.DeviceId] = (item.IsOwnChoice ? item.Choice : null, item.IsSelected);
        ErrorMessage = null;
        RaiseCounts();
    }

    private static bool IsHigh(ParentSuggestionItemViewModel item) =>
        item is { ReplacesExisting: false, MovesRoot: false, IsOwnChoice: false, Source.Confidence: SuggestionConfidence.High };

    /// <summary>Ticks the sure ones that rearrange nothing already set, leaving the rest as they are.</summary>
    private void SelectHigh()
    {
        foreach (var item in Suggestions.Where(s => IsHigh(s) && !s.IsSelected))
        {
            item.SetSelected(true);
            _touched[item.DeviceId] = (null, true);
        }

        RaiseCounts();
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        var selected = Suggestions.Where(s => s.IsSelected).ToList();
        if (LoopError(selected) is { } loop)
        {
            ErrorMessage = loop;
            return;
        }

        var replacing = selected.Where(s => s.ReplacesExisting).ToList();
        if (replacing.Count > 0 && !_windows.Confirm(
                "Replace parents already set",
                replacing.Count == 1
                    ? $"\"{replacing[0].Name}\" already has a parent. Setting {replacing[0].Choice.Name} removes the ones it has now."
                    : $"{DependencyText.Devices(replacing.Count)} already have parents. Setting these removes the ones they have now.",
                "Replace"))
        {
            return;
        }

        // One that isn't saved stays ticked to try again, even if what is saved now makes it look like a root.
        foreach (var item in selected)
        {
            _touched[item.DeviceId] = (item.IsOwnChoice ? item.Choice : null, true);
        }

        IsSaving = true;
        try
        {
            var result = await _dependencies.ApplyAsync(selected
                .Select(s => new ParentChange(s.DeviceId, ParentChangeKind.Set, [s.Choice.DeviceId], s.Source.CurrentParentIds)).ToList(), _server).ConfigureAwait(true);
            if (result.Succeeded)
            {
                RequestClose?.Invoke(this, true);
                return;
            }

            // What was saved drops off the list; what wasn't stays to look at.
            // Should other roots bring a saved one back, replacing it is a new question.
            foreach (var id in result.Saved)
            {
                _touched.Remove(id);
            }

            await SuggestAsync().ConfigureAwait(true);
            ErrorMessage = DependencyText.Failures(_dependencies, result);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Suggestions on their own never make a loop, but a parent picked by hand can. LibreNMS would save it.</summary>
    private string? LoopError(IReadOnlyList<ParentSuggestionItemViewModel> selected)
    {
        var changed = selected.ToDictionary(s => s.DeviceId, s => (IReadOnlyList<int>)[s.Choice.DeviceId]);
        var loop = _dependencies.Tree.With(changed).Loops.FirstOrDefault(l => l.Any(changed.ContainsKey));
        return loop is null ? null
            : $"These would make a loop: {string.Join(", ", loop.Take(5).Select(_dependencies.NameOf))}{(loop.Count > 5 ? " and others" : string.Empty)} would depend on each other. Choose another parent for one of them, or untick it.";
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SaveText));
        SaveCommand.RaiseCanExecuteChanged();
        SelectHighCommand.RaiseCanExecuteChanged();
    }

    private void RaiseStates()
    {
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(ShowNone));
        OnPropertyChanged(nameof(NoneTitle));
        OnPropertyChanged(nameof(NoneHint));
        SaveCommand.RaiseCanExecuteChanged();
    }
}
