using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Services.Intelligence.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// A model on the user's own server (#318), against a scripted
/// OpenAI-compatible one: finding it, asking it, and every way it falls short.
/// </summary>
public sealed class LocalAgentProviderTests
{
    [Theory]
    [InlineData("localhost:11434", "http://localhost:11434/v1", "http://localhost:11434")]
    [InlineData(" http://models.example.net:1234/v1/ ", "http://models.example.net:1234/v1", "http://models.example.net:1234")]
    [InlineData("https://models.example.net/llm/v1/chat/completions", "https://models.example.net/llm/v1", "https://models.example.net/llm")]
    [InlineData("192.0.2.10", "http://192.0.2.10/v1", "http://192.0.2.10")]
    [InlineData("0.0.0.0:11434", "http://localhost:11434/v1", "http://localhost:11434")]
    public void Any_form_of_the_address_finds_the_same_server(string typed, string api, string display)
    {
        var address = LocalModelAddress.Parse(typed, out var error);

        Assert.Null(error);
        Assert.Equal(api, address!.Api.AbsoluteUri);
        Assert.Equal(display, address.Display);
    }

    [Theory]
    [InlineData("ftp://models.example.net")]
    [InlineData("http://someone@models.example.net")]
    [InlineData("http://models.example.net?key=synthetic")]
    [InlineData("not an address")]
    public void An_address_that_cannot_be_used_says_why(string typed)
    {
        Assert.Null(LocalModelAddress.Parse(typed, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("http://localhost:11434", false)]
    [InlineData("http://127.0.0.1:11434", false)]
    [InlineData("https://models.example.net", false)]
    [InlineData("http://192.0.2.10:11434", true)]
    public void Plain_http_to_another_computer_is_called_out(string typed, bool unencrypted)
        => Assert.Equal(unencrypted, LocalModelAddress.Parse(typed, out _)!.IsUnencryptedRemote);

    [Fact]
    public async Task Without_an_address_nothing_is_contacted()
    {
        var server = new Server();
        await using var provider = server.Provider();

        Assert.Equal(AgentProviderState.NotInstalled, (await provider.CheckAsync(null, default)).State);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Ollamas_models_say_what_they_can_do_and_embedding_models_are_left_out()
    {
        var server = new Server();
        server.Abilities["chat"] = ["completion", "tools", "vision"];
        server.Abilities["plain"] = ["completion"];
        server.Abilities["embed"] = ["embedding"];
        await using var provider = server.Provider();

        var status = await provider.CheckAsync("localhost:11434", default);
        var models = await provider.ListModelsAsync(default);

        Assert.True(status.IsReady);
        Assert.Equal("http://localhost:11434", status.AccountText);
        Assert.Equal(["chat", "plain"], models.Select(m => m.Id));
        Assert.Equal((true, true), (models[0].Tools, models[0].Images));
        Assert.Equal((false, false), (models[1].Tools, models[1].Images));
    }

    [Fact]
    public async Task A_server_that_does_not_describe_its_models_is_asked_about_only_one()
    {
        var server = new Server { Models = ["one", "two", "three"], Describes = false };
        await using var provider = server.Provider();

        await provider.CheckAsync("localhost:1234", default);
        var models = await provider.ListModelsAsync(default);

        Assert.All(models, m => Assert.Null(m.Tools));
        Assert.Single(server.Requests, r => r.Path == "/api/show");
    }

    [Theory]
    [InlineData(401, "needs an API key")]
    [InlineData(404, "OpenAI-compatible")]
    [InlineData(302, "another address")]
    [InlineData(500, "HTTP 500")]
    public async Task A_server_that_refuses_says_what_to_do(int status, string expected)
    {
        var server = new Server { ModelsStatus = (HttpStatusCode)status };
        await using var provider = server.Provider();

        var result = await provider.CheckAsync("localhost:11434", default);

        Assert.Equal(AgentProviderState.Unavailable, result.State);
        Assert.Contains(expected, result.Detail);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError, "couldn't reach http://models.example.net")]
    [InlineData(HttpRequestError.NameResolutionError, "No server called models.example.net")]
    [InlineData(HttpRequestError.SecureConnectionError, "secure connection")]
    public async Task A_server_that_is_not_there_says_so(HttpRequestError error, string expected)
    {
        var server = new Server { Unreachable = error };
        await using var provider = server.Provider();

        Assert.Contains(expected, (await provider.CheckAsync("models.example.net", default)).Detail);
    }

    [Fact]
    public async Task The_key_goes_only_to_the_server_it_was_entered_for()
    {
        var server = new Server();
        var keys = new Keys { Saved = new LocalModelKey("https://models.example.net", "synthetic-key") };
        await using var provider = server.Provider(keys);

        await provider.CheckAsync("https://models.example.net/v1", default);
        Assert.All(server.Requests, r => Assert.Equal("Bearer synthetic-key", r.Authorization));

        server.Requests.Clear();
        await provider.CheckAsync("https://other.example.net/v1", default);
        Assert.All(server.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task An_unsaved_key_goes_only_to_the_server_it_was_typed_for()
    {
        var server = new Server();
        await using var provider = server.Provider();
        provider.UnsavedKey = new LocalModelKey("https://models.example.net", "synthetic-key");

        await provider.CheckAsync("https://other.example.net", default);
        Assert.All(server.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task A_check_overtaken_by_another_does_not_change_which_server_answers()
    {
        var server = new Server { SlowHost = "old.example.net", Slow = new TaskCompletionSource() };
        await using var provider = server.Provider();

        var overtaken = provider.CheckAsync("https://old.example.net", default);
        await provider.CheckAsync("https://new.example.net", default);
        server.Slow.SetResult();
        await overtaken;

        Assert.Equal("the server at https://new.example.net", provider.Company);
    }

    [Fact]
    public async Task An_answer_streams_and_the_next_question_carries_the_conversation()
    {
        var server = new Server();
        server.Reply(Text("Two "), Text("alerts."), Finish("stop"));
        server.Reply(Text("Yes."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        var first = await chat.AskAsync("How many alerts?");
        Assert.Equal(["Two ", "alerts."], chat.Listener.Deltas);
        Assert.Equal("Two alerts.", chat.Listener.Answer);
        Assert.Equal(0, chat.Tools.Calls);

        await chat.AskAsync("Both critical?", first.Session);
        Assert.Equal(["system", "user", "assistant", "user"], server.Asked[1]["messages"]!.AsArray().Select(m => (string)m!["role"]!));
        Assert.Equal("Instructions", (string)server.Asked[1]["messages"]![0]!["content"]!);
    }

    [Fact]
    public async Task A_lookup_in_pieces_runs_and_only_approved_tools_are_offered()
    {
        var server = new Server();
        server.Reply(Call(0, "call-1", "network_overview", "{"), Call(0, null, null, "}"), Finish("tool_calls"));
        server.Reply(Text("42 devices."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("How big is the network?");

        Assert.Equal(1, chat.Tools.Calls);
        Assert.Equal(["network_overview"], server.Asked[0]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!));
        var result = server.Asked[1]["messages"]!.AsArray()[^1]!;
        Assert.Equal(("tool", "call-1"), ((string)result["role"]!, (string)result["tool_call_id"]!));
        Assert.Contains("42 devices", (string)result["content"]!);
        Assert.Equal("42 devices.", chat.Listener.Answer);
    }

    [Fact]
    public async Task A_tool_that_is_not_approved_never_runs()
    {
        var server = new Server();
        server.Reply(Call(0, "call-1", "delete_device", "{}"), Finish("tool_calls"));
        server.Reply(Text("I can't."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("Delete it");

        Assert.Equal(0, chat.Tools.Calls);
    }

    [Fact]
    public async Task Calls_without_an_index_sent_whole_are_separate_calls()
    {
        var server = new Server();
        server.Reply("""{"choices":[{"delta":{"tool_calls":[{"function":{"name":"network_overview","arguments":{}}},{"function":{"name":"network_overview","arguments":{}}}]},"finish_reason":"stop"}]}""");
        server.Reply(Text("Done."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("Twice");

        Assert.Equal(2, chat.Tools.Calls);
        Assert.Equal(2, server.Asked[1]["messages"]![2]!["tool_calls"]!.AsArray().Select(c => (string)c!["id"]!).Distinct().Count());
    }

    [Fact]
    public async Task Unreadable_arguments_are_sent_back_then_given_up_on()
    {
        var server = new Server();
        for (var i = 0; i < 3; i++) server.Reply(Call(0, "call-" + i, "network_overview", "{not json"), Finish("tool_calls"));
        await using var chat = await Chat.StartAsync(server);

        var error = await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Overview"));

        Assert.Contains("couldn't read", error.Message);
        Assert.Equal(0, chat.Tools.Calls);
        Assert.StartsWith("Not run", (string)server.Asked[1]["messages"]!.AsArray()[^1]!["content"]!);
        Assert.Equal("{}", (string)server.Asked[1]["messages"]![2]!["tool_calls"]![0]!["function"]!["arguments"]!);
    }

    [Fact]
    public async Task A_model_that_never_stops_looking_things_up_is_stopped()
    {
        var server = new Server { Always = [Call(0, "call-1", "network_overview", "{}"), Finish("tool_calls")] };
        await using var chat = await Chat.StartAsync(server);

        var error = await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Loop"));

        Assert.Contains("without answering", error.Message);
        Assert.Equal(LocalAgentProvider.MaxRounds, chat.Tools.Calls);
        Assert.Null(server.Asked.Last()["tools"]);
    }

    [Fact]
    public async Task A_call_written_as_text_is_an_error_not_an_answer()
    {
        var server = new Server();
        server.Reply(Text("<tool_call>{\"name\":\"network_overview\"}</tool_call>"), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        Assert.Contains("tool support", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Overview"))).Message);
    }

    [Fact]
    public async Task A_model_that_refuses_tools_answers_without_them_and_is_remembered()
    {
        var server = new Server { Describes = false };
        server.Refuse(400, "registry.example/chat does not support tools");
        server.Reply(Text("I can't look that up."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("Overview");

        Assert.Equal("I can't look that up.", chat.Listener.Answer);
        Assert.Null(server.Asked[1]["tools"]);
        Assert.Contains("No tools are available", (string)server.Asked[1]["messages"]![0]!["content"]!);
        Assert.True(chat.Provider.ModelsChanged);
        Assert.False(Assert.Single(await chat.Provider.ListModelsAsync(default)).Tools);
        Assert.False(chat.Provider.ModelsChanged);
    }

    [Fact]
    public async Task One_servers_refusal_of_tools_says_nothing_about_another_servers_model_of_the_same_name()
    {
        var server = new Server();
        server.Refuse(400, "chat does not support tools");
        server.Reply(Text("I can't look that up."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);
        await chat.AskAsync("Overview");

        await chat.Provider.CheckAsync("https://other.example.net", default);

        Assert.True(Assert.Single(await chat.Provider.ListModelsAsync(default)).Tools);
    }

    [Fact]
    public async Task A_lookup_asked_for_when_no_tools_were_offered_never_runs()
    {
        var server = new Server();
        server.Refuse(400, "chat does not support tools");
        server.Reply(Call(0, "call-1", "network_overview", "{}"), Finish("tool_calls"));
        await using var chat = await Chat.StartAsync(server);

        Assert.Contains("given no network tools", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Overview"))).Message);
        Assert.Equal(0, chat.Tools.Calls);
    }

    [Fact]
    public async Task A_question_meant_for_one_server_is_never_sent_to_another()
    {
        var server = new Server();
        await using var chat = await Chat.StartAsync(server);
        var account = (await chat.Provider.CheckAsync("https://models.example.net", default)).AccountKey;
        await chat.Provider.CheckAsync("https://other.example.net", default);

        Assert.Contains("changed before the question was sent", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Overview", account: account))).Message);
        Assert.Empty(server.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_graph_is_shown_only_to_a_model_that_can_see(bool sees)
    {
        var server = new Server();
        server.Abilities["chat"] = sees ? ["completion", "tools", "vision"] : ["completion", "tools"];
        server.Reply(Call(0, "call-1", "network_overview", "{}"), Finish("tool_calls"));
        server.Reply(Text("It rose."), Finish("stop"));
        server.Reply(Text("Again."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);
        chat.Tools.Result = new("""{"status":"ok","summary":"Traffic"}""", IsError: false) { Images = [new IntelligenceImage([1, 2, 3], "image/png")] };

        var turn = await chat.AskAsync("Show the graph");
        Assert.Equal(sees, server.Asked[1].ToJsonString().Contains("data:image/png;base64,AQID", StringComparison.Ordinal));
        Assert.Equal(!sees, server.Asked[1].ToJsonString().Contains("You can", StringComparison.Ordinal));

        await chat.AskAsync("And now?", turn.Session);
        Assert.DoesNotContain("base64", server.Asked[2].ToJsonString());
    }

    [Fact]
    public async Task Reasoning_is_left_out_of_the_answer()
    {
        var server = new Server();
        server.Reply(Text("<thi"), Text("nk>secret plan</th"), Text("ink>\n\nTwo alerts."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("How many?");

        Assert.Equal("Two alerts.", chat.Listener.Answer);
        Assert.DoesNotContain("plan", string.Concat(chat.Listener.Deltas));
    }

    [Fact]
    public async Task Text_that_only_looks_like_reasoning_at_first_is_kept()
    {
        var server = new Server();
        server.Reply(Text("<th"), Text("e answer>"), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("Odd");

        Assert.Equal("<the answer>", chat.Listener.Answer);
    }

    [Theory]
    [InlineData(404, "model 'chat' not found", "no longer has chat")]
    [InlineData(400, "This model's maximum context length is 4096 tokens", "longer than chat can read")]
    [InlineData(500, "model requires more system memory", "enough memory")]
    [InlineData(400, "something odd", "something odd")]
    [InlineData(401, "no", "API key")]
    public async Task A_refused_question_says_what_to_do(int status, string said, string expected)
    {
        var server = new Server();
        server.Refuse(status, said);
        await using var chat = await Chat.StartAsync(server);

        var error = await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Overview"));

        Assert.Contains(expected, error.Message);
        Assert.False(error.SessionLost);
        Assert.Null(error.State);
    }

    [Fact]
    public async Task A_long_chat_that_no_longer_fits_starts_again_from_what_it_shows()
    {
        var server = new Server();
        server.Reply(Text("One."), Finish("stop"));
        server.Refuse(400, "the request exceeds the available context size");
        await using var chat = await Chat.StartAsync(server);
        var turn = await chat.AskAsync("First");

        Assert.True((await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Second", turn.Session))).SessionLost);
    }

    [Fact]
    public async Task A_conversation_from_before_a_restart_is_reported_lost()
    {
        await using var chat = await Chat.StartAsync(new Server());

        Assert.True((await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Again", "from-before"))).SessionLost);
    }

    [Fact]
    public async Task Another_server_never_gets_the_conversation_held_with_this_one()
    {
        var server = new Server();
        server.Reply(Text("One."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);
        var turn = await chat.AskAsync("First");

        await chat.Provider.CheckAsync("https://other.example.net", default);

        Assert.True((await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Second", turn.Session))).SessionLost);
        Assert.Single(server.Asked);
    }

    [Fact]
    public async Task An_error_in_the_stream_or_a_dropped_connection_fails_the_answer()
    {
        var server = new Server();
        server.Reply(Text("Two "), """{"error":{"message":"runner stopped"}}""");
        server.Reply(Text("Two "));
        await using var chat = await Chat.StartAsync(server);

        Assert.Contains("runner stopped", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("One"))).Message);
        Assert.Contains("closed before the answer finished", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("Two"))).Message);
    }

    [Fact]
    public async Task A_server_that_answers_all_at_once_works_too()
    {
        var server = new Server();
        server.Whole("""{"choices":[{"message":{"role":"assistant","content":"Two alerts."},"finish_reason":"stop"}]}""");
        await using var chat = await Chat.StartAsync(server);

        await chat.AskAsync("How many?");

        Assert.Equal("Two alerts.", chat.Listener.Answer);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"choices":[{}]}""")]
    public async Task A_whole_reply_that_cannot_be_read_fails_the_answer(string json)
    {
        var server = new Server();
        server.Whole(json);
        await using var chat = await Chat.StartAsync(server);

        Assert.Contains("couldn't read", (await Assert.ThrowsAsync<AgentProviderException>(() => chat.AskAsync("How many?"))).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stopping_or_retiring_ends_an_answer_at_once(bool retire)
    {
        var server = new Server { Hang = true };
        await using var chat = await Chat.StartAsync(server);
        using var stop = new CancellationTokenSource();
        var asking = chat.AskAsync("Slow", stop: stop.Token);
        while (server.Asked.Count == 0) await Task.Delay(5);

        if (retire) await chat.Provider.RetireAsync();
        else await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_temporary_chat_leaves_nothing_behind()
    {
        var server = new Server();
        server.Reply(Text("One."), Finish("stop"));
        await using var chat = await Chat.StartAsync(server);

        Assert.Null((await chat.AskAsync("First", temporary: true)).Session);
    }

    private static string Text(string text) => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) }.ToJsonString();

    private static string Finish(string reason) => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject(), ["finish_reason"] = reason }) }.ToJsonString();

    private static string Call(int index, string? id, string? name, string arguments) => new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject
        {
            ["delta"] = new JsonObject
            {
                ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = index, ["id"] = id, ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments } }),
            },
        }),
    }.ToJsonString();

    internal sealed class Keys : ILocalModelKeyStore
    {
        public LocalModelKey? Saved { get; set; }
        /// <summary>A key is stored, but the keychain that opens it is out of reach.</summary>
        public bool Unreadable { get; init; }
        public LocalModelKey? Load() => Unreadable ? null : Saved;
        /// <summary>The computer's secret storage can't be written to.</summary>
        public bool Locked { get; set; }
        public bool Save(LocalModelKey key)
        {
            if (!Locked) Saved = key;
            return !Locked;
        }

        public bool Clear()
        {
            if (!Locked) Saved = null;
            return !Locked;
        }
    }

    internal sealed record Received(string Path, string? Authorization);

    /// <summary>A scripted model server: replies in the order they're queued.</summary>
    internal sealed class Server : HttpMessageHandler
    {
        private readonly ConcurrentQueue<Func<HttpResponseMessage>> _replies = new();

        public string[] Models { get; set; } = ["chat"];
        public Dictionary<string, string[]> Abilities { get; } = new();
        public bool Describes { get; set; } = true;
        public HttpStatusCode ModelsStatus { get; set; } = HttpStatusCode.OK;
        public HttpRequestError? Unreachable { get; set; }
        public bool Hang { get; init; }
        public string? SlowHost { get; init; }
        public TaskCompletionSource? Slow { get; init; }
        public string[]? Always { get; init; }
        public List<Received> Requests { get; } = new();
        public List<JsonNode> Asked { get; } = new();

        public LocalAgentProvider Provider(ILocalModelKeyStore? keys = null) => new(keys ?? new Keys(), NullLogger.Instance, this);

        public void Reply(params string[] chunks) => _replies.Enqueue(() => Stream(chunks));

        public void Whole(string json) => _replies.Enqueue(() => Json(json));

        public void Refuse(int status, string message)
            => _replies.Enqueue(() => Json(new JsonObject { ["error"] = new JsonObject { ["message"] = message } }.ToJsonString(), (HttpStatusCode)status));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Unreachable is { } error) throw new HttpRequestException(error, "synthetic");
            Requests.Add(new(request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            if (request.RequestUri.Host == SlowHost) await Slow!.Task;
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            if (request.RequestUri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
            {
                if (ModelsStatus != HttpStatusCode.OK) return new HttpResponseMessage(ModelsStatus);
                var ids = Abilities.Count > 0 ? Abilities.Keys.ToArray() : Models;
                return Json(new JsonObject { ["data"] = new JsonArray(ids.Select(id => (JsonNode)new JsonObject { ["id"] = id }).ToArray()) }.ToJsonString());
            }

            if (request.RequestUri.AbsolutePath == "/api/show")
            {
                var abilities = Abilities.GetValueOrDefault((string)body!["model"]!) ?? ["completion", "tools"];
                return Describes ? Json(JsonSerializer.Serialize(new { capabilities = abilities })) : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            Asked.Add(body!);
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return Always is { } always ? Stream(always) : _replies.TryDequeue(out var reply) ? reply() : throw new InvalidOperationException("No reply was scripted.");
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static HttpResponseMessage Stream(string[] chunks)
            => new(HttpStatusCode.OK) { Content = new StringContent(string.Concat(chunks.Select(c => "data: " + c + "\n\n")), Encoding.UTF8, "text/event-stream") };
    }

    private sealed class Chat : IAsyncDisposable
    {
        private AgentToolBridge _bridge = null!;
        private AgentToolSession _session = null!;

        public required LocalAgentProvider Provider { get; init; }
        public FakeTools Tools { get; } = new();
        public Listener Listener { get; } = new();

        public static async Task<Chat> StartAsync(Server server)
        {
            var chat = new Chat { Provider = server.Provider() };
            Assert.True((await chat.Provider.CheckAsync("localhost:11434", default)).IsReady);
            chat._bridge = new AgentToolBridge(chat.Tools, NullLogger.Instance);
            chat._session = await chat._bridge.OpenSessionAsync(default);
            return chat;
        }

        public async Task<AgentTurnResult> AskAsync(string question, string? session = null, bool temporary = false, CancellationToken stop = default, string? account = null)
        {
            Listener.Deltas.Clear();
            using (_session.BeginTurn(Listener, stop))
                return await Provider.AskAsync(new AgentTurn(question, "chat", null, "Instructions", session, temporary, null, false, account), _session, Listener, stop);
        }

        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            _session.Dispose();
            await _bridge.DisposeAsync();
        }
    }

    private sealed class FakeTools : IIntelligenceTools
    {
        public int Calls;

        public IntelligenceToolResult Result { get; set; } = new("""{"status":"ok","summary":"42 devices"}""", IsError: false);

        public Task<IReadOnlyList<IntelligenceTool>> GetToolsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<IntelligenceTool>>(
            [
                new("network_overview", "Counts", JsonSerializer.SerializeToElement(new { type = "object" })),
                new("delete_device", "Not approved", JsonSerializer.SerializeToElement(new { type = "object" })),
            ]);

        public Task<IntelligenceToolResult> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(Result);
        }
    }

    private sealed class Listener : IIntelligenceListener
    {
        public List<string> Deltas { get; } = new();
        public string? Answer { get; private set; }
        public void OnText(string delta) => Deltas.Add(delta);
        public void OnAnswerCompleted(string text) => Answer = text;
        public void OnToolStarted(string name, string arguments) { }
        public void OnToolFinished(string name, bool isError) { }
        public void OnImage(IntelligenceImage image) { }
    }
}
