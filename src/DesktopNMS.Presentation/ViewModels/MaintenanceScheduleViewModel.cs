using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>One selectable behaviour in the maintenance dialog - wraps <see cref="MaintenanceBehavior"/> with a ToString() override, the established workaround for this app's ComboBox closed-display quirk.</summary>
public sealed class MaintenanceBehaviorOption
{
    public MaintenanceBehaviorOption(MaintenanceBehavior value) => Value = value;

    public MaintenanceBehavior Value { get; }

    public override string ToString() => Value.ToDisplayString();
}

/// <summary>A device the maintenance dialog schedules.</summary>
public sealed record MaintenanceTarget(int DeviceId, string Name);

/// <summary>What one maintenance window can cover as a whole (#838).</summary>
public enum MaintenanceScopeKind
{
    Group,
    Location,

    /// <summary>A poller group whose pollers are all off (#881). LibreNMS has no window for one, so each of its devices gets its own.</summary>
    PollerGroup,
}

/// <summary>What the maintenance dialog schedules for as a whole: a device group or location, with one window whatever devices it holds, or a poller group's devices.</summary>
public sealed record MaintenanceScope(MaintenanceScopeKind Kind, int Id, string Name)
{
    /// <summary>
    /// Why a group's or location's row can't schedule maintenance, or null when
    /// it can. A count that isn't known yet, or couldn't be read, doesn't stop
    /// it: the dialog counts again.
    /// </summary>
    public static string? UnavailableReason(MaintenanceScopeKind kind, int? deviceCount) => deviceCount != 0
        ? null
        : kind switch
        {
            MaintenanceScopeKind.Group => "This group has no devices to put into maintenance.",
            MaintenanceScopeKind.Location => "This location has no devices to put into maintenance.",
            _ => "This poller group has no devices to put into maintenance.",
        };
}

/// <summary>
/// Backs the "Schedule maintenance" dialog (issue #38) - create-only, since
/// LibreNMS's versioned API has no route to list, edit or cancel a
/// maintenance window once scheduled (only <c>maintenance_device</c> to
/// create one and <c>device_under_maintenance</c> to check the current
/// state - see <see cref="IDevicesApi.IsUnderMaintenanceAsync"/>'s remarks).
/// Ending a window early is only possible from LibreNMS's own web UI.
/// </summary>
public sealed class MaintenanceScheduleViewModel : ObservableObject
{
    public static readonly IReadOnlyList<MaintenanceBehaviorOption> BehaviorOptions = new[]
    {
        new MaintenanceBehaviorOption(MaintenanceBehavior.SkipAlerts),
        new MaintenanceBehaviorOption(MaintenanceBehavior.MuteAlerts),
        new MaintenanceBehaviorOption(MaintenanceBehavior.RunAlerts),
    };

    private readonly ILibreNmsClient _client;
    private readonly PollerGroupMaintenance? _pollerGroups;
    private readonly ISelfActionTracker? _selfActions;
    private readonly AlertMonitor? _alertMonitor;
    private readonly ILogger<MaintenanceScheduleViewModel> _logger;

    private IReadOnlyList<MaintenanceTarget> _devices = Array.Empty<MaintenanceTarget>();
    private MaintenanceScope? _scope;
    private string? _coverageText;
    private bool _canSchedule = true;
    private string? _title;
    private string? _notes;
    private bool _startNow = true;
    private bool _acknowledgeAlerts;
    private DateTime _scheduledDate = DateTime.Today;
    private string _scheduledTime = "09:00";
    private string _durationHoursText = "1";
    private string _durationMinutesText = "0";
    private MaintenanceBehaviorOption _selectedBehavior = BehaviorOptions[0];
    private bool _isBusy;
    private string? _errorMessage;

