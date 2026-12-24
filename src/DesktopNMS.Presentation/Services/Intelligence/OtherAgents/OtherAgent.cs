using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Services.Intelligence.Agents;

namespace DesktopNMS.Services.Intelligence.OtherAgents;

/// <summary>How an agent stands with DashyNMS's network tools, as Settings shows it.</summary>
public enum OtherAgentState
{
    /// <summary>Not on this computer, or not where it's looked for.</summary>
    NotFound,

    Installed,
    Added,

    /// <summary>Added by a DashyNMS that was somewhere else, or by another copy of it.</summary>
    Elsewhere,

    /// <summary>It has a server of the same name that DashyNMS didn't add, which is the user's to change.</summary>
    TheirOwn,

    /// <summary>Its configuration couldn't be read, so it's left alone.</summary>
    Unreadable,
}

/// <summary>Adding or removing didn't work; the message is for the user.</summary>
public sealed class OtherAgentException(string message) : Exception(message);

/// <summary>Where agents keep things for this user. Its own type so tests never go near the real ones.</summary>
/// <param name="AppData">%APPDATA%, ~/Library/Application Support or ~/.config.</param>
/// <param name="Environment">CLAUDE_CONFIG_DIR and the like; also given to an agent's own command.</param>
/// <param name="Executable">An agent's command, given the id of its provider in Settings.</param>
internal sealed record OtherAgentPlaces(string Home, string AppData, string LocalAppData, Func<string, string?> Environment, Func<string, string?> Executable)
{
    public static OtherAgentPlaces OfThisUser(ISettingsStore settings) => new(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
        System.Environment.GetEnvironmentVariable,
        id =>
        {
            var chosen = settings.Current.IntelligenceProviders.GetValueOrDefault(id)?.ExecutablePath;
            var found = id switch
            {
                AppSettings.IntelligenceProviderCodex => CodexAgentProvider.FindExecutable(chosen),
                AppSettings.IntelligenceProviderCopilot => CopilotAgentProvider.FindExecutable(chosen),
                AppSettings.IntelligenceProviderClaudeCode => AgentExecutables.Find(chosen, "claude") is { } claude ? NativeClaude(claude) ?? claude : null,
                _ => null,
            };
            return File.Exists(found) ? found : null;
        });

