using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services.Intelligence.Agents;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Settings › Providers (#316): the providers DashyNMS lists, each with its
/// switch for the model picker, and the chosen one's details - how it
/// connects, its account, usage, which models the picker shows and what new
/// chats start with. Everything here is part of Settings' draft and saved with it.
/// </summary>
/// <remarks>
/// ChatGPT is one entry with two connections - DashyNMS's own sign-in or Codex
/// on this computer. A provider is listed once it's added, or until it's
/// removed when it's found: an agent installed, ChatGPT signed in or Codex
/// installed (#759) - never just because it exists. Removing takes it out of
/// the model picker; only ChatGPT's own sign-in is disconnected, as the agents'
/// sign-ins belong to their command-line tools.
/// </remarks>
public sealed class IntelligenceProvidersViewModel : ObservableObject
{
    private readonly AppSettings _draft;
    private readonly IntelligenceViewModel _intelligence;
    private readonly Services.IWindowService? _windows;
    private IntelligenceProviderEntryViewModel? _selected;
    private IntelligenceProviderEntryViewModel? _removedSelection;

    /// <summary>Providers removed since Settings opened or last saved, with how each was listed before, so adding it back undoes the removal.</summary>
    private readonly Dictionary<string, bool?> _removals = new(StringComparer.Ordinal);

    /// <summary>
    /// The default before removals first handed it on - as saved, and the
    /// provider shown - and where the latest handover left it. Adding that
    /// provider back puts the default back, unless it's been chosen since.
    /// </summary>
    private (string Saved, string Shown, string HandedTo)? _handover;

    /// <summary>The default was chosen by hand: that choice stands, whatever is added back.</summary>
    internal void ForgetHandover() => _handover = null;
    private bool _isAdding;

    internal IntelligenceProvidersViewModel(IntelligenceViewModel intelligence, AppSettings draft, Services.IWindowService? windows = null)
    {
        _intelligence = intelligence;
        _draft = draft;
        _windows = windows;
        var chatGpt = new IntelligenceProviderEntryViewModel(this, AppSettings.IntelligenceProviderChatGpt, "ChatGPT", "Plus or Pro: sign in, or use Codex");
        All = [chatGpt];
        foreach (var provider in intelligence.Providers.Where(p => p.IsAgent && p.Id != AppSettings.IntelligenceProviderCodex))
        {
            All.Add(new IntelligenceProviderEntryViewModel(this, provider.Id, provider.Name, Requirement(provider.Id)));
        }

        foreach (var provider in intelligence.Providers) ((INotifyPropertyChanged)provider).PropertyChanged += OnProviderChanged;
        intelligence.PropertyChanged += OnIntelligenceChanged;

        AddCommand = new RelayCommand(() => IsAdding = true);
        CancelAddCommand = new RelayCommand(() => IsAdding = false);
        AddProviderCommand = new RelayCommand(p =>
        {
            // One of each: a provider already in the list can't be added again.
            if (p is not IntelligenceProviderEntryViewModel entry || Listed.Contains(entry)) return;
            if (_removedSelection == entry) _removedSelection = null;

            // Adding back one removed since Settings opened undoes that removal - its
            // listing and, if it took the default with it, the default - so there's
            // nothing left to save. Anything else is a deliberate add.
            if (_removals.Remove(entry.Id, out var added))
            {
                if (_handover is { } handover && handover.Shown == entry.Id && _draft.IntelligenceProvider == handover.HandedTo)
                {
                    _draft.IntelligenceProvider = handover.Saved;
                    _handover = null;
                }

                Edit(entry.Id, chosen => chosen.Added = added);
            }
            else
            {
                Edit(entry.Id, chosen => chosen.Added = true);
            }
            IsAdding = false;
            Refresh();
            Selected = entry;
            _ = entry.Route?.CheckAsync(System.Threading.CancellationToken.None);
        });
        Refresh();
        Selected = Listed.FirstOrDefault();
    }

    /// <summary>Every provider DashyNMS supports, listed or not - Add provider shows them all, the listed ones unavailable.</summary>
    public List<IntelligenceProviderEntryViewModel> All { get; }

    /// <summary>The providers shown in the list.</summary>
    public ObservableCollection<IntelligenceProviderEntryViewModel> Listed { get; } = new();

    /// <summary>The providers Add provider offers: supported, not listed yet.</summary>
    public IReadOnlyList<IntelligenceProviderEntryViewModel> Addable => All.Where(e => !Listed.Contains(e)).ToList();

    public bool HasAddable => Addable.Count > 0;

    /// <summary>At least one provider is listed; with none, the page says so and offers Add provider (#759).</summary>
    public bool HasProviders => Listed.Count > 0;

    /// <summary>What a screen reader announces as the list empties; nothing while providers are listed.</summary>
    public string ListStatus => HasProviders ? string.Empty : "No providers yet. Add a provider to start asking Intelligence.";

    /// <summary>
    /// The provider new chats start with, as Settings shows it: the saved
    /// choice while it's listed, else the first listed that can answer - the
    /// same fallback new chats use - else the first listed, or empty with none. A preference left from when ChatGPT was
    /// listed by default no longer shows ChatGPT once it isn't (#759).
    /// </summary>
    internal string EffectiveDefault(string preferred)
        => (Listed.FirstOrDefault(e => e.Id == preferred)
            ?? Listed.FirstOrDefault(e => e is { IsReady: true, Route.VisibleModels.Count: > 0 })
            ?? Listed.FirstOrDefault())?.Id ?? string.Empty;

    public RelayCommand AddCommand { get; }

    public RelayCommand CancelAddCommand { get; }

    public RelayCommand AddProviderCommand { get; }

    /// <summary>The Add provider panel is open.</summary>
    public bool IsAdding
    {
        get => _isAdding;
        set => SetProperty(ref _isAdding, value);
    }

    public IntelligenceProviderEntryViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            // Every provider, listed or not: one off the list for a moment keeps no stale selection.
            foreach (var entry in All) entry.IsSelected = ReferenceEquals(entry, value);
        }
    }

    internal IntelligenceViewModel Intelligence => _intelligence;

    private void OnProviderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IntelligenceProviderViewModel.Status)) Refresh();
    }

    /// <summary>Signing in to ChatGPT, or out of it, lists or unlists it while Settings is open.</summary>
    private void OnIntelligenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IntelligenceViewModel.IsSignedIn)) Refresh();
    }

    /// <summary>
    /// Settings is closing: stops following the live providers - Settings is
    /// opened afresh each time, and the providers outlive it - and puts back
    /// any provider checked with an executable that wasn't applied.
    /// </summary>
    /// <param name="saved">The settings as saved now, after any Apply.</param>
    internal void Detach(AppSettings saved)
    {
        foreach (var provider in _intelligence.Providers) ((INotifyPropertyChanged)provider).PropertyChanged -= OnProviderChanged;
        _intelligence.PropertyChanged -= OnIntelligenceChanged;
        foreach (var entry in All) entry.Detach(saved);
    }

    /// <summary>Opens a provider's install page in the browser.</summary>
    internal void Open(Uri page) => _windows?.OpenUrl(page);

    internal bool Confirm(string title, string message, string action) => _windows?.Confirm(title, message, action, destructive: true) == true;

    internal AppSettings Draft => _draft;

    internal void RaiseDraftChanged() => DraftChanged?.Invoke();

    private IntelligenceAgentSettingsViewModel? LocalModel => All.FirstOrDefault(e => e.IsLocal)?.Agent;

    /// <summary>An API key was typed for the local model's server and not applied yet: unsaved, though it's in no settings file.</summary>
    internal bool HasUnsavedKey => LocalModel is { ApiKeyInput.Length: > 0 } && _draft.IntelligenceProviders.GetValueOrDefault(AppSettings.IntelligenceProviderLocal)?.Added != false;

    /// <summary>Stores or drops the local model's key, just before the rest of Settings is applied. True when the server should be checked with it.</summary>
    internal bool ApplyKeys() => LocalModel?.ApplyKey() == true;

    /// <summary>Why <see cref="ApplyKeys"/> couldn't store or delete the key, or null when it did.</summary>
    internal string? KeyProblem => LocalModel?.KeyProblem;

    internal event Action? DraftChanged;

    /// <summary>The list changed - a provider added, removed or found - so the default shown may have too.</summary>
    internal event Action? ListedChanged;

    internal void Edit(string id, Action<IntelligenceProviderSettings> change)
    {
        if (!_draft.IntelligenceProviders.TryGetValue(id, out var chosen))
        {
            chosen = new IntelligenceProviderSettings();
            _draft.IntelligenceProviders[id] = chosen;
        }

        change(chosen);
        DraftChanged?.Invoke();
    }

    internal void AcceptChanges()
    {
        _removedSelection = null;
        _removals.Clear();
        _handover = null;
        foreach (var entry in All) entry.ResetBaseline();
    }

    internal void Revert()
    {
        IsAdding = false;
        foreach (var entry in All) entry.ResetAgents();
        Refresh();
        if (_removedSelection is { } previous && Listed.Contains(previous)) Selected = previous;
        _removedSelection = null;
        _removals.Clear();
        _handover = null;
        foreach (var entry in All) entry.ResetBaseline();
    }

    /// <summary>Lists every provider added, or not removed and found, in a fixed order.</summary>
    internal void Refresh()
    {
        var listed = All.Where(e =>
        {
            var added = _draft.IntelligenceProviders.TryGetValue(e.Id, out var chosen) ? chosen.Added : null;
            return added ?? IsFound(e);
        }).ToList();
        for (var i = Listed.Count - 1; i >= 0; i--)
        {
            if (!listed.Contains(Listed[i])) Listed.RemoveAt(i);
        }

        foreach (var entry in listed.Where(e => !Listed.Contains(e))) Listed.Insert(Math.Min(listed.IndexOf(entry), Listed.Count), entry);
        foreach (var entry in All)
        {
            entry.Raise();
        }
        OnPropertyChanged(nameof(Addable));
        OnPropertyChanged(nameof(HasAddable));
        OnPropertyChanged(nameof(HasProviders));
        OnPropertyChanged(nameof(ListStatus));
        AddCommand.RaiseCanExecuteChanged();
        if (Selected is null || !Listed.Contains(Selected)) Selected = Listed.FirstOrDefault();
        ListedChanged?.Invoke();
    }

    /// <summary>
    /// Found on this computer without being added: an agent installed, or for
    /// ChatGPT a live sign-in or Codex installed. A provider being checked
    /// again stays where it was until the check says otherwise.
    /// </summary>
    private bool IsFound(IntelligenceProviderEntryViewModel entry)
    {
        static bool Installed(IntelligenceProviderViewModel? provider)
            => provider?.State is AgentProviderState.Ready or AgentProviderState.SignedOut or AgentProviderState.Unavailable;

        if (entry.IsChatGpt)
        {
            var codex = _intelligence.Providers.FirstOrDefault(p => p.Id == AppSettings.IntelligenceProviderCodex);
            return _intelligence.IsSignedIn || Installed(codex) || codex?.State is AgentProviderState.Checking && Listed.Contains(entry);
        }

        return Installed(entry.Route) || entry.Route?.State is AgentProviderState.Checking && Listed.Contains(entry);
    }

    /// <summary>
    /// Takes a provider off the list and out of the model picker, once Settings
    /// is applied. Its chats are kept; ChatGPT's own sign-in is disconnected then.
    /// </summary>
    internal void Remove(IntelligenceProviderEntryViewModel entry)
    {
        if (Selected == entry) _removedSelection ??= entry;

        // Removing the default hands it to the next listed provider, or none (#759); Revert puts both back.
        // That happens first, so the default list never loses the item it has selected - a ComboBox then
        // clears its selection and shows nothing, though the default is set.
        if (EffectiveDefault(_draft.IntelligenceProvider) == entry.Id)
        {
            var handedTo = Listed.FirstOrDefault(e => e != entry)?.Id ?? string.Empty;
            _handover = _handover is { } earlier && _draft.IntelligenceProvider == earlier.HandedTo
                ? earlier with { HandedTo = handedTo }
                : (_draft.IntelligenceProvider, entry.Id, handedTo);
            _draft.IntelligenceProvider = handedTo;
        }

        _removals.TryAdd(entry.Id, _draft.IntelligenceProviders.GetValueOrDefault(entry.Id)?.Added);

        Edit(entry.Id, chosen => chosen.Added = false);
        Refresh();
    }

    private static string Requirement(string id) => id switch
    {
        AppSettings.IntelligenceProviderClaudeCode => "A Claude plan or Anthropic API key",
        AppSettings.IntelligenceProviderCopilot => "Any Copilot plan, Free included",
        AppSettings.IntelligenceProviderGemini => "A Google account: free, AI Pro or Ultra",
        AppSettings.IntelligenceProviderLocal => "Ollama, LM Studio or another server you run",
        _ => "Installed on this computer",
    };
}

