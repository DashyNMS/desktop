using System.Globalization;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Which devices the Backups page lists.</summary>
public enum BackupFilter
{
    All,
    Failed,
    Overdue,
    NoBackup,

    /// <summary>The backup server has no such device, or several that fit.</summary>
    Unmatched,
    Ok,
}

/// <summary>
/// Devices → Backups (#870): whether every device's configuration is backed
/// up, what changed lately, and how one device's configuration differs from
/// another's. What needs looking at comes first.
/// </summary>
public sealed class BackupsViewModel : RefreshingPageViewModel
{
    /// <summary>How far back Recent changes looks.</summary>
    internal static readonly TimeSpan RecentChanges = TimeSpan.FromDays(7);

    /// <summary>
    /// Reading every device's backups can be several megabytes, as the server
    /// sends the configurations along, and they change about once a day.
    /// </summary>
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(15);

    /// <summary>Long enough for most backups to finish.</summary>
    private static readonly TimeSpan RefreshAfterStarting = TimeSpan.FromMinutes(1);

    private readonly ILibreNmsClient _client;
    private readonly IConfigBackupSource _source;
    private readonly IDeviceCache _devices;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly IWindowService _windows;
    private readonly CsvExport _devicesCsv;
    private readonly CsvExport _changesCsv;

    private IReadOnlyList<(Device Device, DeviceBackupStatus Status)> _read = [];
    private IReadOnlyList<ConfigChange> _changesRead = [];
    private string? _changesError;
    private string _searchText = string.Empty;
    private BackupFilter _filter;
    private bool _showsChanges;
    private bool _isStarting;
    private string? _notice;
    private bool _noticeIsProblem;
    private int _overdueDays;
    private DeviceNameStyle _nameStyle;
    private string? _sourceKey;
    private CancellationTokenSource? _starting;

