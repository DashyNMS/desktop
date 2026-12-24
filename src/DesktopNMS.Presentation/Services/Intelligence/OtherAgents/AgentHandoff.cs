using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services.Intelligence.OtherAgents;

/// <summary>
/// Gives the network tools that another agent started this app's connection
/// (#333), so no token or password is ever in that agent's configuration. The
/// tools ask over a named pipe - a socket in the app's data folder off
/// Windows - that only the same user of this computer can open.
/// </summary>
/// <remarks>
/// The other end is DashyNMS.Mcp's Handoff folder, where the exchange is
/// described: a line of JSON each way, then another from here whenever
/// something changes. The connection closing withdraws what it was given.
/// </remarks>
internal sealed class AgentHandoff : IAsyncDisposable
{
    /// <summary>What an agent's configuration sets for the tools: where to ask, which isn't a secret.</summary>
    public const string AddressKey = "DASHYNMS_HANDOFF";

    private const int Protocol = 1;

    /// <summary>macOS allows a socket's path 104 bytes with its closing zero, Linux 108.</summary>
    private const int MaximumSocketPath = 103;

    private static readonly TimeSpan PatienceWithAgent = TimeSpan.FromSeconds(10);

    private readonly Func<string> _answer;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<SemaphoreSlim, Task> _connections = new();
    private readonly object _sync = new();
    private Task? _listening;

    /// <param name="answer">The line to send now: <see cref="Settings"/> or <see cref="Refusal"/>. Called on any thread.</param>
    public AgentHandoff(string address, Func<string> answer, ILogger logger) => (Address, _answer, _logger) = (address, answer, logger);

    public string Address { get; }

    public bool IsListening => _listening is not null;

    /// <summary>The same for the whole life of a profile, as agents' configurations hold it.</summary>
    public static string AddressFor(string profile)
    {
        if (OperatingSystem.IsWindows()) return "DashyNMS." + ProfileId(profile) + ".mcp";
        var socket = Path.Combine(Path.GetFullPath(profile), "mcp.sock");
        return Encoding.UTF8.GetByteCount(socket) <= MaximumSocketPath ? socket : "/tmp/dashynms-" + ProfileId(profile) + ".sock";
    }