/// <summary>One provider in Settings › Providers: its line in the list and its details.</summary>
public sealed partial class IntelligenceProviderEntryViewModel : ObservableObject
{
    private readonly IntelligenceProvidersViewModel _owner;
    private bool _isSelected;
    private bool _isAccountShown;

    internal IntelligenceProviderEntryViewModel(IntelligenceProvidersViewModel owner, string id, string name, string requirement)
    {
        _owner = owner;
        Id = id;
        Name = name;
        Requirement = requirement;
        RemoveCommand = new RelayCommand(() => _owner.Remove(this));
        ChooseCommand = new RelayCommand(() =>
        {
            if (ShowAdd) _owner.AddProviderCommand.Execute(this);
            else if (ShowInstall && InstallPage is { } page) _owner.Open(page);
        });
        ToggleAccountCommand = new RelayCommand(() =>
        {
            _isAccountShown = !_isAccountShown;
            RaiseAccount();
        });
        UseSignInCommand = new RelayCommand(() => Connection = AppSettings.IntelligenceConnectionSignIn);
        UseCodexCommand = new RelayCommand(() => Connection = AppSettings.IntelligenceConnectionCodex);
    }

    public string Id { get; }

    public string Name { get; }

    /// <summary>What it needs before it can answer - for Add provider.</summary>
    public string Requirement { get; }

