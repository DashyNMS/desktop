using DesktopNMS.Core.Api;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A device that could be a parent, in the list to tick from.</summary>
public sealed class ParentOptionViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public ParentOptionViewModel(int deviceId, string name, string detail, string? blockedReason, bool isChecked, Action changed)
    {
        DeviceId = deviceId;
        Name = name;
        Detail = detail;
        BlockedReason = blockedReason;
        _isChecked = isChecked;
        _changed = changed;
    }

    public int DeviceId { get; }

    public string Name { get; }

    public string Detail { get; }

    /// <summary>Why it can't be a parent here, or null.</summary>
    public string? BlockedReason { get; }

    /// <summary>What's under the name: its address and place, or why it can't be picked.</summary>
    public string SecondLine => BlockedReason ?? Detail;

    public bool HasSecondLine => SecondLine.Length > 0;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                OnPropertyChanged(nameof(CanToggle));
                _changed();
            }
        }
    }

    /// <summary>One that would make a loop can still be unticked: that's how a loop is broken.</summary>
    public bool CanToggle => BlockedReason is null || IsChecked;

    public string AccessibleName => BlockedReason is null ? Name : $"{Name}. {BlockedReason}";
}

/// <summary>
/// The dialog that sets what one or more devices depend on (#306). LibreNMS
/// saves a loop without complaint and only turns down a device that is its own
/// parent, so anything that would make one can't be ticked here.
/// </summary>
public sealed class EditParentsViewModel : ObservableObject, IUnsavedChanges
{
    private readonly IDependencies _dependencies;
    private readonly ILibreNmsClient _client;
    private readonly ILogger<EditParentsViewModel> _logger;

    private IReadOnlyList<int> _deviceIds = [];
    private ParentChangeKind _kind;

    /// <summary>The server the devices are on, and what each had when the dialog opened.</summary>
    private object _server = new();
    private IReadOnlyDictionary<int, IReadOnlyList<int>?> _before = new Dictionary<int, IReadOnlyList<int>?>();

    /// <summary>What a single device had when the dialog opened, read afresh: what's saved must not undo someone else's change.</summary>
    private IReadOnlyList<int>? _current;
    private string _searchText = string.Empty;
    private string? _errorMessage;
    private bool _isLoading = true;
    private bool _isSaving;

