using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopNMS.Services.Intelligence.OtherAgents;

/// <summary>
/// The network tools' executable as other agents start it (#333): the one
/// bundled in the app, or a copy of it where that one can't be relied on.
/// </summary>
/// <remarks>
/// An agent keeps the tools running for as long as it's open. On Windows that
/// would lock the app's own file, so an update would have to close them or
/// fail; and an AppImage is unpacked somewhere new each time it starts. Both
/// use a copy in the user's local application data, brought up to date
/// whenever the app starts.
/// </remarks>
internal sealed class AgentToolsLauncher(string bundled, string? copyDirectory)
{
    private const string Replaced = ".old";

    /// <summary>What an agent's configuration names.</summary>
    public string Path { get; } = copyDirectory is null ? bundled : System.IO.Path.Combine(copyDirectory, System.IO.Path.GetFileName(bundled));

    /// <summary>Why no agent can be given it, in words for Settings; null when one can.</summary>
    public string? Problem => !File.Exists(bundled) ? "This copy of DashyNMS doesn't include its network tools, so they can't be added to other agents."
        : bundled.Contains("/AppTranslocation/", StringComparison.Ordinal)
            ? "Move DashyNMS to your Applications folder and open it from there first. macOS is running it from a temporary place that agents can't use."
            : null;

    /// <param name="profile">The app's data folder, so a development build never replaces the installed app's copy.</param>
    public static AgentToolsLauncher ForThisApp(string profile)
    {
        var copied = OperatingSystem.IsWindows() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE"));
        return new AgentToolsLauncher(McpToolHost.ExecutablePath, copied
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
                Core.Configuration.AppPaths.FolderName, "agent-tools", AgentHandoff.ProfileId(profile))
            : null);
    }

    /// <summary>Copies this version's tools where agents expect them, if they aren't there already.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        if (copyDirectory is null) return;
        Directory.CreateDirectory(copyDirectory);
        foreach (var old in Directory.EnumerateFiles(copyDirectory, "*" + Replaced)) TryDelete(old);
        if (await SameAsync(bundled, Path, cancellationToken).ConfigureAwait(false)) return;

        var fresh = Path + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            File.Copy(bundled, fresh);

            // Windows won't replace a running program, but lets it be renamed; the
            // agent carries on with the old one and starts this one next time.
            if (OperatingSystem.IsWindows() && File.Exists(Path)) File.Move(Path, Path + "." + Guid.NewGuid().ToString("N") + Replaced);
            File.Move(fresh, Path, overwrite: true);
        }
        finally
        {
            TryDelete(fresh);
        }
    }

    private static async Task<bool> SameAsync(string first, string second, CancellationToken cancellationToken)
    {
        if (!File.Exists(second) || new FileInfo(first).Length != new FileInfo(second).Length) return false;
        await using var a = File.OpenRead(first);
        await using var b = File.OpenRead(second);
        var hashes = await Task.WhenAll(System.Security.Cryptography.SHA256.HashDataAsync(a, cancellationToken).AsTask(),
            System.Security.Cryptography.SHA256.HashDataAsync(b, cancellationToken).AsTask()).ConfigureAwait(false);
        return hashes[0].AsSpan().SequenceEqual(hashes[1]);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An agent is still running it; the next start tries again.
        }
    }
}
