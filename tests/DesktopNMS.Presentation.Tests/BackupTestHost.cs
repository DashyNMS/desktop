using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// The Backups page (#870) over a made-up fleet with a device in every state.
/// Shared with the headless UI tests, so the views are tested on the real view model.
/// </summary>
public abstract class BackupTestHost
{
    protected const string ConfigLine = "enable password example-only";

    protected readonly FakeSource _source = new();
    protected readonly FakeSettings _settings = new();
    protected readonly List<string> _windows = [];
    protected readonly Dictionary<int, string[]> _groups = [];
    protected readonly LogLines _log = new();
    protected List<Device> _devices = [];
    protected LibreNmsApiException? _error;
    protected Task<IReadOnlyList<Device>>? _listing;
    protected bool _confirms = true;

    protected void LoadFleet()
    {
        _devices =
        [
            Device(1, "failed"), Device(2, "overdue"), Device(3, "never"), Device(4, "twin"), Device(5, "missing"), Device(6, "core-a"), Device(7, "core-b", "Leeds"),
        ];
        _source.Statuses[1] = new(1, ConfigBackupMatch.Matched, "u1", ConfigBackupJob.Failed, Backup("1", 40, 2, isText: false, "x"));
        _source.Statuses[2] = new(2, ConfigBackupMatch.Matched, "u2", ConfigBackupJob.Successful, Backup("2", 40, 10, "hostname core-a", ConfigLine));
        _source.Statuses[3] = new(3, ConfigBackupMatch.Matched, "u3", ConfigBackupJob.Unknown, null);
        _source.Statuses[4] = new(4, ConfigBackupMatch.Ambiguous, null, ConfigBackupJob.Unknown, null);
        _source.Statuses[5] = new(5, ConfigBackupMatch.NotFound, null, ConfigBackupJob.Unknown, null);
        _source.Statuses[6] = new(6, ConfigBackupMatch.Matched, "u6", ConfigBackupJob.Successful, Backup("6", 20, 0, "hostname core-a", ConfigLine));
        _source.Statuses[7] = new(7, ConfigBackupMatch.Matched, "u7", ConfigBackupJob.Successful, Backup("7", 20, 0, "hostname core-b", ConfigLine));
    }

    protected void LoadMany(int count)
    {
        _devices = Enumerable.Range(1, count).Select(i => Device(i, $"device-{i}")).ToList();
        foreach (var device in _devices)
        {
            _source.Statuses[device.DeviceId] = new(device.DeviceId, ConfigBackupMatch.Matched, $"u{device.DeviceId}", ConfigBackupJob.Successful, Backup($"b{device.DeviceId}", 20, 0, "x"));
        }
    }

    protected ConfigBackup Backup(string id, int changedDaysAgo, int seenDaysAgo, params string[] lines) => Backup(id, changedDaysAgo, seenDaysAgo, true, lines);

    protected ConfigBackup Backup(string id, int changedDaysAgo, int seenDaysAgo, bool isText, params string[] lines)
    {
        _source.Configs[id] = lines;
        var now = DateTime.UtcNow.AddMinutes(-5);
        return new ConfigBackup(id, now.AddDays(-changedDaysAgo), now.AddDays(-seenDaysAgo), isText);
    }

    protected static Device Device(int id, string name, string location = "London") => new() { DeviceId = id, Hostname = name, Ip = $"192.0.2.{id % 250}", Location = location, Status = true };

    protected static IEnumerable<string> Rows(BackupsViewModel vm) => vm.DevicesView.OfItems<BackupItemViewModel>().Select(d => $"{d.Name} {d.StateText}");

    protected static BackupItemViewModel Row(BackupsViewModel vm, string name) => vm.Devices.Single(d => d.Name == name);

    protected static void Refresh(BackupsViewModel vm) => vm.RefreshCommand.Execute(null);