    internal static string ProfileId(string profile) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profile))))[..24];

    public static string Settings(IEnumerable<KeyValuePair<string, string>> settings)
        => JsonSerializer.Serialize(new { protocol = Protocol, settings = new Dictionary<string, string>(settings, StringComparer.Ordinal) });

    /// <param name="reason"><c>signed-out</c>, <c>off</c> or <c>settings</c>: the tools put each in words.</param>
    public static string Refusal(string reason) => JsonSerializer.Serialize(new { protocol = Protocol, refused = reason });

    /// <summary>Starts listening, once: not before an agent has been given the tools.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_listening is not null || _stop.IsCancellationRequested) return;
            _listening = Task.Run(() => ListenAsync(_stop.Token));
        }
    }

    /// <summary>Something the answer depends on may have changed.</summary>
    public void Refresh()
    {
        foreach (var changed in _connections.Keys) changed.Release();
    }

    public async ValueTask DisposeAsync()
    {
        Task? listening;
        lock (_sync)
        {
            _stop.Cancel();
            listening = _listening;
        }

        if (listening is not null) await listening.ConfigureAwait(false);
        await Task.WhenAll(_connections.Values).ConfigureAwait(false);
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        NamedPipeServerStream? turnedAway = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(Address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                if (OperatingSystem.IsWindows() && !IsOurs(pipe)) throw new UnauthorizedAccessException("The pipe's name is another user's.");
                if (turnedAway is not null) await turnedAway.DisposeAsync().ConfigureAwait(false);
                turnedAway = null;
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                // Listed before it's answered, so a change made meanwhile reaches it.
                var changed = new SemaphoreSlim(0);
                _connections[changed] = Task.CompletedTask;
                var serving = ServeAsync(pipe, changed, cancellationToken);
                pipe = null;
                _connections[changed] = serving;
                _ = serving.ContinueWith(_ => _connections.TryRemove(changed, out Task? _), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                // Closing.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
            {
                // Another user of this computer, turned away unanswered, or an address that can't be used yet.
                // Off Windows the socket closes with its last pipe, dropping whoever is waiting on
                // it, so this one is kept until the next is listening. On Windows it goes at once: an
                // agent could connect to it meanwhile, and nothing will answer there.
                _logger.LogWarning("Other agents: a connection wasn't accepted ({ErrorType})", ex.GetType().Name);
                if (pipe is not null)
                {
                    if (OperatingSystem.IsWindows()) await pipe.DisposeAsync().ConfigureAwait(false);
                    else turnedAway = pipe;
                    pipe = null;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (turnedAway is not null) await turnedAway.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the pipe is this user's. Windows gives every pipe of one name the
    /// permissions of the first, so another user who opened the name before the
    /// app could otherwise connect here and be given the credentials.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool IsOurs(NamedPipeServerStream pipe)
    {
        // The owner CurrentUserOnly gives a pipe: the administrators' group when the app runs as one.
        using var user = WindowsIdentity.GetCurrent();
        return user.Owner is { } owner && owner.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }

    /// <summary>One agent's tools, from asking until either side closes. Never throws.</summary>
    private async Task ServeAsync(NamedPipeServerStream pipe, SemaphoreSlim changed, CancellationToken cancellationToken)
    {
        await using var closing = pipe.ConfigureAwait(false);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<int> said = Task.FromResult(0);
        var change = Task.CompletedTask;
        try
        {
            if (!await AskedAsync(pipe, ended.Token).ConfigureAwait(false)) return;
            _logger.LogInformation("Other agents: an agent's network tools connected");
            var buffer = new byte[256];
            said = pipe.ReadAsync(buffer, ended.Token).AsTask();
            change = changed.WaitAsync(ended.Token);
            string? last = null;
            while (true)
            {
                var answer = _answer();
                if (answer != last)
                {
                    await SendAsync(pipe, answer, ended.Token).ConfigureAwait(false);
                    last = answer;
                }

                if (await Task.WhenAny(change, said).ConfigureAwait(false) == change)
                {
                    await change.ConfigureAwait(false);
                    change = changed.WaitAsync(ended.Token);
                }
                else if (await said.ConfigureAwait(false) == 0)
                {
                    return;
                }
                else
                {
                    // Nothing more is expected of it, so nothing more is read into it.
                    said = pipe.ReadAsync(buffer, ended.Token).AsTask();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // It went away, or the app is closing.
        }
        catch (Exception ex)
        {
            // The type only: the answer being built holds the credentials.
            _logger.LogWarning("Other agents: a connection ended ({ErrorType})", ex.GetType().Name);
        }
        finally
        {
            await ended.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(said, change).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task SendAsync(Stream pipe, string line, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(PatienceWithAgent);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), patience.Token).ConfigureAwait(false);
        await pipe.FlushAsync(patience.Token).ConfigureAwait(false);
    }

    /// <summary>Whether what connected asks as the network tools do, in one short line, before it's told anything.</summary>
    private static async Task<bool> AskedAsync(Stream pipe, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(PatienceWithAgent);
        var buffer = new byte[1024];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await pipe.ReadAsync(buffer.AsMemory(length), patience.Token).ConfigureAwait(false);
            if (read == 0) return false;
            length += read;
            var end = buffer.AsSpan(0, length).IndexOf((byte)'\n');
            if (end < 0) continue;
            try
            {
                using var json = JsonDocument.Parse(buffer.AsMemory(0, end));

                // Newer tools can still make sense of this version's answer, or say they can't.
                return json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("protocol", out var protocol) && protocol.ValueKind == JsonValueKind.Number;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        return false;
    }
}
