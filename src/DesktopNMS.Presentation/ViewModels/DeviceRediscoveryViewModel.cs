using System.Globalization;
using System.Windows.Input;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One device's rediscovery, from asking for it to LibreNMS reporting it done
/// (#356), behind the banner under Device Details' header.
/// </summary>
/// <remarks>
/// LibreNMS clears a device's <see cref="Device.LastDiscovered"/> when discovery
/// is asked for and sets it once discovery has run. Its own web page reads that
/// from a route an API token can't use, but the device itself says the same on
/// every supported version, so that is what's watched. A request that was only
/// accepted is never called finished.
/// </remarks>
public sealed class DeviceRediscoveryViewModel : ObservableObject, IDisposable
{
    /// <summary>Soon at first, for a server that runs discovery straight away.</summary>
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Then up to this far apart, as discovery may wait for its next scheduled run.
    /// It's also how late the finishing time shown can be: LibreNMS's own has no
    /// time zone, so the time shown is when this saw it.
    /// </summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Func<bool> _isDisabled;
    private CancellationTokenSource? _watch;
    private DateTimeOffset _requestedAt;
    private DateTimeOffset _finishedAt;
    private bool _isWaiting;
    private bool _isFinished;

    /// <param name="deviceId">The device.</param>
    /// <param name="client">Asks for discovery and reads the device.</param>
    /// <param name="refresh">Reloads Device Details, for <see cref="RefreshCommand"/>.</param>
    /// <param name="isDisabled">Whether LibreNMS has the device disabled, which it never discovers.</param>
    /// <param name="logger">Records a check that failed.</param>
    /// <param name="time">The clock; the system's when null.</param>
    public DeviceRediscoveryViewModel(int deviceId, ILibreNmsClient client, ICommand refresh, Func<bool> isDisabled, ILogger logger, TimeProvider? time = null)
    {
        _deviceId = deviceId;
        _client = client;
        _isDisabled = isDisabled;
        _logger = logger;
        _time = time ?? TimeProvider.System;

        // Unavailable while Device Details is already loading: that load may have started before discovery finished.
        var refreshCommand = new RelayCommand(() =>
        {
            Dismiss();
            refresh.Execute(null);
        }, () => refresh.CanExecute(null));
        refresh.CanExecuteChanged += (_, _) => refreshCommand.RaiseCanExecuteChanged();
        RefreshCommand = refreshCommand;
        DismissCommand = new RelayCommand(Dismiss);
    }

    /// <summary>LibreNMS accepted the request and hasn't reported the result.</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        private set => SetProperty(ref _isWaiting, value);
    }

    /// <summary>LibreNMS has reported a discovery since the request.</summary>
    public bool IsFinished
    {
        get => _isFinished;
        private set => SetProperty(ref _isFinished, value);
    }

    /// <summary>Whether there is anything to say.</summary>
    public bool IsVisible => IsWaiting || IsFinished;

    /// <summary>What is known, in one line.</summary>
    public string Message => (IsWaiting, IsFinished) switch
    {
        (true, _) when _isDisabled() => $"Rediscovery requested at {Clock(_requestedAt)}. LibreNMS won't run it while this device is disabled.",
        (true, _) => $"Rediscovery requested at {Clock(_requestedAt)}. Waiting for LibreNMS to run it.",
        (_, true) => $"Discovery finished at {Clock(_finishedAt)}.",
        _ => string.Empty,
    };

    /// <summary>Reloads what Device Details shows, which discovery may have changed.</summary>
    public ICommand RefreshCommand { get; }

    /// <summary>Puts the banner away, and stops checking when it was still waiting.</summary>
    public ICommand DismissCommand { get; }

    /// <summary>
    /// Asks LibreNMS to rediscover the device, then watches for the result in the
    /// background. Throws <see cref="LibreNmsApiException"/> when it's refused.
    /// </summary>
    public async Task RequestAsync(CancellationToken cancellationToken)
    {
        // Read first: servers that don't clear the time still change it.
        var before = await ReadAsync(cancellationToken).ConfigureAwait(true);
        await _client.Devices.DiscoverAsync(_deviceId, cancellationToken).ConfigureAwait(true);

        StopWatching();
        var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _watch = watch;
        _requestedAt = _time.GetLocalNow();
        Show(waiting: true, finished: false);
        _ = WatchAsync(before, watch.Token);
    }

    public void Dispose() => StopWatching();

    private async Task WatchAsync(Reading before, CancellationToken cancellationToken)
    {
        // Unknown before: only a cleared time that comes back proves anything.
        var cleared = before is { Succeeded: true, LastDiscovered: null };
        try
        {
            for (var wait = FirstCheck; ; wait = Longer(wait))
            {
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(true);
                var now = await ReadAsync(cancellationToken).ConfigureAwait(true);

                // Dismissed as the answer arrived: it stays dismissed.
                cancellationToken.ThrowIfCancellationRequested();
                if (!now.Succeeded) continue;
                if (now.LastDiscovered is null)
                {
                    cleared = true;
                }
                else if (cleared || (before.Succeeded && now.LastDiscovered != before.LastDiscovered))
                {
                    _finishedAt = _time.GetLocalNow();
                    Show(waiting: false, finished: true);
                    return;
                }

                // Disabled or enabled since: the wording follows.
                OnPropertyChanged(nameof(Message));
            }
        }
        catch (OperationCanceledException)
        {
            // Dismissed, asked again, or the window closed.
        }
    }

    /// <summary>The device's last discovery. A failed read says nothing, and the next check may still work.</summary>
    private async Task<Reading> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var device = await _client.Devices.GetAsync(_deviceId.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(true);
            return device is null ? default : new Reading(true, device.LastDiscovered);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not check discovery of device {DeviceId}", _deviceId);
            return default;
        }
    }

    private void Dismiss()
    {
        StopWatching();
        Show(waiting: false, finished: false);
    }

    private void StopWatching()
    {
        _watch?.Cancel();
        _watch?.Dispose();
        _watch = null;
    }

    private void Show(bool waiting, bool finished)
    {
        IsWaiting = waiting;
        IsFinished = finished;
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Message));
    }

    private static TimeSpan Longer(TimeSpan wait) => wait * 1.5 < LongestWait ? wait * 1.5 : LongestWait;

    private static string Clock(DateTimeOffset at) => at.ToString("t", CultureInfo.CurrentCulture);

    private readonly record struct Reading(bool Succeeded, DateTime? LastDiscovered);
}
