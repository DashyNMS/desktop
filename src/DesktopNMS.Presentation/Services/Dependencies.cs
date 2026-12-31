using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services;

public enum ParentChangeKind
{
    /// <summary>These become its only parents; none removes them all.</summary>
    Set,

    /// <summary>These join the ones it has.</summary>
    Add,
}

/// <summary>A change to what one device depends on.</summary>
/// <param name="ExpectedParentIds">
/// The parents the user was shown when they chose this. When LibreNMS has
/// others by now the change is refused rather than overwriting them unseen;
/// null to change it whatever they are.
/// </param>
public sealed record ParentChange(int DeviceId, ParentChangeKind Kind, IReadOnlyList<int> ParentIds, IReadOnlyList<int>? ExpectedParentIds = null);

/// <summary>What came of a set of changes: some can fail while the rest are saved.</summary>
public sealed record ParentChangeResult(IReadOnlyList<int> Saved, IReadOnlyList<(int DeviceId, string Message)> Failures)
{
    public bool Succeeded => Failures.Count == 0;
}

/// <summary>
/// What every device depends on, shared by the Dependencies page, the
/// Dependencies map and Device Details (desktop#306): built once per device
/// poll, and brought up to date as soon as a change is saved rather than at
/// the next poll. Everything here is read and raised on the UI thread.
/// </summary>
public interface IDependencies
{
    /// <summary>The devices, their states or what they depend on may have changed.</summary>
    event EventHandler? Changed;

    /// <summary>The device list has arrived at least once from this server.</summary>
    bool HasLoaded { get; }

    /// <summary>Why the last poll failed; what's here is then from the one before.</summary>
    string? ErrorMessage { get; }

    DateTimeOffset? LastUpdated { get; }

    /// <summary>False when no device says what it depends on, so "no parent" can't be told from "not reported".</summary>
    bool IsReported { get; }

    IReadOnlyList<Device> Devices { get; }

    DeviceDependencies Tree { get; }

    /// <summary>
    /// Stands for the server these devices are on. Kept from when a change is
    /// put together and handed back to save it: another server can be signed
    /// in to while a dialog is open, and its devices have other ids.
    /// </summary>
    object Server { get; }

    Device? Find(int deviceId);

    /// <summary>The device's name in the style chosen in Settings. A deleted parent has only its id left.</summary>
    string NameOf(int deviceId);

    /// <summary>Its state as every page shows it: maintenance outranks up and down.</summary>
    DeviceState StateOf(int deviceId);

    /// <summary>Down, but only because everything it depends on is down.</summary>
    bool IsUnreachable(int deviceId);

    /// <summary>Starts the shared device poll, if nothing has yet.</summary>
    void EnsureStarted();

    void Refresh();

    /// <summary>Saves the changes, several at a time. Never throws for what LibreNMS answers: each failure is in the result.</summary>
    /// <param name="server">The <see cref="Server"/> the changes were put together for. Nothing is sent to any other.</param>
    Task<ParentChangeResult> ApplyAsync(IReadOnlyList<ParentChange> changes, object server);
}

public sealed class Dependencies : IDependencies, IDisposable
{
    /// <summary>LibreNMS takes one device per request, so a large set of suggestions is sent a few at a time.</summary>
    private const int MaxConcurrentWrites = 4;

    private readonly DeviceMonitor _monitor;
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly ILogger<Dependencies> _logger;
    private readonly IUiDispatcher _dispatcher;

    /// <summary>
    /// What was just saved, and when: a device list asked for before then
    /// still has the old parents, and would undo the change on screen.
    /// </summary>
    private readonly Dictionary<int, (IReadOnlyList<int> Parents, DateTimeOffset At)> _written = new();

    private Dictionary<int, Device> _byId = new();
    private IReadOnlySet<int> _maintenance = new HashSet<int>();
    private DateTimeOffset _pollStarted;
    private DeviceNameStyle _nameStyle;

    /// <summary>The server everything here came from.</summary>
    private (Uri? Server, string? Token) _source;

    /// <summary>
    /// The server a poll asked, so one of the server before is dropped. Read
    /// from the session: signing in starts the first poll before the UI thread
    /// hears of the new server, and that poll is one to keep.
    /// </summary>
    private (Uri? Server, string? Token) _pollSource;