    public bool IsChatGpt => Id == AppSettings.IntelligenceProviderChatGpt;

    /// <summary>A model server at an address (#318): it has no installation or sign-in to look for.</summary>
    public bool IsLocal => Id == AppSettings.IntelligenceProviderLocal;

    /// <summary>In the provider list already - Add provider shows it as added and won't add it twice.</summary>
    public bool IsListed => _owner.Listed.Contains(this);

    public bool CanAdd => !IsListed;

    /// <summary>
    /// Add provider's second line: how to install it when it isn't, how to
    /// sign in when it's installed but signed out, otherwise what it needs.
    /// </summary>
    public string AddNote => Route switch
    {
        { State: AgentProviderState.NotInstalled, SetupCommandText: { } install } => "Not installed. Install with " + install,
        { State: AgentProviderState.SignedOut, SetupCommandText: { } signIn } => "Installed. Sign in with " + signIn,
        _ => Requirement,
    };

    public RelayCommand RemoveCommand { get; }

    /// <summary>
    /// Add provider's card: adds the provider when it's installed, opens its
    /// install page when it isn't, and does nothing once it's in the list.
    /// </summary>
    public RelayCommand ChooseCommand { get; }

    /// <summary>The card's label for what choosing it does.</summary>
    public string ActionText => IsListed ? "Added" : IsInstalled ? "Add" : "Install";

