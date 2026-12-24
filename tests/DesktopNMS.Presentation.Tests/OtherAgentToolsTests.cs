using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.Services.Intelligence.OtherAgents;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Giving other agents the network tools (#333), against agents made up in a
/// temporary folder: what's written to them, and what's handed to the tools
/// they then start.
/// </summary>
public sealed class OtherAgentToolsTests
{
    private const string Token = "synthetic-librenms-token";

    [Fact]
    public async Task Nothing_is_opened_until_an_agent_is_given_the_tools()
    {
        await using var kit = new Kit();
        await kit.Tools.StartAsync();
        Assert.False(kit.Tools.IsListening);
        Assert.False(kit.Tools.Problem is not null);

        await kit.Tools.AddAsync("cursor");
        Assert.True(kit.Tools.IsListening);

        // And from then on whenever the app starts.
        await using var again = kit.Restarted();
        await again.StartAsync();
        Assert.True(again.IsListening);
    }

    [Theory]
    [InlineData("claude-desktop", "mcpServers")]
    [InlineData("cursor", "mcpServers")]
    [InlineData("vscode", "servers")]
    [InlineData("antigravity", "mcpServers")]
    [InlineData("copilot", "mcpServers")]
    public async Task An_agent_is_told_where_the_tools_are_and_nothing_secret(string id, string section)
    {
        await using var kit = new Kit();
        var before = (await kit.Tools.CheckAsync()).Single(a => a.Id == id);
        Assert.Equal(OtherAgentState.Installed, before.State);
        Assert.False(File.Exists(kit.File(before)));

        Assert.Equal(OtherAgentState.Added, (await kit.Tools.AddAsync(id)).State);
        var written = await File.ReadAllTextAsync(kit.File(before));
        using var json = JsonDocument.Parse(written);
        var entry = json.RootElement.GetProperty(section).GetProperty("dashynms");
        Assert.Equal(kit.Launcher, entry.GetProperty("command").GetString());
        Assert.Equal([AgentHandoff.AddressKey], entry.GetProperty("env").EnumerateObject().Select(v => v.Name));
        Assert.DoesNotContain(Token, written, StringComparison.Ordinal);
        Assert.DoesNotContain("librenms.example.net", written, StringComparison.Ordinal);

        // What was shown is what was written.
        Assert.Equal(string.Concat(before.Change.Where(c => !char.IsWhiteSpace(c))), string.Concat(written.Where(c => !char.IsWhiteSpace(c)))[1..^1]);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(kit.File(before)));

        Assert.Equal(OtherAgentState.Installed, (await kit.Tools.RemoveAsync(id)).State);
        Assert.DoesNotContain("dashynms", await File.ReadAllTextAsync(kit.File(before)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_the_user_set_up_themselves_is_never_touched()
    {
        await using var kit = new Kit();
        var file = Path.Combine(kit.Home, ".cursor", "mcp.json");
        const string Theirs = """{ "mcpServers": { "dashynms": { "command": "dashynms-mcp", "env": { "LIBRENMS_TOKEN": "their-own" } } } }""";
        await File.WriteAllTextAsync(file, Theirs);
        Assert.Equal(OtherAgentState.TheirOwn, await kit.StateAsync("cursor"));
        await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("cursor"));
        await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.RemoveAsync("cursor"));
        Assert.Equal(Theirs, await File.ReadAllTextAsync(file));
        Assert.False(kit.Tools.IsListening);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_left_as_it_is_and_says_so()
    {
        await using var kit = new Kit();
        var file = Path.Combine(kit.Home, ".cursor", "mcp.json");
        await File.WriteAllTextAsync(file, "{ \"mcpServers\": ");
        Assert.Equal(OtherAgentState.Unreadable, await kit.StateAsync("cursor"));
        var error = await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("cursor"));
        Assert.Contains("Cursor", error.Message, StringComparison.Ordinal);
        Assert.Equal("{ \"mcpServers\": ", await File.ReadAllTextAsync(file));

        // As an empty one, which Antigravity makes for itself, can be.
        await File.WriteAllTextAsync(Path.Combine(kit.Home, ".gemini", "config", "mcp_config.json"), string.Empty);
        Assert.Equal(OtherAgentState.Added, (await kit.Tools.AddAsync("antigravity")).State);
    }

    [Fact]
    public async Task Tools_added_by_a_DashyNMS_that_has_moved_are_offered_an_update()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using var moved = kit.Restarted(launcher: Path.Combine(kit.Home, "moved", "dashynms-mcp"));
        Assert.Equal(OtherAgentState.Elsewhere, (await moved.CheckAsync()).Single(a => a.Id == "cursor").State);
        Assert.Equal(OtherAgentState.Added, (await moved.AddAsync("cursor")).State);
    }

    [UnixFact]
    public async Task A_linked_file_stays_a_link_and_keeps_its_permissions()
    {
        await using var kit = new Kit();
        var real = Path.Combine(kit.Home, "dotfiles.json");
        var link = Path.Combine(kit.Home, ".cursor", "mcp.json");
        await File.WriteAllTextAsync(real, "{}");
        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(real, Mode);
        File.CreateSymbolicLink(link, real);
        await kit.Tools.AddAsync("cursor");
        Assert.Equal(real, new FileInfo(link).LinkTarget);
        Assert.Contains("dashynms", await File.ReadAllTextAsync(real), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows()) Assert.Equal(Mode, File.GetUnixFileMode(real));
    }

    /// <summary>Stand-ins for the two commands: they record how they were asked and keep the entry where the real ones do.</summary>
    [UnixFact]
    public async Task Claude_Code_and_Codex_are_asked_to_change_their_own_settings()
    {
        await using var kit = new Kit();
        await kit.CommandAsync("claude-code", """
            echo "$@" >> "$HOME_DIR/asked"
            if [ "$2" = add ]; then printf '{"mcpServers":{"dashynms":{"type":"stdio","command":"%s","args":[],"env":{"DASHYNMS_HANDOFF":"%s"}}}}' "$9" "${7#*=}" > "$HOME_DIR/.claude.json"; else echo '{}' > "$HOME_DIR/.claude.json"; fi
            """);
        await kit.CommandAsync("codex", """
            echo "$@" >> "$HOME_DIR/asked"
            C="$HOME_DIR/.codex/config.toml"
            case "$2" in
              add) mkdir -p "$HOME_DIR/.codex"; printf '%s\n%s' "$7" "${5#*=}" > "$C";;
              remove) echo > "$C";;
              get) if [ "$(wc -l < "$C")" -eq 1 ] && [ -s "$C" ] && grep -q sock "$C"; then printf '{"transport":{"command":"%s","env":{"DASHYNMS_HANDOFF":"%s"}}}' "$(head -1 "$C")" "$(tail -1 "$C")"; else echo "Error: No MCP server named 'dashynms' found." >&2; exit 1; fi;;
            esac
            """);
        foreach (var id in new[] { "claude-code", "codex" })
        {
            Assert.Equal(OtherAgentState.Installed, await kit.StateAsync(id));
            Assert.Equal(OtherAgentState.Added, (await kit.Tools.AddAsync(id)).State);
            Assert.True(await kit.NamedAfterRestartAsync());
            Assert.Equal(OtherAgentState.Installed, (await kit.Tools.RemoveAsync(id)).State);
        }

        var asked = await File.ReadAllTextAsync(Path.Combine(kit.Home, "asked"));
        Assert.Contains($"mcp add --scope user dashynms --env DASHYNMS_HANDOFF={kit.Address} -- {kit.Launcher}\n", asked, StringComparison.Ordinal);
        Assert.Contains($"mcp add dashynms --env DASHYNMS_HANDOFF={kit.Address} -- {kit.Launcher}\n", asked, StringComparison.Ordinal);
        Assert.Contains("mcp remove --scope user dashynms\n", asked, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, asked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tools_get_the_connection_and_every_change_to_it()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using var agent = await kit.ConnectAsync();
        var settings = (await agent.NextAsync()).GetProperty("settings");
        Assert.Equal(Token, settings.GetProperty("LIBRENMS_TOKEN").GetString());
        Assert.Equal("summary", settings.GetProperty("MCP_CONFIG_TEXT").GetString());
        Assert.Equal("true", settings.GetProperty("MCP_WEB_SEARCH").GetString());

        kit.Settings.Current.IntelligenceConfigText = AppSettings.IntelligenceConfigTextOff;
        kit.Settings.Current.IntelligenceWebSearchEnabled = false;
        kit.Settings.Current.TemperatureThresholds.HighCritical = 71;
        kit.Settings.Save();
        settings = (await agent.NextAsync()).GetProperty("settings");
        Assert.Equal("off", settings.GetProperty("MCP_CONFIG_TEXT").GetString());
        Assert.Equal("false", settings.GetProperty("MCP_WEB_SEARCH").GetString());
        Assert.Equal("71", settings.GetProperty("MCP_TEMPERATURE_HIGH_CRITICAL").GetString());

        kit.Session.Connection = new LibreNmsConnection(new Uri("https://librenms.example.net/"), "synthetic-rotated-token", false);
        kit.Session.Raise();
        Assert.Equal("synthetic-rotated-token", (await agent.NextAsync()).GetProperty("settings").GetProperty("LIBRENMS_TOKEN").GetString());

        kit.Session.Connection = null;
        kit.Session.Raise();
        Assert.Equal("signed-out", (await agent.NextAsync()).GetProperty("refused").GetString());
    }

    [Fact]
    public async Task Turning_Intelligence_off_or_removing_the_last_agent_withdraws_the_connection()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using var agent = await kit.ConnectAsync();
        Assert.True((await agent.NextAsync()).TryGetProperty("settings", out _));
        kit.Settings.Current.IntelligenceEnabled = false;
        kit.Settings.Save();
        Assert.Equal("off", (await agent.NextAsync()).GetProperty("refused").GetString());
        kit.Settings.Current.IntelligenceEnabled = true;
        kit.Settings.Save();
        Assert.True((await agent.NextAsync()).TryGetProperty("settings", out _));

        await kit.Tools.AddAsync("vscode");
        await kit.Tools.RemoveAsync("cursor");
        await kit.Tools.RemoveAsync("vscode");
        Assert.Equal("off", (await agent.NextAsync()).GetProperty("refused").GetString());
    }

    [Theory]
    [InlineData("GET / HTTP/1.1\r\n")]
    [InlineData("{}\n")]
    [InlineData("[]\n")]
    public async Task Whatever_does_not_ask_as_the_tools_do_is_told_nothing(string hello)
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using var other = await kit.ConnectAsync(hello);
        Assert.Null(await other.LineAsync());
    }

    [Fact]
    public async Task Several_agents_are_answered_at_once_and_closing_the_app_ends_them_all()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using var first = await kit.ConnectAsync();
        await using var second = await kit.ConnectAsync();
        Assert.True((await first.NextAsync()).TryGetProperty("settings", out _));
        Assert.True((await second.NextAsync()).TryGetProperty("settings", out _));
        await kit.Tools.DisposeAsync();
        Assert.Null(await first.LineAsync());
        Assert.Null(await second.LineAsync());
    }

    [Fact]
    public async Task No_secret_reaches_the_log()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await using (var agent = await kit.ConnectAsync()) await agent.NextAsync();
        await kit.Tools.RemoveAsync("cursor");
        Assert.NotEmpty(kit.Logged);
        Assert.All(kit.Logged, line =>
        {
            Assert.DoesNotContain(Token, line, StringComparison.Ordinal);
            Assert.DoesNotContain("example.net", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task The_demo_shares_nothing()
    {
        await using var kit = new Kit(demo: true);
        Assert.NotNull(kit.Tools.Problem);
        await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("cursor"));
        await kit.Tools.StartAsync();
        Assert.False(kit.Tools.IsListening);
    }

    [SecondAccountFact]
    public async Task A_different_user_of_this_computer_is_turned_away()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        var said = Path.Combine(kit.Home, "said");
        Sudo($"python3 -c \"import socket;s=socket.socket(socket.AF_UNIX);s.settimeout(10);s.connect('{kit.Address}');s.sendall(b'{{\\\"protocol\\\":1}}\\n');print(len(s.recv(9999)))\" > '{said}' 2>&1");
        Assert.DoesNotContain(Token, await File.ReadAllTextAsync(said), StringComparison.Ordinal);
        Assert.Matches("^0\\s*$|Error", await File.ReadAllTextAsync(said));

        // And whoever may ask still can.
        await using var agent = await kit.ConnectAsync();
        Assert.True((await agent.NextAsync()).TryGetProperty("settings", out _));
    }

    [ElevatedWindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task A_pipe_another_user_opened_first_is_never_answered_on()
    {
        await using var kit = new Kit();
        using var me = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var theirs = new PipeSecurity();
        theirs.SetOwner(me.Owner == administrators ? me.User! : administrators);
        theirs.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        await using (NamedPipeServerStreamAcl.Create(kit.Address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, theirs))
        {
            await kit.Tools.AddAsync("cursor");
            for (var tries = 0; tries < 6; tries++)
            {
                await using var thief = new NamedPipeClientStream(".", kit.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await thief.ConnectAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None);

                    // The other user's pipe never reads, so even writing to it would wait for ever.
                    using var patience = new CancellationTokenSource(500);
                    await thief.WriteAsync("{\"protocol\":1}\n"u8.ToArray(), patience.Token);
                    Assert.Equal(0, await thief.ReadAsync(new byte[1], patience.Token));
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
                {
                    // Not answered.
                }
            }

            Assert.Contains(kit.Logged.ToArray(), line => line.Contains(nameof(UnauthorizedAccessException), StringComparison.Ordinal));
        }

        // With the name free again the user's own agents are answered. Like the tools, this asks
        // again if it met a pipe the app was just about to refuse.
        for (var tries = 0; ; tries++)
        {
            try
            {
                await using var agent = await kit.ConnectAsync();
                Assert.True((await agent.NextAsync()).TryGetProperty("settings", out _));
                break;
            }
            catch (Exception ex) when (tries < 5 && ex is (UnauthorizedAccessException or IOException or InvalidOperationException))
            {
                await Task.Delay(200);
            }
        }
    }

    [UnixFact]
    public async Task An_address_that_cannot_be_opened_does_not_stop_the_app_closing()
    {
        var log = NullLoggerFactory.Instance.CreateLogger("test");
        await using var handoff = new AgentHandoff("/nowhere-at-all/mcp.sock", () => AgentHandoff.Refusal("off"), log);
        handoff.Start();
        await Task.Delay(600);
    }

    [Theory]
    [InlineData("windows-1252")]
    [InlineData("utf-16")]
    public async Task A_file_that_is_not_utf8_is_left_as_it_is(string encoding)
    {
        await using var kit = new Kit();
        var file = Path.Combine(kit.Home, ".cursor", "mcp.json");
        var text = "{ /* caf\u00e9 */ \"mcpServers\": {} }";
        var bytes = encoding == "utf-16" ? [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)] : Encoding.Latin1.GetBytes(text);
        await File.WriteAllBytesAsync(file, bytes);
        Assert.Equal(OtherAgentState.Unreadable, await kit.StateAsync("cursor"));
        await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("cursor"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task A_server_the_user_saved_after_the_check_is_still_left_alone()
    {
        using var folder = new Folder();
        var file = Path.Combine(folder.Path, "mcp.json");
        const string theirs = "{\"mcpServers\":{\"dashynms\":{\"command\":\"mine\"}}}";
        await File.WriteAllTextAsync(file, theirs);
        var agent = new JsonFileAgent("cursor", "Cursor", file, "mcpServers", null, () => true);
        await Assert.ThrowsAsync<OtherAgentException>(() => agent.AddAsync(new AgentToolsTarget("/tools", "/socket"), default));
        await Assert.ThrowsAsync<OtherAgentException>(() => agent.RemoveAsync(default));
        Assert.Equal(theirs, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Checking_again_starts_answering_an_agent_whose_settings_could_not_be_read_before()
    {
        await using var kit = new Kit();
        await kit.Tools.AddAsync("cursor");
        await kit.Tools.DisposeAsync();
        var file = Path.Combine(kit.Home, ".cursor", "mcp.json");
        var good = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, "{ broken");
        await using var again = kit.Restarted();
        await again.StartAsync();
        Assert.False(again.IsListening);
        await File.WriteAllTextAsync(file, good);
        await again.CheckAsync();
        Assert.True(again.IsListening);
    }

    [ScriptLauncherFact]
    public async Task A_script_launcher_that_would_misread_the_path_is_refused_before_anything_is_removed()
    {
        await using var kit = new Kit();
        await File.WriteAllTextAsync(Path.Combine(kit.Home, ".claude.json"), "{\"mcpServers\":{\"dashynms\":{\"command\":\"/old\",\"env\":{\"DASHYNMS_HANDOFF\":\"/old.sock\"}}}}");
        kit.Shim("claude-code", Path.Combine(kit.Home, "John Smith", "claude.cmd"));
        var refused = await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("claude-code"));
        Assert.Contains("Providers", refused.Message, StringComparison.Ordinal);
        Assert.Equal(OtherAgentState.Elsewhere, await kit.StateAsync("claude-code"));
    }

    [UnixFact]
    public async Task Losing_the_old_entry_without_adding_the_new_one_is_said()
    {
        await using var kit = new Kit();
        await File.WriteAllTextAsync(Path.Combine(kit.Home, ".claude.json"), "{\"mcpServers\":{\"dashynms\":{\"command\":\"/old\",\"env\":{\"DASHYNMS_HANDOFF\":\"/old.sock\"}}}}");
        await kit.CommandAsync("claude-code", "if [ \"$2\" = remove ]; then echo '{}' > \"$HOME_DIR/.claude.json\"; else exit 1; fi\n");
        var failed = await Assert.ThrowsAsync<OtherAgentException>(() => kit.Tools.AddAsync("claude-code"));
        Assert.Contains("removed its earlier entry", failed.Message, StringComparison.Ordinal);

        // No agent has the tools, so nothing is given out.
        await using var agent = await kit.ConnectAsync();
        Assert.Equal("off", (await agent.NextAsync()).GetProperty("refused").GetString());
    }

    [ScriptLauncherFact]
    public void Claude_Codes_script_launcher_gives_way_to_the_program_it_starts()
    {
        using var folder = new Folder();
        var shim = Path.Combine(folder.Path, "claude.cmd");
        Assert.Null(OtherAgentPlaces.NativeClaude(shim));
        var native = Path.Combine(folder.Path, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(native)!);
        File.WriteAllText(native, string.Empty);
        Assert.Equal(native, OtherAgentPlaces.NativeClaude(shim));
        Assert.Null(OtherAgentPlaces.NativeClaude(native));
    }

    [Fact]
    public void An_address_is_always_short_enough_to_open()
    {
        var address = AgentHandoff.AddressFor(Path.Combine(Path.GetTempPath(), new string('p', 150)));
        Assert.Equal(address, AgentHandoff.AddressFor(Path.Combine(Path.GetTempPath(), new string('p', 150))));
        Assert.NotEqual(address, AgentHandoff.AddressFor(Path.Combine(Path.GetTempPath(), new string('q', 150))));
        Assert.InRange(Encoding.UTF8.GetByteCount(address), 1, 103);
    }

    [Fact]
    public async Task A_copied_launcher_is_brought_up_to_date_even_while_an_agent_runs_it()
    {
        using var folder = new Folder();
        var bundled = Path.Combine(folder.Path, "dashynms-mcp.exe");
        var copies = Path.Combine(folder.Path, "copies");
        await File.WriteAllTextAsync(bundled, "one");
        var launcher = new AgentToolsLauncher(bundled, copies);
        await launcher.PrepareAsync(default);
        Assert.Equal("one", await File.ReadAllTextAsync(launcher.Path));

        await File.WriteAllTextAsync(bundled, "two");

        // Open as Windows holds a running program: it can be renamed but not replaced.
        await using (File.Open(launcher.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) await launcher.PrepareAsync(default);
        Assert.Equal("two", await File.ReadAllTextAsync(launcher.Path));
        await launcher.PrepareAsync(default);
        Assert.Single(Directory.GetFiles(copies));
    }

    [Fact]
    public async Task Settings_shows_the_change_first_and_writes_it_only_when_confirmed()
    {
        await using var kit = new Kit();
        var page = new OtherAgentsViewModel(kit.Tools, kit.Settings);
        await page.RefreshAsync();
        Assert.Equal(["Claude Desktop", "GitHub Copilot CLI", "Cursor", "VS Code", "Antigravity"], page.Agents.Select(a => a.Name));
        Assert.Equal("Not found: Claude Code, Codex", page.NotFound);

        var cursor = page.Agents.Single(a => a.Id == "cursor");
        var file = Path.Combine(kit.Home, ".cursor", "mcp.json");
        cursor.AddCommand.Execute(null);
        Assert.True(page.IsAdding);
        Assert.Contains(AgentHandoff.AddressKey, page.Adding!.Change, StringComparison.Ordinal);
        Assert.Equal(Path.Combine("~", ".cursor", "mcp.json"), cursor.ConfigFile);
        Assert.Contains("summary of config changes", page.Sent, StringComparison.Ordinal);
        page.CancelCommand.Execute(null);
        Assert.False(page.IsAdding);
        Assert.False(File.Exists(file));

        cursor.AddCommand.Execute(null);
        page.ConfirmCommand.Execute(null);
        await UntilAsync(() => !page.IsAdding && !page.IsBusy);
        Assert.True(File.Exists(file));
        cursor = page.Agents.Single(a => a.Id == "cursor");
        Assert.True(cursor.IsAdded);
        Assert.False(cursor.CanAdd);
        Assert.Contains("Restart Cursor", page.Message, StringComparison.Ordinal);

        cursor.RemoveCommand.Execute(null);
        await UntilAsync(() => !page.IsBusy);
        Assert.False(page.Agents.Single(a => a.Id == "cursor").IsAdded);
        Assert.Null(page.Error);
    }

    [Fact]
    public async Task Settings_says_why_an_agent_was_not_changed()
    {
        await using var kit = new Kit();
        var page = new OtherAgentsViewModel(kit.Tools, kit.Settings);
        await page.RefreshAsync();
        page.Agents.Single(a => a.Id == "cursor").AddCommand.Execute(null);
        await File.WriteAllTextAsync(Path.Combine(kit.Home, ".cursor", "mcp.json"), "{ broken");
        page.ConfirmCommand.Execute(null);
        await UntilAsync(() => !page.IsAdding && !page.IsBusy);
        Assert.Contains("left as they are", page.Error, StringComparison.Ordinal);
        Assert.Null(page.Message);
        Assert.True(page.Agents.Single(a => a.Id == "cursor").NeedsAttention);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var tries = 0; !done(); tries++)
        {
            Assert.True(tries < 500, "It didn't finish.");
            await Task.Delay(20);
        }
    }

    private static bool Sudo(string command)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sudo", ["-n", "sh", "-c", command]) { RedirectStandardError = true })!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Links, permissions and shell scripts as macOS and Linux have them.";
        }
    }

    private sealed class ScriptLauncherFactAttribute : FactAttribute
    {
        public ScriptLauncherFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Only Windows starts an agent through a .cmd script.";
        }
    }

    /// <summary>Only an administrator can make a pipe that looks like another user's, as build machines run.</summary>
    private sealed class ElevatedWindowsFactAttribute : FactAttribute
    {
        public ElevatedWindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess) Skip = "Needs Windows and an administrator.";
        }
    }

    /// <summary>Where a build machine or a container can act as another user without a password.</summary>
    private sealed class SecondAccountFactAttribute : FactAttribute
    {
        public SecondAccountFactAttribute()
        {
            if (OperatingSystem.IsWindows() || Environment.UserName == "root" || !Sudo("command -v python3 >/dev/null")) Skip = "Needs sudo without a password, and Python.";
        }
    }

    private sealed class Folder : IDisposable
    {
        // Short, as a socket's path has little over 100 characters.
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(OperatingSystem.IsWindows() ? System.IO.Path.GetTempPath() : "/tmp", "dnms-" + Guid.NewGuid().ToString("N")[..12])).FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    internal sealed class Kit : IAsyncDisposable, ILogger
    {
        private readonly Folder _folder = new();
        private readonly McpToolHost _host;
        private readonly OtherAgentPlaces _places;
        private readonly Dictionary<string, string> _commands = [];

        public Kit(bool demo = false)
        {
            Session.Connection = new LibreNmsConnection(new Uri("https://librenms.example.net/"), Token, false);
            Launcher = Path.Combine(Home, "Dashy NMS", "dashynms-mcp");
            Directory.CreateDirectory(Path.GetDirectoryName(Launcher)!);
            System.IO.File.WriteAllText(Launcher, string.Empty);
            Address = AgentHandoff.AddressFor(Home);
            foreach (var folder in new[] { ".cursor", ".gemini/config", "AppData/Claude", "AppData/Code/User" }) Directory.CreateDirectory(Path.Combine(Home, folder));
            _commands["copilot"] = Launcher;
            _places = new OtherAgentPlaces(Home, Path.Combine(Home, "AppData"), Path.Combine(Home, "LocalAppData"), _ => null, _commands.GetValueOrDefault);
            _host = new McpToolHost(Session, Settings, new NoSecret(), new NoSecret(), NullLoggerFactory.Instance);
            Tools = new OtherAgentTools(_host, Session, Settings, this, demo, new AgentToolsLauncher(Launcher, null), Address, _places);
        }

        public string Home => _folder.Path;
        public string Launcher { get; }
        public string Address { get; }
        public TestSession Session { get; } = new();
        public TestSettings Settings { get; } = new();
        public OtherAgentTools Tools { get; }
        public List<string> Logged { get; } = [];

        public string File(OtherAgentStatus agent) => agent.ConfigFile.Replace("~", Home, StringComparison.Ordinal);

        public async Task<OtherAgentState> StateAsync(string id) => (await Tools.CheckAsync()).Single(a => a.Id == id).State;

        /// <summary>The app opened again: only one listens at a time, so the first must not have, or must be gone.</summary>
        public OtherAgentTools Restarted(string? launcher = null)
        {
            if (launcher is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
                System.IO.File.WriteAllText(launcher, string.Empty);
            }

            return new OtherAgentTools(_host, Session, Settings, this, false, new AgentToolsLauncher(launcher ?? Launcher, null), Address, _places);
        }

        public async Task<bool> NamedAfterRestartAsync()
        {
            await using var again = Restarted();
            await again.StartAsync();
            return again.IsListening;
        }

        public void Shim(string id, string path) => _commands[id] = path;

        public async Task CommandAsync(string id, string script)
        {
            var file = Path.Combine(Home, id);
            await System.IO.File.WriteAllTextAsync(file, "#!/bin/sh\nHOME_DIR='" + Home + "'\n" + script);
            if (!OperatingSystem.IsWindows()) System.IO.File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _commands[id] = file;
        }

        public async Task<Agent> ConnectAsync(string hello = "{\"protocol\":1}\n")
        {
            var pipe = new NamedPipeClientStream(".", Address, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(hello));
            return new Agent(pipe);
        }

        public async ValueTask DisposeAsync()
        {
            await Tools.DisposeAsync();
            await _host.DisposeAsync();
            _folder.Dispose();
        }

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Logged) Logged.Add(formatter(state, exception) + exception);
        }
    }

    /// <summary>The network tools' end, as an agent starts them.</summary>
    internal sealed class Agent(NamedPipeClientStream pipe) : IAsyncDisposable
    {
        private readonly StreamReader _reader = new(pipe, new UTF8Encoding(false));

        public async Task<string?> LineAsync()
        {
            try
            {
                return await _reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (IOException)
            {
                return null;
            }
        }

        public async Task<JsonElement> NextAsync()
        {
            using var json = JsonDocument.Parse(await LineAsync() ?? throw new InvalidOperationException("It closed."));
            Assert.Equal(1, json.RootElement.GetProperty("protocol").GetInt32());
            return json.RootElement.Clone();
        }

        public ValueTask DisposeAsync()
        {
            _reader.Dispose();
            return pipe.DisposeAsync();
        }
    }

    internal sealed class TestSession : ISessionService
    {
        public LibreNmsConnection? Connection { get; set; }
        public SystemInfo? ServerInfo => null;
        public bool IsConnected => Connection is not null;
        public event EventHandler? StateChanged;
        public void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
        public Task<ConnectionTestResult> SignInAsync(string serverUrl, string apiToken, bool allowUntrustedCertificate, bool rememberToken, CancellationToken cancellationToken = default, string? backupAddress = null) => throw new NotSupportedException();
        public Task<ConnectionTestResult> ReconnectAsync(string serverUrl, string? newApiToken, bool allowUntrustedCertificate, string? backupAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void TrustCertificate(CertificateDetails certificate) => throw new NotSupportedException();
        public Task<ConnectionTestResult?> TryRestoreAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void SignOut(bool forgetToken) => throw new NotSupportedException();
    }

    internal sealed class TestSettings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) { Current = settings; Save(); }
    }

    private sealed class NoSecret : IUnimusTokenProtector, IGraylogPasswordProtector
    {
        public bool HasStoredToken => false;
        public bool HasStoredPassword => false;
        public string? Load() => null;
        public void Save(string value) { }
        public void Clear() { }
    }
}
