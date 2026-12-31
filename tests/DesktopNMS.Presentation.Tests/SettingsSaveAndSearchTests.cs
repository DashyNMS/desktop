using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Updates;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence.Agents;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #680: single Save / Revert model with unsaved-change
/// tracking, sidebar settings search with result jump, and explicit Saved /
/// Replace API token state on the Server page.
/// </summary>
public sealed class SettingsSaveAndSearchTests
{
    [Fact]
    public async Task Tracks_unsaved_changes_supports_revert_and_clears_after_save()
    {
        var store = new MemorySettingsStore(new AppSettings { PollIntervalSeconds = 60, TimeoutSeconds = 30 });
        var dialog = CreateDialog(store, connected: true);

        Assert.False(dialog.HasUnsavedChanges);
        Assert.Equal("All changes saved", dialog.UnsavedChangesText);
        Assert.False(dialog.SaveCommand.CanExecute(null));
        Assert.False(dialog.RevertCommand.CanExecute(null));

        // One change -> "1 unsaved change", Save and Revert enabled.
        dialog.PollIntervalSeconds = 120;
        Assert.True(dialog.HasUnsavedChanges);
        Assert.Equal(1, dialog.UnsavedChangeCount);
        Assert.Equal("1 unsaved change", dialog.UnsavedChangesText);
        Assert.True(dialog.SaveCommand.CanExecute(null));
        Assert.True(dialog.RevertCommand.CanExecute(null));

        // Second change -> "2 unsaved changes".
        dialog.TimeoutSeconds = 45;
        Assert.Equal(2, dialog.UnsavedChangeCount);
        Assert.Equal("2 unsaved changes", dialog.UnsavedChangesText);

        // Revert restores both values and clears dirty state.
        dialog.RevertCommand.Execute(null);
        Assert.Equal(60, dialog.PollIntervalSeconds);
        Assert.Equal(30, dialog.TimeoutSeconds);
        Assert.False(dialog.HasUnsavedChanges);
        Assert.Equal("All changes saved", dialog.UnsavedChangesText);

        // Edit again and Save -> persists to store and clears dirty state without closing.
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Applied += (_, _) => applied.TrySetResult();
        dialog.PollIntervalSeconds = 90;
        dialog.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(90, store.Current.PollIntervalSeconds);
        Assert.False(dialog.HasUnsavedChanges);
        Assert.Equal("All changes saved", dialog.UnsavedChangesText);
    }

    /// <summary>#870: how old a backup can be before the Backups page calls it overdue.</summary>
    [Fact]
    public async Task Backup_overdue_starts_at_a_week_and_is_saved()
    {
        var store = new MemorySettingsStore(new AppSettings());
        var dialog = CreateDialog(store, connected: true);
        Assert.Equal(7, dialog.BackupOverdueDays);

        // An emptied box keeps the last number.
        dialog.BackupOverdueDays = null;
        Assert.Equal(7, dialog.BackupOverdueDays);
        Assert.False(dialog.HasUnsavedChanges);

        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Applied += (_, _) => applied.TrySetResult();
        dialog.BackupOverdueDays = 14;
        Assert.Equal(1, dialog.UnsavedChangeCount);
        dialog.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(14, store.Current.BackupOverdueDays);
    }

