using System;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Services.Intelligence.Agents;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The default provider chosen in Settings, and what to say while it can't
/// answer (#829). A hosted default that isn't ready gives way to the first
/// provider that is - one that's ready but shows no models doesn't; whoever answers instead is named, so nobody has to guess.
/// </summary>
public sealed partial class IntelligenceViewModel
{
    /// <summary>
    /// The provider chosen as the default, whether or not it can answer; null
    /// when none is. ChatGPT counts only once it's set up some way: it was the
    /// saved default before anyone chose one (#759).
    /// </summary>
    private IntelligenceProviderViewModel? ChosenDefault
    {
        get
        {
            var saved = _settings.Current.IntelligenceProvider;
            if (string.IsNullOrEmpty(saved) || ProviderSettings(saved)?.Added == false) return null;
            if (saved == AppSettings.IntelligenceProviderChatGpt && ProviderSettings(saved)?.Added != true && !IsSignedIn
                && Providers.FirstOrDefault(p => p.Id == AppSettings.IntelligenceProviderCodex) is not { State: AgentProviderState.Ready or AgentProviderState.SignedOut or AgentProviderState.Unavailable })
            {
                return null;
            }

            var route = RouteFor(saved);
            return Providers.FirstOrDefault(p => p.Id == route);
        }
    }

    /// <summary>Codex is one of ChatGPT's two connections, and which one has the problem matters.</summary>
    private static string NameOf(IntelligenceProviderViewModel provider)
        => provider.Id == AppSettings.IntelligenceProviderCodex ? "ChatGPT (through Codex)" : provider.Name;

    /// <summary>Why new chats can't start on the chosen default, in one sentence; null when they can, or when none is chosen.</summary>
    internal string? DefaultProblem
    {
        get
        {
            if (ChosenDefault is not { } provider || StartingModel(provider.Id) is not null) return null;
            var name = NameOf(provider);
            if (!IsReady(provider.Id) && provider.IsChecking) return $"DashyNMS is still checking {name}, your default provider.";
            var problem = provider switch
            {
                _ when IsReady(provider.Id) => IsLoadingModels(provider) ? "is still listing its models" : "has no models to show",
                { State: AgentProviderState.NotInstalled } => provider.IsLocal ? "isn't set up" : "isn't installed",
                { State: AgentProviderState.SignedOut } => "is signed out",
                _ => "isn't available",
            };
            return $"{name}, your default provider, {problem}.";
        }
    }

    /// <summary>Nothing can answer yet, but a check that may change that is still running.</summary>
    public bool IsCheckingProviders => NeedsProvider
        && (ChosenDefault is { } provider ? provider.IsChecking : Providers.Any(p => p.IsAgent && p.IsChecking));

    /// <summary>What the panel says while providers are being checked.</summary>
    public string CheckingProvidersText => ChosenDefault is { } provider ? $"Checking {NameOf(provider)}…" : "Checking your providers…";

    /// <summary>The panel is about the chosen default, not about setting up a first provider.</summary>
    public bool ShowDefaultProblem => NeedsProvider && !IsCheckingProviders && DefaultProblem is not null;

    public string? DefaultProblemText => DefaultProblem;

    /// <summary>No default is chosen: the panel offers every provider.</summary>
    public bool ShowProviderChoice => NeedsProvider && !IsCheckingProviders && !ShowDefaultProblem;

    /// <summary>ChatGPT's sign-in is offered to someone choosing a provider, or whose default it is - never as the fix for another one.</summary>
    public bool ShowChatGptSignIn => ShowProviderChoice || ShowDefaultProblem && ChosenDefault is { IsChatGpt: true };

    /// <summary>What to do when a request needs a provider and none may take it.</summary>
    internal string NoProviderText
    {
        get
        {
            if (DefaultProblem is { } problem)
            {
                return problem + (ChosenDefault is { IsChecking: true } ? " Try again in a moment." : " Check it in Settings › Providers, then ask again.");
            }

            return IsCheckingProviders ? "DashyNMS is still checking your providers. Try again in a moment." : "Add a provider in Settings, then ask again.";
        }
    }

    /// <summary>Which provider takes new chats and dashboard requests in the default's place, and why; null when the default does.</summary>
    internal string? FallbackText => DefaultProblem is { } problem && DefaultModel(null) is { } model
        ? $"{problem} {ProviderName(model.Provider)} answers instead."
        : null;