    public Dependencies(DeviceMonitor monitor, ILibreNmsClient client, ISessionService session, ISettingsStore settings, ILogger<Dependencies> logger)
    {
        _monitor = monitor;
        _client = client;
        _session = session;
        _settings = settings;
        _logger = logger;
        _dispatcher = UiThread.Dispatcher;
        _nameStyle = settings.Current.DeviceNameStyle;
        _source = CurrentSource;
        _monitor.PollStarted += OnPollStarted;
        _monitor.Polled += OnPolled;
        _session.StateChanged += OnSessionStateChanged;
        _settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? Changed;

    public bool HasLoaded { get; private set; }

    public string? ErrorMessage { get; private set; }

    public DateTimeOffset? LastUpdated { get; private set; }

    public bool IsReported { get; private set; } = true;

    public IReadOnlyList<Device> Devices { get; private set; } = [];

    public DeviceDependencies Tree { get; private set; } = DeviceDependencies.Build([]);

    public object Server => _source;

    private (Uri? Server, string? Token) CurrentSource => (_session.Connection?.WebRoot, _session.Connection?.ApiToken);

    public Device? Find(int deviceId) => _byId.GetValueOrDefault(deviceId);

    public string NameOf(int deviceId) => Find(deviceId) is { } device
        ? _nameStyle.Resolve(device, device.Hostname)
        : $"Device {deviceId} (not found)";

    public DeviceState StateOf(int deviceId) => _maintenance.Contains(deviceId) ? DeviceState.Maintenance : Find(deviceId)?.State ?? DeviceState.Disabled;

    public bool IsUnreachable(int deviceId) => !_maintenance.Contains(deviceId) && Tree.IsUnreachable(deviceId);

    public void EnsureStarted()
    {
        _monitor.Start();
        if (!HasLoaded)
        {
            _monitor.RequestRefresh();
        }
    }

    public void Refresh()
    {
        _monitor.Start();
        _monitor.RequestRefresh();
    }

    public async Task<ParentChangeResult> ApplyAsync(IReadOnlyList<ParentChange> changes, object server)
    {
        var source = ((Uri? Server, string? Token))server;
        var saved = new List<int>();
        var failures = new List<(int DeviceId, string Message)>();
        var isOutOfDate = false;
        using var gate = new SemaphoreSlim(MaxConcurrentWrites);

        async Task RunAsync(ParentChange change)
        {
            await gate.WaitAsync().ConfigureAwait(true);
            try
            {
                ThrowIfNot(source);

                // Refused once, it would be refused for every other device too.
                if (failures.Count > 0 && _client.Permissions.IsRefused(ApiPermission.EditDevices))
                {
                    failures.Add((change.DeviceId, _client.Permissions.Reason(ApiPermission.EditDevices)));
                    return;
                }

                var parents = await SaveAsync(change, source).ConfigureAwait(true);
                saved.Add(change.DeviceId);
                if (source == CurrentSource)
                {
                    _written[change.DeviceId] = (parents, DateTimeOffset.UtcNow);
                    if (Find(change.DeviceId) is { } device)
                    {
                        device.ParentIds = parents;
                    }
                }
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogWarning(ex, "Could not change the parents of device {DeviceId}", change.DeviceId);
                failures.Add((change.DeviceId, ex.ToUserMessage()));
            }
            catch (ServerChangedException)
            {
                failures.Add((change.DeviceId, "Not saved: DashyNMS is connected to another server now."));
            }
            catch (ParentsChangedException)
            {
                failures.Add((change.DeviceId, "Not saved: its parents were changed somewhere else since this was opened."));
                isOutOfDate = true;
            }
            catch (ParentsUnknownException)
            {
                failures.Add((change.DeviceId, "Not saved: LibreNMS didn't say which parents it has now."));
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(changes.Select(RunAsync)).ConfigureAwait(true);

        if (saved.Count > 0 && source == CurrentSource)
        {
            Rebuild();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        // A refusal means what's on screen is old, and trying again would be refused for the same reason.
        if ((saved.Count > 0 || isOutOfDate) && source == CurrentSource)
        {
            _monitor.RequestRefresh();
        }

        return new ParentChangeResult(saved, failures);
    }

    public void Dispose()
    {
        _monitor.PollStarted -= OnPollStarted;
        _monitor.Polled -= OnPolled;
        _session.StateChanged -= OnSessionStateChanged;
        _settings.Changed -= OnSettingsChanged;
    }

    /// <returns>The parents it has now.</returns>
    private async Task<IReadOnlyList<int>> SaveAsync(ParentChange change, (Uri? Server, string? Token) source)
    {
        var parents = change.ParentIds.Distinct().ToList();

        // LibreNMS replaces the whole set, so adding to it means sending the
        // ones there already, as they are now rather than at the last poll.
        if (change.Kind == ParentChangeKind.Add || change.ExpectedParentIds is not null)
        {
            var current = await _client.Devices.GetParentIdsAsync(change.DeviceId).ConfigureAwait(true)
                ?? throw new ParentsUnknownException();

            // Already what was asked for, as when a save went through but its answer didn't arrive.
            if (change.Kind == ParentChangeKind.Set && current.ToHashSet().SetEquals(parents))
            {
                return current;
            }

            if (change.ExpectedParentIds is { } expected && !current.ToHashSet().SetEquals(expected))
            {
                throw new ParentsChangedException();
            }

            if (change.Kind == ParentChangeKind.Add)
            {
                parents = current.Union(parents).ToList();
            }

            if (current.ToHashSet().SetEquals(parents))
            {
                return current;
            }
        }

        // Reading them took a moment, and another server's devices have other ids.
        ThrowIfNot(source);
        await _client.Devices.SetParentsAsync(change.DeviceId, parents).ConfigureAwait(true);
        return parents;
    }

    private void ThrowIfNot((Uri? Server, string? Token) source)
    {
        if (source != CurrentSource)
        {
            throw new ServerChangedException();
        }
    }

    private void OnPollStarted(object? sender, EventArgs e)
    {
        _pollStarted = DateTimeOffset.UtcNow;
        _pollSource = CurrentSource;
    }

    private void OnPolled(object? sender, DevicePollResult result)
    {
        var (started, source) = (_pollStarted, _pollSource);
        _dispatcher.Post(() =>
        {
            if (source == CurrentSource)
            {
                Take(result, started);
            }
        });
    }

    private void Take(DevicePollResult result, DateTimeOffset started)
    {
        ErrorMessage = result.Succeeded ? null : result.ErrorMessage;
        if (result.Succeeded)
        {
            HasLoaded = true;
            LastUpdated = result.CompletedAt;
            Devices = result.Devices;
            _maintenance = result.DeviceIdsUnderMaintenance;
            _byId = Devices.GroupBy(d => d.DeviceId).ToDictionary(g => g.Key, g => g.First());

            foreach (var (id, (parents, at)) in _written.ToList())
            {
                if (at < started)
                {
                    _written.Remove(id);
                }
                else if (Find(id) is { } device)
                {
                    device.ParentIds = parents;
                }
            }

            Rebuild();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Rebuild()
    {
        IsReported = Devices.Count == 0 || Devices.Any(d => d.ParentIds is not null);
        Tree = DeviceDependencies.Build(Devices);
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => _dispatcher.Post(() =>
    {
        if (_nameStyle != settings.DeviceNameStyle)
        {
            _nameStyle = settings.DeviceNameStyle;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    });

    /// <summary>Another server's devices share nothing with these but their ids. The same one signing in again keeps them.</summary>
    private void OnSessionStateChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (_source == CurrentSource)
        {
            return;
        }

        _source = CurrentSource;
        _written.Clear();
        _byId = new();
        _maintenance = new HashSet<int>();
        Devices = [];
        HasLoaded = false;
        ErrorMessage = null;
        LastUpdated = null;
        Rebuild();
        Changed?.Invoke(this, EventArgs.Empty);
    });

    private sealed class ServerChangedException : Exception;

    private sealed class ParentsChangedException : Exception;

    private sealed class ParentsUnknownException : Exception;
}
