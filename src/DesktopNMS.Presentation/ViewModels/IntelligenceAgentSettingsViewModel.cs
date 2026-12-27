using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services.Intelligence.Agents;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One agent provider's details in Settings › Providers (#316): where it
/// stands and how to fix it, which executable to use, and the model and
/// reasoning a new chat starts with. The choices are part of Settings'
/// draft, saved with everything else; the status is the live provider's.
/// </summary>
public sealed class IntelligenceAgentSettingsViewModel : ObservableObject
{
    private readonly IntelligenceProvidersViewModel _owner;

    internal IntelligenceAgentSettingsViewModel(IntelligenceProviderViewModel provider, IntelligenceProvidersViewModel owner)
    {
        Provider = provider;
        _owner = owner;
        BrowseCommand = new RelayCommand(Browse);
        CopySetupCommand = new RelayCommand(() =>
        {
            if (Provider.SetupCommandText is { } command) UiPlatform.Clipboard.SetText(command);
        }, () => Provider.HasSetupCommand);
        CheckCommand = new AsyncRelayCommand(CheckEnteredAsync, () => !Provider.IsChecking);
        _local = provider.Agent as LocalAgentProvider;
        _storedKey = _local?.Keys.Load();
        ClearApiKeyCommand = new RelayCommand(ClearApiKey, () => HasStoredKey);
        _originalModel = Chosen?.Model;
        ((INotifyPropertyChanged)Provider).PropertyChanged += OnProviderChanged;
        Provider.Models.CollectionChanged += OnModelsChanged;
    }

    private string? _checkedPath;

    private bool _checked;
    private Task _pendingCheck = Task.CompletedTask;

    /// <summary>
    /// Checks what's entered here on the live provider, before it's saved;
    /// <see cref="Detach"/> puts the saved one back if it's never applied. It
    /// takes over from a check still running.
    /// </summary>
    private Task CheckEnteredAsync()
    {
        DropKeyForAnotherServer();
        _checked = true;
        _checkedPath = Location;
        if (_local is not null)
        {
            _local.UnsavedKey = ApiKeyInput.Length > 0 && Address is { } address ? new(address.Origin, ApiKeyInput) : null;
            if (_local.UnsavedKey is { } sent) _testedKeyOrigin = sent.Origin;
        }

        return _pendingCheck = Provider.CheckAsync(CancellationToken.None, Location ?? (IsLocal ? string.Empty : null));
    }

    /// <summary>The model as saved, so choosing the one shown at open again puts back "unset" rather than saving it.</summary>
    private string? _originalModel;

    /// <summary>Saved or reverted: what's saved now is what an undo goes back to.</summary>
    internal void ResetBaseline() => _originalModel = Chosen?.Model;

