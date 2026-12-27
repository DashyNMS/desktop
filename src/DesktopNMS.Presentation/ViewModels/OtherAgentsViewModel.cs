using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services.Intelligence.OtherAgents;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Settings › Intelligence › Other agents (#333): the agents on this computer,
/// with Add and Remove for DashyNMS's network tools, and the panel that shows
/// exactly what Add writes before anything is written.
/// </summary>
public sealed class OtherAgentsViewModel : ObservableObject
{
    private readonly OtherAgentTools? _tools;
    private readonly ISettingsStore _settings;
    private readonly CancellationTokenSource _closed = new();
    private IReadOnlyList<OtherAgentRowViewModel> _agents = [];
    private OtherAgentRowViewModel? _adding;
    private string _notFound = string.Empty;
    private string? _message;
    private string? _error;
    private bool _isBusy;

    internal OtherAgentsViewModel(OtherAgentTools? tools, ISettingsStore settings)
    {
        _tools = tools;
        _settings = settings;
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Adding = null, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
    }

    /// <summary>Why the tools can't be added here, in place of the list; null when they can.</summary>
    public string? Problem => _tools is null ? "Other agents can't be set up in this copy of DashyNMS." : _tools.Problem;

    public bool IsAvailable => Problem is null;

    /// <summary>Those found on this computer.</summary>
    public IReadOnlyList<OtherAgentRowViewModel> Agents
    {
        get => _agents;
        private set => SetProperty(ref _agents, value);
    }

    /// <summary>The rest, by name, so it's clear which agents are supported.</summary>
    public string NotFound
    {
        get => _notFound;
        private set
        {
            if (SetProperty(ref _notFound, value)) OnPropertyChanged(nameof(HasNotFound));
        }
    }

    public bool HasNotFound => _notFound.Length > 0;

    /// <summary>What to do after a change: the agent has to start again to notice it.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            ConfirmCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
            RefreshCommand.RaiseCanExecuteChanged();
            foreach (var agent in Agents) agent.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The agent whose change is being shown, waiting for Add or Cancel.</summary>
    public OtherAgentRowViewModel? Adding
    {
        get => _adding;
        internal set
        {
            if (value is not null) (Error, Message) = (null, null);
            if (!SetProperty(ref _adding, value)) return;
            OnPropertyChanged(nameof(IsAdding));
            OnPropertyChanged(nameof(Sent));
        }
    }

    public bool IsAdding => _adding is not null;

    /// <summary>What the agent will be able to read, as things are set now.</summary>
    public string Sent => _settings.Current.IntelligenceConfigText switch
    {
        AppSettings.IntelligenceConfigTextFull => "What it looks up - device names, addresses, alerts, log lines and config backups with their secrets redacted - goes to its provider.",
        AppSettings.IntelligenceConfigTextOff => "What it looks up - device names, addresses, alerts and log lines, but no config backups - goes to its provider.",
        _ => "What it looks up - device names, addresses, alerts, log lines and a summary of config changes - goes to its provider.",
    };

    public AsyncRelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    /// <summary>Looks at every agent again, for one just installed or put right.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    public Task RefreshAsync() => RunAsync(null, null);

    /// <summary>A password was deleted without saving the settings, so agents lose it now rather than at the next change.</summary>
    internal void Refresh() => _tools?.Refresh();

    /// <summary>Settings has closed; a change already being written is finished.</summary>
    internal void Detach() => _closed.Cancel();

    internal Task RemoveAsync(OtherAgentRowViewModel agent) => RunAsync(tools => tools.RemoveAsync(agent.Id), $"Removed. Restart {agent.Name} if it's open.");

    private async Task ConfirmAsync()
    {
        if (Adding is not { } agent) return;
        await RunAsync(tools => tools.AddAsync(agent.Id), $"Added. Restart {agent.Name} if it's open.");
        Adding = null;
    }

    private async Task RunAsync(Func<OtherAgentTools, Task>? change, string? done)
    {
        if (_tools is null || !IsAvailable || IsBusy) return;
        IsBusy = true;
        (Error, Message) = (null, null);
        try
        {
            try
            {
                if (change is not null) await change(_tools);
                Message = done;
            }
            catch (OtherAgentException ex)
            {
                Error = ex.Message;
            }

            var found = await _tools.CheckAsync(_closed.Token);
            Agents = found.Where(a => a.State != OtherAgentState.NotFound).Select(a => new OtherAgentRowViewModel(this, a)).ToList();
            var missing = found.Where(a => a.State == OtherAgentState.NotFound).Select(a => a.Name).ToList();
            NotFound = missing.Count == 0 ? string.Empty : "Not found: " + string.Join(", ", missing);
        }
        catch (OperationCanceledException)
        {
            // Settings closed.
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>One agent found on this computer.</summary>
public sealed class OtherAgentRowViewModel : ObservableObject
{
    private readonly OtherAgentStatus _status;

    internal OtherAgentRowViewModel(OtherAgentsViewModel owner, OtherAgentStatus status)
    {
        _status = status;
        AddCommand = new RelayCommand(() => owner.Adding = this, () => !owner.IsBusy);
        RemoveCommand = new AsyncRelayCommand(() => owner.RemoveAsync(this), () => !owner.IsBusy);
    }

    public string Id => _status.Id;

    public string Name => _status.Name;

    public string ConfigFile => _status.ConfigFile;

    /// <summary>Exactly what Add puts in <see cref="ConfigFile"/>.</summary>
    public string Change => _status.Change;

    public bool IsAdded => _status.State == OtherAgentState.Added;

    /// <summary>There's something here for the user to sort out.</summary>
    public bool NeedsAttention => _status.State is OtherAgentState.Elsewhere or OtherAgentState.TheirOwn or OtherAgentState.Unreadable;

    public string State => _status.State switch
    {
        OtherAgentState.Added => "Added",
        OtherAgentState.Elsewhere => "Uses a DashyNMS in another place. Update it to use this one.",
        OtherAgentState.TheirOwn => $"Already has a server called dashynms that DashyNMS didn't add. To use this one, remove it from {ConfigFile} first.",
        OtherAgentState.Unreadable => $"DashyNMS couldn't read {ConfigFile}, so it was left as it is.",
        _ => "Installed",
    };

    public bool CanAdd => _status.State is OtherAgentState.Installed or OtherAgentState.Elsewhere;

    public bool CanRemove => _status.State is OtherAgentState.Added or OtherAgentState.Elsewhere;

    public string AddText => _status.State == OtherAgentState.Elsewhere ? "Update…" : "Add…";

    public string AddName => _status.State == OtherAgentState.Elsewhere ? $"Update {Name}" : $"Add to {Name}";

    public string RemoveName => $"Remove from {Name}";

    public string AddTitle => _status.State == OtherAgentState.Elsewhere ? $"Update {Name}?" : $"Add to {Name}?";

    public string AddIntro => _status.State == OtherAgentState.Elsewhere
        ? $"DashyNMS will replace what was added to {ConfigFile} before with this. The rest of the file stays as it is."
        : $"DashyNMS will add this to {ConfigFile}. The rest of the file stays as it is.";

    /// <summary>The panel's button.</summary>
    public string ConfirmText => _status.State == OtherAgentState.Elsewhere ? "Update" : "Add";

    public RelayCommand AddCommand { get; }

    public AsyncRelayCommand RemoveCommand { get; }

    internal void RaiseCanExecuteChanged()
    {
        AddCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
    }
}