    /// <summary>npm's claude.cmd starts a native claude.exe; running that directly avoids cmd.exe re-reading the arguments.</summary>
    internal static string? NativeClaude(string executable)
    {
        if (!AgentProcess.IsShim(executable)) return null;
        var packages = Path.Combine(Path.GetDirectoryName(executable) ?? string.Empty, "node_modules", "@anthropic-ai");
        try
        {
            return Directory.Exists(packages) ? Directory.EnumerateFiles(packages, "claude.exe", SearchOption.AllDirectories).FirstOrDefault() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A folder an environment variable can move, as the agent itself reads it.</summary>
    public string Folder(string variable, string usual) => Environment(variable) is { Length: > 0 } moved ? moved : Path.Combine(Home, usual);

    /// <summary><paramref name="path"/> with the home folder as ~, to fit and to keep a user name out of screenshots.</summary>
    public string Display(string path) => path.StartsWith(Home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + path[Home.Length..] : path;
}

/// <summary>What an agent is told to run: the tools' executable, and where they ask DashyNMS for its connection.</summary>
internal sealed record AgentToolsTarget(string Command, string Address);

/// <summary>Another agent on this computer that can use DashyNMS's network tools (#333).</summary>
internal abstract class OtherAgent(string id, string name, string configFile)
{
    /// <summary>What the tools are called in every agent.</summary>
    public const string ServerName = "dashynms";

    public string Id { get; } = id;

    public string Name { get; } = name;

    public string ConfigFile { get; } = configFile;

    public abstract bool IsInstalled { get; }

    /// <summary>What will be added, as it will look in <see cref="ConfigFile"/>.</summary>
    public abstract string Preview(AgentToolsTarget target);

    public async Task<OtherAgentState> CheckAsync(AgentToolsTarget target, CancellationToken cancellationToken)
    {
        if (!IsInstalled) return OtherAgentState.NotFound;
        try
        {
            var entry = await EntryAsync(cancellationToken).ConfigureAwait(false);
            if (entry is null) return OtherAgentState.Installed;
            if (IsTheirOwn(entry)) return OtherAgentState.TheirOwn;
            return Text(entry as JsonObject, "env", AgentHandoff.AddressKey) == target.Address && Text(entry as JsonObject, "command") == target.Command ? OtherAgentState.Added : OtherAgentState.Elsewhere;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or AgentProviderException or TimeoutException)
        {
            return OtherAgentState.Unreadable;
        }
    }

    /// <summary>
    /// Whether its configuration names <paramref name="address"/>, without
    /// starting anything: asked each time the app starts.
    /// </summary>
    public virtual async Task<bool> NamesAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            return File.Exists(ConfigFile) && Text(await EntryAsync(cancellationToken).ConfigureAwait(false) as JsonObject, "env", AgentHandoff.AddressKey) == address;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Adds the tools, or replaces what an earlier DashyNMS added.</summary>
    public abstract Task AddAsync(AgentToolsTarget target, CancellationToken cancellationToken);

    public abstract Task RemoveAsync(CancellationToken cancellationToken);

    /// <summary>Its server called <see cref="ServerName"/>, in the shape most agents share; null when it has none.</summary>
    protected abstract Task<JsonNode?> EntryAsync(CancellationToken cancellationToken);

    protected static JsonObject Entry(AgentToolsTarget target, string? type) => type is null
        ? new JsonObject { ["command"] = target.Command, ["args"] = new JsonArray(), ["env"] = Environment(target) }
        : new JsonObject { ["type"] = type, ["command"] = target.Command, ["args"] = new JsonArray(), ["env"] = Environment(target) };

    /// <summary>
    /// Refuses a server the user set up. Asked of the very text or entry about to be
    /// changed, as the agent or the user may have saved since Settings last looked.
    /// </summary>
    protected void RefuseTheirOwn(JsonNode? entry)
    {
        if (IsTheirOwn(entry)) throw LeftAlone();
    }

    internal OtherAgentException LeftAlone() => new($"{Name} already has a server called {ServerName} that DashyNMS didn't add, so it was left as it is.");

    private static bool IsTheirOwn(JsonNode? entry) => entry is not null && Text(entry as JsonObject, "env", AgentHandoff.AddressKey) is null;

    private static JsonObject Environment(AgentToolsTarget target) => new() { [AgentHandoff.AddressKey] = target.Address };

    private static string? Text(JsonObject? entry, params string[] path)
    {
        JsonNode? node = entry;
        foreach (var key in path) node = (node as JsonObject)?[key];
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}

/// <summary>An agent whose servers are in a JSON file that's edited in place.</summary>
internal sealed class JsonFileAgent(string id, string name, string configFile, string section, string? type, Func<bool> installed) : OtherAgent(id, name, configFile)
{
    /// <summary>Copilot only offers a server's tools once they're listed.</summary>
    public bool ListsTools { get; init; }

    public override bool IsInstalled => installed();

    public override string Preview(AgentToolsTarget target) => AgentConfigJson.Preview(section, ServerName, Shape(target));

    public override async Task AddAsync(AgentToolsTarget target, CancellationToken cancellationToken)
    {
        var text = await ReadAsync(cancellationToken).ConfigureAwait(false);
        RefuseTheirOwn(AgentConfigJson.Entry(text, section, ServerName));
        await WriteAsync(text, AgentConfigJson.Add(text, section, ServerName, Shape(target)), cancellationToken).ConfigureAwait(false);
    }

    public override async Task RemoveAsync(CancellationToken cancellationToken)
    {
        var text = await ReadAsync(cancellationToken).ConfigureAwait(false);
        RefuseTheirOwn(AgentConfigJson.Entry(text, section, ServerName));
        var without = AgentConfigJson.Remove(text, section, ServerName);
        if (without != text) await WriteAsync(text, without, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<JsonNode?> EntryAsync(CancellationToken cancellationToken)
        => AgentConfigJson.Entry(await ReadAsync(cancellationToken).ConfigureAwait(false), section, ServerName);

    private JsonObject Shape(AgentToolsTarget target)
    {
        var entry = Entry(target, type);
        if (ListsTools) entry["tools"] = new JsonArray("*");
        return entry;
    }

    private async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(ConfigFile)) return string.Empty;
        var bytes = await File.ReadAllBytesAsync(ConfigFile, cancellationToken).ConfigureAwait(false);
        try
        {
            // Strictly: a character that couldn't be read would be lost when the file is written back.
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(3) : bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("The file isn't UTF-8.", ex);
        }
    }

    /// <summary>
    /// Written beside the file and moved over it, so an agent reading it
    /// meanwhile, or a full disk, never finds half a file. A link, as people
    /// who keep their settings in a repository use, stays a link.
    /// </summary>
    /// <param name="was">What the edit was made from: if the file has changed since, that change is kept and this one isn't made.</param>
    private async Task WriteAsync(string was, string text, CancellationToken cancellationToken)
    {
        var file = File.Exists(ConfigFile) ? File.ResolveLinkTarget(ConfigFile, returnFinalTarget: true)?.FullName ?? ConfigFile : ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var marked = File.Exists(file) && await StartsWithMarkAsync(file, cancellationToken).ConfigureAwait(false);
        var fresh = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Readable only by this user from the start: other servers' entries can hold secrets.
            await PrivateFiles.WriteAsync(fresh, marked ? "\uFEFF" + text : text, cancellationToken).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows() && File.Exists(file)) File.SetUnixFileMode(fresh, File.GetUnixFileMode(file));
            if (await ReadAsync(cancellationToken).ConfigureAwait(false) != was) throw new IOException("The file changed meanwhile.");
            File.Move(fresh, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(fresh)) File.Delete(fresh);
        }
    }

    private static async Task<bool> StartsWithMarkAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        var start = new byte[3];
        return await stream.ReadAtLeastAsync(start, 3, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) == 3
            && start.AsSpan().SequenceEqual(Encoding.UTF8.Preamble);
    }
}

/// <summary>
/// An agent that adds and removes servers with its own command. Claude Code
/// rewrites its settings as it runs, so an edit from outside could be lost or
/// undo its own; and Codex's are TOML, which its command edits in place.
/// </summary>
internal sealed class CommandAgent(string id, string name, string configFile, OtherAgentPlaces places, string homeVariable) : OtherAgent(id, name, configFile)
{
    /// <summary>These only edit a file, but start slowly on a busy computer.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private bool IsCodex => Id == AppSettings.IntelligenceProviderCodex;