    [Fact]
    public void Settings_search_filters_pages_and_jumps_to_result()
    {
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), connected: true);

        Assert.False(dialog.IsSearching);
        Assert.Empty(dialog.SearchResults);

        dialog.SearchQuery = "token api";
        Assert.True(dialog.IsSearching);
        var match = Assert.Single(dialog.SearchResults);
        Assert.Equal(SettingsSection.Server, match.Section);

        Assert.True(dialog.JumpToFirstSearchResult());
        Assert.Equal(SettingsSection.Server, dialog.SelectedSection);

        dialog.SearchQuery = "definitely-not-a-setting-xyz";
        Assert.True(dialog.HasNoSearchResults);
        Assert.False(dialog.JumpToFirstSearchResult());

        dialog.ClearSearchCommand.Execute(null);
        Assert.False(dialog.IsSearching);
        Assert.False(dialog.HasNoSearchResults);
    }

    [Fact]
    public void Server_token_shows_saved_state_until_replace_is_chosen()
    {
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), connected: true);

        Assert.True(dialog.HasSavedServerToken);
        Assert.Equal("Saved", dialog.ServerTokenStatusBadge);
        Assert.True(dialog.ShowSavedServerTokenState);

        var sessionOnly = CreateDialog(new MemorySettingsStore(new AppSettings { RememberToken = false }), connected: true);
        Assert.Equal("In use", sessionOnly.ServerTokenStatusBadge);
        Assert.False(dialog.ShowServerTokenInput);

        dialog.StartReplaceServerTokenCommand.Execute(null);
        Assert.False(dialog.ShowSavedServerTokenState);
        Assert.True(dialog.ShowServerTokenInput);

        dialog.ServerTokenInput = "new-token-value";
        Assert.True(dialog.HasUnsavedChanges);

        dialog.CancelReplaceServerTokenCommand.Execute(null);
        Assert.True(dialog.ShowSavedServerTokenState);
        Assert.False(dialog.ShowServerTokenInput);
        Assert.Equal(string.Empty, dialog.ServerTokenInput);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Changing_only_the_default_provider_can_be_reverted_saved_and_reloaded()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var store = new SettingsStore(NullLogger<SettingsStore>.Instance, path);
            store.Load();
            var dialog = await CreateCheckedDialog(store);

            // Unset (Core #161): shown as the first listed, without that counting as a change.
            Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.DefaultProvider);
            Assert.False(dialog.HasUnsavedChanges);

            dialog.DefaultProvider = AppSettings.IntelligenceProviderGemini;
            Assert.True(dialog.SaveCommand.CanExecute(null));
            Assert.Equal(1, dialog.UnsavedChangeCount);
            Assert.Equal(string.Empty, store.Current.IntelligenceProvider);

            dialog.RevertCommand.Execute(null);
            Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.DefaultProvider);
            Assert.False(dialog.HasUnsavedChanges);

            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Applied += (_, _) => applied.TrySetResult();
            dialog.DefaultProvider = AppSettings.IntelligenceProviderGemini;
            dialog.SaveCommand.Execute(null);
            await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(dialog.HasUnsavedChanges);
            Assert.Equal(AppSettings.IntelligenceProviderGemini, (await CreateCheckedDialog(store)).DefaultProvider);
            var restarted = new SettingsStore(NullLogger<SettingsStore>.Instance, path);
            Assert.Equal(AppSettings.IntelligenceProviderGemini, restarted.Load().IntelligenceProvider);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_default_shown_is_the_one_new_chats_use_and_can_be_kept()
    {
        var signedOut = new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderClaudeCode) { State = AgentProviderState.SignedOut };
        var ready = new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderGemini);
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false }), true, signedOut, ready);
        await dialog.Intelligence.CheckAgentsAsync();

        Assert.Equal(ready.Id, dialog.DefaultProvider);
        Assert.Equal(dialog.Intelligence.DefaultModel(null)?.Provider, dialog.DefaultProvider);
        Assert.True(dialog.IsDefaultProviderAutomatic);
        Assert.False(dialog.HasUnsavedChanges);

        dialog.KeepDefaultProviderCommand.Execute(null);

        Assert.False(dialog.IsDefaultProviderAutomatic);
        Assert.Equal(1, dialog.UnsavedChangeCount);
        dialog.RevertCommand.Execute(null);
        Assert.True(dialog.IsDefaultProviderAutomatic);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public void With_nothing_found_ChatGPT_is_not_listed_and_the_page_is_empty()
    {
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), connected: true);

        Assert.Empty(dialog.IntelligenceProviders.Listed);
        Assert.False(dialog.IntelligenceProviders.HasProviders);
        Assert.Equal(string.Empty, dialog.DefaultProvider);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task A_ChatGPT_default_left_from_before_falls_back_to_a_found_provider_without_a_change()
    {
        var store = new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false, IntelligenceProvider = AppSettings.IntelligenceProviderChatGpt });
        var dialog = await CreateCheckedDialog(store);

        Assert.DoesNotContain(dialog.IntelligenceProviders.Listed, e => e.IsChatGpt);
        Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.DefaultProvider);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Removing_the_default_moves_it_to_the_next_provider_and_Revert_puts_both_back()
    {
        var store = new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false, IntelligenceProvider = AppSettings.IntelligenceProviderGemini });
        var dialog = await CreateCheckedDialog(store);
        var gemini = dialog.IntelligenceProviders.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderGemini);

        gemini.RemoveCommand.Execute(null);

        Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.DefaultProvider);
        Assert.True(dialog.HasUnsavedChanges);

        dialog.RevertCommand.Execute(null);

        Assert.Equal(AppSettings.IntelligenceProviderGemini, dialog.DefaultProvider);
        Assert.Contains(gemini, dialog.IntelligenceProviders.Listed);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Removing_and_adding_back_a_found_provider_leaves_nothing_to_save()
    {
        var dialog = await CreateCheckedDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false }));
        var claude = dialog.IntelligenceProviders.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderClaudeCode);

        claude.RemoveCommand.Execute(null);
        Assert.True(dialog.HasUnsavedChanges);
        dialog.IntelligenceProviders.AddProviderCommand.Execute(claude);

        Assert.Contains(claude, dialog.IntelligenceProviders.Listed);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Adding_back_removed_providers_in_any_order_restores_the_default()
    {
        var dialog = await CreateCheckedDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false, IntelligenceProvider = AppSettings.IntelligenceProviderClaudeCode }));
        var providers = dialog.IntelligenceProviders;
        var claude = providers.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderClaudeCode);
        var gemini = providers.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderGemini);

        claude.RemoveCommand.Execute(null);
        gemini.RemoveCommand.Execute(null);
        providers.AddProviderCommand.Execute(gemini);
        providers.AddProviderCommand.Execute(claude);

        Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.DefaultProvider);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task A_default_chosen_after_a_removal_stays_when_the_provider_is_added_back()
    {
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false, IntelligenceProvider = AppSettings.IntelligenceProviderClaudeCode }), true,
            new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderClaudeCode),
            new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderGemini),
            new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderCopilot));
        await dialog.Intelligence.CheckAgentsAsync();
        var providers = dialog.IntelligenceProviders;
        var claude = providers.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderClaudeCode);

        claude.RemoveCommand.Execute(null);
        var handedTo = dialog.DefaultProvider;
        dialog.DefaultProvider = providers.Listed.First(e => e.Id != handedTo).Id;
        dialog.DefaultProvider = handedTo;
        providers.AddProviderCommand.Execute(claude);

        Assert.Equal(handedTo, dialog.DefaultProvider);
        Assert.True(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Revert_holds_a_provider_back_until_its_saved_executable_is_checked_again()
    {
        var agent = new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderClaudeCode);
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false }), true, agent);
        await dialog.Intelligence.CheckAgentsAsync();
        var settings = dialog.IntelligenceProviders.Listed.Single(e => e.Id == agent.Id).Agent!;

        settings.ExecutablePath = "unsaved-agent";
        agent.Gate = new TaskCompletionSource();
        settings.CheckCommand.Execute(null);
        dialog.RevertCommand.Execute(null);

        // The unsaved check is still running: nothing may start on that executable meanwhile.
        Assert.False(dialog.Intelligence.IsReady(agent.Id));

        agent.Gate.SetResult();
        for (var i = 0; i < 100 && settings.CheckCommand.IsRunning; i++) await Task.Delay(10);
        for (var i = 0; i < 100 && !dialog.Intelligence.IsReady(agent.Id); i++) await Task.Delay(10);

        Assert.Equal(new[] { null, "unsaved-agent", null }, agent.Checked);
        Assert.True(dialog.Intelligence.IsReady(agent.Id));
    }

    [Fact]
    public async Task Choosing_the_model_shown_at_open_again_leaves_it_unset()
    {
        var dialog = await CreateCheckedDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false }));
        var agent = dialog.IntelligenceProviders.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderClaudeCode).Agent!;

        agent.DefaultModel = "second";
        Assert.True(dialog.HasUnsavedChanges);
        agent.DefaultModel = "first";

        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Hiding_a_model_again_in_another_order_leaves_nothing_to_save()
    {
        var settings = new AppSettings { IntelligenceEnabled = false };
        settings.IntelligenceProviders[AppSettings.IntelligenceProviderClaudeCode] = new() { HiddenModels = ["first", "second"] };
        var dialog = await CreateCheckedDialog(new MemorySettingsStore(settings));
        var entry = dialog.IntelligenceProviders.Listed.Single(e => e.Id == AppSettings.IntelligenceProviderClaudeCode);

        entry.Models.Single(m => m.Model.Id == "first").IsShown = true;
        entry.Models.Single(m => m.Model.Id == "first").IsShown = false;

        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Removing_every_provider_leaves_no_default_and_survives_a_restart()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var store = new SettingsStore(NullLogger<SettingsStore>.Instance, path);
            store.Load();
            var dialog = await CreateCheckedDialog(store);
            foreach (var entry in dialog.IntelligenceProviders.Listed.ToList()) entry.RemoveCommand.Execute(null);

            Assert.False(dialog.IntelligenceProviders.HasProviders);
            Assert.Equal(string.Empty, dialog.DefaultProvider);

            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Applied += (_, _) => applied.TrySetResult();
            dialog.SaveCommand.Execute(null);
            await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var restarted = new SettingsStore(NullLogger<SettingsStore>.Instance, path);
            restarted.Load();
            var reopened = await CreateCheckedDialog(restarted);
            Assert.Empty(reopened.IntelligenceProviders.Listed);
            Assert.Equal(string.Empty, restarted.Current.IntelligenceProvider);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(AppSettings.IntelligenceProviderChatGpt)]
    public async Task New_chats_and_dashboard_requests_start_on_the_first_ready_provider_without_a_usable_default(string saved)
    {
        var dialog = await CreateCheckedDialog(new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false, IntelligenceProvider = saved }));

        // DashboardIntelligence asks DefaultModel(null) too, so both follow the same fallback.
        Assert.Equal(AppSettings.IntelligenceProviderClaudeCode, dialog.Intelligence.DefaultModel(null)?.Provider);
    }

    /// <summary>Settings with Claude Code and Gemini found installed and ready, and nothing signed in to ChatGPT.</summary>
    private static async Task<SettingsViewModel> CreateCheckedDialog(ISettingsStore store)
    {
        var dialog = CreateDialog(store, true,
            new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderClaudeCode),
            new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderGemini));
        await dialog.Intelligence.CheckAgentsAsync();
        return dialog;
    }

    [Fact]
    public async Task Reading_provider_details_and_undoing_a_visibility_change_leave_no_changes()
    {
        var store = new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false });
        var agent = new IntelligenceProvidersSettingsTests.FakeAgent(AppSettings.IntelligenceProviderClaudeCode);
        var dialog = CreateDialog(store, true, agent);
        await dialog.Intelligence.CheckAgentsAsync();
        var entry = dialog.IntelligenceProviders.Listed.Single(item => item.Id == agent.Id);
        Assert.Null(entry.Agent!.ExecutablePath);
        var model = entry.Models[0];
        model.IsShown = false;
        Assert.True(dialog.HasUnsavedChanges);
        model.IsShown = true;
        Assert.False(dialog.HasUnsavedChanges);
        Assert.Empty(store.Current.IntelligenceProviders);
    }

    [Fact]
    public void NavigateToSection_clears_active_search_and_switches_section()
    {
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), true);
        dialog.SearchQuery = "polling";
        Assert.True(dialog.IsSearching);

        dialog.NavigateToSection(SettingsSection.About);

        Assert.False(dialog.IsSearching);
        Assert.Equal(string.Empty, dialog.SearchQuery);
        Assert.Equal(SettingsSection.About, dialog.SelectedSection);
        Assert.True(dialog.IsAboutSectionSelected);

        dialog.NavigateToSection(SettingsSection.Updates, triggerUpdateCheck: true);

        Assert.Equal(SettingsSection.Updates, dialog.SelectedSection);
        Assert.True(dialog.IsUpdatesSectionSelected);
    }

    [Fact]
    public async Task Saving_a_non_connection_setting_while_signed_out_saves_without_reconnecting()
    {
        var store = new MemorySettingsStore(new AppSettings
        {
            Theme = AppTheme.Dark,
            ServerUrl = "https://nms.example.net",
            BackupServerAddress = "https://backup.example.net",
            AllowUntrustedCertificate = false,
        });
        var dialog = CreateDialog(store, connected: false);
        Assert.False(dialog.IsConnectedToServer);

        // Sign out is offered as soon as a session connects behind the open window.
        var raised = new List<string?>();
        dialog.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        dialog.OnSessionStateChanged();
        Assert.Contains(nameof(dialog.IsConnectedToServer), raised);

        dialog.SelectedSection = SettingsSection.Updates;
        dialog.DownloadUpdatesAutomatically = false;
        dialog.ServerAddress = "https://untested.example.net";
        dialog.BackupServerAddress = "https://untested-backup.example.net";
        dialog.AllowUntrustedCertificate = true;

        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Applied += (_, _) => applied.TrySetResult();
        dialog.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(store.Current.DownloadUpdatesAutomatically);
        Assert.Equal("https://nms.example.net", store.Current.ServerUrl);
        Assert.Equal("https://backup.example.net", store.Current.BackupServerAddress);
        Assert.False(store.Current.AllowUntrustedCertificate);
        Assert.Equal(SettingsSection.Updates, dialog.SelectedSection);
        Assert.False(dialog.HasUnsavedChanges);
    }

    [Fact]
    public async Task Revert_restores_the_removed_selection_not_a_provider_already_added_back()
    {
        const string id = AppSettings.IntelligenceProviderClaudeCode;
        var store = new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false });
        store.Current.IntelligenceProviders[AppSettings.IntelligenceProviderChatGpt] = new() { Added = true };
        var dialog = CreateDialog(store, true, new IntelligenceProvidersSettingsTests.FakeAgent(id));
        await dialog.Intelligence.CheckAgentsAsync();
        var providers = dialog.IntelligenceProviders;
        var agent = providers.Listed.Single(item => item.Id == id);
        var chat = providers.Listed.Single(item => item.IsChatGpt);
        providers.Selected = agent;
        agent.RemoveCommand.Execute(null);
        providers.AddProviderCommand.Execute(agent);
        providers.Selected = chat;
        chat.RemoveCommand.Execute(null);
        dialog.RevertCommand.Execute(null);
        Assert.Same(chat, providers.Selected);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("connection")]
    [InlineData("path")]
    [InlineData("model")]
    [InlineData("effort")]
    [InlineData("visibility")]
    public async Task Provider_edits_alone_enable_revert_and_survive_save(string edit)
    {
        const string id = AppSettings.IntelligenceProviderClaudeCode;
        var store = new MemorySettingsStore(new AppSettings { IntelligenceEnabled = false });
        store.Current.IntelligenceProviders[AppSettings.IntelligenceProviderChatGpt] = new() { Added = true };
        if (edit == "add") store.Current.IntelligenceProviders[id] = new() { Added = false };
        var agent = new IntelligenceProvidersSettingsTests.FakeAgent(id);
        var dialog = CreateDialog(store, true, agent);
        await dialog.Intelligence.CheckAgentsAsync();
        var providers = dialog.IntelligenceProviders;
        var entry = providers.All.Single(item => item.Id == id);
        var chat = providers.All.Single(item => item.IsChatGpt);
        if (edit == "remove") providers.Selected = entry;
        void Change()
        {
            switch (edit)
            {
                case "add": providers.AddProviderCommand.Execute(entry); break;
                case "remove": entry.RemoveCommand.Execute(null); break;
                case "connection": chat.UseCodexCommand.Execute(null); break;
                case "path": entry.Agent!.ExecutablePath = "custom-agent"; break;
                case "model": entry.Agent!.DefaultModel = "second"; break;
                case "effort": entry.Agent!.DefaultEffort = "high"; break;
                case "visibility": entry.Models[0].IsShown = false; break;
            }
        }

        Assert.False(dialog.HasUnsavedChanges);
        Change();
        Assert.True(dialog.SaveCommand.CanExecute(null));
        Assert.True(dialog.RevertCommand.CanExecute(null));
        dialog.RevertCommand.Execute(null);
        Assert.Equal(edit != "add", entry.IsListed);
        if (edit == "remove") Assert.Same(entry, providers.Selected);
        Assert.True(chat.UsesSignIn);
        Assert.Null(entry.Agent!.ExecutablePath);
        Assert.Equal("first", entry.Agent.DefaultModel);
        Assert.Equal(0, entry.Agent.DefaultEffortIndex);
        Assert.True(entry.Models[0].IsShown);
        Assert.False(dialog.HasUnsavedChanges);

        Change();
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Applied += (_, _) => applied.TrySetResult();
        dialog.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(dialog.HasUnsavedChanges);
        var saved = store.Current.IntelligenceProviders[edit == "connection" ? chat.Id : id];
        switch (edit)
        {
            case "add": Assert.True(saved.Added); break;
            case "remove": Assert.False(saved.Added); break;
            case "connection": Assert.Equal(AppSettings.IntelligenceConnectionCodex, saved.Connection); break;
            case "path": Assert.Equal("custom-agent", saved.ExecutablePath); break;
            case "model": Assert.Equal("second", saved.Model); break;
            case "effort": Assert.Equal("high", saved.Effort); break;
            case "visibility": Assert.Contains("first", saved.HiddenModels); break;
        }
    }

    [Fact]
    public async Task A_local_models_server_and_key_are_tested_then_kept_only_when_applied()
    {
        const string id = AppSettings.IntelligenceProviderLocal;
        const string typed = "synthetic-key";
        var server = new LocalAgentProviderTests.Server();
        var keys = new LocalAgentProviderTests.Keys();
        await using var provider = server.Provider(keys);
        var store = new MemorySettingsStore(new AppSettings());
        var dialog = CreateDialog(store, connected: true, provider);
        var entry = dialog.IntelligenceProviders.All.Single(e => e.Id == id);

        // Nothing to find on this computer: it's offered, never listed by itself.
        Assert.False(entry.IsListed);
        Assert.True(entry.ShowAdd);
        dialog.IntelligenceProviders.AddProviderCommand.Execute(entry);
        var local = entry.Agent!;
        Assert.True(local.HasConnectionProblem);
        Assert.Empty(server.Requests);

        local.ServerAddress = "http://192.0.2.10:11434";
        local.ApiKeyInput = typed;
        Assert.True(local.IsUnencrypted);
        local.CheckCommand.Execute(null);
        for (var i = 0; i < 200 && !local.ShowConnected; i++) await Task.Delay(10);
        Assert.Equal("Connected · 1 model", local.ConnectionText);
        Assert.Equal("Can use network tools. Can't read graphs. No web search.", local.ModelNote);
        Assert.Equal(("chat", 0), (local.DefaultModels.Single().Id, local.DefaultModelIndex));
        Assert.All(server.Requests, r => Assert.Equal($"Bearer {typed}", r.Authorization));
        Assert.Null(keys.Saved);

        dialog.RevertCommand.Execute(null);
        Assert.Equal(string.Empty, local.ApiKeyInput);
        Assert.False(dialog.HasUnsavedChanges);

        dialog.IntelligenceProviders.AddProviderCommand.Execute(entry);
        local.ServerAddress = "http://192.0.2.10:11434";
        local.ApiKeyInput = typed;
        await ApplyAsync(dialog);
        Assert.Equal(new LocalModelKey("http://192.0.2.10:11434", typed), keys.Saved);
        Assert.Equal("http://192.0.2.10:11434", store.Current.IntelligenceProviders[id].Endpoint);
        Assert.False(dialog.HasUnsavedChanges);
        Assert.True(local.HasStoredKey);

        // The only provider, so shown as the default: kept as the choice, for when another turns up.
        Assert.Equal(id, dialog.DefaultProvider);
        Assert.Equal(id, store.Current.IntelligenceProvider);

        // Another server is not shown the key, nor said to have one.
        local.ServerAddress = "http://192.0.2.20:11434";
        Assert.False(local.HasStoredKey);

        entry.RemoveCommand.Execute(null);
        await ApplyAsync(dialog);
        Assert.Null(keys.Saved);
    }

    [Fact]
    public async Task A_new_key_alone_can_be_applied()
    {
        const string id = AppSettings.IntelligenceProviderLocal;
        const string typed = "synthetic-key";
        var server = new LocalAgentProviderTests.Server();
        var keys = new LocalAgentProviderTests.Keys();
        await using var provider = server.Provider(keys);
        var settings = new AppSettings();
        settings.IntelligenceProviders[id] = new() { Added = true, Endpoint = "https://models.example.net" };
        var dialog = CreateDialog(new MemorySettingsStore(settings), connected: true, provider);

        dialog.IntelligenceProviders.All.Single(e => e.Id == id).Agent!.ApiKeyInput = typed;
        Assert.True(dialog.HasUnsavedChanges);
        server.Requests.Clear();
        await ApplyAsync(dialog);

        Assert.False(dialog.HasUnsavedChanges);
        Assert.Contains(server.Requests, r => r.Authorization == $"Bearer {typed}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_tested_with_one_server_is_not_sent_to_the_next_address_entered(bool saveInstead)
    {
        const string typed = "synthetic-key";
        var server = new LocalAgentProviderTests.Server();
        await using var provider = server.Provider();
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), connected: true, provider);
        var local = LocalModel(dialog);
        local.ServerAddress = "https://models.example.net";
        local.ApiKeyInput = typed;
        await CheckAsync(local);
        Assert.Contains(server.Requests, r => r.Authorization == $"Bearer {typed}");

        // An address that isn't one yet, tested in between, doesn't make the key anyone's.
        server.Requests.Clear();
        local.ServerAddress = "not an address";
        await CheckAsync(local);
        local.ServerAddress = "https://other.example.net";
        if (saveInstead) await ApplyAsync(dialog);
        else await CheckAsync(local);
        await WaitAsync(() => !local.Provider.IsChecking);

        Assert.Equal(saveInstead, dialog.IntelligenceProviders.KeyProblem is not null);
        Assert.False(local.HasStoredKey);
        Assert.NotEmpty(server.Requests);
        Assert.All(server.Requests, r => Assert.Null(r.Authorization));
        Assert.Empty(local.ApiKeyInput);
        Assert.Contains("another server", local.ApiKeyStatus);
        local.ApiKeyInput = typed;
        Assert.DoesNotContain("another server", local.ApiKeyStatus);
    }

    [Fact]
    public async Task A_key_that_cannot_be_stored_stays_unsaved_and_one_that_cannot_be_deleted_still_shows()
    {
        const string typed = "synthetic-key";
        var server = new LocalAgentProviderTests.Server();
        var keys = new LocalAgentProviderTests.Keys { Locked = true };
        await using var provider = server.Provider(keys);
        var dialog = CreateDialog(new MemorySettingsStore(new AppSettings()), connected: true, provider);
        var local = LocalModel(dialog);
        local.ServerAddress = "https://models.example.net";
        local.ApiKeyInput = typed;

        await ApplyAsync(dialog);
        Assert.Equal(typed, local.ApiKeyInput);
        Assert.False(local.HasStoredKey);
        Assert.True(dialog.HasUnsavedChanges);

        keys.Locked = false;
        await ApplyAsync(dialog);
        Assert.True(local.HasStoredKey);
        Assert.False(dialog.HasUnsavedChanges);

        keys.Locked = true;
        dialog.IntelligenceProviders.All.Single(e => e.Id == AppSettings.IntelligenceProviderLocal).RemoveCommand.Execute(null);
        await ApplyAsync(dialog);
        Assert.NotNull(dialog.IntelligenceProviders.KeyProblem);
        Assert.True(local.HasStoredKey);
    }

    [Fact]
    public async Task Removing_the_provider_deletes_a_key_that_could_not_be_read_when_settings_opened()
    {
        var keys = new LocalAgentProviderTests.Keys { Saved = new("https://models.example.net", "synthetic-key"), Unreadable = true };
        await using var provider = new LocalAgentProviderTests.Server().Provider(keys);
        var settings = new AppSettings();
        settings.IntelligenceProviders[AppSettings.IntelligenceProviderLocal] = new() { Added = true, Endpoint = "https://models.example.net" };
        var dialog = CreateDialog(new MemorySettingsStore(settings), connected: true, provider);

        dialog.IntelligenceProviders.All.Single(e => e.Id == AppSettings.IntelligenceProviderLocal).RemoveCommand.Execute(null);
        await ApplyAsync(dialog);

        Assert.Null(keys.Saved);
    }

    [Fact]
    public async Task Clearing_the_key_during_a_check_takes_it_from_that_check_too()
    {
        const string typed = "synthetic-key";
        var server = new LocalAgentProviderTests.Server { SlowHost = "models.example.net", Slow = new TaskCompletionSource() };
        var keys = new LocalAgentProviderTests.Keys { Saved = new("https://models.example.net", typed) };
        await using var provider = server.Provider(keys);
        var settings = new AppSettings();
        settings.IntelligenceProviders[AppSettings.IntelligenceProviderLocal] = new() { Added = true, Endpoint = "https://models.example.net" };
        var windows = Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? true : null);
        var local = LocalModel(CreateDialog(new MemorySettingsStore(settings), connected: true, windows, provider));
        local.CheckCommand.Execute(null);
        Assert.False(local.CheckCommand.CanExecute(null));
        Assert.Single(server.Requests);

        local.ClearApiKeyCommand.Execute(null);

        Assert.Null(keys.Saved);
        Assert.Equal([$"Bearer {typed}", null], server.Requests.Select(r => r.Authorization));
        server.Slow.SetResult();
        await WaitAsync(() => !local.Provider.IsChecking);
        Assert.True(local.Provider.IsReady);
    }

    [Fact]
    public async Task Reverting_to_a_saved_server_that_is_away_says_so()
    {
        var server = new LocalAgentProviderTests.Server();
        await using var provider = server.Provider();
        var settings = new AppSettings();
        settings.IntelligenceProviders[AppSettings.IntelligenceProviderLocal] = new() { Added = true, Endpoint = "https://models.example.net" };
        var dialog = CreateDialog(new MemorySettingsStore(settings), connected: true, provider);
        var local = LocalModel(dialog);
        local.ServerAddress = "https://other.example.net";
        await CheckAsync(local);

        server.Unreachable = HttpRequestError.ConnectionError;
        dialog.RevertCommand.Execute(null);
        await WaitAsync(() => LocalModel(dialog).ConnectionProblem is not null);

        Assert.Contains("https://models.example.net", LocalModel(dialog).ConnectionProblem);
    }

    private static IntelligenceAgentSettingsViewModel LocalModel(SettingsViewModel dialog)
        => dialog.IntelligenceProviders.All.Single(e => e.Id == AppSettings.IntelligenceProviderLocal).Agent!;

    private static async Task CheckAsync(IntelligenceAgentSettingsViewModel local)
    {
        local.CheckCommand.Execute(null);
        await WaitAsync(() => !local.Provider.IsChecking);
    }

    private static async Task WaitAsync(Func<bool> until)
    {
        for (var i = 0; i < 200 && !until(); i++) await Task.Delay(10);
        Assert.True(until());
    }

    private static async Task ApplyAsync(SettingsViewModel dialog)
    {
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Applied += (_, _) => applied.TrySetResult();
        dialog.SaveCommand.Execute(null);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static SettingsViewModel CreateDialog(ISettingsStore store, bool connected, params IAgentProvider[] agents)
        => CreateDialog(store, connected, Proxy<IWindowService>(), agents);

    private static SettingsViewModel CreateDialog(ISettingsStore store, bool connected, IWindowService windows, params IAgentProvider[] agents)
    {
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>();
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? connected : null);
        var updates = Proxy<IUpdateCheckService>((method, _) =>
            method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult<UpdateCheckResult?>(null) : null);
        var intelligence = new IntelligenceViewModel(
            Proxy<IChatGptCredentialStore>(),
            null!,
            session,
            Proxy<IWindowService>(),
            devices,
            client,
            store,
            new AlertMonitor(client, null!, store, null!, devices, NullLogger<AlertMonitor>.Instance),
            Proxy<IIntelligenceChatStore>(),
            NullLogger<IntelligenceViewModel>.Instance, agents: agents);

        return new SettingsViewModel(
            store,
            Proxy<IStartupRegistration>(),
            Proxy<IAlertNotificationService>(),
            updates,
            windows,
            session,
            client,
            Proxy<IUnimusApi>(),
            Proxy<IUnimusTokenProtector>(),
            Proxy<IUnimusDeviceResolver>(),
            Proxy<IGraylogApi>(),
            Proxy<IGraylogPasswordProtector>(),
            Proxy<ICustomMapStore>(),
            intelligence);
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public MemorySettingsStore(AppSettings current) => Current = current;

        public AppSettings Current { get; private set; }

        public AppSettings Load() => Current;

        public event EventHandler<AppSettings>? Changed;

        public void Save() => Changed?.Invoke(this, Current);

        public void SaveQuietly() { }

        public void Replace(AppSettings settings)
        {
            Current = settings;
            Changed?.Invoke(this, Current);
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (Handler?.Invoke(method!, args) is { } answer) return answer;
            var type = method!.ReturnType;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var arg = type.GetGenericArguments()[0];
                var defaultVal = arg.IsValueType ? Activator.CreateInstance(arg) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(arg).Invoke(null, new[] { defaultVal });
            }

            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler ?? ((_, _) => null);
        return proxy;
    }
}
