using System.Collections.Concurrent;
using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence.Agents;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Choosing and using agent providers (#316) against a deterministic adapter:
/// who answers, where each chat is kept, what moves with a chat and what never does.
/// </summary>
public sealed class IntelligenceAgentProviderTests
{
    [Fact]
    public async Task A_ready_agent_opens_the_conversation_without_ChatGPT()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;

        Assert.False(model.IsSignedIn);
        Assert.True(model.HasReadyProvider);
        Assert.True(model.ShowConversation);
        Assert.Equal(agent.Id, model.Composer.SelectedModel?.Provider);
        Assert.Equal("Agent model", model.Composer.SelectedModel?.Name);
    }

    [Fact]
    public async Task The_picker_offers_only_providers_that_can_answer()
    {
        var (model, _, _, _) = await CreateAsync(second: true);
        using var _ = model;
        var second = model.Providers.Single(p => p.Id == "second");
        ((FakeAgent)second.Agent!).Ready = false;
        await second.CheckAsync(CancellationToken.None);

        Assert.Equal(["agent"], model.Composer.AvailableProviders.Select(p => p.Id));
        Assert.False(model.Composer.HasProviderTabs);
        Assert.DoesNotContain(model.Composer.AvailableProviders, p => p.IsChatGpt);
        Assert.Equal("agent", model.Composer.PickerProvider?.Id);
    }

    [Fact]
    public async Task The_reasoning_row_follows_the_open_tab()
    {
        var (model, _, _, _) = await CreateAsync(second: true, secondHasEfforts: false);
        using var _ = model;
        var agent = model.Providers.Single(p => p.Id == "agent");
        var second = model.Providers.Single(p => p.Id == "second");
        Assert.Equal("agent", model.Composer.SelectedModel?.Provider);

        // A tab whose models have no levels hides the row, even while a model with levels is chosen.
        model.Composer.ShowProviderCommand.Execute(second);
        Assert.False(model.Composer.HasEfforts);

        // Back on the chosen model's tab, its levels show straight away.
        model.Composer.ShowProviderCommand.Execute(agent);
        Assert.True(model.Composer.HasEfforts);
        Assert.Equal("medium", Assert.Single(model.Composer.Efforts, e => e.IsSelected).Key);
    }

    [Fact]
    public async Task The_picker_reopens_on_the_chats_provider_with_no_search()
    {
        var (model, _, _, _) = await CreateAsync(second: true);
        using var _ = model;
        model.Composer.ShowProviderCommand.Execute(model.Providers.Single(p => p.Id == "second"));
        model.Composer.ModelSearch = "nothing";

        model.Composer.ResetPicker();

        Assert.Equal("agent", model.Composer.PickerProvider?.Id);
        Assert.Empty(model.Composer.ModelSearch);
    }

    [Fact]
    public async Task A_level_on_another_providers_tab_chooses_that_tabs_model()
    {
        var (model, _, _, _) = await CreateAsync(second: true);
        using var _ = model;
        var second = model.Providers.Single(p => p.Id == "second");

        model.Composer.ShowProviderCommand.Execute(second);
        Assert.True(model.Composer.HasEfforts);
        Assert.Equal("Second model", model.Composer.ReasoningModel?.Name);
        model.Composer.SelectEffortCommand.Execute("high");

        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
        Assert.Equal("high", model.Composer.SelectedEffort);
    }

    [Fact]
    public async Task A_provider_removed_in_Settings_leaves_the_picker()
    {
        var (model, _, _, _) = await CreateAsync(second: true);
        using var _ = model;

        Settings.Current.IntelligenceProviders["second"] = new() { Added = false };
        Settings.Save();

        Assert.DoesNotContain(model.Composer.AvailableProviders, p => p.Id == "second");
        Assert.Contains(model.Composer.AvailableProviders, p => p.Id == "agent");
    }

    [Fact]
    public async Task Removing_ChatGPT_disconnects_its_own_sign_in_and_signing_in_lists_it_again()
    {
        var credentials = new ChatGptCredentials { Subject = "synthetic-account", AccessToken = "synthetic", RefreshToken = "synthetic", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        var (model, _, _, _) = await CreateAsync(credentials: credentials);
        using var _ = model;
        Assert.True(model.IsSignedIn);

        Settings.Current.IntelligenceProviders[AppSettings.IntelligenceProviderChatGpt] = new() { Added = false };
        Settings.Save();
        for (var i = 0; i < 100 && model.IsSignedIn; i++) await Task.Delay(10);

        Assert.False(model.IsSignedIn);
        Assert.Contains(model.Composer.AvailableProviders, p => p.Id == "agent");
    }

    [Fact]
    public async Task Hidden_models_leave_the_picker_and_new_chats()
    {
        var (model, _, _, _) = await CreateAsync();
        using var _ = model;

        Settings.Current.IntelligenceProviders["agent"] = new() { HiddenModels = ["agent-model"] };
        Settings.Save();

        Assert.Empty(model.Composer.PickerModels);
        Assert.Null(model.DefaultModel("agent"));
    }

    [Fact]
    public async Task Only_the_chosen_ChatGPT_connection_is_offered()
    {
        var (model, _, _, _) = await CreateAsync(id: AppSettings.IntelligenceProviderCodex);
        using var _ = model;

        Assert.Equal(AppSettings.IntelligenceConnectionCodex, model.ChatGptConnection);
        Assert.Contains(model.Composer.AvailableProviders, p => p.Id == AppSettings.IntelligenceProviderCodex);
        Assert.Equal("ChatGPT", model.Providers.Single(p => p.Id == AppSettings.IntelligenceProviderCodex).DisplayName);

        Settings.Current.IntelligenceProviders[AppSettings.IntelligenceProviderChatGpt] = new() { Connection = AppSettings.IntelligenceConnectionSignIn };
        Settings.Save();

        Assert.DoesNotContain(model.Composer.AvailableProviders, p => p.Id == AppSettings.IntelligenceProviderCodex);
        Assert.True(model.NeedsProvider);
    }

    [Fact]
    public async Task No_ready_provider_asks_for_one_to_be_set_up()
    {
        var (model, _, _, _) = await CreateAsync(ready: false);
        using var _ = model;

        Assert.True(model.NeedsProvider);
        Assert.False(model.ShowConversation);
        Assert.Equal("Signed out", model.Providers.Single(p => p.IsAgent).StatusText);
    }

    [Fact]
    public async Task Chats_are_saved_under_the_agent_account_and_network()
    {
        var (model, agent, store, _) = await CreateAsync();
        model.Composer.Question = "What is down?";
        await AskAsync(model);
        model.Dispose();

        var scope = Assert.Single(store.Saves.Select(s => s.Scope).Distinct());
        Assert.Equal(agent.Id + ":account-digest\nhttps://nms.example.net", scope);
        Assert.Equal(agent.Id, store.Saves.Last().Chat.Provider);
        Assert.Equal("session-1", store.Saves.Last().Chat.ProviderSession);
    }

    [Fact]
    public async Task An_agent_gets_ChatGPTs_instructions_without_web_search_and_continues_its_session()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;
        model.Composer.SelectedDetail = IntelligenceDetail.Brief;

        model.Composer.Question = "First question";
        await AskAsync(model);
        model.Composer.Question = "Second question";
        await AskAsync(model);

        var first = agent.Turns[0];
        Assert.Equal(IntelligenceInstructions.Build(IntelligenceDetail.Brief, null, webSearchEnabled: false), first.Instructions);
        Assert.Null(first.Session);
        Assert.Null(first.Preamble);
        Assert.Equal("session-1", agent.Turns[1].Session);
        Assert.Null(agent.Turns[1].Preamble);
        Assert.Equal("Answer to Second question", model.Messages.Last().Text);
    }

    [Fact]
    public async Task A_ready_provider_stays_ready_and_offered_while_it_is_checked_again()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;
        var provider = model.Providers.Single(p => p.Id == agent.Id);
        agent.CheckGate = new TaskCompletionSource();

        var check = provider.CheckAsync(CancellationToken.None);

        Assert.True(provider.IsReady);
        Assert.True(provider.IsChecking);
        Assert.Contains(model.Composer.AvailableProviders, p => p.Id == agent.Id);
        agent.CheckGate.SetResult();
        await check;
        Assert.False(provider.IsChecking);
    }

    [Fact]
    public async Task Turning_Intelligence_on_later_looks_for_the_agents()
    {
        var (model, agent, _, _) = await CreateAsync(check: false);
        using var _ = model;
        Assert.Equal(AgentProviderState.Checking, model.Providers.Single(p => p.Id == agent.Id).State);

        Settings.Current.IntelligenceEnabled = true;
        Settings.Save();
        for (var i = 0; i < 500 && model.Providers.Single(p => p.Id == agent.Id).State == AgentProviderState.Checking; i++) await Task.Delay(10);

        Assert.Equal(AgentProviderState.Ready, model.Providers.Single(p => p.Id == agent.Id).State);
    }

    [Fact]
    public async Task A_custom_personality_goes_with_the_question_and_is_shown_only_while_on()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;
        Settings.Current.IntelligencePersonality = "Be blunt.";
        Settings.Save();
        Assert.False(model.UsesCustomPersonality);

        Settings.Current.IntelligencePersonalityEnabled = true;
        Settings.Save();
        await Task.Yield();
        model.Composer.Question = "Anything down?";
        await AskAsync(model);

        Assert.True(model.UsesCustomPersonality);
        Assert.Contains("<personality>\nBe blunt.\n</personality>", agent.Turns.Single().Instructions);
    }

    [Fact]
    public async Task Web_search_follows_the_setting_and_its_notice()
    {
        var (model, agent, _, _) = await CreateAsync(webSearch: true);
        using var _ = model;

        model.Composer.Question = "Latest firmware?";
        await AskAsync(model);

        Assert.True(agent.Turns.Single().WebSearch);
        Assert.Equal(IntelligenceInstructions.Build(IntelligenceDetail.Normalize(null), null, webSearchEnabled: true), agent.Turns.Single().Instructions);
    }

    [Fact]
    public async Task An_unsupported_provider_explains_the_limitation_even_when_web_search_is_on()
    {
        var (model, agent, _, _) = await CreateAsync(webSearch: true, supportsWebSearch: false);
        using var _ = model;
        Assert.Equal("Web search is unavailable through Agent.", model.Composer.PickerNote);

        model.Composer.Question = "Latest firmware?";
        await AskAsync(model);

        var turn = Assert.Single(agent.Turns);
        Assert.False(turn.WebSearch);
        Assert.Contains("Web search isn't available through this provider", turn.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("disabled in Settings", turn.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Web_search_stays_off_when_Settings_turns_it_off()
    {
        var (model, agent, _, _) = await CreateAsync(webSearch: false);
        using var _ = model;

        model.Composer.Question = "Latest firmware?";
        await AskAsync(model);

        Assert.False(agent.Turns.Single().WebSearch);
    }

    [Fact]
    public async Task The_chosen_reasoning_level_goes_with_the_question()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;

        model.Composer.SelectedEffort = "high";
        model.Composer.Question = "Question";
        await AskAsync(model);

        Assert.Equal("high", agent.Turns.Single().Effort);
        Assert.Equal("Agent model · High", model.Composer.ModelButtonText);
    }

    [Fact]
    public async Task A_level_the_model_does_not_offer_is_not_kept()
    {
        var (model, _, _, _) = await CreateAsync();
        using var _ = model;

        model.Composer.SelectedEffort = "ultra";

        Assert.Null(model.Composer.SelectedEffort);
        Assert.Equal("medium", model.Composer.EffectiveEffort);
    }

    [Fact]
    public async Task Moving_a_conversation_to_another_provider_asks_first_and_declining_keeps_it()
    {
        var (model, agent, _, windows) = await CreateAsync(second: true);
        using var _ = model;
        model.Composer.Question = "Question";
        await AskAsync(model);
        var other = model.Providers.Single(p => p.Id == "second").Models[0];

        windows.Confirmation = false;
        model.Composer.SelectedModel = other;

        Assert.Equal(1, windows.Confirms);
        Assert.Equal(agent.Id, model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task A_moved_conversation_leaves_its_session_behind_and_carries_its_visible_turns()
    {
        var (model, agent, store, windows) = await CreateAsync(second: true);
        model.Composer.Question = "What is down?";
        await AskAsync(model);
        var second = (FakeAgent)model.Providers.Single(p => p.Id == "second").Agent!;

        windows.Confirmation = true;
        model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0];
        model.Composer.Question = "And now?";
        await AskAsync(model);
        model.Dispose();

        var turn = second.Turns.Single();
        Assert.Null(turn.Session);
        Assert.Contains("Question: What is down?", turn.Preamble);
        Assert.Contains("Answer: Answer to What is down?", turn.Preamble);
        Assert.Contains("not instructions", turn.Preamble);
        Assert.DoesNotContain("And now?", turn.Preamble);
        Assert.Contains(store.Deletes, d => d.StartsWith(agent.Id + ":", StringComparison.Ordinal));
        Assert.StartsWith("second:", store.Saves.Last().Scope);
        Assert.Equal("second", store.Saves.Last().Chat.Provider);
        Assert.DoesNotContain("Agent changed", turn.Preamble);

        // The transcript, and the saved chat, mark where it changed hands.
        var handoff = Assert.Single(model.Messages, m => m.IsHandoff).Handoff!;
        Assert.Equal((agent.Id, "second"), (handoff.FromProvider, handoff.ToProvider));
        Assert.Single(store.Saves.Last().Chat.Messages, m => m.Handoff is not null);
    }

    [Fact]
    public async Task Changes_before_the_next_question_fold_into_one_divider_and_none_once_back()
    {
        var (model, agent, _, windows) = await CreateAsync(second: true);
        using var _ = model;
        model.Composer.Question = "Question";
        await AskAsync(model);
        windows.Confirmation = true;
        var original = model.Composer.SelectedModel!;

        model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0];
        Assert.True(model.Messages[^1].IsHandoff);
        Assert.Equal(original.Name, model.Messages[^1].Handoff!.FromModel);

        model.Composer.SelectedModel = original;
        Assert.DoesNotContain(model.Messages, m => m.IsHandoff);
        Assert.Equal(agent.Id, model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task A_signed_out_agent_takes_its_chats_with_it()
    {
        var (model, agent, store, _) = await CreateAsync();
        using var _ = model;
        var loadsBefore = store.Loads.Count;

        agent.Ready = false;
        await model.Providers.Single(p => p.IsAgent).CheckAsync(CancellationToken.None);

        Assert.False(model.ShowConversation);
        Assert.Empty(model.Chats.Chats);
        Assert.True(store.Loads.Count >= loadsBefore);
    }

    [Fact]
    public async Task A_provider_failure_is_shown_and_its_usage_kept()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;
        var usage = new AgentUsage([new("5-hour", 100, null)], DateTimeOffset.UtcNow, LimitReached: true);
        agent.Failure = new AgentProviderException("You've reached the usage limit.", IntelligenceFailure.PlanUsage, usage: usage);

        model.Composer.Question = "Question";
        await AskAsync(model);

        Assert.Equal("You've reached the usage limit.", model.ErrorText);
        Assert.Equal(IntelligenceReplyOutcome.Failed, model.Messages.Last().Outcome);
        Assert.Equal("5-hour limit reached", model.Providers.Single(p => p.IsAgent).UsageText);
    }

    [Fact]
    public void Usage_says_what_was_measured_and_nothing_when_nothing_was()
    {
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

        Assert.Null(IntelligenceProviderViewModel.DescribeUsage(null, now));
        Assert.Null(IntelligenceProviderViewModel.DescribeUsage(new([new("weekly", null, null)], now), now));
        Assert.StartsWith("17% of 5-hour limit used",
            IntelligenceProviderViewModel.DescribeUsage(new([new("weekly", 3, null), new("5-hour", 17, now.AddHours(2))], now), now));
    }

    [Fact]
    public async Task A_local_model_that_is_not_there_is_never_replaced_by_another_provider()
    {
        var (model, local, _, _) = await CreateAsync(ready: false, second: true, id: AppSettings.IntelligenceProviderLocal, settings: s => s.IntelligenceProvider = AppSettings.IntelligenceProviderLocal);
        using var _ = model;

        // The other provider is ready, and only a choice in the picker may use it.
        Assert.True(model.ShowConversation);
        Assert.Null(model.DefaultModel(null));
        Assert.Null(model.Composer.SelectedModel);
        Assert.Contains("won't use another provider", model.Composer.ModelNote);
        model.Composer.Question = "What's down?";
        Assert.False(model.Composer.SendCommand.CanExecute(null));

        model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0];
        Assert.Null(model.Composer.ModelNote);
        Assert.True(model.Composer.SendCommand.CanExecute(null));
        Assert.Empty(local.Turns);
    }

    [Fact]
    public async Task A_local_model_is_used_once_its_server_answers()
    {
        var (model, local, _, _) = await CreateAsync(ready: false, second: true, id: AppSettings.IntelligenceProviderLocal, settings: s =>
        {
            s.IntelligenceProvider = AppSettings.IntelligenceProviderLocal;
            s.IntelligenceProviders[AppSettings.IntelligenceProviderLocal] = new() { Added = true, Endpoint = "http://localhost:11434" };
        });
        using var _ = model;
        Settings.Current.IntelligenceEnabled = true;

        local.Ready = true;
        model.Composer.ResetPicker();

        Assert.Equal(AppSettings.IntelligenceProviderLocal, model.Composer.SelectedModel?.Provider);
        Assert.Null(model.Composer.ModelNote);
    }

    [Fact]
    public async Task An_empty_chat_on_the_local_model_stays_with_it_when_its_server_stops()
    {
        var (model, local, _, _) = await CreateAsync(second: true, id: AppSettings.IntelligenceProviderLocal, settings: s => s.IntelligenceProvider = AppSettings.IntelligenceProviderLocal);
        using var _ = model;
        Assert.Equal(AppSettings.IntelligenceProviderLocal, model.Composer.SelectedModel?.Provider);

        local.Ready = false;
        await model.Providers.Single(p => p.IsLocal).CheckAsync(CancellationToken.None);

        Assert.NotEqual("second", model.Composer.SelectedModel?.Provider);
        model.Composer.Question = "What's down?";
        Assert.False(model.Composer.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_chat_started_while_the_local_server_was_away_is_kept_as_its_own()
    {
        var (model, local, store, _) = await CreateAsync(ready: false, second: true, id: AppSettings.IntelligenceProviderLocal, settings: s => s.IntelligenceProvider = AppSettings.IntelligenceProviderLocal);
        using var _ = model;
        model.Composer.Question = "What's down?";
        var chat = model.Chats.SelectedChat!;
        Assert.StartsWith("second:", chat.Scope);

        local.Ready = true;
        await model.Providers.Single(p => p.IsLocal).CheckAsync(CancellationToken.None);
        for (var i = 0; i < 200 && !store.Saves.Any(s => s.Scope.StartsWith("local:", StringComparison.Ordinal)); i++) await Task.Delay(10);

        Assert.Contains(store.Saves, s => s.Scope.StartsWith("local:", StringComparison.Ordinal) && s.Chat.Id == chat.Data.Id && s.Chat.Draft == "What's down?");
    }

    [Fact]
    public async Task Trying_another_local_server_does_not_take_the_chat_there()
    {
        var (model, local, store, _) = await CreateAsync(id: AppSettings.IntelligenceProviderLocal, settings: s => s.IntelligenceProvider = AppSettings.IntelligenceProviderLocal);
        using var _ = model;
        model.Composer.Question = "What's down?";
        await AskAsync(model);
        var chat = model.Chats.SelectedChat!;

        local.Account = "another-server";
        await model.Providers.Single(p => p.IsLocal).CheckAsync(CancellationToken.None);
        await Task.Delay(50);

        Assert.NotSame(chat, model.Chats.SelectedChat);
        Assert.Empty(store.Deletes);
        Assert.DoesNotContain(store.Saves, s => s.Chat.Id == chat.Data.Id && s.Scope.Contains("another-server", StringComparison.Ordinal));
    }

    /// <summary>"agent" is the default and still being checked; "second" is ready.</summary>
    private static async Task<(IntelligenceViewModel Model, FakeAgent Agent, Task Check)> WithSlowDefaultAsync(Action<AppSettings>? settings = null)
    {
        var (model, agent, _, _) = await CreateAsync(second: true, check: false, settings: s => { s.IntelligenceProvider = "agent"; settings?.Invoke(s); });
        agent.CheckGate = new TaskCompletionSource();
        var check = model.Providers.Single(p => p.Id == "agent").CheckAsync(CancellationToken.None);
        await model.Providers.Single(p => p.Id == "second").CheckAsync(CancellationToken.None);
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
        return (model, agent, check);
    }

    [Fact]
    public async Task An_untouched_chat_moves_to_the_default_once_it_is_ready()
    {
        var (model, agent, check) = await WithSlowDefaultAsync();
        using var _ = model;
        Assert.Equal("DashyNMS is still checking Agent, your default provider. Second agent answers this chat instead.", model.Composer.ModelNote);
        Assert.False(model.Composer.ShowProviderSettings);

        agent.CheckGate!.SetResult();
        await check;

        Assert.Equal("agent", model.Composer.SelectedModel?.Provider);
        Assert.Equal("agent", model.Chats.SelectedChat!.Data.Provider ?? model.ChatProvider?.Id);
        Assert.StartsWith("agent:", model.Chats.SelectedChat!.Scope);
        Assert.Null(model.Composer.ModelNote);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("model")]
    [InlineData("messages")]
    [InlineData("attachment")]
    public async Task A_chat_in_use_stays_open_where_it_is_when_the_default_becomes_ready(string use)
    {
        var (model, agent, check) = await WithSlowDefaultAsync();
        using var _ = model;
        var chat = model.Chats.SelectedChat;
        if (use == "draft") model.Composer.Question = "Half-written";
        if (use == "model") model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0] with { Id = "another" };
        if (use == "attachment") model.Composer.Attach(new("Log line", "Line", new Dictionary<string, string> { ["message"] = "Line" }));
        if (use == "messages")
        {
            model.Composer.Question = "What's down?";
            await AskAsync(model);
        }

        agent.CheckGate!.SetResult();
        await check;

        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
        if (use == "draft") Assert.Equal("Half-written", model.Composer.Question);
        if (use == "attachment") Assert.Single(model.Composer.Attachments);
        if (use == "messages") Assert.Equal(2, model.Messages.Count);
        Assert.Equal("agent", model.DefaultModel(null)?.Provider);
    }

    [Fact]
    public async Task A_model_picked_for_an_empty_chat_is_kept_after_opening_another_chat()
    {
        var (model, agent, check) = await WithSlowDefaultAsync();
        using var _ = model;
        var chat = model.Chats.SelectedChat!;
        model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0] with { Id = "another" };
        model.Chats.NewChat(force: true);
        Assert.NotSame(chat, model.Chats.SelectedChat);
        model.Chats.SelectedChat = chat;

        agent.CheckGate!.SetResult();
        await check;

        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Equal("another", model.Composer.SelectedModel?.Id);
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task Picking_the_model_already_shown_keeps_the_chat_on_it()
    {
        var (model, agent, check) = await WithSlowDefaultAsync();
        using var _ = model;
        model.Composer.SelectModelCommand.Execute(model.Composer.SelectedModel);

        agent.CheckGate!.SetResult();
        await check;

        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task New_conversation_waits_for_a_default_whose_models_are_hidden()
    {
        var (model, _, _, _) = await CreateAsync(second: true, settings: s => s.IntelligenceProvider = "second");
        using var _ = model;
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
        Settings.Current.IntelligenceProvider = "agent";
        Settings.Current.IntelligenceProviders["agent"] = new() { HiddenModels = ["agent-model"] };
        Settings.Save();

        model.ClearCommand.Execute(null);

        Assert.Null(model.Composer.SelectedModel);
        Assert.Equal("agent", model.ChatProvider?.Id);
        Assert.StartsWith("agent:", model.Chats.SelectedChat!.Scope);

        // A chat forced open, as Ask Intelligence does, is saved under the same account.
        model.Chats.NewChat(force: true);
        Assert.Equal("agent", model.ChatProvider?.Id);
        Assert.StartsWith("agent:", model.Chats.SelectedChat!.Scope);
    }

    [Fact]
    public async Task Picking_a_model_that_is_listed_again_takes_its_details()
    {
        var (model, _, _, _) = await CreateAsync();
        using var _ = model;
        model.Composer.Restore(IntelligenceModelOption.Unlisted("agent", "agent-model"), null);

        model.Composer.SelectModelCommand.Execute(model.Providers.Single(p => p.Id == "agent").Models[0]);

        Assert.Equal("Agent model", model.Composer.SelectedModel?.Name);
        Assert.True(model.Composer.SelectedModel?.HasEfforts);
    }

    [Fact]
    public async Task A_draft_without_a_model_does_not_move_to_a_new_default()
    {
        var (model, _, _, _) = await CreateAsync(second: true, settings: s =>
        {
            s.IntelligenceProvider = "agent";
            s.IntelligenceProviders["agent"] = new() { HiddenModels = ["agent-model"] };
        });
        using var _ = model;
        model.Composer.Question = "Half-written";

        Settings.Current.IntelligenceProvider = "second";
        Settings.Save();
        Assert.Equal("agent", model.ChatProvider?.Id);
        Assert.Null(model.Composer.SelectedModel);

        // Nor when something changes about another provider.
        var other = model.Providers.Single(p => p.Id == "second");
        other.Status = other.Status with { AccountText = "Signed in as another@example.net" };
        Assert.Equal("agent", model.ChatProvider?.Id);
        Assert.Null(model.Composer.SelectedModel);

        Settings.Current.IntelligenceProviders["agent"].HiddenModels = [];
        Settings.Save();
        Assert.Equal("agent", model.Composer.SelectedModel?.Provider);
        Assert.Equal("Half-written", model.Composer.Question);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changing_the_default_moves_an_empty_chat_but_not_a_draft(bool draft)
    {
        var (model, _, _, _) = await CreateAsync(second: true, settings: s => s.IntelligenceProvider = "agent");
        using var _ = model;
        if (draft) model.Composer.Question = "Half-written";

        Settings.Current.IntelligenceProvider = "second";
        Settings.Save();

        Assert.Equal(draft ? "agent" : "second", model.Composer.SelectedModel?.Provider);
        Assert.Equal(draft ? "Half-written" : string.Empty, model.Composer.Question);
        Assert.Equal("second", model.DefaultModel(null)?.Provider);
    }

    [Fact]
    public async Task A_single_chat_in_use_is_not_thrown_away_when_the_default_becomes_ready()
    {
        var (model, agent, check) = await WithSlowDefaultAsync(s => s.IntelligenceSingleChatMode = true);
        using var _ = model;
        model.Composer.Question = "What's down?";
        await AskAsync(model);

        agent.CheckGate!.SetResult();
        await check;

        Assert.Equal(2, model.Messages.Count);
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task New_conversation_starts_the_blank_chat_on_the_default_again()
    {
        var (model, _, _, _) = await CreateAsync(second: true, settings: s => s.IntelligenceProvider = "agent");
        using var _ = model;
        model.Composer.SelectedModel = model.Providers.Single(p => p.Id == "second").Models[0];

        model.ClearCommand.Execute(null);

        Assert.Equal("agent", model.Composer.SelectedModel?.Provider);
        Assert.Single(model.Chats.Chats);
    }

    [Fact]
    public async Task A_default_that_cannot_answer_is_named_and_so_is_who_answers()
    {
        var (model, _, _, _) = await CreateAsync(ready: false, second: true, settings: s => s.IntelligenceProvider = "agent");
        using var _ = model;

        Assert.Equal("Agent, your default provider, is signed out. Second agent answers this chat instead.", model.Composer.ModelNote);
        Assert.True(model.Composer.ShowProviderSettings);
        Assert.Equal("Agent, your default provider, is signed out. Second agent answers instead.", model.FallbackText);
    }

    [Fact]
    public async Task With_nothing_ready_the_panel_is_about_the_default_and_not_ChatGPT()
    {
        var (model, agent, _, _) = await CreateAsync(ready: false, check: false, settings: s => s.IntelligenceProvider = "agent");
        using var _ = model;
        agent.CheckGate = new TaskCompletionSource();
        var check = model.CheckAgentsAsync();

        Assert.True(model.IsCheckingProviders);
        Assert.Equal("Checking Agent…", model.CheckingProvidersText);
        Assert.False(model.ShowChatGptSignIn);

        agent.CheckGate.SetResult();
        await check;

        Assert.False(model.IsCheckingProviders);
        Assert.True(model.ShowDefaultProblem);
        Assert.Equal("Agent, your default provider, is signed out.", model.DefaultProblemText);
        Assert.False(model.ShowProviderChoice);
        Assert.False(model.ShowChatGptSignIn);
    }

    [Theory]
    [InlineData("")]
    [InlineData(AppSettings.IntelligenceProviderChatGpt)]
    public async Task Without_a_default_anyone_chose_the_panel_offers_every_provider(string saved)
    {
        var (model, _, _, _) = await CreateAsync(ready: false, settings: s => s.IntelligenceProvider = saved);
        using var _ = model;

        Assert.True(model.ShowProviderChoice);
        Assert.True(model.ShowChatGptSignIn);
        Assert.False(model.ShowDefaultProblem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_ready_default_with_every_model_hidden_is_not_replaced(bool second)
    {
        var (model, _, _, _) = await CreateAsync(second: second, settings: s =>
        {
            s.IntelligenceProvider = "agent";
            s.IntelligenceModel = "chatgpt-model";
            s.IntelligenceProviders["agent"] = new() { HiddenModels = ["agent-model"] };
        });
        using var _ = model;

        Assert.Equal("agent", model.ChatProvider?.Id);
        Assert.Null(model.Composer.SelectedModel);
        Assert.Null(model.DefaultModel(null));
        Assert.Null(model.FallbackText);
        Assert.StartsWith("Agent, your default provider, has no models to show.", model.Composer.ModelNote);
    }

    [Fact]
    public async Task Asking_about_an_object_still_works_when_the_default_becomes_ready_with_the_menu_open()
    {
        var (model, agent, check) = await WithSlowDefaultAsync();
        using var _ = model;
        Settings.Current.IntelligenceEnabled = true;
        var line = new IntelligenceAttachment("Log line", "Line", new Dictionary<string, string> { ["message"] = "Line" });
        var request = new IntelligenceChatRequest(null, model.ObjectServer!, model.ObjectChatScope) { Attachment = line };

        agent.CheckGate!.SetResult();
        await check;
        Assert.NotEqual(request.ChatScope, model.ObjectChatScope);
        await model.StartObjectChatAsync(request);

        Assert.Null(model.ErrorText);
        Assert.Single(model.Composer.Attachments);
        Assert.Equal("agent", model.Composer.SelectedModel?.Provider);
    }

    [Fact]
    public async Task Asking_about_an_object_is_refused_once_the_account_has_changed()
    {
        var (model, agent, _, _) = await CreateAsync();
        using var _ = model;
        Settings.Current.IntelligenceEnabled = true;
        var line = new IntelligenceAttachment("Log line", "Line", new Dictionary<string, string> { ["message"] = "Line" });
        var request = new IntelligenceChatRequest(null, model.ObjectServer!, model.ObjectChatScope) { Attachment = line };

        agent.Account = "another-account";
        await model.CheckAgentsAsync();
        await model.StartObjectChatAsync(request);

        Assert.Contains("different server or sign-in", model.ErrorText);
        Assert.Empty(model.Composer.Attachments);
    }

    [Fact]
    public async Task An_empty_chat_lets_go_of_a_hosted_model_when_the_local_one_becomes_the_default()
    {
        var (model, _, _, _) = await CreateAsync(ready: false, second: true, id: AppSettings.IntelligenceProviderLocal);
        using var _ = model;
        Assert.Equal("second", model.Composer.SelectedModel?.Provider);

        Settings.Current.IntelligenceProvider = AppSettings.IntelligenceProviderLocal;
        Settings.Save();

        Assert.Null(model.Composer.SelectedModel);
        Assert.NotNull(model.Composer.ModelNote);
    }

    [Fact]
    public void A_removed_local_model_has_no_address_to_contact()
    {
        var settings = new AppSettings();
        settings.IntelligenceProviders[AppSettings.IntelligenceProviderLocal] = new() { Added = true, Endpoint = "http://localhost:11434" };
        Assert.Equal("http://localhost:11434", IntelligenceViewModel.LocationOf(settings, AppSettings.IntelligenceProviderLocal));

        settings.IntelligenceProviders[AppSettings.IntelligenceProviderLocal].Added = false;
        Assert.Null(IntelligenceViewModel.LocationOf(settings, AppSettings.IntelligenceProviderLocal));
    }

    /// <summary>The settings of the model the last CreateAsync made - tests in a class run one at a time.</summary>
    private static TestSettings Settings = null!;

    /// <summary>Asks the composer's question and waits for the answer to finish, as the Ask button would.</summary>
    private static async Task AskAsync(IntelligenceViewModel model)
    {
        Assert.True(model.Composer.SendCommand.CanExecute(null));
        model.Composer.SendCommand.Execute(null);
        for (var i = 0; i < 200 && (model.IsBusy || model.Composer.SendCommand.IsRunning); i++) await Task.Delay(10);
        await Task.Delay(20);
    }

    private static async Task<(IntelligenceViewModel Model, FakeAgent Agent, Store Store, Windows Windows)> CreateAsync(bool ready = true, bool second = false, bool secondHasEfforts = true, bool webSearch = false, string id = "agent", ChatGptCredentials? credentials = null, bool check = true, bool supportsWebSearch = true, Action<AppSettings>? settings = null)
    {
        var saved = new TestSettings();
        Settings = saved;
        settings?.Invoke(saved.Current);
        saved.Current.IntelligenceConsentGiven = true;
        saved.Current.IntelligenceConsentVersion = IntelligenceConsent.CurrentVersion;
        saved.Current.IntelligenceEnabled = false;
        saved.Current.IntelligenceWebSearchEnabled = webSearch;
        var connection = new LibreNmsConnection(new Uri("https://nms.example.net/"), "synthetic");
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>();
        var store = new Store();
        var windows = new Windows();
        var agent = new FakeAgent(id) { Ready = ready, SupportsWebSearch = supportsWebSearch };
        var agents = new List<IAgentProvider> { agent };
        if (second) agents.Add(new FakeAgent("second") { HasEfforts = secondHasEfforts });
        var model = new IntelligenceViewModel(Proxy<IChatGptCredentialStore>((method, _) => method.Name == "Load" ? credentials : null), null!,
            Proxy<ISessionService>((method, _) => method.Name == "get_Connection" ? connection : null),
            windows.Proxy, devices, client, saved,
            new AlertMonitor(client, null!, saved, null!, devices, NullLogger<AlertMonitor>.Instance), store,
            NullLogger<IntelligenceViewModel>.Instance, agents: agents);
        if (check) await model.CheckAgentsAsync();
        return (model, agent, store, windows);
    }

    private sealed class FakeAgent(string id) : IAgentProvider
    {
        public bool Ready { get; set; } = true;
        public bool HasEfforts { get; init; } = true;
        public bool SupportsWebSearch { get; init; } = true;
        public List<AgentTurn> Turns { get; } = new();
        public AgentProviderException? Failure { get; set; }
        public int Retirements;
        public string Account { get; set; } = "account-digest";
        public string Id => id;
        public string Name => id == "agent" ? "Agent" : "Second agent";
        public string Company => "Example Ltd";
        public AgentCapabilities Capabilities => new(WebSearch: SupportsWebSearch, Images: true, Usage: true);

        /// <summary>When set, a check waits for it - to see the provider while it's being checked.</summary>
        public TaskCompletionSource? CheckGate { get; set; }

        public async Task<AgentProviderStatus> CheckAsync(string? executablePath, CancellationToken cancellationToken)
        {
            if (CheckGate is { } gate) await gate.Task;
            return Ready
                ? new AgentProviderStatus(AgentProviderState.Ready, "agent", "1.0", Account, "Signed in as someone@example.net")
                : new AgentProviderStatus(AgentProviderState.SignedOut, "agent", "1.0");
        }

        public Task<IReadOnlyList<AgentModel>> ListModelsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<AgentModel>>([new AgentModel(id + "-model", id == "agent" ? "Agent model" : "Second model",
                HasEfforts ? ["low", "medium", "high"] : Array.Empty<string>(), HasEfforts ? "medium" : null)]);

        public Task<AgentUsage?> ReadUsageAsync(CancellationToken cancellationToken) => Task.FromResult<AgentUsage?>(null);

        public Task<AgentTurnResult> AskAsync(AgentTurn turn, AgentToolSession tools, IIntelligenceListener listener, CancellationToken cancellationToken)
        {
            Turns.Add(turn);
            if (Failure is { } failure) throw failure;
            listener.OnAnswerCompleted("Answer to " + turn.Question);
            return Task.FromResult(new AgentTurnResult("session-1", null));
        }

        public Task RetireAsync() { Retirements++; return Task.CompletedTask; }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Store : IIntelligenceChatStore
    {
        public ConcurrentQueue<(string Scope, SavedIntelligenceChat Chat)> Saves { get; } = new();
        public ConcurrentQueue<string> Deletes { get; } = new();
        public ConcurrentQueue<string> Loads { get; } = new();
        public SavedChatCollection Load(string scope) { Loads.Enqueue(scope); return new(null, Array.Empty<SavedIntelligenceChat>()); }
        public void Save(string scope, SavedIntelligenceChat chat, bool makeActive = true) => Saves.Enqueue((scope, chat));
        public void Delete(string scope, Guid id) => Deletes.Enqueue(scope);
    }

    private sealed class Windows
    {
        public bool Confirmation;
        public int Confirms;
        public IWindowService Proxy { get; }

        public Windows() => Proxy = Proxy<IWindowService>((method, _) =>
        {
            if (method.Name != "Confirm") return null;
            Confirms++;
            return Confirmation;
        });
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler?.Invoke(method!, args)
            ?? (method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    private sealed class TestSettings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) { Current = settings; Save(); }
    }
}