    /// <param name="pollerGroups">Needed only for a poller group.</param>
    /// <param name="selfActions">Told what was acknowledged here, so the app doesn't announce it back.</param>
    /// <param name="alertMonitor">Asked to read the alerts again once some are acknowledged.</param>
    public MaintenanceScheduleViewModel(ILibreNmsClient client, ILogger<MaintenanceScheduleViewModel> logger,
        PollerGroupMaintenance? pollerGroups = null, ISelfActionTracker? selfActions = null, AlertMonitor? alertMonitor = null)
    {
        _client = client;
        _pollerGroups = pollerGroups;
        _selfActions = selfActions;
        _alertMonitor = alertMonitor;
        _logger = logger;

        SaveCommand = new AsyncRelayCommand(SaveAsync, CanSave);
    }

    /// <summary>Called by <see cref="Services.WindowService.ShowScheduleMaintenanceDialog"/> before the dialog is shown.</summary>
    public void Initialize(int deviceId, string deviceName) => Initialize(new[] { new MaintenanceTarget(deviceId, deviceName) });

    /// <summary>Several devices at once (#271): each is scheduled with the same window.</summary>
    public void Initialize(IReadOnlyList<MaintenanceTarget> devices) => _devices = devices;

    /// <summary>
    /// A whole device group or location (#838): one window in LibreNMS. Or a
    /// poller group (#881), which has to start now. Its devices are counted
    /// afresh, as the list behind the dialog may be old.
    /// </summary>
    public void Initialize(MaintenanceScope scope)
    {
        _scope = scope;

        // Its devices aren't being polled, so their alerts are about the pollers: here acknowledging is the likely answer.
        _acknowledgeAlerts = IsPollerGroup && !_client.Permissions.IsRefused(ApiPermission.AcknowledgeAlerts);
        CoverageLoad = LoadCoverageAsync(scope);
    }

    /// <summary>The count in progress, for tests to wait on.</summary>
    public Task CoverageLoad { get; private set; } = Task.CompletedTask;

    /// <summary>How many devices a group's or location's window covers. Null for devices chosen one by one, which the title counts.</summary>
    public string? CoverageText
    {
        get => _coverageText;
        private set
        {
            if (SetProperty(ref _coverageText, value))
            {
                OnPropertyChanged(nameof(HasCoverage));
            }
        }
    }

    public bool HasCoverage => !string.IsNullOrEmpty(_coverageText);

    private async Task LoadCoverageAsync(MaintenanceScope scope)
    {
        SetCoverage("Counting devices…", canSchedule: false);
        try
        {
            if (scope.Kind == MaintenanceScopeKind.PollerGroup)
            {
                ShowPollerGroupCoverage(await _pollerGroups!.PreviewAsync(scope.Id).ConfigureAwait(true));
                return;
            }

            var count = scope.Kind == MaintenanceScopeKind.Group
                ? (await _client.DeviceGroups.GetMemberDeviceIdsAsync(scope.Id).ConfigureAwait(true)).Count
                : (await _client.Devices.ListAsync().ConfigureAwait(true))
                    .Count(d => string.Equals(d.Location, scope.Name, StringComparison.OrdinalIgnoreCase));

            if (MaintenanceScope.UnavailableReason(scope.Kind, count) is { } reason)
            {
                SetCoverage(reason, canSchedule: false);
                return;
            }

            var devices = count == 1 ? "1 device" : $"{count} devices";
            SetCoverage(scope.Kind == MaintenanceScopeKind.Group
                ? $"Covers {devices} in this group, and any that join it during the window."
                : $"Covers {devices} at this location, and any that move there during the window.", canSchedule: true);
        }
        catch (LibreNmsApiException ex)
        {
            // The window doesn't need the count, so not knowing it doesn't stop urgent work.
            _logger.LogWarning(ex, "Could not count the devices a maintenance window covers");
            SetCoverage($"DashyNMS couldn't count the devices this covers. {ex.ToUserMessage()}", canSchedule: true);
        }
    }

    private void ShowPollerGroupCoverage(PollerGroupPreview preview)
    {
        if (MaintenanceScope.UnavailableReason(MaintenanceScopeKind.PollerGroup, preview.Devices.Count) is { } reason)
        {
            SetCoverage(reason, canSchedule: false);
            return;
        }

        var devices = preview.Devices.Count == 1 ? "the 1 device" : $"the {preview.Devices.Count} devices";
        SetCoverage($"Covers {devices} in this poller group, one window each. " + preview.UnacknowledgedAlerts switch
        {
            null => "DashyNMS couldn't count their alerts.",
            0 => "They have no unacknowledged alerts.",
            1 => "They have 1 unacknowledged alert.",
            { } alerts => $"They have {alerts} unacknowledged alerts.",
        }, canSchedule: true);
    }

