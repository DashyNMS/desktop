using System.Reflection;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Row = DesktopNMS.Presentation.Tests.IntelligenceSpotlightAlertTests.Row;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Asking about an object changes chat only once its exact identity is confirmed.</summary>
public sealed class IntelligenceObjectChatTests
{
    [Fact]
    public async Task A_missing_object_keeps_the_current_chat_draft_and_spotlight()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false, new Row(73, 12, 4, 2));
        using var model = Model(server, out var settings);
        var (chat, request) = Prepare(model, new("alert", 74, 12, 4));

        await model.StartObjectChatAsync(request);

        Assert.Contains("no longer available", model.ErrorText, StringComparison.Ordinal);
        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Equal("Half-written question", model.Composer.Question);
        Assert.Empty(model.Context.Spotlight);
    }

    [Fact]
    public async Task A_refused_check_keeps_the_current_chat_and_draft()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: true, new Row(73, 12, 4, 1, "port:5")) { RefuseAlerts = true };
        using var model = Model(server, out _);
        var (chat, request) = Prepare(model, new("fault", 73, 12, 4));

        await model.StartObjectChatAsync(request);

        Assert.Contains("Couldn't check access", model.ErrorText, StringComparison.Ordinal);
        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Equal("Half-written question", model.Composer.Question);
    }

    [Fact]
    public async Task A_switch_while_checking_discards_the_result_and_keeps_the_chat()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false, new Row(73, 12, 4, 2));
        using var model = Model(server, out _, switchAfterLookup: true);
        var (chat, request) = Prepare(model, new("alert", 73, 12, 4));

        await model.StartObjectChatAsync(request);

        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Empty(model.Context.Spotlight);
    }

    [Fact]
    public async Task An_acknowledged_alert_is_confirmed_and_opens_a_chat_spotlighting_only_it()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false, new Row(73, 12, 4, 2));
        using var model = Model(server, out _);
        var (chat, request) = Prepare(model, new("alert", 73, 12, 4));

        await model.StartObjectChatAsync(request);

        Assert.Null(model.ErrorText);
        Assert.NotSame(chat, model.Chats.SelectedChat);
        Assert.Equal(new IntelligenceObjectReference("alert", 73, 12, 4), Assert.Single(model.Context.Spotlight).Identity);
    }

    [Fact]
    public async Task A_log_line_becomes_a_removable_chip_with_its_own_questions_and_nothing_is_sent()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out _);
        model.Chats.EnsureScope();
        var row = new EventLogItemViewModel(new EventLogEntry { Id = 5, DeviceId = 12, Message = "Port went down", Type = "interface" }, serverTimestampsAreUtc: true);

        await model.StartObjectChatAsync(model.ObjectRequest(row, model.ObjectServer)!);

        Assert.Null(model.ErrorText);
        Assert.Empty(model.Messages);
        Assert.Contains("Is this log line a problem?", model.Composer.SubjectQuestions);
        Assert.True(model.Composer.ShowSubjectQuestions);
        Assert.False(model.ShowSuggestions);
        var chip = Assert.Single(model.Composer.Chips);
        Assert.Equal(("Log line", "Port went down"), (chip.Kind, chip.Title));

        // A second line can join it before anything is asked, to compare the two.
        Assert.NotNull(model.ObjectChatTitle);

        model.Composer.Question = "Something else";
        Assert.False(model.Composer.ShowSubjectQuestions);
        model.Composer.Question = string.Empty;

        model.Composer.RemoveChipCommand.Execute(chip);
        Assert.False(model.Composer.HasChips);
        Assert.Null(model.ObjectChatTitle);
        Assert.Empty(model.Composer.Attachments);
        Assert.False(model.Composer.ShowSubjectQuestions);
    }

    [Fact]
    public async Task Asking_in_the_current_chat_keeps_its_draft_and_spotlight_and_adds_to_them()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false, new Row(73, 12, 4, 2));
        using var model = Model(server, out _);
        var (chat, request) = Prepare(model, new("alert", 73, 12, 4));
        model.Context.AddSpotlight(IntelligenceObjectTargets.Create(new("device", 9), "Switch")!);

        await model.StartObjectChatAsync(request, currentChat: true);

        Assert.Same(chat, model.Chats.SelectedChat);
        Assert.Equal("Half-written question", model.Composer.Question);
        Assert.Equal([9, 73], model.Context.Spotlight.Select(s => s.Id));
        Assert.Equal(2, model.Composer.Chips.Count);
        Assert.Contains("Why is this alerting?", model.Composer.SubjectQuestions);
    }

    [Fact]
    public async Task An_attachment_is_saved_with_the_draft_and_comes_back_with_its_chat()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out _);
        model.Chats.EnsureScope();
        var row = new EventLogItemViewModel(new EventLogEntry { Id = 5, Message = "Port went down" }, serverTimestampsAreUtc: true);
        await model.StartObjectChatAsync(model.ObjectRequest(row, model.ObjectServer)!, draft: "Explain");
        var asked = model.Chats.SelectedChat;

        model.Chats.NewChat(force: true);
        Assert.Empty(model.Composer.Attachments);
        model.Chats.SelectedChat = asked;

        Assert.Equal("Explain", model.Composer.Question);
        Assert.Equal("Port went down", Assert.Single(model.Composer.Attachments).Fields["message"]);
        Assert.Single(model.Composer.Chips);
    }

    [Fact]
    public void A_question_being_written_is_a_chat_to_add_to()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out _);
        model.Chats.EnsureScope();
        Assert.Null(model.ObjectChatTitle);

        model.Composer.Question = "Half-written question";

        Assert.NotNull(model.ObjectChatTitle);
    }

    [Fact]
    public async Task A_full_chat_takes_nothing_more_and_offers_no_question_about_it()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out _);
        model.Chats.EnsureScope();
        for (var i = 0; i < IntelligenceAttachment.MaxPerQuestion; i++) Assert.True(model.Composer.Attach(Line(i)));

        await model.StartObjectChatAsync(new(null, model.ObjectServer!, model.ObjectChatScope) { Attachment = Line(99) }, currentChat: true, draft: "Explain");

        Assert.Contains("Remove one", model.ErrorText, StringComparison.Ordinal);
        Assert.Empty(model.Composer.Question);
        Assert.Empty(model.Composer.SubjectQuestions);
        Assert.DoesNotContain(model.Composer.Attachments, a => a.Title == "Line 99");
    }

    [Fact]
    public void A_new_chat_is_blank_and_leaves_one_with_only_an_attachment_as_it_was()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out _);
        model.Chats.EnsureScope();
        model.Composer.Attach(Line(1));
        var kept = model.Chats.SelectedChat;

        model.Chats.NewChat();

        Assert.NotSame(kept, model.Chats.SelectedChat);
        Assert.Empty(model.Composer.Attachments);
        Assert.Single(kept!.Data.Attachments);
    }

    private static IntelligenceAttachment Line(int number) => new("Log line", $"Line {number}", new Dictionary<string, string> { ["message"] = $"Line {number}" });

    [Fact]
    public void Actions_show_only_while_intelligence_is_on_and_something_can_answer()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out var settings);
        Assert.True(model.ShowObjectActions);
        settings.Current.IntelligenceProviders[AppSettings.IntelligenceProviderChatGpt] = new() { Connection = AppSettings.IntelligenceConnectionCodex };
        Assert.False(model.ShowObjectActions);
        settings.Current.IntelligenceProviders.Clear();
        settings.Current.IntelligenceEnabled = false;
        Assert.False(model.ShowObjectActions);
    }

    [Fact]
    public void A_backup_carries_its_id_and_never_its_text_and_is_not_offered_when_unimus_is_kept_from_intelligence()
    {
        using var server = new IntelligenceSpotlightAlertTests.AlertServer(faults: false);
        using var model = Model(server, out var settings);
        var backup = new UnimusBackupItemViewModel(new UnimusBackup { Id = 8, ValidSince = 1_700_000_000, Bytes = Convert.ToBase64String("hostname secret-config"u8) }, isCurrent: true);

        var request = model.ObjectRequest(backup, model.ObjectServer)!;
        Assert.Equal("8", request.Attachment!.Fields["backup_id"]);
        Assert.DoesNotContain("secret-config", IntelligenceAttachment.Describe("Q", [request.Attachment]), StringComparison.Ordinal);

        settings.Current.IntelligenceConfigText = AppSettings.IntelligenceConfigTextOff;
        Assert.Null(model.ObjectRequest(backup, model.ObjectServer));
    }

    private static (IntelligenceChatItemViewModel? Chat, IntelligenceChatRequest Request) Prepare(IntelligenceViewModel model, IntelligenceObjectReference identity)
    {
        model.Chats.EnsureScope();
        model.Composer.Question = "Half-written question";
        var chat = model.Chats.SelectedChat;
        return (chat, new IntelligenceChatRequest(IntelligenceObjectTargets.Create(identity, "Object")!, model.ObjectServer!, model.ObjectChatScope));
    }

    private static IntelligenceViewModel Model(IntelligenceSpotlightAlertTests.AlertServer server, out Settings settings, bool switchAfterLookup = false)
    {
        settings = new Settings();
        settings.Current.IntelligenceEnabled = true;
        var credentials = new ChatGptCredentials { Subject = "synthetic-account", AccessToken = "synthetic", RefreshToken = "synthetic", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        var connection = server.Connection;
        var other = new DesktopNMS.Core.Api.LibreNmsConnection(new Uri("https://other.example/"), "other");
        var lookups = 0;
        var client = Proxy<DesktopNMS.Core.Api.ILibreNmsClient>((method, args) =>
        {
            if (method.Name == "get_Alerts") lookups++;
            return method.Invoke(server.Client, args);
        });
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_Connection" ? (switchAfterLookup && lookups > 0 ? other : connection) : null);
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var model = new IntelligenceViewModel(Proxy<IChatGptCredentialStore>((method, _) => method.Name == "Load" ? credentials : null), null!,
            session, Proxy<IWindowService>(), devices, client, settings,
            new AlertMonitor(client, null!, settings, null!, devices, NullLogger<AlertMonitor>.Instance), new MemoryStore(),
            NullLogger<IntelligenceViewModel>.Instance);
        model.ConsentGiven = true;
        return model;
    }

    internal sealed class Settings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) { Current = settings; Save(); }
    }

    private sealed class MemoryStore : IIntelligenceChatStore
    {
        private readonly Dictionary<Guid, SavedIntelligenceChat> _chats = new();
        public SavedChatCollection Load(string scope) => new(_chats.Keys.FirstOrDefault(), _chats.Values.ToList());
        public void Save(string scope, SavedIntelligenceChat chat, bool makeActive = true) => _chats[chat.Id] = chat;
        public void Delete(string scope, Guid id) => _chats.Remove(id);
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler?.Invoke(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