    public BackupsViewModel(ILibreNmsClient client, IConfigBackupSource source, ISessionService session, ISettingsStore settings, IDeviceCache devices,
        IDeviceGroupMembershipService membership, IWindowService windows, ILogger<BackupsViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _source = source;
        _devices = devices;
        _membership = membership;
        _windows = windows;
        _overdueDays = settings.Current.BackupOverdueDays;
        _nameStyle = settings.Current.DeviceNameStyle;
        _sourceKey = SourceKey;
        Scope = new DeviceScope(membership, ApplyFilter);
        Compare = new BackupCompareViewModel(source, windows, logger, () => Devices.ToList());
        Compare.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BackupCompareViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(ShowsList));
                OnPropertyChanged(nameof(StatusBarText));
            }
        };

        DevicesView = new FilteredView(Devices)
        {
            Filter = item => item is BackupItemViewModel device && Matches(device),
            Sort = FilteredView.ThenBy(
                FilteredView.By<BackupItemViewModel, int>(d => d.StateOrder),
                FilteredView.By<BackupItemViewModel, string>(d => d.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };

        ChangesView = new FilteredView(Changes)
        {
            Filter = item => item is ConfigChangeItemViewModel change && Matches(change),
            Sort = FilteredView.By<ConfigChangeItemViewModel, DateTime>(c => c.ChangedUtc, descending: true),
        };

        Selection = new KeptSelection<BackupItemViewModel>(DevicesView, d => d.DeviceId, OnSelectedChanged);

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll);
        ClearSelectionCommand = new RelayCommand(() => Untick(_ => true));
        OpenDeviceCommand = new RelayCommand(parameter => Open(parameter, _windows.ShowDeviceDetail));
        OpenHistoryCommand = new RelayCommand(parameter => Open(parameter, _windows.ShowDeviceBackups), parameter => parameter is BackupItemViewModel { HasBackup: true });
        BackUpSelectedCommand = new AsyncRelayCommand(() => BackUpAsync(Ticked), () => !IsStarting && Ticked.Any(d => d.CanBackUp));
        BackUpDeviceCommand = new AsyncRelayCommand(
            parameter => parameter is BackupItemViewModel item ? BackUpAsync([item]) : Task.CompletedTask,
            parameter => !IsStarting && parameter is BackupItemViewModel { CanBackUp: true });
        CompareCommand = new RelayCommand(CompareTicked, () => HasRows);
        CompareWithCommand = new RelayCommand(
            parameter => Compare.Open([(BackupItemViewModel)parameter!]),
            parameter => parameter is BackupItemViewModel { HasBackup: true });
        SeeChangeCommand = new AsyncRelayCommand(SeeChangeAsync, parameter => parameter is ConfigChangeItemViewModel or BackupItemViewModel { HasBackup: true });
        DismissNoticeCommand = new RelayCommand(() => SetNotice(null, isProblem: false));

        _devicesCsv = new CsvExport("backups", ["State", "Device", "IP address", "Last backup", "Config changed", "Location"],
            () => DevicesView.OfItems<BackupItemViewModel>().Select(d => CsvExport.Row(d.StateText, d.Name, d.Ip, Stamp(d.LastBackupUtc), Stamp(d.ChangedUtc), d.Location)));
        _changesCsv = new CsvExport("config-changes", ["Changed", "Device", "Version before", "Location"],
            () => ChangesView.OfItems<ConfigChangeItemViewModel>().Select(c => CsvExport.Row(Stamp(c.ChangedUtc), c.DeviceName, Stamp(c.PreviousUtc), c.Location)));

        _membership.Changed += OnMembershipChanged;
        _source.ConfigurationChanged += OnSourceChanged;
        Settings.Changed += OnSettingsChanged;
    }

    public BatchObservableCollection<BackupItemViewModel> Devices { get; } = new();

    /// <summary>Failed, overdue and missing backups first.</summary>
    public FilteredView DevicesView { get; }

    public BatchObservableCollection<ConfigChangeItemViewModel> Changes { get; } = new();

    public FilteredView ChangesView { get; }

    public DeviceScope Scope { get; }

    public BackupCompareViewModel Compare { get; }

    public KeptSelection<BackupItemViewModel> Selection { get; }

    /// <summary>The device whose details the side pane shows.</summary>
    public BackupItemViewModel? Selected
    {
        get => Selection.Chosen;
        set => Selection.Chosen = value;
    }

    public bool HasSelection => Selected is not null;

    /// <summary>The devices or the changes, whichever is showing.</summary>
    public CsvExport Csv => _showsChanges ? _changesCsv : _devicesCsv;

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand ToggleSelectAllCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenHistoryCommand { get; }

    public AsyncRelayCommand BackUpSelectedCommand { get; }

    public AsyncRelayCommand BackUpDeviceCommand { get; }

    public RelayCommand CompareCommand { get; }

    public RelayCommand CompareWithCommand { get; }

    public AsyncRelayCommand SeeChangeCommand { get; }

    public RelayCommand DismissNoticeCommand { get; }

    /// <summary>The list and its changes, rather than a comparison.</summary>
    public bool ShowsList => !Compare.IsOpen;

    /// <summary>Recent changes, rather than devices.</summary>
    public bool ShowsChanges
    {
        get => _showsChanges;
        set
        {
            if (SetProperty(ref _showsChanges, value))
            {
                OnPropertyChanged(nameof(ShowsDevices));
                OnPropertyChanged(nameof(Csv));
                if (HasRows)
                {
                    CompleteLoadState();
                }

                RaiseCounts();
                RaiseTicked();
            }
        }
    }

    public bool ShowsDevices
    {
        get => !_showsChanges;
        set => ShowsChanges = !value;
    }

    public BackupFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public bool HasAnyFilterApplied => (_filter != BackupFilter.All && !_showsChanges) || Scope.IsActive || !string.IsNullOrWhiteSpace(_searchText);

    // Counted within the group and location, so each chip says how many rows it would show.
    public int AllCount => Count(BackupFilter.All);

    public int FailedCount => Count(BackupFilter.Failed);

    public int OverdueCount => Count(BackupFilter.Overdue);

    public int NoBackupCount => Count(BackupFilter.NoBackup);

    public int UnmatchedCount => Count(BackupFilter.Unmatched);

    public int OkCount => Count(BackupFilter.Ok);

    public int ChangesCount => Changes.Count;

    public string ChangesAccessibleName => $"Recent changes, {BackupText.Count(ChangesCount, "change")} in the last 7 days";

    /// <summary>"24 devices · 18 OK · 1 failed · 1 overdue · 4 without a backup": the whole network, whatever the filters.</summary>
    public string SummaryText
    {
        get
        {
            if (Devices.Count == 0)
            {
                return "Whether every device's configuration is backed up, and what changed";
            }

            var without = Devices.Count(d => Is(d, BackupFilter.NoBackup) || Is(d, BackupFilter.Unmatched));
            return $"{BackupText.Count(Devices.Count, "device")} · {Devices.Count(d => d.IsOk):N0} OK · {Devices.Count(d => d.IsFailed):N0} failed · "
                + $"{Devices.Count(d => Is(d, BackupFilter.Overdue)):N0} overdue · {without:N0} without a backup";
        }
    }

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText
    {
        get
        {
            if (LoadState.IsLoading || Compare.IsOpen)
            {
                return string.Empty;
            }

            var (shown, all) = _showsChanges ? (ChangesView.Count, Changes.Count) : (DevicesView.Count, Devices.Count);
            return shown == all ? $"{all:N0} shown" : $"{shown:N0} of {all:N0} shown";
        }
    }

    /// <summary>LibreNMS has no devices, whichever list is showing.</summary>
    public bool ShowNoDevices => Problem == PageProblem.None && !LoadState.IsLoading && !HasRows;

    public bool ShowNoChanges => _showsChanges && !LoadState.IsLoading && HasRows && Changes.Count == 0 && _changesError is null;

    public string? ChangesError => _changesError;

    public bool ShowChangesFailed => _showsChanges && _changesError is not null && Changes.Count == 0;

    public bool ShowDevicesTable => ShowsDevices && LoadState.HasVisibleItems;

    public bool ShowChangesTable => _showsChanges && LoadState.HasVisibleItems;

    public bool ShowNoMatches => LoadState.IsNoMatches && !ShowNoChanges && !ShowChangesFailed;

    /// <summary>What came of the last backups asked for.</summary>
    public string? Notice => _notice;

    public bool HasNotice => _notice is not null;

    public bool NoticeIsProblem => _noticeIsProblem;

    public int TickedCount => Devices.Count(d => d.IsSelected);

    public string TickedText => $"{TickedCount:N0} selected";

    public bool ShowBulkBar => ShowsDevices && TickedCount > 0;

    /// <summary>The header's box: ticked, empty, or a dash for some of the rows showing.</summary>
    public bool? SelectAllState => TickedCount == 0 ? false : TickedCount == DevicesView.Count ? true : null;

    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (SetProperty(ref _isStarting, value))
            {
                RaiseTicked();
            }
        }
    }

    protected override TimeSpan Interval => RefreshEvery;

    protected override bool HasRows => Devices.Count > 0;

    /// <summary>In the list's order, so a comparison's reference is the first of them. A row out of sight is never ticked.</summary>
    private List<BackupItemViewModel> Ticked => DevicesView.OfItems<BackupItemViewModel>().Where(d => d.IsSelected).ToList();

    /// <summary>Which server's backups these are. Settings sets the source up again on every save, whether or not it changed.</summary>
    private string? SourceKey => _source.IsConfigured ? Settings.Current.Unimus.Url?.Trim() : null;

    /// <summary>Ticks or unticks one row.</summary>
    public void ToggleSelection(BackupItemViewModel item)
    {
        item.IsSelected = !item.IsSelected;
        RaiseTicked();
    }

    public override void Dispose()
    {
        base.Dispose();
        _membership.Changed -= OnMembershipChanged;
        _source.ConfigurationChanged -= OnSourceChanged;
        Settings.Changed -= OnSettingsChanged;
        Compare.Close();
    }

    protected override (PageProblem Problem, string Message)? Explain(Exception error) =>
        error is ConfigBackupException ? (PageProblem.Failed, error.Message) : null;

    protected override async Task<Action> FetchAsync()
    {
        _membership.EnsureStarted();
        var fleet = await _client.Devices.ListAsync().ConfigureAwait(true);
        var statuses = await _source.ReadAsync(fleet).ConfigureAwait(true);

        // The list still answers "is everything backed up?" when the changes can't be read.
        IReadOnlyList<ConfigChange> changes = [];
        string? changesError = null;
        try
        {
            var now = DateTime.UtcNow;
            changes = await _source.ReadChangesAsync(statuses, now - RecentChanges, now).ConfigureAwait(true);
        }
        catch (ConfigBackupException ex)
        {
            changesError = ex.Message;
        }

        return () =>
        {
            _devices.UpdateFrom(fleet);
            _read = fleet.Zip(statuses).ToList();
            _changesRead = changes;
            _changesError = changesError;
            Scope.Sync(fleet);
            BuildRows();
        };
    }

    protected override void Clear()
    {
        _read = [];
        _changesRead = [];
        _changesError = null;
        Compare.Close();
        Devices.Clear();
        Changes.Clear();
        Selected = null;
        SetNotice(null, isProblem: false);
        ClearFilters();
    }

    protected override void CompleteLoadState() =>
        LoadState.CompleteLoad(_showsChanges ? Changes.Count : Devices.Count, _showsChanges ? ChangesView.Count : DevicesView.Count);

    protected override void RaiseCounts()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(OverdueCount));
        OnPropertyChanged(nameof(NoBackupCount));
        OnPropertyChanged(nameof(UnmatchedCount));
        OnPropertyChanged(nameof(OkCount));
        OnPropertyChanged(nameof(ChangesCount));
        OnPropertyChanged(nameof(ChangesAccessibleName));
        OnPropertyChanged(nameof(ChangesError));
        OnPropertyChanged(nameof(HasAnyFilterApplied));
        OnPropertyChanged(nameof(ShowDevicesTable));
        OnPropertyChanged(nameof(ShowChangesTable));
        OnPropertyChanged(nameof(ShowNoDevices));
        OnPropertyChanged(nameof(ShowNoChanges));
        OnPropertyChanged(nameof(ShowChangesFailed));
        OnPropertyChanged(nameof(ShowNoMatches));
        CompareCommand.RaiseCanExecuteChanged();
    }

    private static string? Stamp(DateTime? utc) => utc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Rows from what was last read: again whenever that, how old is overdue or how devices are named changes.</summary>
    private void BuildRows()
    {
        var now = DateTime.UtcNow;
        var overdueAfter = TimeSpan.FromDays(_overdueDays);
        var ticked = Devices.Where(d => d.IsSelected).Select(d => d.DeviceId).ToHashSet();
        var items = _read.Select(r => new BackupItemViewModel(r.Device, r.Status, _nameStyle, now, overdueAfter) { IsSelected = ticked.Contains(r.Device.DeviceId) }).ToList();
        var byId = items.ToDictionary(d => d.DeviceId);

        Selection.Keep(() => Devices.ReplaceAll(items), Devices);
        Changes.ReplaceAll(_changesRead.Where(c => byId.ContainsKey(c.DeviceId)).Select(c => new ConfigChangeItemViewModel(c, byId[c.DeviceId], now)));
        Untick(d => !Matches(d));
        Compare.Update(byId);
    }

    private void OnSelectedChanged()
    {
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
        RaiseDeviceCommands();
    }

    private void OnMembershipChanged(object? sender, EventArgs e)
    {
        Scope.Sync(_read.Select(r => r.Device).ToList());
        if (Scope.IsActive)
        {
            ApplyFilter();
        }
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        // At once rather than when the UI thread gets round to it: many backups are asked for in batches, and the ids
        // in the next one belong to the server that was set up when they started.
        _starting?.Cancel();
        UiThread.Dispatcher.Post(() =>
        {
            if (!ForgetAnotherServers())
            {
                Invalidate();
            }
        });
    }

    /// <summary>Drops the rows when Settings has moved to another backup server, or turned it off.</summary>
    private bool ForgetAnotherServers()
    {
        if (_sourceKey == SourceKey)
        {
            return false;
        }

        _sourceKey = SourceKey;
        Forget();
        return true;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => UiThread.Dispatcher.Post(() =>
    {
        // Settings sets the source up before it saves the address.
        ForgetAnotherServers();
        if (_overdueDays == settings.BackupOverdueDays && _nameStyle == settings.DeviceNameStyle)
        {
            return;
        }

        _overdueDays = settings.BackupOverdueDays;
        _nameStyle = settings.DeviceNameStyle;
        if (HasRows)
        {
            BuildRows();
            CompleteLoadState();
            RaiseCounts();
        }
    });

    private void ApplyFilter()
    {
        Selection.Keep(DevicesView.Refresh, Devices);
        ChangesView.Refresh();
        if (HasRows)
        {
            CompleteLoadState();
        }

        // A row the filters hide is unticked: backups never start for a device that isn't in sight.
        Untick(d => !Matches(d));
        RaiseCounts();
    }

    private void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
        Filter = BackupFilter.All;
    }

    private int Count(BackupFilter filter) => Devices.Count(d => Scope.Includes(d.DeviceId, d.Location) && Is(d, filter));

    private static bool Is(BackupItemViewModel item, BackupFilter filter) => filter switch
    {
        BackupFilter.Failed => item.State == ConfigBackupState.Failed,
        BackupFilter.Overdue => item.State == ConfigBackupState.Overdue,
        BackupFilter.NoBackup => item.State == ConfigBackupState.Missing,
        BackupFilter.Unmatched => item.IsUnmatched,
        BackupFilter.Ok => item.IsOk,
        _ => true,
    };

    private bool Matches(BackupItemViewModel item) =>
        Is(item, _filter) && Scope.Includes(item.DeviceId, item.Location) && (string.IsNullOrWhiteSpace(_searchText) || item.Matches(_searchText.Trim()));

    private bool Matches(ConfigChangeItemViewModel item) =>
        Scope.Includes(item.DeviceId, item.Location) && (string.IsNullOrWhiteSpace(_searchText) || item.Matches(_searchText.Trim()));

    private void ToggleSelectAll()
    {
        var all = SelectAllState != true;
        foreach (var item in DevicesView.OfItems<BackupItemViewModel>())
        {
            item.IsSelected = all;
        }

        RaiseTicked();
    }

    private void Untick(Func<BackupItemViewModel, bool> which)
    {
        foreach (var item in Devices.Where(d => d.IsSelected && which(d)))
        {
            item.IsSelected = false;
        }

        RaiseTicked();
    }

    private void RaiseTicked()
    {
        OnPropertyChanged(nameof(TickedCount));
        OnPropertyChanged(nameof(TickedText));
        OnPropertyChanged(nameof(ShowBulkBar));
        OnPropertyChanged(nameof(SelectAllState));
        BackUpSelectedCommand.RaiseCanExecuteChanged();
        RaiseDeviceCommands();
    }

    private void RaiseDeviceCommands()
    {
        BackUpDeviceCommand.RaiseCanExecuteChanged();
        CompareWithCommand.RaiseCanExecuteChanged();
        OpenHistoryCommand.RaiseCanExecuteChanged();
        SeeChangeCommand.RaiseCanExecuteChanged();
    }

    private static void Open(object? parameter, Action<int> open)
    {
        switch (parameter)
        {
            case BackupItemViewModel device:
                open(device.DeviceId);
                break;
            case ConfigChangeItemViewModel change:
                open(change.DeviceId);
                break;
        }
    }

    private void CompareTicked()
    {
        var ticked = Ticked;
        var chosen = ticked.Where(d => d.HasBackup).ToList();
        if (chosen.Count > BackupCompareViewModel.MaxDevices)
        {
            _windows.ShowInformation("Too many devices", $"Compare up to {BackupCompareViewModel.MaxDevices} devices at a time. {chosen.Count:N0} are selected.");
            return;
        }

        Compare.Open(chosen, ticked.Count - chosen.Count);
    }

    private async Task SeeChangeAsync(object? parameter)
    {
        var device = parameter switch
        {
            ConfigChangeItemViewModel row => Devices.FirstOrDefault(d => d.DeviceId == row.DeviceId),
            _ => parameter as BackupItemViewModel,
        };
        if (device is not { Status: { SourceDeviceId: { } sourceId, Latest: { } latest } })
        {
            return;
        }

        var change = (parameter as ConfigChangeItemViewModel)?.Change
            ?? _changesRead.FirstOrDefault(c => c.DeviceId == device.DeviceId && c.Backup.Id == latest.Id)
            ?? new ConfigChange(device.DeviceId, sourceId, latest, null);
        await Compare.OpenChangeAsync(device, change).ConfigureAwait(true);
    }

    private async Task BackUpAsync(IReadOnlyList<BackupItemViewModel> chosen)
    {
        // Two devices can be matched to the same one on the backup server, which is backed up once.
        var matched = chosen.Where(d => d.CanBackUp).ToList();
        var devices = matched.DistinctBy(d => d.Status.SourceDeviceId).ToList();
        if (devices.Count == 0)
        {
            return;
        }

        if (chosen.Count > 1)
        {
            var left = chosen.Count - matched.Count;
            var leftOut = left == 0 ? string.Empty : $" {BackupText.Count(left, "selected device")} can't be matched to one on the backup server, so {(left == 1 ? "it's" : "they're")} left out.";
            if (matched.Count > devices.Count)
            {
                leftOut += " Selected devices matched to the same one on the backup server are backed up once.";
            }

            if (!_windows.Confirm("Back up now", $"Starts a backup of {BackupText.Count(devices.Count, "device")} now.{leftOut}", $"Back up {BackupText.Count(devices.Count, "device")}"))
            {
                return;
            }
        }

        SetNotice(null, isProblem: false);
        IsStarting = true;
        var key = _sourceKey;
        var starting = new CancellationTokenSource();
        _starting = starting;
        try
        {
            var result = await _source.StartAsync(devices.Select(d => d.Status.SourceDeviceId!).ToList(), starting.Token).ConfigureAwait(true);
            if (key != _sourceKey)
            {
                return;
            }

            SetNotice(Describe(result, devices), result.Accepted + result.Discovering == 0 || result.Refused + result.Unmanaged + result.Unconfirmed > 0);
            if (chosen.Count > 1)
            {
                // Only these: others may have been ticked while they were starting.
                var asked = chosen.Select(d => d.DeviceId).ToHashSet();
                Untick(d => asked.Contains(d.DeviceId));
            }

            if (result.Accepted + result.Discovering + result.Unconfirmed > 0)
            {
                RefreshIn(RefreshAfterStarting);
            }
        }
        catch (OperationCanceledException) when (starting.IsCancellationRequested)
        {
            if (key == _sourceKey)
            {
                SetNotice($"The {(devices.Count == 1 ? "backup" : "backups")} may not have started, because the backup server's settings changed.", isProblem: true);
            }
        }
        catch (ConfigBackupException ex)
        {
            if (key == _sourceKey)
            {
                SetNotice($"The {(devices.Count == 1 ? "backup" : "backups")} couldn't be started. {ex.Message}", isProblem: true);
            }
        }
        finally
        {
            _starting = null;
            IsStarting = false;
        }
    }

    /// <summary>"3 backups started, 1 refused.", with a reason for each that wasn't.</summary>
    private static string Describe(ConfigBackupStart result, IReadOnlyList<BackupItemViewModel> devices)
    {
        var parts = new List<string>();
        if (devices.Count == 1)
        {
            if (result.Accepted > 0)
            {
                parts.Add($"Backup started for {devices[0].Name}.");
            }
            else if (result.Refused > 0)
            {
                parts.Add($"The backup for {devices[0].Name} was refused.");
            }
        }
        else
        {
            parts.Add($"{BackupText.Count(result.Accepted, "backup")} started, {result.Refused:N0} refused.");
        }

        if (result.Refused > 0)
        {
            parts.Add("One is usually refused because it's already running.");
        }

        if (result.Discovering > 0)
        {
            parts.Add($"{BackupText.Count(result.Discovering, "device")} will be discovered first, then backed up.");
        }

        if (result.Unmanaged > 0)
        {
            parts.Add($"{BackupText.Count(result.Unmanaged, "device")} {(result.Unmanaged == 1 ? "isn't" : "aren't")} managed by the backup server.");
        }

        if (result.Unconfirmed > 0)
        {
            parts.Add($"{BackupText.Count(result.Unconfirmed, "device")} may not have started: {result.Problem}");
        }

        if (result.Accepted + result.Discovering > 0)
        {
            parts.Add($"This page refreshes in a minute to show {(result.Accepted + result.Discovering == 1 ? "it" : "them")}.");
        }

        return string.Join(" ", parts);
    }

    private void SetNotice(string? text, bool isProblem)
    {
        _notice = text;
        _noticeIsProblem = isProblem;
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(NoticeIsProblem));
    }
}