    public EditParentsViewModel(IDependencies dependencies, ILibreNmsClient client, ILogger<EditParentsViewModel> logger)
    {
        _dependencies = dependencies;
        _client = client;
        _logger = logger;
        OptionsView = new FilteredView(Options)
        {
            Filter = item => item is ParentOptionViewModel option && Matches(option),
        };
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
        RetryCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading);
    }

    public event EventHandler<bool>? RequestClose;

    public BatchObservableCollection<ParentOptionViewModel> Options { get; } = new();

    public FilteredView OptionsView { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand RetryCommand { get; }

    private bool IsSingle => _deviceIds.Count == 1;

    private string Subject => IsSingle ? _dependencies.NameOf(_deviceIds[0]) : DependencyText.Devices(_deviceIds.Count);

    public string Title => _kind == ParentChangeKind.Add ? "Add parents" : IsSingle ? "Edit parents" : "Set parents";

    public string IntroText => _kind == ParentChangeKind.Add
        ? $"Adds the devices you tick to the parents {Subject} {(IsSingle ? "has" : "have")} already."
        : IsSingle
            ? $"Tick what {Subject} depends on. LibreNMS holds back its alerts while all of these are down."
            : $"Replaces every parent of {Subject} with the devices you tick.";

    public string SaveText => _kind == ParentChangeKind.Add ? "Add parents" : "Save";

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                OptionsView.Refresh();
                OnPropertyChanged(nameof(ShowNoMatches));
            }
        }
    }

    public bool ShowNoMatches => !IsLoading && Options.Count > 0 && OptionsView.Count == 0;

    /// <summary>"Depends on core-sw-01, core-sw-02".</summary>
    public string ChosenText
    {
        get
        {
            var names = Options.Where(o => o.IsChecked).Select(o => o.Name).ToList();
            return names.Count == 0 ? (_kind == ParentChangeKind.Set && IsSingle ? "Depends on nothing" : "Nothing ticked")
                : names.Count <= 3 ? string.Join(", ", names)
                : $"{string.Join(", ", names.Take(3))} and {names.Count - 3:N0} more";
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _errorMessage is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(ShowNoMatches));
                OnPropertyChanged(nameof(ShowRetry));
                OnPropertyChanged(nameof(ShowNoOptions));
                SaveCommand.RaiseCanExecuteChanged();
                RetryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The parents couldn't be read, so there is nothing safe to edit until they can.</summary>
    public bool ShowRetry => !IsLoading && Options.Count == 0 && HasError;

    /// <summary>Every device is one of those being changed, and none can be its own parent.</summary>
    public bool ShowNoOptions => !IsLoading && Options.Count == 0 && !HasError;

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Off during a save: what's ticked meanwhile wouldn't be in it, and is lost as the dialog closes.</summary>
    public bool CanEdit => !IsSaving;

    public string UnsavedChangesSubject => IsSingle ? Subject : string.Empty;

    public bool HasUnsavedChanges => !IsLoading && (_current is { } current ? !current.ToHashSet().SetEquals(ChosenIds) : ChosenIds.Any());

    private bool CanSave => !IsLoading && !IsSaving && HasUnsavedChanges;

    private IEnumerable<int> ChosenIds => Options.Where(o => o.IsChecked).Select(o => o.DeviceId);

    /// <summary>Called right after resolving this from DI, before the dialog is shown.</summary>
    public void Initialize(IReadOnlyList<int> deviceIds, ParentChangeKind kind)
    {
        _deviceIds = deviceIds;
        _kind = kind;
        _server = _dependencies.Server;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        ErrorMessage = null;
        IsLoading = true;
        try
        {
            _before = _deviceIds.ToDictionary(id => id, id => _dependencies.Find(id)?.ParentIds);
            if (!IsSingle && _kind == ParentChangeKind.Set && _before.Values.Contains(null))
            {
                // Replacing them would remove parents nobody was told about.
                ErrorMessage = "LibreNMS didn't say which parents some of these devices have now, so they can't be replaced here.";
                return;
            }

            if (IsSingle && _kind == ParentChangeKind.Set)
            {
                _current = await _client.Devices.GetParentIdsAsync(_deviceIds[0]).ConfigureAwait(true);
                if (_current is null)
                {
                    ErrorMessage = "LibreNMS didn't say which parents this device has now, so they can't be edited here.";
                    return;
                }
            }

            BuildOptions();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not read the parents of device {DeviceId}", _deviceIds[0]);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsLoading = false;
            RaiseChosen();
        }
    }

    private void BuildOptions()
    {
        var targets = _deviceIds.ToHashSet();

        // Replacing drops the old parents, so only what the devices would
        // still have above them can close a loop.
        var tree = _kind == ParentChangeKind.Set
            ? _dependencies.Tree.With(_deviceIds.ToDictionary(id => id, _ => (IReadOnlyList<int>)[]))
            : _dependencies.Tree;
        var below = _deviceIds.SelectMany(tree.DependentsOf).ToHashSet();
        var current = (_current ?? []).ToHashSet();
        var it = IsSingle ? Subject : "one of these devices";

        var options = _dependencies.Devices
            .Where(d => !targets.Contains(d.DeviceId))
            .Select(d => new ParentOptionViewModel(
                d.DeviceId,
                _dependencies.NameOf(d.DeviceId),
                string.Join(" · ", new[] { d.Ip, d.Location, d.Disabled ? "Disabled" : null }.Where(t => !string.IsNullOrWhiteSpace(t))),
                below.Contains(d.DeviceId) ? $"Depends on {it}, so this would make a loop" : null,
                current.Contains(d.DeviceId),
                RaiseChosen))

            // A parent deleted from LibreNMS, or hidden from this account, is still listed so it can be taken off.
            .Concat(current.Where(id => _dependencies.Find(id) is null)
                .Select(id => new ParentOptionViewModel(id, _dependencies.NameOf(id), "No longer in LibreNMS, or hidden from this account", null, true, RaiseChosen)))
            .OrderByDescending(o => o.IsChecked)
            .ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Options.ReplaceAll(options);
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        IsSaving = true;
        try
        {
            var chosen = ChosenIds.ToList();
            var result = await _dependencies.ApplyAsync(_deviceIds.Select(id => new ParentChange(id, _kind, chosen, _kind == ParentChangeKind.Set ? _current ?? _before[id] : null)).ToList(), _server).ConfigureAwait(true);
            if (result.Succeeded)
            {
                RequestClose?.Invoke(this, true);
                return;
            }

            ErrorMessage = DependencyText.Failures(_dependencies, result);

            // Trying again is only for the ones that failed.
            _deviceIds = result.Failures.Select(f => f.DeviceId).ToList();
            OnPropertyChanged(nameof(IntroText));
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool Matches(ParentOptionViewModel option)
    {
        var term = _searchText.Trim();
        return term.Length == 0
            || option.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || option.Detail.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private void RaiseChosen()
    {
        OnPropertyChanged(nameof(ChosenText));
        SaveCommand.RaiseCanExecuteChanged();
    }
}
