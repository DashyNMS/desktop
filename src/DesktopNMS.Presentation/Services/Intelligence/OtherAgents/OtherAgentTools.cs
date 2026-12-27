using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Demo;
using DesktopNMS.Services.Intelligence.Agents;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services.Intelligence.OtherAgents;

/// <summary>One agent, for Settings.</summary>
/// <param name="ConfigFile">Where its servers are, with ~ for the home folder.</param>
/// <param name="Change">Exactly what adding puts there.</param>
public sealed record OtherAgentStatus(string Id, string Name, OtherAgentState State, string ConfigFile, string Change);

/// <summary>
/// The other agents on this computer that can use DashyNMS's network tools in
/// their own sessions (#333): which there are, adding the tools to one and
/// taking them out, and answering the tools once an agent starts them.
/// </summary>
/// <remarks>
/// Each agent is only ever told where the tools are and where they ask for
/// the connection. The connection itself goes from this app to them while
/// both run, so signing out, or a changed setting, reaches every agent at once.
/// </remarks>
public sealed class OtherAgentTools : IAsyncDisposable
{
    private readonly McpToolHost _tools;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly ILogger _logger;
    private readonly bool _demo;
    private readonly AgentToolsLauncher _launcher;
    private readonly AgentHandoff _handoff;
    private readonly AgentToolsTarget _target;
    private readonly OtherAgentPlaces _places;
    private readonly IReadOnlyList<OtherAgent> _agents;
    private readonly SemaphoreSlim _changing = new(1, 1);
    private volatile bool _shared;

    public OtherAgentTools(McpToolHost tools, ISessionService session, ISettingsStore settings, ILogger<OtherAgentTools> logger, DemoMode? demo = null)
        : this(tools, session, settings, logger, demo?.IsActive == true, AgentToolsLauncher.ForThisApp(AppPaths.DataDirectory),
            AgentHandoff.AddressFor(AppPaths.DataDirectory), OtherAgentPlaces.OfThisUser(settings))
    {
    }

