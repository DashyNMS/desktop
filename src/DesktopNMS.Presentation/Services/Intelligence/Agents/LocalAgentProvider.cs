using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services.Intelligence.Agents;

/// <summary>
/// A model on the user's own server (#318) - Ollama, LM Studio, llama.cpp,
/// vLLM or anything else with an OpenAI-compatible API - as a Desktop
/// Intelligence provider.
/// </summary>
/// <remarks>
/// <para>
/// Unlike the other agents nothing runs the tool loop for it, so this does:
/// it streams a reply, runs the lookups the model asked for through the same
/// <see cref="AgentToolSession"/> - and so the same allowlist, limits and
/// read-only rules - and asks again with the results.
/// </para>
/// <para>
/// Requests go to the address in Settings and nowhere else: redirects aren't
/// followed, no proxy is used, the API key is only sent to the server it was entered for, and a
/// failure is reported rather than answered by another provider. The server
/// keeps no conversation, so this holds each one in memory; after a restart
/// the chat carries on from what it shows.
/// </para>
/// </remarks>
public sealed class LocalAgentProvider : IAgentProvider
{
    /// <summary>The most times one question goes back to the model with results - as many as the ChatGPT route.</summary>
    internal const int MaxRounds = IntelligenceConversation.MaxToolRounds;

    /// <summary>Rounds in a row in which no tool call could be read, before giving up on the model.</summary>
    private const int MaxUnreadableRounds = 3;

    private const int MaxSessions = 32;

    /// <summary>More than any answer needs: a server that never stops is stopped.</summary>
    private const int MaxReplyChars = 400_000;

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How long a reply may say nothing. Long, as a large model can take minutes to load and read the question.</summary>
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromMinutes(10);

    private readonly ILocalModelKeyStore _keys;
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly object _sync = new();

    /// <summary>Each conversation's messages by session, without the instructions, which can change between questions.</summary>
    private readonly Dictionary<string, (long Used, IReadOnlyList<JsonObject> Messages)> _sessions = new(StringComparer.Ordinal);

    /// <summary>Models the server refused tools for, though it hadn't said so beforehand.</summary>
    private readonly HashSet<string> _withoutTools = new(StringComparer.Ordinal);
    private CancellationTokenSource _lifetime = new();
    private Connection? _connection;
    private IReadOnlyList<AgentModel> _models = Array.Empty<AgentModel>();
    private long _uses;
    private int _checks;