    protected static async Task Until(Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, "It never happened");
            await Task.Delay(10);
        }
    }

    protected BackupsViewModel Shown()
    {
        var vm = Create();
        vm.OnShown();
        return vm;
    }

    protected BackupsViewModel Create()
    {
        var devices = Proxy<IDevicesApi>((_, _) => _listing ?? (_error is { } error ? Task.FromException<IReadOnlyList<Device>>(error) : Task.FromResult<IReadOnlyList<Device>>(_devices)));
        return new BackupsViewModel(
            Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Devices" ? devices : null),
            _source,
            Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null),
            _settings,
            Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? _devices : null),
            Proxy<IDeviceGroupMembershipService>((method, args) => method.Name switch
            {
                "get_HasLoaded" => true,
                "get_GroupNames" => _groups.Values.SelectMany(g => g).Distinct().ToArray(),
                nameof(IDeviceGroupMembershipService.GroupsFor) => _groups.GetValueOrDefault((int)args![0]!) ?? [],
                _ => null,
            }),
            Proxy<IWindowService>((method, args) =>
            {
                _windows.Add(string.Join(' ', [method.Name, .. args!]));
                return method.ReturnType == typeof(bool) ? _confirms : null;
            }),
            _log);
    }

    protected static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    protected sealed class FakeSettings : ISettingsStore
    {
        public AppSettings Current { get; } = new() { DeviceNameStyle = DeviceNameStyle.Hostname };

        public event EventHandler<AppSettings>? Changed;

        public AppSettings Load() => Current;

        public void Save() => RaiseChanged();

        public void SaveQuietly()
        {
        }

        public void Replace(AppSettings settings)
        {
        }

        public void RaiseChanged() => Changed?.Invoke(this, Current);
    }

    protected sealed class LogLines : ILogger<BackupsViewModel>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add($"{formatter(state, exception)} {exception}");
            }
        }
    }

    /// <summary>A backup server in memory. Differences come from Core's own reading of what Unimus answers.</summary>
    protected sealed class FakeSource : IConfigBackupSource
    {
        public Dictionary<int, DeviceBackupStatus> Statuses { get; } = [];

        public Dictionary<string, string[]> Configs { get; } = [];

        public Dictionary<string, IReadOnlyList<ConfigBackup>> History { get; } = [];

        public IReadOnlyList<ConfigChange> Changes { get; set; } = [];

        public Func<ConfigChange, ConfigChangeVersions?> Change { get; set; } = change => new(change.Backup, change.Previous);

        public Func<IReadOnlyCollection<string>, ConfigBackupStart> Start { get; set; } = ids => new ConfigBackupStart(ids.Count, 0, 0, 0);

        /// <summary>Answers a start later, in place of <see cref="Start"/>.</summary>
        public Func<CancellationToken, Task<ConfigBackupStart>>? StartLater { get; set; }

        public ConfigBackupException? ReadError { get; set; }

        public ConfigBackupException? ChangesError { get; set; }

        public ConfigBackupException? CompareError { get; set; }

        public List<IReadOnlyCollection<string>> Started { get; } = [];

        public List<(string, string)> Compared { get; } = [];

        public string Name => "Example";

        public bool IsConfigured { get; set; } = true;

        public event EventHandler? ConfigurationChanged;

        public void RaiseConfigurationChanged() => ConfigurationChanged?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<DeviceBackupStatus>> ReadAsync(IReadOnlyCollection<Device> devices, CancellationToken cancellationToken = default) =>
            ReadError is { } error ? Task.FromException<IReadOnlyList<DeviceBackupStatus>>(error) : Task.FromResult<IReadOnlyList<DeviceBackupStatus>>(devices.Select(d => Statuses[d.DeviceId]).ToList());

        public Task<IReadOnlyList<ConfigChange>> ReadChangesAsync(IReadOnlyCollection<DeviceBackupStatus> devices, DateTime sinceUtc, DateTime untilUtc, CancellationToken cancellationToken = default) =>
            ChangesError is { } error ? Task.FromException<IReadOnlyList<ConfigChange>>(error) : Task.FromResult(Changes);

        public Task<ConfigBackupPage> ReadHistoryAsync(string sourceDeviceId, int page = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ConfigBackupPage(History[sourceDeviceId], page, 1, History[sourceDeviceId].Count));

        public Task<ConfigChangeVersions?> ReadChangeAsync(ConfigChange change, CancellationToken cancellationToken = default) => Task.FromResult(Change(change));

        public Task<ConfigBackupStart> StartAsync(IReadOnlyCollection<string> sourceDeviceIds, CancellationToken cancellationToken = default)
        {
            Started.Add(sourceDeviceIds);
            if (StartLater is { } later)
            {
                return later(cancellationToken);
            }

            try
            {
                return Task.FromResult(Start(sourceDeviceIds));
            }
            catch (ConfigBackupException ex)
            {
                return Task.FromException<ConfigBackupStart>(ex);
            }
        }

        public async Task<ConfigComparison> CompareAsync(ConfigSide original, ConfigSide revised, CancellationToken cancellationToken = default)
        {
            lock (Compared)
            {
                Compared.Add((original.Backup.Id, revised.Backup.Id));
            }

            if (CompareError is { } error)
            {
                throw error;
            }

            if (!original.Backup.IsText || !revised.Backup.IsText)
            {
                return new ConfigComparison(original, revised, null);
            }

            using var api = new UnimusApi(NullLogger<UnimusApi>.Instance);
            var answer = Differences(Configs[original.Backup.Id], Configs[revised.Backup.Id]);
            api.Configure(new UnimusConnection(new Uri("https://unimus.example.net/"), "token").WithHandler(() => new Answer(answer)));
            var side = new ConfigSide(1, "a", "1", original.Backup with { Id = "1" });
            var compared = await new UnimusBackupSource(api, new FakeSettings()).CompareAsync(side, side with { Backup = side.Backup with { Id = "2" } }, cancellationToken);
            return new ConfigComparison(original, revised, compared.Diff);
        }

        /// <summary>Line by line, which is enough for configurations this short.</summary>
        private static string Differences(string[] original, string[] revised) => JsonSerializer.Serialize(new
        {
            data = new
            {
                lineGroups = Enumerable.Range(0, Math.Max(original.Length, revised.Length)).Select(i =>
                {
                    var (old, now) = (original.ElementAtOrDefault(i), revised.ElementAtOrDefault(i));
                    return new
                    {
                        type = old == now ? "COMMON" : old is null ? "INSERTED" : now is null ? "DELETED" : "CHANGED",
                        originalLines = new[] { new { number = old is null ? -1 : i + 1, text = old } },
                        revisedLines = new[] { new { number = now is null ? -1 : i + 1, text = now } },
                    };
                }),
            },
        });

        private sealed class Answer(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