    internal OtherAgentTools(McpToolHost tools, ISessionService session, ISettingsStore settings, ILogger logger, bool demo,
        AgentToolsLauncher launcher, string address, OtherAgentPlaces places)
    {
        (_tools, _session, _settings, _logger, _demo, _launcher, _places) = (tools, session, settings, logger, demo, launcher, places);
        _target = new AgentToolsTarget(launcher.Path, address);
        _handoff = new AgentHandoff(address, Answer, logger);
        _agents = Known(places);
        _session.StateChanged += OnSessionChanged;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>Why nothing can be added here, in words for Settings; null when it can.</summary>
    public string? Problem => _demo ? "The demo's example network can't be shared with other agents." : _launcher.Problem;

    internal bool IsListening => _handoff.IsListening;

    /// <summary>Listens if an agent was given the tools before. Without one, nothing is opened and nothing is copied.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Problem is not null) return;
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var agent in _agents)
            {
                if (!await agent.NamesAsync(_target.Address, cancellationToken).ConfigureAwait(false)) continue;

                // Answering even if the copy can't be refreshed: the one agents already have still works.
                Share();
                await PrepareAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Other agents: the network tools couldn't be brought up to date ({ErrorType})", ex.GetType().Name);
        }
        finally
        {
            _changing.Release();
        }
    }

    public async Task<IReadOnlyList<OtherAgentStatus>> CheckAsync(CancellationToken cancellationToken = default)
    {
        // An agent's settings may have been unreadable when the app started, or been put back since.
        if (!_shared) await StartAsync(cancellationToken).ConfigureAwait(false);
        return await Task.WhenAll(_agents.Select(agent => Task.Run(() => StatusAsync(agent, cancellationToken), cancellationToken))).ConfigureAwait(false);
    }

    /// <summary>Adds the tools to an agent, or puts right what a DashyNMS somewhere else added.</summary>
    /// <exception cref="OtherAgentException">It couldn't, and nothing was changed.</exception>
    public Task<OtherAgentStatus> AddAsync(string id, CancellationToken cancellationToken = default) => ChangeAsync(id, async agent =>
    {
        if (Problem is { } problem) throw new OtherAgentException(problem);

        // Asked again now: the file may have changed since the user was shown it.
        switch (await agent.CheckAsync(_target, cancellationToken).ConfigureAwait(false))
        {
            case OtherAgentState.TheirOwn:
                throw agent.LeftAlone();
            case OtherAgentState.Unreadable or OtherAgentState.NotFound:
                throw new OtherAgentException(Failed(agent));
        }

        // Answering first, so an agent that starts the tools at once isn't told DashyNMS is closed.
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        Share();
        try
        {
            await agent.AddAsync(_target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await StopSharingIfUnusedAsync().ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Other agents: added the network tools to {Agent}", agent.Id);
    }, OtherAgentState.Added, cancellationToken);

    /// <summary>Takes the tools out of an agent. Those it's already running stop with its session.</summary>
    /// <exception cref="OtherAgentException">It couldn't, and nothing was changed.</exception>
    public Task<OtherAgentStatus> RemoveAsync(string id, CancellationToken cancellationToken = default) => ChangeAsync(id, async agent =>
    {
        if (await agent.CheckAsync(_target, cancellationToken).ConfigureAwait(false) is OtherAgentState.Added or OtherAgentState.Elsewhere)
        {
            await agent.RemoveAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Other agents: removed the network tools from {Agent}", agent.Id);
        }

        // With none left, sessions still running are refused at once.
        await StopSharingIfUnusedAsync().ConfigureAwait(false);
    }, OtherAgentState.Installed, cancellationToken);

    /// <summary>Tells the agents' tools of any change, such as a password saved apart from the settings.</summary>
    public void Refresh() => _handoff.Refresh();

    public async ValueTask DisposeAsync()
    {
        _session.StateChanged -= OnSessionChanged;
        _settings.Changed -= OnSettingsChanged;
        await _handoff.DisposeAsync().ConfigureAwait(false);
    }

    private static IReadOnlyList<OtherAgent> Known(OtherAgentPlaces places)
    {
        var claudeHome = places.Folder("CLAUDE_CONFIG_DIR", string.Empty);
        var claudeDesktop = ClaudeDesktopFolder(places);
        var cursor = Path.Combine(places.Home, ".cursor");
        var code = Path.Combine(places.AppData, "Code", "User");
        var antigravity = Path.Combine(places.Home, ".gemini", "config");
        return
        [
            new CommandAgent(AppSettings.IntelligenceProviderClaudeCode, "Claude Code", Path.Combine(claudeHome, ".claude.json"), places, "CLAUDE_CONFIG_DIR"),
            new JsonFileAgent("claude-desktop", "Claude Desktop", Path.Combine(claudeDesktop, "claude_desktop_config.json"), "mcpServers", null, () => Directory.Exists(claudeDesktop)),
            new CommandAgent(AppSettings.IntelligenceProviderCodex, "Codex", Path.Combine(places.Folder("CODEX_HOME", ".codex"), "config.toml"), places, "CODEX_HOME"),
            new JsonFileAgent(AppSettings.IntelligenceProviderCopilot, "GitHub Copilot CLI", Path.Combine(places.Folder("COPILOT_HOME", ".copilot"), "mcp-config.json"), "mcpServers", "local",
                () => places.Executable(AppSettings.IntelligenceProviderCopilot) is not null) { ListsTools = true },
            new JsonFileAgent("cursor", "Cursor", Path.Combine(cursor, "mcp.json"), "mcpServers", null, () => Directory.Exists(cursor)),
            new JsonFileAgent("vscode", "VS Code", Path.Combine(code, "mcp.json"), "servers", "stdio", () => Directory.Exists(code)),
            new JsonFileAgent("antigravity", "Antigravity", Path.Combine(antigravity, "mcp_config.json"), "mcpServers", null, () => Directory.Exists(antigravity)),
        ];
    }

    /// <summary>Claude from the Microsoft Store keeps its settings in its package's folder, and doesn't see the usual one.</summary>
    private static string ClaudeDesktopFolder(OtherAgentPlaces places)
    {
        var packages = Path.Combine(places.LocalAppData, "Packages");
        try
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(packages))
            {
                var store = Directory.EnumerateDirectories(packages, "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")).FirstOrDefault(Directory.Exists);
                if (store is not null) return store;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then it's looked for in the usual place.
        }

        return Path.Combine(places.AppData, "Claude");
    }

    private static string Failed(OtherAgent agent) => $"DashyNMS couldn't change {agent.Name}'s settings, so they were left as they are.";

    private async Task<OtherAgentStatus> StatusAsync(OtherAgent agent, CancellationToken cancellationToken)
        => new(agent.Id, agent.Name, await agent.CheckAsync(_target, cancellationToken).ConfigureAwait(false), _places.Display(agent.ConfigFile), agent.Preview(_target));

    private async Task<OtherAgentStatus> ChangeAsync(string id, Func<OtherAgent, Task> change, OtherAgentState expected, CancellationToken cancellationToken)
    {
        var agent = _agents.First(a => a.Id == id);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await change(agent).ConfigureAwait(false);
            var status = await StatusAsync(agent, cancellationToken).ConfigureAwait(false);
            if (status.State == OtherAgentState.Unreadable) throw new OtherAgentException($"DashyNMS made the change, but couldn't check that {agent.Name} kept it. Look in {status.ConfigFile}, then choose Check again.");
            return status.State == expected ? status : throw new OtherAgentException($"{agent.Name} didn't keep the change. Check its settings in {status.ConfigFile}.");
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or AgentProviderException or TimeoutException)
        {
            _logger.LogWarning("Other agents: {Agent}'s settings weren't changed ({ErrorType})", agent.Id, ex.GetType().Name);
            throw new OtherAgentException(Failed(agent));
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Off the calling thread: a copy is tens of megabytes, and Settings asks from the window's.</summary>
    private Task PrepareAsync(CancellationToken cancellationToken) => Task.Run(() => _launcher.PrepareAsync(cancellationToken), cancellationToken);

    private async Task StopSharingIfUnusedAsync()
    {
        var named = await Task.WhenAll(_agents.Select(a => a.NamesAsync(_target.Address, CancellationToken.None))).ConfigureAwait(false);
        _shared = named.Any(n => n);
        Refresh();
    }

    private void Share()
    {
        _shared = true;
        _handoff.Start();
        _handoff.Refresh();
    }

    private string Answer()
    {
        if (!_shared || !_settings.Current.IntelligenceEnabled) return AgentHandoff.Refusal("off");
        try
        {
            return _tools.SettingsForOtherAgents() is { } settings ? AgentHandoff.Settings(settings) : AgentHandoff.Refusal("signed-out");
        }
        catch (DesktopNMS.Core.Intelligence.IntelligenceException)
        {
            return AgentHandoff.Refusal("settings");
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingsChanged(object? sender, AppSettings e) => Refresh();
}