    public LocalAgentProvider(ILocalModelKeyStore keys, ILogger logger, HttpMessageHandler? handler = null)
    {
        _keys = keys;
        _logger = logger;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
        {
            // Replies stream for as long as they need; each step has its own limit.
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
    }

    public string Id => AppSettings.IntelligenceProviderLocal;

    public string Name => "Local model";

    public string Company => _connection is { } connection ? "the server at " + connection.Address.Display : "your model server";

    public AgentCapabilities Capabilities { get; } = new(WebSearch: false, Images: false, Usage: false);

    /// <summary>The saved key, for Settings to show whether there is one and to save or clear it.</summary>
    internal ILocalModelKeyStore Keys => _keys;

    /// <summary>A key typed in Settings and not saved yet, used for the server it was typed for until it's applied or dropped. Null uses the saved one.</summary>
    internal LocalModelKey? UnsavedKey { get; set; }

    public bool ModelsChanged { get; private set; }

    // ---------------------------------------------------- Checking

    public async Task<AgentProviderStatus> CheckAsync(string? address, CancellationToken cancellationToken)
    {
        // Checks can overlap - the tab opening, then Settings saving another address. Only the last one asked for
        // decides where questions go, whichever finishes last.
        var check = Interlocked.Increment(ref _checks);
        void Use(Connection? connection, IReadOnlyList<AgentModel>? models = null)
        {
            lock (_sync)
            {
                if (check != _checks) return;

                // Another server never gets what was said to this one, and its models of the same name are its own.
                if (_connection?.Address != connection?.Address)
                {
                    _sessions.Clear();
                    _withoutTools.Clear();
                }

                _connection = connection;
                if (models is not null) _models = models;
            }
        }

        if (LocalModelAddress.Parse(address, out var error) is not { } server)
        {
            Use(null);
            return error is null ? new AgentProviderStatus(AgentProviderState.NotInstalled) : new AgentProviderStatus(AgentProviderState.Unavailable, Detail: error);
        }

        var connection = new Connection(server, UnsavedKey is { } typed && typed.Origin == server.Origin ? typed.Key
            : _keys.Load() is { } saved && saved.Origin == server.Origin ? saved.Key : null);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            var models = await ReadModelsAsync(connection, limit.Token).ConfigureAwait(false);
            Use(connection, models);
            if (models.Count == 0)
            {
                return new AgentProviderStatus(AgentProviderState.Unavailable,
                    Detail: "The server answered but has no chat models. Download one there, then test the connection again.");
            }

            return new AgentProviderStatus(AgentProviderState.Ready, AccountKey: Account(server), AccountText: server.Display);
        }
        catch (AgentProviderException ex)
        {
            Use(null);
            return new AgentProviderStatus(AgentProviderState.Unavailable, Detail: ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Use(null);
            return new AgentProviderStatus(AgentProviderState.Unavailable, Detail: Unreachable(server) + " It didn't answer in time.");
        }
    }

    private static string Account(LocalModelAddress server) => CodexAgentProvider.Digest("local", server.Api.AbsoluteUri);

    public Task<IReadOnlyList<AgentModel>> ListModelsAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ModelsChanged = false;
            return Task.FromResult<IReadOnlyList<AgentModel>>(_models.Select(m => _withoutTools.Contains(m.Id) ? m with { Tools = false } : m).ToList());
        }
    }

    public Task<AgentUsage?> ReadUsageAsync(CancellationToken cancellationToken) => Task.FromResult<AgentUsage?>(null);

    private async Task<IReadOnlyList<AgentModel>> ReadModelsAsync(Connection connection, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connection, HttpMethod.Get, connection.Address.Endpoint("models"), null, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await FailureAsync(connection, response, null, cancellationToken).ConfigureAwait(false);
        var ids = (await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false))?["data"] is JsonArray data
            ? data.OfType<JsonObject>().Select(m => Text(m["id"])).OfType<string>().Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList()
            : throw new AgentProviderException(NotCompatible(connection.Address), IntelligenceFailure.Network);

        // The OpenAI API doesn't say what a model can do. Ollama's own does; a server without it is asked nothing more.
        var models = new List<AgentModel>();
        var described = true;
        foreach (var id in ids)
        {
            var abilities = described ? await AbilitiesAsync(connection, id, cancellationToken).ConfigureAwait(false) : null;
            described = abilities is not null;
            if (abilities is { Count: > 0 } && !abilities.Contains("completion")) continue;
            models.Add(new AgentModel(id, id, Array.Empty<string>(),
                Tools: abilities is { Count: > 0 } ? abilities.Contains("tools") : null,
                Images: abilities is { Count: > 0 } ? abilities.Contains("vision") : null));
        }

        return models.OrderByDescending(m => m.Tools != false).ToList();
    }

    /// <summary>What Ollama says the model can do - "completion", "tools", "vision" - or null from a server that isn't Ollama.</summary>
    private async Task<IReadOnlySet<string>?> AbilitiesAsync(Connection connection, string model, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(connection, HttpMethod.Post, new Uri(connection.Address.Display + "/api/show"),
                new JsonObject { ["model"] = model }, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return (await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false))?["capabilities"] is JsonArray abilities
                ? abilities.Select(Text).OfType<string>().ToHashSet(StringComparer.Ordinal)
                : null;
        }
        catch (AgentProviderException)
        {
            return null;
        }
    }

    // ---------------------------------------------------- Asking

    public async Task<AgentTurnResult> AskAsync(AgentTurn turn, AgentToolSession tools, IIntelligenceListener listener, CancellationToken cancellationToken)
    {
        Connection connection;
        List<JsonObject> messages;
        CancellationToken lifetime;
        lock (_sync)
        {
            connection = _connection ?? throw new AgentProviderException("The local model server isn't connected. Test the connection in Settings › Providers.", IntelligenceFailure.Network);

            // Settings can try another server while a question is being prepared: it goes to the one it was asked of, or nowhere.
            if (turn.Account is { } account && account != Account(connection.Address)) throw new AgentProviderException("The local model server changed before the question was sent. Ask again.", IntelligenceFailure.Network);
            lifetime = _lifetime.Token;
            if (turn.Session is null) messages = new();
            else if (_sessions.TryGetValue(turn.Session, out var kept)) messages = kept.Messages.ToList();
            else throw new AgentProviderException("DashyNMS no longer holds this conversation.", IntelligenceFailure.Model) { SessionLost = true };
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        var continued = messages.Count > 0;
        messages.Add(Message("user", (turn.Preamble ?? string.Empty) + turn.Question));
        await RunAsync(new Asking(connection, turn, messages, continued), tools, listener, stop.Token).ConfigureAwait(false);
        stop.Token.ThrowIfCancellationRequested();
        if (turn.Temporary) return new AgentTurnResult(null, null);

        var session = turn.Session ?? Guid.NewGuid().ToString("N");
        lock (_sync)
        {
            // Retired or connected elsewhere as it finished: the conversation belongs to a server that's no longer the one in use.
            if (lifetime.IsCancellationRequested || _connection?.Address != connection.Address) return new AgentTurnResult(null, null);
            _sessions[session] = (++_uses, messages.Select(WithoutImages).ToList());
            if (_sessions.Count > MaxSessions) _sessions.Remove(_sessions.MinBy(s => s.Value.Used).Key);
        }

        return new AgentTurnResult(session, null);
    }

    public async Task RetireAsync()
    {
        CancellationTokenSource old;
        lock (_sync)
        {
            old = _lifetime;
            _lifetime = new CancellationTokenSource();
            _sessions.Clear();
            _withoutTools.Clear();
        }

        await old.CancelAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await RetireAsync().ConfigureAwait(false);
        _http.Dispose();
    }

    private async Task RunAsync(Asking asking, AgentToolSession tools, IIntelligenceListener listener, CancellationToken cancellationToken)
    {
        var (_, turn, messages, _) = asking;
        AgentModel? model;
        bool useTools;
        lock (_sync)
        {
            model = _models.FirstOrDefault(m => m.Id == turn.Model);
            useTools = model?.Tools != false && !_withoutTools.Contains(turn.Model);
        }

        JsonArray? offered = null;
        if (useTools)
        {
            try
            {
                offered = Functions(await tools.ListToolsAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (IntelligenceException ex)
            {
                throw new AgentProviderException(ex.Message, IntelligenceFailure.Tools);
            }
        }

        var unreadable = 0;
        var spoke = false;
        for (var round = 0; ; round++)
        {
            // Out of rounds: without tools on offer, the model has to answer from what it has.
            var request = new JsonObject
            {
                ["model"] = turn.Model,
                ["messages"] = new JsonArray([Message("system", offered is null ? turn.Instructions + WithoutTools : turn.Instructions), .. messages.Select(m => m.DeepClone())]),
                ["stream"] = true,
            };
            if (offered is { Count: > 0 } && round < MaxRounds) request["tools"] = offered.DeepClone();

            Reply reply;
            try
            {
                var separator = spoke;
                reply = await ReadReplyAsync(asking, request, text =>
                {
                    listener.OnText(separator ? "\n\n" + text : text);
                    separator = false;
                    spoke = true;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (ToolsRefusedException) when (!request.ContainsKey("tools"))
            {
                throw new AgentProviderException($"{turn.Model} can't take part in a chat that has used network tools. Start a new chat, or choose another model.", IntelligenceFailure.Model);
            }
            catch (ToolsRefusedException)
            {
                // Asked again without them, and remembered, so the picker says so from here on.
                lock (_sync)
                {
                    if (_connection?.Address == asking.Connection.Address)
                    {
                        _withoutTools.Add(turn.Model);
                        ModelsChanged = true;
                    }
                }

                offered = null;
                continue;
            }

            if (reply.Calls.Count == 0)
            {
                if (WroteToolCall(reply.Text))
                {
                    throw new AgentProviderException($"{turn.Model} wrote its lookup as text instead of asking for it, so nothing was looked up. Choose a model with tool support, or update its template on the server.", IntelligenceFailure.Model);
                }

                if (reply.CutShort && reply.Text.Length == 0) throw TooLong(turn.Model);
                var answer = reply.CutShort ? reply.Text + "\n\n_The model reached its length limit, so this answer is cut short._" : reply.Text;
                messages.Add(Message("assistant", answer));
                if (answer.Length > 0) listener.OnAnswerCompleted(answer);
                return;
            }

            if (round >= MaxRounds) throw new AgentProviderException($"{turn.Model} kept looking things up without answering. Ask something narrower, or choose another model.", IntelligenceFailure.Model);

            // Only what was offered is run: a model said to answer from the chat alone doesn't get to look things up.
            if (!request.ContainsKey("tools")) throw new AgentProviderException($"{turn.Model} asked to look something up, though it was given no network tools. Try again, or choose a model with tool support.", IntelligenceFailure.Model);
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = reply.Text, ["tool_calls"] = new JsonArray(reply.Calls.Select(c => (JsonNode)c.ToJson()).ToArray()) });
            var images = new List<JsonObject>();
            var readable = false;
            foreach (var call in reply.Calls)
            {
                string result;
                if (call.Read() is { } arguments)
                {
                    readable = true;
                    result = Result(await tools.CallToolAsync(new JsonObject { ["name"] = call.Name, ["arguments"] = arguments }, cancellationToken).ConfigureAwait(false), model?.Images == true, images);
                }
                else
                {
                    result = "Not run: the arguments weren't a JSON object. Call the tool again with arguments that match its schema.";
                }

                cancellationToken.ThrowIfCancellationRequested();
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = result });
            }

            unreadable = readable ? 0 : unreadable + 1;
            if (unreadable >= MaxUnreadableRounds)
            {
                throw new AgentProviderException($"{turn.Model} kept sending lookups DashyNMS couldn't read. Try again, or choose a model with better tool support.", IntelligenceFailure.Model);
            }

            // A tool's answer is text only in this API, so a graph follows as something to look at.
            if (images.Count > 0) messages.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray([new JsonObject { ["type"] = "text", ["text"] = "The graphs from those lookups:" }, .. images]) });
        }
    }

    private const string WithoutTools = "\n\nNo tools are available to you in this chat, whatever is said above. You can't look anything up on the network. " +
        "Answer only from what the conversation contains, and when a question needs live data, say plainly that this model can't look it up. Never invent devices, states or figures.";

    /// <summary>One streamed reply: its text as it comes, and the tool calls put back together from their pieces.</summary>
    private async Task<Reply> ReadReplyAsync(Asking asking, JsonObject request, Action<string> onText, CancellationToken cancellationToken)
    {
        var connection = asking.Connection;
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        silence.CancelAfter(SilenceTimeout);
        var reply = new Reply();
        var text = new ReasoningFilter(delta =>
        {
            reply.Append(delta);
            onText(delta);
        });
        try
        {
            using var response = await SendAsync(connection, HttpMethod.Post, connection.Address.Endpoint("chat/completions"), request, silence.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw await FailureAsync(connection, response, asking, silence.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentType?.MediaType is "application/json")
            {
                // A server that doesn't stream answers all at once.
                var whole = await ReadJsonAsync(response, silence.Token).ConfigureAwait(false);
                Read(whole, "message", reply, text, asking);
                if ((whole as JsonObject)?["choices"] is not JsonArray { Count: > 0 } choices || (choices[0] as JsonObject)?["message"] is not JsonObject)
                {
                    throw new AgentProviderException($"The server at {connection.Address.Display} sent a reply DashyNMS couldn't read. Check its log, then try again.", IntelligenceFailure.Network);
                }
            }
            else
            {
                await using var stream = await response.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var finished = false;
                while (await reader.ReadLineAsync(silence.Token).ConfigureAwait(false) is { } line)
                {
                    silence.CancelAfter(SilenceTimeout);
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = line["data:".Length..].Trim();
                    if (data == "[DONE]")
                    {
                        finished = true;
                        break;
                    }

                    JsonNode? chunk;
                    try
                    {
                        chunk = JsonNode.Parse(data);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    finished |= Read(chunk, "delta", reply, text, asking);
                }

                if (!finished) throw Interrupted(connection.Address);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentProviderException($"The server at {connection.Address.Display} stopped answering. Check it's still running, then try again.", IntelligenceFailure.Network);
        }
        catch (IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Interrupted(connection.Address);
        }

        text.Finish();
        return reply;
    }

    private static AgentProviderException Interrupted(LocalModelAddress address)
        => new($"The connection to {address.Display} closed before the answer finished. The server may have run out of memory; check its log, then try again.", IntelligenceFailure.Network);

    /// <summary>Takes in one piece of a reply. True once the server says it has finished.</summary>
    private static bool Read(JsonNode? chunk, string part, Reply reply, ReasoningFilter text, Asking asking)
    {
        if (chunk is not JsonObject body) return false;
        if (body["error"] is { } error) throw Refusal(ErrorText(error), asking);
        if (body["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject choice) return false;
        if (choice[part] is JsonObject message)
        {
            if (Text(message["content"]) is { Length: > 0 } content) text.Add(content);
            foreach (var call in (message["tool_calls"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>()) reply.Add(call);
        }

        if (Text(choice["finish_reason"]) is not { Length: > 0 } finish) return false;
        reply.CutShort = finish == "length";
        return true;
    }

    // ---------------------------------------------------- HTTP

    private async Task<HttpResponseMessage> SendAsync(Connection connection, HttpMethod method, Uri address, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address);
        if (connection.Key is { } key)
        {
            // Never through AddWithoutValidation: a key with a line break in it mustn't become another header.
            if (!AuthenticationHeaderValue.TryParse("Bearer " + key, out var header)) throw new AgentProviderException("The API key has characters that can't be sent. Enter it again in Settings › Providers.", IntelligenceFailure.SignIn);
            request.Headers.Authorization = header;
        }

        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            return await _http.SendAsync(request, method == HttpMethod.Get ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning("Intelligence: the local model server couldn't be reached ({Error})", ex.HttpRequestError);
            throw new AgentProviderException(ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => $"No server called {address.Host} was found. Check the address.",
                HttpRequestError.SecureConnectionError => $"DashyNMS couldn't make a secure connection to {connection.Address.Display}. Its certificate must be trusted by this computer, or use http if that's what the server speaks.",
                _ => Unreachable(connection.Address),
            }, IntelligenceFailure.Network);
        }
    }

    private static async Task<JsonNode?> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>A refused request in words that say what to do about it.</summary>
    private static async Task<Exception> FailureAsync(Connection connection, HttpResponseMessage response, Asking? asking, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400) return new AgentProviderException($"{connection.Address.Display} sends requests on to another address, which DashyNMS doesn't follow. Enter that address instead.", IntelligenceFailure.Network);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new AgentProviderException(connection.Key is null
                ? "The server needs an API key. Enter it in Settings › Providers."
                : "The server refused the API key. Check it in Settings › Providers.", IntelligenceFailure.SignIn);
        }

        var said = ErrorText((await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false))?["error"]);
        if (asking is not null && (said.Length > 0 || response.StatusCode == HttpStatusCode.NotFound)) return Refusal(said, asking, response.StatusCode);
        return new AgentProviderException(response.StatusCode == HttpStatusCode.NotFound
            ? NotCompatible(connection.Address)
            : $"The server at {connection.Address.Display} answered with an error (HTTP {status}). Check its log, then try again.", IntelligenceFailure.Network);
    }

    /// <summary>What the server said about a question it wouldn't answer. The API has no error codes for these that servers agree on, so it goes by their words.</summary>
    private static Exception Refusal(string said, Asking asking, HttpStatusCode status = HttpStatusCode.OK)
    {
        bool Says(params string[] words) => words.All(word => said.Contains(word, StringComparison.OrdinalIgnoreCase));

        var model = asking.Turn.Model;
        if (Says("support", "tool") || Says("tool", "--jinja") || Says("tool choice", "requires")) return new ToolsRefusedException();
        if (Says("context", "length") || Says("context", "window") || Says("context", "size") || Says("exceed", "token") || Says("too long"))
        {
            // Only what the chat shows goes with it next time: earlier lookups are most of what fills the context.
            return asking.Continued && asking.Messages[^1]["role"]?.GetValue<string>() == "user"
                ? new AgentProviderException(TooLong(model).Message, IntelligenceFailure.Model) { SessionLost = true }
                : TooLong(model);
        }

        if (status == HttpStatusCode.NotFound || Says("model", "not found") || Says("model", "does not exist"))
        {
            return new AgentProviderException($"The server no longer has {model}. Download it there again, or choose another model.", IntelligenceFailure.Model);
        }

        if (Says("memory")) return new AgentProviderException($"The server doesn't have enough memory for {model}. Choose a smaller model.", IntelligenceFailure.Model);
        return new AgentProviderException(said.Length > 0 ? $"The model server refused the question: {said}" : "The model server refused the question. Check its log, then try again.", IntelligenceFailure.Model);
    }

    private static AgentProviderException TooLong(string model)
        => new($"This question and its lookups are longer than {model} can read at once. Start a new chat, ask something narrower, or raise the model's context length on the server.", IntelligenceFailure.Model);

    private static string Unreachable(LocalModelAddress address) => $"DashyNMS couldn't reach {address.Display}. Check the server is running and the address is right.";

    private static string NotCompatible(LocalModelAddress address) => $"The server at {address.Display} doesn't have an OpenAI-compatible API there. Check the address and port.";

    /// <summary>An error's message on one short line: it's shown to the person, never logged.</summary>
    private static string ErrorText(JsonNode? error)
    {
        var text = Text(error) ?? Text((error as JsonObject)?["message"]) ?? string.Empty;
        var line = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // ---------------------------------------------------- Messages

    private static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    /// <summary>The tools as this API takes them, from their MCP form.</summary>
    private static JsonArray Functions(JsonObject listed) => new((listed["tools"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(tool => (JsonNode)new JsonObject
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = tool["name"]?.DeepClone(),
            ["description"] = tool["description"]?.DeepClone(),
            ["parameters"] = tool["inputSchema"]?.DeepClone(),
        },
    }).ToArray());

    /// <summary>A lookup's result as text, with its graphs set aside for a model that can see them.</summary>
    private static string Result(JsonObject result, bool canSee, List<JsonObject> images)
    {
        var text = new StringBuilder();
        foreach (var part in (result["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            if (Text(part["text"]) is { } said) text.AppendLine(said);
            else if (canSee) images.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{Text(part["mimeType"])};base64,{Text(part["data"])}" } });
            else text.AppendLine("[The graph is shown to the user. You can't see it, so describe it only from the figures above.]");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Graphs are looked at once: kept, they'd fill the model's context for the rest of the chat.</summary>
    private static JsonObject WithoutImages(JsonObject message)
        => message["content"] is JsonArray ? Message("user", "[Graphs shown earlier.]") : message;

    /// <summary>A model whose template has no tool support often writes the call out instead, in one of these forms.</summary>
    private static bool WroteToolCall(string text)
    {
        var start = text.TrimStart();
        return start.StartsWith("<tool_call>", StringComparison.Ordinal) || start.StartsWith("[TOOL_CALLS]", StringComparison.Ordinal) || start.StartsWith("<function=", StringComparison.Ordinal);
    }

    private sealed record Connection(LocalModelAddress Address, string? Key)
    {
        // A record prints its members, and this one holds a key.
        public override string ToString() => Address.Display;
    }

    /// <param name="Continued">The conversation has earlier turns that could be dropped to make room.</param>
    private sealed record Asking(Connection Connection, AgentTurn Turn, List<JsonObject> Messages, bool Continued);

    private sealed class ToolsRefusedException : Exception;

    /// <summary>A reply being put together.</summary>
    private sealed class Reply
    {
        private readonly StringBuilder _text = new();
        private int _received;

        public string Text => _text.ToString().Trim();

        public List<Call> Calls { get; } = new();

        public bool CutShort { get; set; }

        public void Append(string text)
        {
            Count(text.Length);
            _text.Append(text);
        }

        /// <summary>Adds to a call by its index; a server that leaves the index out sends each call whole.</summary>
        public void Add(JsonObject piece)
        {
            var id = LocalAgentProvider.Text(piece["id"]);
            var index = piece["index"] is JsonValue value && value.TryGetValue<int>(out var number) ? number : (int?)null;
            var call = index is null ? null : Calls.FirstOrDefault(c => c.Index == index);
            if (call is null)
            {
                if (Calls.Count >= AgentToolSession.MaxToolCalls) return;
                call = new Call { Index = index, Id = id is { Length: > 0 } ? id : "call_" + Guid.NewGuid().ToString("N")[..12] };
                Calls.Add(call);
            }

            if (piece["function"] is not JsonObject function) return;
            if (LocalAgentProvider.Text(function["name"]) is { Length: > 0 } name) call.Name = name;

            // Some servers send the arguments as an object rather than as text holding one.
            var arguments = function["arguments"] is JsonObject whole ? whole.ToJsonString() : LocalAgentProvider.Text(function["arguments"]) ?? string.Empty;
            Count(arguments.Length);
            call.Arguments.Append(arguments);
        }

        private void Count(int characters)
        {
            _received += characters;
            if (_received > MaxReplyChars) throw new AgentProviderException("The model's reply never ended, so it was stopped. Try again, or choose another model.", IntelligenceFailure.Model);
        }
    }

    private sealed class Call
    {
        public int? Index { get; init; }

        public required string Id { get; init; }

        public string Name { get; set; } = string.Empty;

        public StringBuilder Arguments { get; } = new();

        /// <summary>The arguments, or null when they aren't an object. None at all is an empty one.</summary>
        public JsonObject? Read()
        {
            var text = Arguments.ToString();
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The call as history keeps it. Arguments that couldn't be read go back empty: some servers refuse the whole conversation over them.</summary>
        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = Name, ["arguments"] = Read()?.ToJsonString() ?? "{}" },
        };
    }

    /// <summary>
    /// Leaves out reasoning written into the answer as &lt;think&gt;…&lt;/think&gt;, as
    /// servers do when they don't separate it. Only at the start of a reply,
    /// so an answer that mentions the tag keeps it.
    /// </summary>
    internal sealed class ReasoningFilter(Action<string> onText)
    {
        private const string Open = "<think>";
        private const string Close = "</think>";
        private readonly StringBuilder _held = new();
        private bool _thinking;
        private bool _passing;

        public void Add(string delta)
        {
            if (_passing)
            {
                onText(delta);
                return;
            }

            _held.Append(delta);
            var held = _held.ToString();
            if (!_thinking)
            {
                var start = held.TrimStart();
                if (start.StartsWith(Open, StringComparison.Ordinal)) _thinking = true;
                else if (Open.StartsWith(start, StringComparison.Ordinal)) return;
                else
                {
                    Pass(held);
                    return;
                }
            }

            var end = held.IndexOf(Close, StringComparison.Ordinal);
            if (end >= 0) Pass(held[(end + Close.Length)..].TrimStart());
            else if (held.Length > MaxReplyChars) throw new AgentProviderException("The model kept reasoning without answering, so it was stopped. Try again, or choose another model.", IntelligenceFailure.Model);
        }

        /// <summary>The reply ended: what was held back in case it was a tag wasn't one.</summary>
        public void Finish()
        {
            if (!_passing && !_thinking) Pass(_held.ToString());
        }

        private void Pass(string text)
        {
            _passing = true;
            _held.Clear();
            if (text.Length > 0) onText(text);
        }
    }
}
