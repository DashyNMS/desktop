using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A port that could join the group, in the list to tick from.</summary>
public sealed class PortOptionViewModel(FleetPortItemViewModel port, Action changed) : ObservableObject
{
    private bool _isChecked;

    public int PortId => port.PortId;

    public string Name => port.Name;

    public string Title => $"{port.DeviceName} · {port.Name}";

    /// <summary>"Uplink to core · Down": what tells it from the next port along.</summary>
    public string Detail { get; } = string.Join(" · ", new[] { port.Description, port.StatusText }.Where(t => t.Length > 0));

    public string AccessibleName => $"{port.Name} on {port.DeviceName}, {Detail}";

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

    /// <summary>Every word has to match somewhere, so "core uplink" finds the uplinks on the core switches.</summary>
    public bool Matches(string[] words) => words.All(port.Matches);
}

/// <summary>The dialog that adds ports to a port group (#837), from any device. It lists those that aren't in it yet.</summary>
public sealed class AddPortsToGroupViewModel : ObservableObject, IUnsavedChanges
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger<AddPortsToGroupViewModel> _logger;

    private PortGroup _group = new();
    private string[] _words = [];
    private string _searchText = string.Empty;
    private string? _errorMessage;
    private bool _isSaving;

    public AddPortsToGroupViewModel(ILibreNmsClient client, ILogger<AddPortsToGroupViewModel> logger)
    {
        _client = client;
        _logger = logger;
        OptionsView = new FilteredView(Options)
        {
            Filter = item => item is PortOptionViewModel option && option.Matches(_words),
        };
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsSaving && HasUnsavedChanges);
    }

    public event EventHandler<bool>? RequestClose;

    public BatchObservableCollection<PortOptionViewModel> Options { get; } = new();

    public FilteredView OptionsView { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public string IntroText => $"Tick the ports to add to \"{_group.Name}\". A port can be in more than one group.";

    public string SaveText => Chosen.Count is > 0 and var count ? $"Add {PortStateFilter.Ports(count)}" : "Add ports";

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                _words = _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                OptionsView.Refresh();
                OnPropertyChanged(nameof(ShowNoMatches));
            }
        }
    }

    public bool ShowNoMatches => Options.Count > 0 && OptionsView.Count == 0;

    /// <summary>Every port this account can see is in it already, or it can see none.</summary>
    public bool ShowNoOptions => Options.Count == 0;

    /// <summary>What's ticked, as a search can hide it.</summary>
    public string ChosenText
    {
        get
        {
            var names = Chosen.Select(o => o.Title).ToList();
            return names.Count == 0 ? "Nothing ticked"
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

    public bool HasUnsavedChanges => Options.Any(o => o.IsChecked);

    public string UnsavedChangesSubject => _group.Name;

    private List<PortOptionViewModel> Chosen => Options.Where(o => o.IsChecked).ToList();

    /// <summary>Called right after resolving this from DI, before the dialog is shown.</summary>
    /// <param name="ports">Those that could be added, which the page has already.</param>
    public void Initialize(PortGroup group, IReadOnlyList<FleetPortItemViewModel> ports)
    {
        _group = group;
        Options.ReplaceAll(ports
            .OrderBy(p => p.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.PortId)
            .Select(p => new PortOptionViewModel(p, RaiseChosen))
            .ToList());
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        IsSaving = true;
        try
        {
            await _client.PortGroups.AddPortsAsync(_group.Id, Chosen.Select(o => o.PortId).ToList()).ConfigureAwait(true);
            RequestClose?.Invoke(this, true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not add ports to port group {GroupId}", _group.Id);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void RaiseChosen()
    {
        OnPropertyChanged(nameof(ChosenText));
        OnPropertyChanged(nameof(SaveText));
        SaveCommand.RaiseCanExecuteChanged();
    }
}