    public override bool IsInstalled => places.Executable(Id) is not null;

    public override string Preview(AgentToolsTarget target) => IsCodex
        ? $"[mcp_servers.{ServerName}]\ncommand = {Toml(target.Command)}\n\n[mcp_servers.{ServerName}.env]\n{AgentHandoff.AddressKey} = {Toml(target.Address)}"
        : AgentConfigJson.Preview("mcpServers", ServerName, Entry(target, "stdio"));

    public override async Task<bool> NamesAsync(string address, CancellationToken cancellationToken)
    {
        if (!IsCodex) return await base.NamesAsync(address, cancellationToken).ConfigureAwait(false);
        try
        {
            return File.Exists(ConfigFile) && (await File.ReadAllTextAsync(ConfigFile, cancellationToken).ConfigureAwait(false)).Contains(address, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public override async Task AddAsync(AgentToolsTarget target, CancellationToken cancellationToken)
    {
        // Windows' cmd.exe misreads a script launcher's path and another together if either needs quoting. Said before anything is removed.
        if (places.Executable(Id) is { } executable && AgentProcess.IsShim(executable) && !(IsPlain(executable) && IsPlain(target.Command)))
        {
            throw new OtherAgentException($"DashyNMS can't change {Name}'s settings through its script launcher. Choose its .exe in Settings › Providers, then try again.");
        }

        // Claude Code won't add a name it already has; Codex replaces it.
        var entry = await EntryAsync(cancellationToken).ConfigureAwait(false);
        RefuseTheirOwn(entry);
        var replacing = !IsCodex && entry is not null;
        if (replacing) await RemoveAsync(cancellationToken).ConfigureAwait(false);
        string[] scope = IsCodex ? [] : ["--scope", "user"];
        try
        {
            await RunAsync(["mcp", "add", .. scope, ServerName, "--env", AgentHandoff.AddressKey + "=" + target.Address, "--", target.Command], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (replacing && ex is (IOException or AgentProviderException or TimeoutException))
        {
            throw new OtherAgentException($"DashyNMS removed its earlier entry from {Name}, but couldn't add the new one. Try adding it again.");
        }
    }

    public override async Task RemoveAsync(CancellationToken cancellationToken)
    {
        RefuseTheirOwn(await EntryAsync(cancellationToken).ConfigureAwait(false));
        string[] scope = IsCodex ? [] : ["--scope", "user"];
        await RunAsync(["mcp", "remove", .. scope, ServerName], cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<JsonNode?> EntryAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(ConfigFile)) return null;
        if (!IsCodex) return AgentConfigJson.Entry(await File.ReadAllTextAsync(ConfigFile, cancellationToken).ConfigureAwait(false), "mcpServers", ServerName);

        var (code, output, errors) = await StartAsync(["mcp", "get", ServerName, "--json"], cancellationToken).ConfigureAwait(false);
        if (code != 0) return errors.Contains("No MCP server named", StringComparison.OrdinalIgnoreCase) ? null : throw new FormatException("Codex couldn't read its settings.");
        try
        {
            return JsonNode.Parse(output)?["transport"] ?? JsonValue.Create(string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("Codex's answer wasn't JSON.", ex);
        }
    }

    private async Task RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        if ((await StartAsync(arguments, cancellationToken).ConfigureAwait(false)).Code != 0) throw new IOException(Name + " refused the change.");
    }

    private async Task<(int Code, string Output, string Errors)> StartAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var executable = places.Executable(Id) ?? throw new FileNotFoundException(Name + " isn't installed.");
        var process = AgentProcess.Start(executable, arguments, Path.GetTempPath(),
            new Dictionary<string, string?> { [homeVariable] = places.Environment(homeVariable) }, redirectInput: false);
        await using (process.ConfigureAwait(false))
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(Patience);
            try
            {
                var output = new StringBuilder();
                while (await process.ReadLineAsync(patience.Token).ConfigureAwait(false) is { } line) output.Append(line).Append('\n');
                var code = await process.Exited.WaitAsync(patience.Token).ConfigureAwait(false);
                return (code, output.ToString(), await process.StderrTailAsync().ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(Name + " didn't finish.");
            }
        }
    }

    private static bool IsPlain(string path) => path.All(c => char.IsAsciiLetterOrDigit(c) || c is '\\' or '/' or ':' or '.' or '-' or '_');

    /// <summary>As Codex writes it: a path with backslashes goes in quotes that don't escape them.</summary>
    private static string Toml(string value) => value.Contains('\\') && !value.Contains('\'') ? "'" + value + "'" : JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
