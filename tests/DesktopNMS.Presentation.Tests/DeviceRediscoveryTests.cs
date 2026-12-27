using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static DesktopNMS.Presentation.Tests.DeviceEditAndDeleteTests;

namespace DesktopNMS.Presentation.Tests;

/// <summary>A rediscovery is only finished once LibreNMS says so (#356).</summary>
public sealed class DeviceRediscoveryTests : IDisposable
{
    private static readonly DateTime Earlier = new(2026, 12, 23, 9, 0, 0);
    private readonly Clock _clock = new();
    private readonly DeviceRediscoveryViewModel _rediscovery;
    private DateTime? _lastDiscovered = Earlier;
    private bool _refuse;
    private bool _unreadable;
    private bool _disabled;
    private bool _canRefresh = true;
    private int _reads;
    private Action? _onRead;
    private int _refreshes;

    public DeviceRediscoveryTests()
    {
        var devices = Proxy<IDevicesApi>((method, _) => method.Name switch
        {
            nameof(IDevicesApi.GetAsync) => Read(),
            nameof(IDevicesApi.DiscoverAsync) => _refuse
                ? Task.FromException<string>(new LibreNmsApiException("Refused"))
                : Task.FromResult("Device will be rediscovered"),
            _ => null,
        });
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Devices" ? devices : null);
        _rediscovery = new DeviceRediscoveryViewModel(12, client, new RelayCommand(() => _refreshes++, () => _canRefresh), () => _disabled, NullLogger.Instance, _clock);
    }

    public void Dispose() => _rediscovery.Dispose();

    [Fact]
    public async Task It_waits_until_LibreNMS_reports_a_discovery_then_offers_to_refresh()
    {
        await _rediscovery.RequestAsync(CancellationToken.None);
        Assert.True(_rediscovery.IsWaiting);
        Assert.Contains("Waiting for LibreNMS", _rediscovery.Message);

        _lastDiscovered = null;
        _clock.Tick();
        Assert.True(_rediscovery.IsWaiting);

        _lastDiscovered = Earlier.AddHours(1);
        _clock.Tick();
        Assert.True(_rediscovery.IsFinished);
        Assert.False(_rediscovery.IsWaiting);
        Assert.StartsWith("Discovery finished at", _rediscovery.Message);

        _rediscovery.RefreshCommand.Execute(null);
        Assert.Equal(1, _refreshes);
        Assert.False(_rediscovery.IsVisible);
    }

    [Fact]
    public async Task A_server_that_never_changes_the_time_is_never_called_finished()
    {
        await _rediscovery.RequestAsync(CancellationToken.None);
        for (var i = 0; i < 20; i++) _clock.Tick();

        Assert.True(_rediscovery.IsWaiting);
        Assert.Equal(DeviceRediscoveryViewModel.LongestWait, _clock.Waits[^1]);
    }

    [Fact]
    public async Task Failed_checks_keep_waiting_and_an_unknown_start_needs_the_time_cleared_first()
    {
        _unreadable = true;
        await _rediscovery.RequestAsync(CancellationToken.None);
        _clock.Tick();
        _unreadable = false;
        _clock.Tick();
        Assert.True(_rediscovery.IsWaiting);

        _lastDiscovered = null;
        _clock.Tick();
        _lastDiscovered = Earlier;
        _clock.Tick();
        Assert.True(_rediscovery.IsFinished);
    }

    [Fact]
    public async Task A_refused_request_shows_nothing()
    {
        _refuse = true;

        await Assert.ThrowsAsync<LibreNmsApiException>(() => _rediscovery.RequestAsync(CancellationToken.None));
        Assert.False(_rediscovery.IsVisible);
    }

    [Fact]
    public async Task Dismissing_stops_the_checks()
    {
        await _rediscovery.RequestAsync(CancellationToken.None);
        _rediscovery.DismissCommand.Execute(null);
        var reads = _reads;
        _clock.Tick();

        Assert.Equal(reads, _reads);
        Assert.False(_rediscovery.IsVisible);
    }

    [Fact]
    public async Task A_check_that_answers_after_the_banner_is_dismissed_does_not_bring_it_back()
    {
        await _rediscovery.RequestAsync(CancellationToken.None);
        _lastDiscovered = Earlier.AddHours(1);
        _onRead = () => _rediscovery.DismissCommand.Execute(null);
        _clock.Tick();

        Assert.False(_rediscovery.IsVisible);
    }

    [Fact]
    public async Task Refreshing_waits_for_a_refresh_already_running()
    {
        await _rediscovery.RequestAsync(CancellationToken.None);
        _lastDiscovered = Earlier.AddHours(1);
        _clock.Tick();
        _canRefresh = false;

        Assert.False(_rediscovery.RefreshCommand.CanExecute(null));
        Assert.True(_rediscovery.IsFinished);

        _canRefresh = true;
        Assert.True(_rediscovery.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_disabled_device_says_why_it_is_not_running()
    {
        _disabled = true;
        await _rediscovery.RequestAsync(CancellationToken.None);

        Assert.Contains("disabled", _rediscovery.Message);
    }

    [Fact]
    public void Device_Details_shows_the_banner_instead_of_a_message_box()
    {
        var (details, _, _) = CreateDeviceDetail(new Device { DeviceId = 12, LastDiscovered = Earlier });
        Assert.True(details.RediscoverCommand.CanExecute(null));
        details.RediscoverCommand.Execute(null);

        Assert.True(details.Rediscovery.IsWaiting);
        Assert.False(details.RediscoverCommand.CanExecute(null));
        details.Dispose();
    }

    private Task<Device?> Read()
    {
        _reads++;
        _onRead?.Invoke();
        return _unreadable
            ? Task.FromException<Device?>(new LibreNmsApiException("Unreachable"))
            : Task.FromResult<Device?>(new Device { DeviceId = 12, LastDiscovered = _lastDiscovered });
    }

    /// <summary>Runs each wait when told to, on the test's own thread.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Pending> _pending = [];

        public List<TimeSpan> Waits { get; } = [];

        public void Tick()
        {
            foreach (var timer in _pending.ToList())
            {
                _pending.Remove(timer);
                timer.Fire();
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            var timer = new Pending(this, callback, state);
            _pending.Add(timer);
            return timer;
        }

        private sealed class Pending(Clock clock, TimerCallback callback, object? state) : ITimer
        {
            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => clock._pending.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