    /// <summary>The card as a screen reader announces it: what choosing it does, and to which provider.</summary>
    public string ActionName => IsListed ? $"{Name}, added" : IsInstalled ? $"Add {Name}" : $"Install {Name}";

    /// <summary>The provider's own install instructions, for the ones that run on this computer.</summary>
    public Uri? InstallPage => Id switch
    {
        AppSettings.IntelligenceProviderClaudeCode => new Uri("https://code.claude.com/docs/en/setup"),
        AppSettings.IntelligenceProviderCopilot => new Uri("https://docs.github.com/copilot/how-tos/copilot-cli"),
        AppSettings.IntelligenceProviderGemini => new Uri("https://antigravity.google"),
        _ => null,
    };

    /// <summary>Installed on this computer, or needs no install - ChatGPT signs in from DashyNMS.</summary>
    public bool IsInstalled => IsChatGpt || IsLocal || Route is { State: not AgentProviderState.NotInstalled and not AgentProviderState.Checking };

    /// <summary>Add provider shows Add: installed, and not in the list yet.</summary>
    public bool ShowAdd => CanAdd && IsInstalled;

    /// <summary>Add provider shows Install: not installed yet, and not in the list.</summary>
    public bool ShowInstall => CanAdd && !IsInstalled;

    /// <summary>
    /// Whose account answers, with an email address masked until it's asked for
    /// (#692), as Settings is often open in a screenshot or a shared screen.
    /// Each opening of Settings starts masked.
    /// </summary>
    public string? AccountText => _isAccountShown ? Route?.AccountText : MaskEmail(Route?.AccountText);

    public bool HasAccount => !string.IsNullOrEmpty(Route?.AccountText);

    /// <summary>There's an address to show or hide; a GitHub user name or an API key note has none.</summary>
    public bool HasMaskedAccount => HasAccount && MaskEmail(Route!.AccountText) != Route.AccountText;

    public string AccountToggleText => _isAccountShown ? "Hide email" : "Show email";

    public RelayCommand ToggleAccountCommand { get; }

