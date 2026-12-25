using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;

namespace DesktopNMS.ViewModels;

public sealed partial class IntelligenceViewModel
{
    private bool _isOpeningObject;
    public string? ObjectServer => _session.Connection?.WebRoot.AbsoluteUri.TrimEnd('/');
    public string? ObjectChatScope => ((IIntelligenceChatHost)this).ChatScope;
    public bool CanStartObjectChat => _settings.Current.IntelligenceEnabled && !IsBusy && !_isOpeningObject;

    /// <summary>Offered only while something can answer (#331).</summary>
    public bool ShowObjectActions => _settings.Current.IntelligenceEnabled && HasReadyProvider;

    /// <summary>The open chat's name while it has something to add to - a conversation, a question being written, or things to ask about; null for an empty one, where a new chat is the same.</summary>
    public string? ObjectChatTitle => Messages.Count > 0 || Composer.HasChips || !string.IsNullOrWhiteSpace(Composer.Question) ? Chats.SelectedChat?.Title : null;

    public IntelligenceChatRequest? ObjectRequest(object? value, string? sourceServer)
    {
        if (sourceServer is null || IntelligenceObjectTargets.Subject(value) is not { } subject || subject is { Target: null, Attachment: null }) return null;

        // Backups aren't offered while Settings keeps Unimus from Intelligence; the device around them still is.
        if (IntelligenceObjectTargets.IsConfiguration(subject) && _settings.Current.IntelligenceConfigText == AppSettings.IntelligenceConfigTextOff) return null;
        return new(subject.Target, sourceServer, ObjectChatScope) { Attachment = subject.Attachment };
    }

    /// <summary>
    /// The server is the same and the account the request was made under is
    /// still signed in. It needn't be where new chats start any more: the
    /// default can become ready while the menu is open (#829).
    /// </summary>
    private bool MatchesCurrentScope(IntelligenceChatRequest request)
        => ((IIntelligenceChatHost)this).ChatScopes.Values.Any(scope => request.Matches(ObjectServer, scope));

    /// <summary>
    /// Opens a chat about something on screen (#331). Nothing is sent: the thing
    /// becomes a chip on the question box, with questions to pick from.
    /// </summary>
    /// <param name="currentChat">Adds it to the open chat instead of starting one.</param>
    /// <param name="draft">A question to put in the box, ready to send.</param>
    public async Task StartObjectChatAsync(IntelligenceChatRequest request, bool currentChat = false, string? draft = null)
    {
        if (!CanStartObjectChat) return;
        if (!HasReadyProvider) { ErrorText = NoProviderText; return; }
        if (!MatchesCurrentScope(request)) { ErrorText = "This object belongs to a different server or sign-in. Open it again on the current network."; return; }
        var chat = Chats.SelectedChat;
        SetOpeningObject(true);
        try
        {
            SpotlightOption? target = null;
            if (request.Target is { } wanted)
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                target = await Context.ResolveObjectAsync(wanted, cancel.Token);
                if (!MatchesCurrentScope(request) || !_settings.Current.IntelligenceEnabled || IsBusy) return;
                if (target is null) { ErrorText = "This object is no longer available to this account. Your current chat has been kept."; return; }
            }

            Chats.EnsureScope();
            if (currentChat)
            {
                // Another chat was opened while the object was being checked: it isn't the one that was named.
                if (!ReferenceEquals(chat, Chats.SelectedChat)) return;

                // No room: nothing is added, and no question is offered about something that isn't there.
                if (request.Attachment is { } wantedAttachment && !Composer.CanAttach(wantedAttachment))
                {
                    ErrorText = $"A question can carry {IntelligenceAttachment.MaxPerQuestion} attachments. Remove one and try again.";
                    return;
                }

                if (target is not null && !Context.AddSpotlight(target)) { ErrorText = "Spotlight is full. Remove an object and try again."; return; }
            }
            else
            {
                Chats.NewChat(force: true);
                if (target is not null) Context.AddSpotlight(target, replace: true);
                else Context.ClearSpotlightCommand.Execute(null);
            }

            ErrorText = null;
            if (request.Attachment is { } attachment) Composer.Attach(attachment);

            if (draft is not null && string.IsNullOrWhiteSpace(Composer.Question)) Composer.Question = draft;
            Composer.OfferQuestions(IntelligenceSubjectQuestions.For(new(target, request.Attachment)));
            Chats.SaveActive();
            QuestionFocusRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText = "Couldn't check access to this object. Your current chat has been kept; try again when the network is available.";
        }
        finally { SetOpeningObject(false); }
    }

    private bool CanAskSubjectQuestion(object? parameter) => parameter is string question && Composer.ShowSubjectQuestions
        && Composer.SubjectQuestions.Contains(question) && _consentGiven && !_isBusy
        && Composer.SelectedModel is { } model && IsReady(model.Provider);

    private void RefreshChips() => Composer.ShowChips(Context.Spotlight);

    private void RemoveChip(object? parameter)
    {
        if (_isBusy || parameter is not IntelligenceContextChip chip) return;
        if (chip.Source is SpotlightOption option) Context.RemoveSpotlightCommand.Execute(option);
        else if (chip.Source is IntelligenceAttachment attachment) Composer.Attachments.Remove(attachment);

        // The questions were about what was just added; without it they'd ask about nothing.
        Composer.OfferQuestions(Array.Empty<string>());
    }

    private void SetOpeningObject(bool value)
    {
        _isOpeningObject = value;
        OnPropertyChanged(nameof(CanStartObjectChat));
    }

    public async Task SpotlightReferenceAsync(IntelligenceMessageViewModel message, IntelligenceInlineReference reference, bool replace)
    {
        if (!CanStartObjectChat || !Messages.Contains(message) || message.SpotlightTarget(reference) is not { } candidate
            || ObjectServer is not { } server || ObjectChatScope is null) return;
        var request = new IntelligenceChatRequest(candidate, server, ObjectChatScope);
        var chat = Chats.SelectedChat;
        SetOpeningObject(true);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var target = await Context.ResolveObjectAsync(candidate, cancel.Token);
            if (!MatchesCurrentScope(request) || Chats.SelectedChat != chat || !Messages.Contains(message)
                || IsBusy || !_settings.Current.IntelligenceEnabled) return;
            if (target is null) { ErrorText = "This object is no longer available to this account. Your Spotlight has been kept."; return; }
            if (!Context.AddSpotlight(target, replace)) { ErrorText = "Spotlight is full. Remove an object or choose Spotlight only this object."; return; }
            Chats.SaveActive();
            IsSidebarOpen = true;
            ErrorText = null;
            QuestionFocusRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText = "Couldn't check access to this object. Your Spotlight has been kept; try again when the network is available.";
        }
        finally { SetOpeningObject(false); }
    }
}

public sealed record IntelligenceReferenceAction(IntelligenceInlineReference Reference, bool Replace);