    /// <summary>An empty chat says why it isn't on the default; one with messages already shows who answered.</summary>
    private string? DefaultNote()
    {
        if (Messages.Count > 0 || PrefersLocal || DefaultProblem is not { } problem) return null;
        return Composer.SelectedModel is { } model && model.Provider != ChosenDefault?.Id && IsReady(model.Provider)
            ? $"{problem} {ProviderName(model.Provider)} answers this chat instead."
            : problem;
    }

    /// <summary>Who takes new chats and dashboard requests may have changed.</summary>
    internal event EventHandler? DefaultChanged;

    private void RaiseDefault()
    {
        OnPropertyChanged(nameof(IsCheckingProviders));
        OnPropertyChanged(nameof(CheckingProvidersText));
        OnPropertyChanged(nameof(ShowDefaultProblem));
        OnPropertyChanged(nameof(DefaultProblemText));
        OnPropertyChanged(nameof(ShowProviderChoice));
        OnPropertyChanged(nameof(ShowChatGptSignIn));
        Composer.RaiseModelNote();
        DefaultChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ChatGPT lists its models only after it's ready; an agent has them by then.</summary>
    private static bool IsLoadingModels(IntelligenceProviderViewModel provider) => provider.IsChatGpt && provider.Models.Count == 0;

    /// <summary>The model a chat on <paramref name="provider"/> starts with, or null while it can't answer or shows none.</summary>
    private IntelligenceModelOption? StartingModel(string provider)
    {
        if (Providers.FirstOrDefault(p => p.Id == provider && IsReady(p.Id)) is not { } found) return null;
        var preferred = found.IsChatGpt ? _settings.Current.IntelligenceModel : ProviderSettings(found.Id)?.Model;
        var models = found.VisibleModels;
        return models.FirstOrDefault(m => m.Id == preferred) ?? models.FirstOrDefault();
    }

    /// <summary>
    /// The model a chat starts with on <paramref name="provider"/>: the one
    /// chosen in Settings, else the first listed. Null provider picks the
    /// default provider, or the first that can answer - except in place of the
    /// local model (#318): choosing that is choosing where the data goes, so
    /// nothing hosted ever stands in for it.
    /// </summary>
    internal IntelligenceModelOption? DefaultModel(string? provider)
    {
        if (provider is not null) return StartingModel(provider);
        var wanted = RouteFor(_settings.Current.IntelligenceProvider);
        if (StartingModel(wanted) is { } chosen) return chosen;

        // Ready, but still listing its models or with all of them hidden: that's for the user to put right,
        // not a reason to send the question to another provider.
        if (PrefersLocal || IsReady(wanted)) return null;
        return Providers.Select(p => StartingModel(p.Id)).FirstOrDefault(model => model is not null);
    }

    /// <summary>
    /// Moves an empty chat nobody has used to where a new one would start: it
    /// may have been opened before the default was ready. One with a draft,
    /// something to ask about or a model picked for it stays.
    /// </summary>
    private void FollowDefault()
    {
        if (_isBusy || Chats is null || Chats.IsInUse || !IsBlank || Chats.SelectedChat is not { Data.IsRenamed: false }) return;
        if (DefaultModel(null) is { } model && model.Provider != Composer.SelectedModel?.Provider) StartOnDefault();
    }

    private bool IsBlank => Messages.Count == 0 && string.IsNullOrWhiteSpace(Composer.Question)
        && Composer.Attachments.Count == 0 && Context.Spotlight.Count == 0;

    /// <summary>Puts the open, empty chat on the default provider and model.</summary>
    private void StartOnDefault()
    {
        if (DefaultModel(null) is { } model)
        {
            Composer.Restore(model, DefaultEffort(model.Provider));
            OnModelChanged();
        }
        else if (RouteFor(_settings.Current.IntelligenceProvider) is var wanted && (PrefersLocal || IsReady(wanted)))
        {
            // The local model isn't there, or the default is ready but shows no models: an empty chat waits
            // for it rather than keep another provider's model.
            _chatProvider = wanted;
            _providerSession = null;
            Composer.Restore(null, null);
            if (Chats.SelectedChat is { } waiting) waiting.Data.Model = null;
            Chats.MoveSelected();
            OnPropertyChanged(nameof(ChatProvider));
        }
    }
}