    /// <summary>"Signed in as someone@example.net (ChatGPT Plus)" → "Signed in as s•••@••• (ChatGPT Plus)". The domain goes too, as it can name an employer.</summary>
    internal static string? MaskEmail(string? account) => account is null ? null : EmailPattern().Replace(account, "$1•••@•••");

    [GeneratedRegex(@"([^\s@(])[^\s@]*@[^\s@)]+")]
    private static partial Regex EmailPattern();

    private void RaiseAccount()
    {
        OnPropertyChanged(nameof(AccountText));
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasMaskedAccount));
        OnPropertyChanged(nameof(AccountToggleText));
    }

    public RelayCommand UseSignInCommand { get; }

    public RelayCommand UseCodexCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>For ChatGPT: <see cref="AppSettings.IntelligenceConnectionSignIn"/> or <see cref="AppSettings.IntelligenceConnectionCodex"/>.</summary>
    /// <summary>The connection as saved and as shown before the first change, taken then - the live sign-in can settle after Settings opens.</summary>
    private (string? Saved, string Shown)? _connectionAtOpen;

    public string Connection
    {
        get => _owner.Draft.IntelligenceProviders.TryGetValue(Id, out var chosen) && chosen.Connection is { } connection
            ? connection
            : _owner.Intelligence.ChatGptConnection;
        set
        {
            if (!IsChatGpt || value == Connection) return;

            // Back to the connection shown at open: keep it as it was saved, unset included.
            _connectionAtOpen ??= (_owner.Draft.IntelligenceProviders.GetValueOrDefault(Id)?.Connection, Connection);
            var connection = value == _connectionAtOpen.Value.Shown ? _connectionAtOpen.Value.Saved : value;
            _owner.Edit(Id, chosen => chosen.Connection = connection);
            Raise();
        }
    }

    public bool UsesSignIn => IsChatGpt && Connection == AppSettings.IntelligenceConnectionSignIn;

    public bool UsesCodex => IsChatGpt && Connection == AppSettings.IntelligenceConnectionCodex;

    /// <summary>The provider that answers for this entry: ChatGPT's chosen route, or the agent itself.</summary>
    public IntelligenceProviderViewModel? Route
    {
        get
        {
            var id = IsChatGpt && Connection == AppSettings.IntelligenceConnectionCodex ? AppSettings.IntelligenceProviderCodex : Id;
            return _owner.Intelligence.Providers.FirstOrDefault(p => p.Id == id);
        }
    }

    /// <summary>The route's executable and defaults, when it's an agent on this computer.</summary>
    public IntelligenceAgentSettingsViewModel? Agent => Route is { IsAgent: true } route ? AgentFor(route) : null;

    public bool IsAgentRoute => Agent is not null;

    /// <summary>An agent installed on this computer, with an executable and its own sign-in.</summary>
    public bool IsInstalledAgent => IsAgentRoute && !IsLocal;

    /// <summary>The bin's tooltip: what removing does for this provider.</summary>
    public string RemoveTip => IsChatGpt
        ? "Remove ChatGPT and disconnect DashyNMS's ChatGPT sign-in. Its chats are kept."
        : IsLocal ? "Remove the local model and delete its saved API key. Its chats are kept."
        : $"Remove {Name}. Its sign-in stays with {Name} itself, and its chats are kept.";

    /// <summary>The list's second line: ready and on what plan, or what's wrong.</summary>
    public string StatusLine => Route switch
    {
        null => "Not available",
        { IsReady: true } route => "Ready" + (Plan(route.AccountText) is { } plan ? " · " + plan : string.Empty),
        { } route => route.StatusText,
    };

    public bool IsReady => Route?.IsReady == true;

    /// <summary>The list's version beside the name: the agent's, or the route for ChatGPT through Codex.</summary>
    public string? VersionText => Route?.Status.Version is { } version ? (UsesCodex ? "Codex " : string.Empty) + Shorten(version) : null;

    /// <summary>The icon the list shows - OpenAI's for ChatGPT, whichever way it connects.</summary>
    public string IconId => Id;

    /// <summary>The route's models, each with its picker switch.</summary>
    public IReadOnlyList<ModelSwitch> Models => Route?.Models.Select(m => new ModelSwitch(this, m)).ToList() ?? new List<ModelSwitch>();

    public bool HasModels => Route?.Models.Count > 0;

    private bool _showModels;

    /// <summary>Whether the models' switches are open. Closed at first: a provider can list ten or more, and the summary says enough until one needs changing (#693).</summary>
    public bool ShowModels
    {
        get => _showModels;
        private set
        {
            if (!SetProperty(ref _showModels, value)) return;
            OnPropertyChanged(nameof(ModelsToggleText));
            OnPropertyChanged(nameof(ModelsToggleName));
        }
    }

    public string ModelsToggleText => ShowModels ? "Hide models" : "Choose models";

    public string ModelsToggleName => $"{ModelsToggleText} for {Name}";

    public RelayCommand ToggleModelsCommand => _toggleModelsCommand ??= new RelayCommand(() => ShowModels = !ShowModels);

    private RelayCommand? _toggleModelsCommand;

    public string ModelsSummary
    {
        get
        {
            var hidden = Hidden;
            var total = Route?.Models.Count ?? 0;
            var shown = Route?.Models.Count(m => !hidden.Contains(m.Id)) ?? 0;
            return shown == total ? $"All {total} shown in the picker" : $"{shown} of {total} shown in the picker";
        }
    }

    private List<string> Hidden => Route is { } route && _owner.Draft.IntelligenceProviders.TryGetValue(route.Id, out var chosen) ? chosen.HiddenModels : new List<string>();

    internal void SetShown(IntelligenceModelOption model, bool shown)
    {
        if (Route is not { } route || shown == IsShown(model)) return;
        _owner.Edit(route.Id, chosen =>
        {
            if (shown) chosen.HiddenModels.Remove(model.Id);
            else chosen.HiddenModels.Add(model.Id);
        });
        OnPropertyChanged(nameof(ModelsSummary));
    }

    internal bool IsShown(IntelligenceModelOption model) => !Hidden.Contains(model.Id);

    private readonly Dictionary<string, IntelligenceAgentSettingsViewModel> _agents = new(StringComparer.Ordinal);

    internal void ResetAgents()
    {
        foreach (var agent in _agents.Values) agent.Revert();
    }

    /// <summary>Saved or reverted: what's saved now is what an undo goes back to.</summary>
    internal void ResetBaseline()
    {
        _connectionAtOpen = null;
        foreach (var agent in _agents.Values) agent.ResetBaseline();
    }

    internal void Detach(AppSettings saved)
    {
        foreach (var (id, agent) in _agents)
        {
            agent.Detach(IntelligenceViewModel.LocationOf(saved, id));
        }
    }

    private IntelligenceAgentSettingsViewModel AgentFor(IntelligenceProviderViewModel route)
    {
        if (!_agents.TryGetValue(route.Id, out var agent))
        {
            agent = new IntelligenceAgentSettingsViewModel(route, _owner);
            _agents[route.Id] = agent;
        }

        return agent;
    }

    internal void Raise()
    {
        foreach (var name in new[]
                 {
                     nameof(Connection), nameof(UsesSignIn), nameof(UsesCodex), nameof(Route), nameof(Agent), nameof(IsAgentRoute), nameof(IsInstalledAgent),
                     nameof(StatusLine), nameof(IsReady), nameof(VersionText), nameof(Models), nameof(HasModels), nameof(ModelsSummary),
                     nameof(IsListed), nameof(CanAdd), nameof(AddNote), nameof(IsInstalled), nameof(ShowAdd), nameof(ShowInstall), nameof(ActionText), nameof(ActionName),
                 })
        {
            OnPropertyChanged(name);
        }

        RaiseAccount();
        Agent?.RaiseDefaults();
    }

    /// <summary>"Signed in as … (ChatGPT Plus)" → "ChatGPT Plus".</summary>
    private static string? Plan(string? account)
    {
        if (account is null) return null;
        var open = account.LastIndexOf('(');
        return open >= 0 && account.EndsWith(')') ? account[(open + 1)..^1] : null;
    }

    /// <summary>"0.167.0-alpha.3.2" → "0.167": enough to tell versions apart in a narrow list.</summary>
    private static string Shorten(string version)
    {
        var parts = version.Split('-')[0].Split('.');
        return parts.Length >= 3 && parts[2] == "0" ? string.Join(".", parts.Take(2)) : string.Join(".", parts);
    }

    /// <summary>One model's switch for whether the picker shows it.</summary>
    public sealed class ModelSwitch(IntelligenceProviderEntryViewModel owner, IntelligenceModelOption model) : ObservableObject
    {
        public IntelligenceModelOption Model { get; } = model;

        public string Name => Model.Name;

        public bool IsShown
        {
            get => owner.IsShown(Model);
            set
            {
                owner.SetShown(Model, value);
                OnPropertyChanged();
            }
        }
    }
}