    private void OnProviderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IntelligenceProviderViewModel.Status) or nameof(IntelligenceProviderViewModel.IsChecking))
        {
            CopySetupCommand.RaiseCanExecuteChanged();
            CheckCommand.RaiseCanExecuteChanged();
            RaiseConnection();
        }
    }

    private void OnModelsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RaiseDefaults();
        RaiseConnection();
    }

    /// <summary>
    /// Settings is closing: stops following the live provider, and if an
    /// executable was checked but never applied, checks the saved one again
    /// so the provider is back as it was.
    /// </summary>
    internal void Detach(string? appliedPath)
    {
        ((INotifyPropertyChanged)Provider).PropertyChanged -= OnProviderChanged;
        Provider.Models.CollectionChanged -= OnModelsChanged;
        RestoreCheckedPath(appliedPath);
    }

    private void RestoreCheckedPath(string? appliedPath)
    {
        var unsavedKey = _local?.UnsavedKey is not null;
        if (_local is not null) _local.UnsavedKey = null;
        if (_checked && (_checkedPath != appliedPath || unsavedKey))
        {
            // Not offered until the saved executable is checked again: until then
            // the provider may still hold the unsaved one, and a chat mustn't run it.
            Provider.MarkUnchecked();
            _ = RecheckSavedAsync(_pendingCheck);
        }

        _checked = false;
    }

    /// <summary>
    /// Checks the saved executable again only after a check of the unsaved one
    /// has finished: the provider keeps the executable of whichever check ends
    /// last, so the saved one has to be that one.
    /// </summary>
    private async Task RecheckSavedAsync(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Its outcome doesn't matter: the saved executable is checked next either way.
        }

        await Provider.CheckAsync(CancellationToken.None).ConfigureAwait(true);
    }

    internal void Revert()
    {
        ApiKeyInput = string.Empty;
        SetKeyNote(null);
        RestoreCheckedPath(Location);
        OnPropertyChanged(nameof(ExecutablePath));
        OnPropertyChanged(nameof(ServerAddress));
        RaiseConnection();
        RaiseDefaults();
    }

    /// <summary>
    /// Offers the defaults again: shown after its models, a list can drop a
    /// selection that arrived first, so Settings re-sends it once the provider is on screen.
    /// </summary>
    internal void RaiseDefaults()
    {
        OnPropertyChanged(nameof(DefaultModel));
        OnPropertyChanged(nameof(DefaultModels));
        OnPropertyChanged(nameof(DefaultModelIndex));
        OnPropertyChanged(nameof(DefaultEfforts));
        OnPropertyChanged(nameof(HasDefaultEfforts));
        OnPropertyChanged(nameof(DefaultEffort));
        OnPropertyChanged(nameof(DefaultEffortIndex));
        OnPropertyChanged(nameof(ModelNote));
    }

    /// <summary>The live provider: status, version, account, models.</summary>
    public IntelligenceProviderViewModel Provider { get; }

    public RelayCommand BrowseCommand { get; }

    public RelayCommand CopySetupCommand { get; }

    /// <summary>Checks with the executable as entered here, before it's saved.</summary>
    public AsyncRelayCommand CheckCommand { get; }

    private IntelligenceProviderSettings? Chosen => _owner.Draft.IntelligenceProviders.GetValueOrDefault(Provider.Id);

    /// <summary>Empty to find the installed agent; a path when it's somewhere DashyNMS doesn't look.</summary>
    public string? ExecutablePath
    {
        get => Chosen?.ExecutablePath;
        set
        {
            var path = string.IsNullOrWhiteSpace(value) ? null : value.Trim().Trim('"');
            if (ExecutablePath == path) return;
            _owner.Edit(Provider.Id, chosen => chosen.ExecutablePath = path);
            OnPropertyChanged();
        }
    }

    // ---------------------------------------------------- A local model's server (#318)

    private readonly LocalAgentProvider? _local;
    private LocalModelKey? _storedKey;
    private string _apiKeyInput = string.Empty;

    public bool IsLocal => Provider.IsLocal;

    /// <summary>What a check uses: the server's address, or the agent's executable.</summary>
    private string? Location => IntelligenceViewModel.LocationOf(_owner.Draft, Provider.Id);

    /// <summary>Where the model server answers, as typed.</summary>
    public string? ServerAddress
    {
        get => Chosen?.Endpoint;
        set
        {
            var address = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (ServerAddress == address) return;
            _owner.Edit(Provider.Id, chosen => chosen.Endpoint = address);
            OnPropertyChanged();
            RaiseConnection();
        }
    }

    /// <summary>A new API key; blank on save keeps the stored one. Never filled in from what's stored.</summary>
    public string ApiKeyInput
    {
        get => _apiKeyInput;
        set
        {
            if (!SetProperty(ref _apiKeyInput, value?.Trim() ?? string.Empty)) return;
            _testedKeyOrigin = null;
            SetKeyNote(null);
            _owner.RaiseDraftChanged();
        }
    }

    /// <summary>The server the key typed was already sent to by a test: from then on it's that server's.</summary>
    private string? _testedKeyOrigin;

    /// <summary>What happened to the key that the person has to know, in place of the usual line under it.</summary>
    private string? _keyNote;

    private void SetKeyNote(string? note)
    {
        if (_keyNote == note) return;
        _keyNote = note;
        OnPropertyChanged(nameof(ApiKeyStatus));
    }

    /// <summary>A key tested with one server isn't carried to another by editing the address: it has to be entered again.</summary>
    /// <returns>True when a key was dropped, so the person has to be told.</returns>
    private bool DropKeyForAnotherServer()
    {
        if (_testedKeyOrigin is null || Address is not { } address || address.Origin == _testedKeyOrigin) return false;
        ApiKeyInput = string.Empty;
        SetKeyNote("The key you entered was for another server, so it wasn't sent to this one. Enter this server's key if it needs one.");
        return true;
    }

    private LocalModelAddress? Address => LocalModelAddress.Parse(ServerAddress, out _);

    /// <summary>A key is stored for the server entered - one for another server isn't sent to this one.</summary>
    public bool HasStoredKey => _storedKey is { } key && key.Origin == Address?.Origin;

    public string ApiKeyStatus => _keyNote is { } note ? note : HasStoredKey
        ? "A key is saved for this server. Leave blank to keep it."
        : "Only if your server asks for one. It's kept encrypted on this computer.";

    public RelayCommand ClearApiKeyCommand { get; }

    private bool IsConnected => Provider.IsReady && Address is { } address && Provider.AccountText == address.Display;

    /// <summary>How the address entered last answered: "Connected · 3 models", or null when it hasn't.</summary>
    public string? ConnectionText => Provider.IsChecking ? "Connecting…"
        : IsConnected ? $"Connected · {Provider.Models.Count} {(Provider.Models.Count == 1 ? "model" : "models")}"
        : null;

    public bool ShowConnected => IsConnected && !Provider.IsChecking;

    /// <summary>What's wrong with the connection - the address itself first, as that's what's being typed.</summary>
    public string? ConnectionProblem
    {
        get
        {
            if (Provider.IsChecking || IsConnected) return null;
            LocalModelAddress.Parse(ServerAddress, out var error);
            return error ?? (Provider.State == AgentProviderState.Unavailable && Provider.CheckedLocation != Location ? null : Provider.DetailText);
        }
    }

    public bool HasConnectionProblem => ConnectionProblem is not null;

    /// <summary>Said before the first question: what's looked up would cross the network readable.</summary>
    public bool IsUnencrypted => Address?.IsUnencryptedRemote == true;

    /// <summary>What the default model can and can't do.</summary>
    public string? ModelNote => IsLocal ? Provider.Models.FirstOrDefault(m => m.Id == DefaultModel)?.Abilities : null;

    public bool HasModelNote => ModelNote is not null;

    private void RaiseConnection()
    {
        if (!IsLocal) return;
        foreach (var name in new[]
                 {
                     nameof(HasStoredKey), nameof(ApiKeyStatus), nameof(ConnectionText), nameof(ShowConnected), nameof(ConnectionProblem),
                     nameof(HasConnectionProblem), nameof(IsUnencrypted), nameof(ModelNote), nameof(HasModelNote),
                 })
        {
            OnPropertyChanged(name);
        }

        ClearApiKeyCommand.RaiseCanExecuteChanged();
    }

    private void ClearApiKey()
    {
        if (_local is null || !_owner.Confirm("Clear API key", $"Remove the saved API key for {_storedKey?.Origin} from this computer? {Confirmations.CannotBeUndone}", "Clear")) return;
        var cleared = _local.Keys.Clear();
        if (cleared) _storedKey = null;
        SetKeyNote(cleared ? null : "The saved key couldn't be removed from this computer. Try Clear again.");
        RaiseConnection();

        // Not through the command, which waits its turn: a check already running holds the key that was just removed.
        _ = CheckEnteredAsync();
    }

    /// <summary>
    /// Settings is being applied: stores a key that was typed, for the server
    /// it was typed for, and drops the stored one with the provider. Done
    /// before the settings change is announced, so the check that follows
    /// uses it.
    /// </summary>
    /// <returns>True when the server should be checked again: its key changed, or was tested and then dropped.</returns>
    internal bool ApplyKey()
    {
        if (_local is null) return false;
        var tested = _local.UnsavedKey is not null;
        KeyProblem = DropKeyForAnotherServer()
            ? "The API key you entered was tested with another server, so it wasn't saved for this one. Your other changes were saved. Enter this server's key if it needs one."
            : null;
        _local.UnsavedKey = null;
        var typed = ApiKeyInput;
        if (Chosen?.Added == false)
        {
            // Even when none was read: a keychain out of reach when Settings opened leaves the key where it is.
            if (_local.Keys.Clear()) _storedKey = null;
            else KeyProblem = "The local model was removed, but its API key couldn't be deleted from this computer. Add it again and choose Clear to try once more.";
        }
        else if (typed.Length > 0 && Address is { } address)
        {
            var key = new LocalModelKey(address.Origin, typed);
            if (!_local.Keys.Save(key))
            {
                // Left in the box, still unsaved, so it can be tried again.
                KeyProblem = "The API key couldn't be saved on this computer. Your other changes were saved. Try Save again.";
                return tested;
            }

            _storedKey = key;
        }
        else
        {
            return tested;
        }

        ApiKeyInput = string.Empty;
        RaiseConnection();
        return Chosen?.Added != false;
    }

    /// <summary>Why the last <see cref="ApplyKey"/> couldn't store or delete the key, or null when it did.</summary>
    internal string? KeyProblem { get; private set; }

    /// <summary>The model new chats start with on this provider; the first listed when unset.</summary>
    public string? DefaultModel
    {
        get => Chosen?.Model ?? Provider.Models.FirstOrDefault()?.Id;
        set
        {
            if (value is null || DefaultModel == value) return;

            // Back to what showed when Settings opened: keep it as it was saved, unset included.
            var shownAtOpen = _originalModel ?? Provider.Models.FirstOrDefault()?.Id;
            var model = value == shownAtOpen ? _originalModel : value;
            _owner.Edit(Provider.Id, chosen =>
            {
                chosen.Model = model;
                if (chosen.Effort is { } effort && !DefaultEfforts.Any(level => level.Key == effort)) chosen.Effort = null;
            });
            RaiseDefaults();
        }
    }

    private IReadOnlyList<IntelligenceModelOption> _defaultModels = Array.Empty<IntelligenceModelOption>();

    /// <summary>
    /// The models to choose the default from. A list of its own, replaced whole
    /// when they change: models arriving one by one while Settings is open would
    /// leave the box empty, as its selection was set before its items were there.
    /// </summary>
    public IReadOnlyList<IntelligenceModelOption> DefaultModels
    {
        get
        {
            if (!_defaultModels.SequenceEqual(Provider.Models)) _defaultModels = Provider.Models.ToList();
            return _defaultModels;
        }
    }

    /// <summary><see cref="DefaultModel"/> by its place in <see cref="DefaultModels"/>. -1 is the list clearing itself and changes nothing.</summary>
    public int DefaultModelIndex
    {
        get
        {
            var id = DefaultModel;
            var models = DefaultModels;
            for (var i = 0; i < models.Count; i++)
            {
                if (models[i].Id == id) return i;
            }

            return -1;
        }
        set
        {
            var models = DefaultModels;
            if (value >= 0 && value < models.Count) DefaultModel = models[value].Id;
        }
    }

    private (string? Model, IReadOnlyList<KeyValuePair<string, string>> Levels) _efforts;

    /// <summary>
    /// The default model's reasoning levels, with "the model's default" first.
    /// The same list until the model changes: a new one each time would clear
    /// the list's selection.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> DefaultEfforts
    {
        get
        {
            var id = DefaultModel;
            var model = Provider.Models.FirstOrDefault(m => m.Id == id);
            if (_efforts.Levels is { } cached && _efforts.Model == id && cached.Count == (model?.Efforts.Count ?? 0) + 1) return cached;
            var levels = new List<KeyValuePair<string, string>> { new(ModelDefault, model?.DefaultEffort is { } d ? $"Model default ({IntelligenceModelOption.EffortName(d)})" : "Model default") };
            levels.AddRange((model?.Efforts ?? Array.Empty<string>()).Select(e => new KeyValuePair<string, string>(e, IntelligenceModelOption.EffortName(e))));
            _efforts = (id, levels);
            return levels;
        }
    }

    /// <summary>
    /// <see cref="DefaultEffort"/> by its place in <see cref="DefaultEfforts"/>,
    /// for the list in Settings. -1 is the list clearing itself and changes nothing.
    /// </summary>
    public int DefaultEffortIndex
    {
        get
        {
            var effort = DefaultEffort;
            var levels = DefaultEfforts;
            for (var i = 0; i < levels.Count; i++)
            {
                if (levels[i].Key == effort) return i;
            }

            return 0;
        }
        set
        {
            var levels = DefaultEfforts;
            if (value < 0 || value >= levels.Count) return;
            DefaultEffort = levels[value].Key;
        }
    }

    public bool HasDefaultEfforts => DefaultEfforts.Count > 1;

    /// <summary>The list's key for "the model's own default" - a real key, since a list won't select an empty one.</summary>
    internal const string ModelDefault = "default";

    public string DefaultEffort
    {
        get => Chosen?.Effort ?? ModelDefault;
        set
        {
            // Null is a list clearing its own selection, not a choice: the model's default is ModelDefault.
            if (string.IsNullOrEmpty(value)) return;
            var effort = value == ModelDefault ? null : value;
            if (Chosen?.Effort == effort) return;
            _owner.Edit(Provider.Id, chosen => chosen.Effort = effort);
            OnPropertyChanged();
            OnPropertyChanged(nameof(DefaultEffortIndex));
        }
    }

    private void Browse()
    {
        var filter = OperatingSystem.IsWindows()
            ? "Programs (*.exe;*.cmd)|*.exe;*.cmd|All files (*.*)|*.*"
            : "All files (*)|*";
        if (UiPlatform.FileDialogs.PickFileToOpen(new FileDialogOptions(filter, Title: $"Choose the {Provider.Name} executable")) is { } path)
        {
            ExecutablePath = path;
            CheckCommand.Execute(null);
        }
    }
}
