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
            var dialog = CreateDialog(store, connected: true);
            dialog.DefaultProvider = AppSettings.IntelligenceProviderGemini;
            Assert.True(dialog.SaveCommand.CanExecute(null));
            Assert.Equal(1, dialog.UnsavedChangeCount);
            Assert.Equal(AppSettings.IntelligenceProviderChatGpt, store.Current.IntelligenceProvider);

            dialog.RevertCommand.Execute(null);
            Assert.Equal(AppSettings.IntelligenceProviderChatGpt, dialog.DefaultProvider);
            Assert.False(dialog.HasUnsavedChanges);

            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Applied += (_, _) => applied.TrySetResult();
            dialog.DefaultProvider = AppSettings.IntelligenceProviderGemini;
            dialog.SaveCommand.Execute(null);
            await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(dialog.HasUnsavedChanges);
            Assert.Equal(AppSettings.IntelligenceProviderGemini, CreateDialog(store, connected: true).DefaultProvider);
            var restarted = new SettingsStore(NullLogger<SettingsStore>.Instance, path);
            Assert.Equal(AppSettings.IntelligenceProviderGemini, restarted.Load().IntelligenceProvider);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static SettingsViewModel CreateDialog(ISettingsStore store, bool connected)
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
            NullLogger<IntelligenceViewModel>.Instance);

        return new SettingsViewModel(
            store,
            Proxy<IStartupRegistration>(),
            Proxy<IAlertNotificationService>(),
            updates,
            Proxy<IWindowService>(),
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