    private void SetCoverage(string text, bool canSchedule)
    {
        CoverageText = text;
        _canSchedule = canSchedule;
        SaveCommand.RaiseCanExecuteChanged();
    }

    public bool IsSeveral => _devices.Count > 1;

    public bool IsPollerGroup => _scope?.Kind == MaintenanceScopeKind.PollerGroup;

    /// <summary>A poller group is put into maintenance because it's off now, so there's nothing to choose.</summary>
    public bool CanChooseStart => !IsPollerGroup;

    public string Title => _scope is { } scope
        ? $"Schedule maintenance - {scope.Name}"
        : IsSeveral
            ? $"Schedule maintenance - {_devices.Count} devices"
            : $"Schedule maintenance - {_devices.FirstOrDefault()?.Name}";

    public event EventHandler<bool>? RequestClose;

    /// <summary>Placeholder text for the name field - blank sends nothing, and LibreNMS falls back to each device's own display name, or the group's or location's name. The exception is <see cref="SharedTitle"/>.</summary>
    public string TitlePlaceholder => _scope is { } scope ? scope.Name : SharedTitle ?? (IsSeveral ? "Each device's own name" : _devices.FirstOrDefault()?.Name ?? string.Empty);

    public string? MaintenanceTitle
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string? Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value);
    }

    public bool StartNow
    {
        get => _startNow;
        set
        {
            if (SetProperty(ref _startNow, value))
            {
                OnPropertyChanged(nameof(IsScheduledForLater));
                OnPropertyChanged(nameof(AcknowledgeHint));
                OnPropertyChanged(nameof(TitlePlaceholder));
            }
        }
    }

    /// <summary>Acknowledge the devices' open alerts too, with a note naming this window. Off unless someone asks, except for a poller group.</summary>
    public bool AcknowledgeAlerts
    {
        get => _acknowledgeAlerts;
        set
        {
            if (SetProperty(ref _acknowledgeAlerts, value))
            {
                OnPropertyChanged(nameof(TitlePlaceholder));
            }
        }
    }

    public string AcknowledgeHint => IsScheduledForLater
        ? "Only for maintenance that starts now."
        : IsPollerGroup
            ? "And new ones until the window ends, while DashyNMS is open. Any still open then return to active."
            : "Each gets a note naming this maintenance, and stays acknowledged until it clears.";

    public bool IsScheduledForLater
    {
        get => !_startNow;
        set => StartNow = !value;
    }

    public DateTime ScheduledDate
    {
        get => _scheduledDate;
        set => SetProperty(ref _scheduledDate, value);
    }

    /// <summary>24-hour "HH:mm" - a plain text field rather than a time picker control, matching this app's other simple inputs.</summary>
    public string ScheduledTime
    {
        get => _scheduledTime;
        set => SetProperty(ref _scheduledTime, value);
    }

    /// <summary>Whole hours, as free text rather than a numeric control - this app's established pattern for a plain numeric field (see SettingsViewModel's colour fields).</summary>
    public string DurationHoursText
    {
        get => _durationHoursText;
        set
        {
            if (SetProperty(ref _durationHoursText, value ?? string.Empty))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string DurationMinutesText
    {
        get => _durationMinutesText;
        set
        {
            if (SetProperty(ref _durationMinutesText, value ?? string.Empty))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public IReadOnlyList<MaintenanceBehaviorOption> Behaviors => BehaviorOptions;

    public MaintenanceBehaviorOption SelectedBehavior
    {
        get => _selectedBehavior;
        set => SetProperty(ref _selectedBehavior, value);
    }

    public AsyncRelayCommand SaveCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    private bool CanSave() =>
        !IsBusy
        && _canSchedule
        && int.TryParse(DurationHoursText, out var hours) && hours >= 0
        && int.TryParse(DurationMinutesText, out var minutes) && minutes is >= 0 and < 60
        && (hours > 0 || minutes > 0);

    private async Task SaveAsync()
    {
        ErrorMessage = null;

        if (!int.TryParse(DurationHoursText, out var hours) || hours < 0
            || !int.TryParse(DurationMinutesText, out var minutes) || minutes < 0 || minutes >= 60
            || (hours == 0 && minutes == 0))
        {
            ErrorMessage = "Enter a duration of at least a minute - hours as a whole number, minutes from 0 to 59.";
            return;
        }

        string? start = null;
        if (!StartNow)
        {
            if (!TimeSpan.TryParse(ScheduledTime, out var timeOfDay))
            {
                ErrorMessage = "Enter the scheduled time as HH:mm, e.g. 09:00 or 17:30.";
                return;
            }

            // Server-local wall-clock time, unspecified kind - same convention
            // every LibreNMS timestamp this app reads already uses
            // (LibreNmsDateTimeConverter): no timezone conversion either way.
            start = ScheduledDate.Date.Add(timeOfDay).ToString("yyyy-MM-dd HH:mm:00", System.Globalization.CultureInfo.InvariantCulture);
        }

        IsBusy = true;

        try
        {
            var request = new DeviceMaintenanceRequest
            {
                Title = string.IsNullOrWhiteSpace(MaintenanceTitle) ? SharedTitle : MaintenanceTitle,
                Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes,
                Start = start,
                Duration = $"{hours}:{minutes:D2}",
                Behavior = (int)SelectedBehavior.Value,
            };

            // Taken with the request: the form can still be changed while LibreNMS answers.
            var acknowledge = AcknowledgeAlerts && StartNow;

            if (_scope is { Kind: MaintenanceScopeKind.PollerGroup } pollerGroup)
            {
                await StartPollerGroupAsync(pollerGroup, request).ConfigureAwait(true);
                return;
            }

            if (_scope is { } scope)
            {
                var message = await (scope.Kind == MaintenanceScopeKind.Group
                    ? _client.DeviceGroups.ScheduleMaintenanceAsync(scope.Id, request)
                    : _client.Locations.ScheduleMaintenanceAsync(scope.Id, request)).ConfigureAwait(true);
                var covers = $"{(scope.Kind == MaintenanceScopeKind.Group ? "device group" : "location")} {scope.Name}";
                ConfirmationMessage = message + await AcknowledgeAsync(acknowledge, () => DeviceIdsAsync(scope), request, covers, scope.Name).ConfigureAwait(true);
                RequestClose?.Invoke(this, true);
                return;
            }

            if (!IsSeveral)
            {
                var device = _devices[0];
                var message = await _client.Devices.ScheduleMaintenanceAsync(device.DeviceId, request).ConfigureAwait(true);
                ConfirmationMessage = message + await AcknowledgeAsync(acknowledge, () => Task.FromResult<IReadOnlyList<int>>([device.DeviceId]), request, $"device {device.Name}", device.Name).ConfigureAwait(true);
                RequestClose?.Invoke(this, true);
                return;
            }

            // Several (#271): the same call for each, four at a time; one
            // failing doesn't stop the rest, and the failures are listed.
            var failures = new List<string>();
            var failedIds = new HashSet<int>();
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(_devices.Select(async device =>
            {
                await gate.WaitAsync().ConfigureAwait(true);
                try
                {
                    await _client.Devices.ScheduleMaintenanceAsync(device.DeviceId, request).ConfigureAwait(true);
                }
                catch (LibreNmsApiException ex)
                {
                    _logger.LogWarning(ex, "Could not schedule maintenance for device {DeviceId}", device.DeviceId);
                    lock (failures)
                    {
                        failures.Add($"{device.Name}: {ex.ToUserMessage()}");
                        failedIds.Add(device.DeviceId);
                    }
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(true);

            var scheduled = _devices.Count - failures.Count;
            if (scheduled == 0)
            {
                ErrorMessage = "Maintenance couldn't be scheduled for any of them:\n" + string.Join("\n", failures);
                return;
            }

            // Only those in maintenance: the note would be wrong on the rest.
            var names = scheduled == 1 ? "1 device" : $"{scheduled} devices";
            var acknowledged = await AcknowledgeAsync(
                acknowledge,
                () => Task.FromResult<IReadOnlyList<int>>(_devices.Select(d => d.DeviceId).Where(id => !failedIds.Contains(id)).ToList()),
                request, names, names).ConfigureAwait(true);
            ConfirmationMessage = failures.Count == 0
                ? $"Maintenance scheduled for all {_devices.Count} devices.{acknowledged}"
                : $"Maintenance scheduled for {scheduled} of {_devices.Count} devices.{acknowledged}\n\nNot scheduled:\n" + string.Join("\n", failures);
            RequestClose?.Invoke(this, true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not schedule maintenance for {Kind} {Id}", _scope?.Kind.ToString() ?? "Device", _scope?.Id ?? _devices.FirstOrDefault()?.DeviceId);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// LibreNMS names a window with no title after its device. An alert's note
    /// names the window, so several devices whose alerts are acknowledged
    /// together need one name that LibreNMS shows too.
    /// </summary>
    private string? SharedTitle => IsSeveral && AcknowledgeAlerts && StartNow ? $"Maintenance for {_devices.Count} devices" : null;

    /// <summary>Its progress, and any devices that failed, show on the group's card afterwards.</summary>
    private async Task StartPollerGroupAsync(MaintenanceScope scope, DeviceMaintenanceRequest request)
    {
        var run = await _pollerGroups!.StartAsync(scope.Id, scope.Name, request, AcknowledgeAlerts).ConfigureAwait(true);
        if (run.Failed.Count == run.DeviceIds.Count)
        {
            ErrorMessage = run.Failed.Count == 0
                ? MaintenanceScope.UnavailableReason(MaintenanceScopeKind.PollerGroup, 0)
                : "Maintenance couldn't be scheduled for any of them:\n" + string.Join("\n", run.Failed.Select(f => $"{f.Name}: {f.Reason}"));
            return;
        }

        ConfirmationMessage = $"Maintenance scheduled for {scope.Name}.";
        RequestClose?.Invoke(this, true);
    }

    private async Task<IReadOnlyList<int>> DeviceIdsAsync(MaintenanceScope scope) => scope.Kind == MaintenanceScopeKind.Group
        ? await _client.DeviceGroups.GetMemberDeviceIdsAsync(scope.Id).ConfigureAwait(true)
        : (await _client.Devices.ListAsync().ConfigureAwait(true))
            .Where(d => string.Equals(d.Location, scope.Name, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.DeviceId)
            .ToList();

    /// <summary>
    /// Acknowledges the devices' open alerts if asked to, and says what came of
    /// it. The window is made by now, so a failure is reported beside it
    /// rather than as if nothing had been scheduled.
    /// </summary>
    private async Task<string> AcknowledgeAsync(bool acknowledge, Func<Task<IReadOnlyList<int>>> deviceIds, DeviceMaintenanceRequest request, string covers, string name)
    {
        if (!acknowledge)
        {
            return string.Empty;
        }

        try
        {
            var result = await new AlertActions(_client.Alerts, _client.Rules)
                .AcknowledgeDevicesAsync(await deviceIds().ConfigureAwait(true), MaintenanceNote.For(request, covers, name)).ConfigureAwait(true);
            foreach (var alert in result.Changed)
            {
                _selfActions?.Record(alert.Id, AlertChangeKind.Acknowledged);
            }

            if (result.Changed.Count > 0)
            {
                _alertMonitor?.RequestRefresh();
            }

            return "\n\n" + (result.Changed.Count + result.Unchanged.Count == 0 && result.Error is null ? "There were no alerts to acknowledge." : $"{result.Summary.TrimEnd('.')}.");
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not acknowledge the alerts of devices put into maintenance");
            return $"\n\nTheir alerts couldn't be acknowledged. {ex.ToUserMessage()}";
        }
    }

    /// <summary>LibreNMS's own confirmation text (e.g. "Device x will begin maintenance mode at ... for 2h") - shown by the caller after the dialog closes successfully.</summary>
    public string? ConfirmationMessage { get; private set; }
}
