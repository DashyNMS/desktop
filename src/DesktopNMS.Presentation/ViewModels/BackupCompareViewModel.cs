using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Backups;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The Backups page's comparison (#870): one device's configuration as the
/// reference, and how each of the others differs from it. Either side can be
/// an older version, and one device's two versions show what a change did.
/// </summary>
public sealed class BackupCompareViewModel : ObservableObject
{
    /// <summary>With the reference. Each comparison is held in memory, and a configuration can be megabytes.</summary>
    public const int MaxDevices = 20;

    private readonly IConfigBackupSource _source;
    private readonly IWindowService _windows;
    private readonly ILogger _logger;
    private readonly Func<IReadOnlyList<BackupItemViewModel>> _devices;
    private readonly HashSet<int> _expanded = [];

    /// <summary>A few at a time, so a long list doesn't hold up everything else the backup server does.</summary>
    private readonly SemaphoreSlim _turns = new(2);

    private CancellationTokenSource _cancellation = new();
    private bool _isOpen;
    private bool _isLoading;
    private string? _problem;
    private string? _notice;
    private BackupSideViewModel? _reference;
    private BackupSideViewModel? _selected;
    private ConfigDiffView? _view;
    private IReadOnlyList<UnimusDiffLineViewModel>? _lines;
    private bool _onlyChanged = true;
    private bool _ignoreEmptyLines;
    private int _changeIndex = -1;

    public BackupCompareViewModel(IConfigBackupSource source, IWindowService windows, ILogger logger, Func<IReadOnlyList<BackupItemViewModel>> devices)
    {
        _source = source;
        _windows = windows;
        _logger = logger;
        _devices = devices;

        CloseCommand = new RelayCommand(Close);
        RemoveCommand = new RelayCommand(parameter => Remove(parameter as BackupSideViewModel));
        RetryCommand = new RelayCommand(() => _ = CompareAsync(Selected), () => Selected?.Problem is not null);
        NextChangeCommand = new RelayCommand(() => GoToChange(_changeIndex + 1), () => _view is { } v && _changeIndex < v.ChangeStarts.Count - 1);
        PreviousChangeCommand = new RelayCommand(() => GoToChange(_changeIndex - 1), () => _changeIndex > 0);
        ExpandCommand = new RelayCommand(Expand);
        CopyCommand = new RelayCommand(Copy, () => HasLines);
        ExportCommand = new RelayCommand(Export, () => HasLines);
        AddPicker = new BackupDevicePickerViewModel(() => _devices().Where(d => d.HasBackup && !Sides.Any(s => s.DeviceId == d.DeviceId)), Add);
        ReferencePicker = new BackupDevicePickerViewModel(() => _devices().Where(d => d.HasBackup && d.DeviceId != Reference?.DeviceId), ChangeReference);
    }

    /// <summary>Asks the view to scroll to a row, or (null) to stay where it is after more lines appear above or below.</summary>
    public event Action<int?>? ScrollRequested;

    /// <summary>Asks the view to offer the devices to add, when there is a reference and nothing to compare with it.</summary>
    public event EventHandler? AddRequested;

    public RelayCommand CloseCommand { get; }

    public RelayCommand RemoveCommand { get; }

    public RelayCommand RetryCommand { get; }

    public RelayCommand NextChangeCommand { get; }

    public RelayCommand PreviousChangeCommand { get; }

    public RelayCommand ExpandCommand { get; }

    public RelayCommand CopyCommand { get; }

    public RelayCommand ExportCommand { get; }

    public BackupDevicePickerViewModel AddPicker { get; }

    public BackupDevicePickerViewModel ReferencePicker { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    /// <summary>Finding the version before a change.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseShown();
            }
        }
    }

    /// <summary>Why there is nothing to compare at all.</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>What was left out of the comparison asked for.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>What the others are compared with: the "−" side.</summary>
    public BackupSideViewModel? Reference
    {
        get => _reference;
        private set => SetProperty(ref _reference, value);
    }

    public bool HasReference => _reference is not null;

    /// <summary>Not while a change's versions are being found, as they'd take the place of the one chosen.</summary>
    public bool CanChangeReference => !IsLoading;

    public string ReferenceButtonText => HasReference ? "Change reference…" : "Choose a device…";

    public ObservableCollection<BackupSideViewModel> Others { get; } = [];

    public bool HasOthers => Others.Count > 0;

    /// <summary>Whose differences are on show: the "+" side.</summary>
    public BackupSideViewModel? Selected
    {
        get => _selected;
        set
        {
            // The list clears its selection while its rows change; that isn't the user's doing.
            if (value is null && Others.Count > 0)
            {
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _selected, value))
            {
                ShowSelected();
            }
        }
    }

    private bool IsOneDevice => Reference is { } reference && Others.Count == 1 && Others[0].DeviceId == reference.DeviceId;

    public string Title => IsOneDevice ? $"What changed on {Reference!.Name}" : "Compare devices";

    public string Subtitle => Reference is not { } reference ? "How one device's configuration differs from others'"
        : IsOneDevice ? $"{BackupText.Date(reference.Backup.ChangedUtc)} to {BackupText.Date(Others[0].Backup.ChangedUtc)}"
        : Others.Count == 0 ? $"Choose what to compare with {reference.Name}"
        : $"{BackupText.Count(Others.Count, "device")} against {reference.Name}";

    public bool CanAdd => HasReference && Others.Count + 1 < MaxDevices;

    public string AddHint => CanAdd || !HasReference ? "Add a device to compare with the reference" : $"Compare up to {MaxDevices} devices at a time";

    // What fills the right-hand side, one at a time.

    public bool ShowChooseReference => !IsLoading && Problem is null && !HasReference;

    public bool ShowChooseOther => !IsLoading && Problem is null && HasReference && !HasOthers;

    public bool ShowComparing => IsLoading || Selected?.IsComparing == true;

    public bool ShowFailed => !IsLoading && Selected?.Problem is not null;

    public bool ShowNotText => !IsLoading && Selected is { IsComparing: false, Comparison.IsComparable: false };

    /// <summary>Which of the two isn't text.</summary>
    public string NotTextHint
    {
        get
        {
            if (Reference is not { } reference || Selected is not { Comparison: not null } selected)
            {
                return string.Empty;
            }

            var binary = new[] { reference, selected }.Where(s => !s.Backup.IsText).Select(s => s.Name).Distinct().ToList();
            return $"{string.Join(" and ", binary)}'s backup is a binary file, so there are no lines to compare.";
        }
    }

    public bool ShowIdentical => !IsLoading && Selected?.IsIdentical == true;

    public string IdenticalHint => IgnoreEmptyLines ? "These two configurations have the same lines, apart from any empty ones." : "These two configurations have the same lines.";

    /// <summary>What to leave out can be chosen, including to bring back differences that are only empty lines.</summary>
    public bool ShowOptions => HasLines || (ShowIdentical && IgnoreEmptyLines);

    public bool HasLines => _lines is { Count: > 0 } && Selected?.IsIdentical == false;

    public IReadOnlyList<UnimusDiffLineViewModel>? Lines
    {
        get => _lines;
        private set => SetProperty(ref _lines, value);
    }

    public bool OnlyChanged
    {
        get => _onlyChanged;
        set
        {
            if (SetProperty(ref _onlyChanged, value))
            {
                Render();
            }
        }
    }

    public bool IgnoreEmptyLines
    {
        get => _ignoreEmptyLines;
        set
        {
            if (SetProperty(ref _ignoreEmptyLines, value))
            {
                // Hidden runs are found by position, which this moves.
                _expanded.Clear();
                foreach (var side in Others)
                {
                    side.Count(value);
                }

                Render();
            }
        }
    }

    public string ChangePositionText => _view is { ChangeStarts.Count: > 0 } view && _changeIndex >= 0 ? $"{_changeIndex + 1} of {view.ChangeStarts.Count}" : string.Empty;

    private IEnumerable<BackupSideViewModel> Sides => Reference is { } reference ? Others.Prepend(reference) : Others;

    /// <summary>Compares the devices with the first of them. With one, or none, the rest are chosen on the page.</summary>
    /// <param name="leftOut">How many more were asked for, but have no backup.</param>
    public void Open(IReadOnlyList<BackupItemViewModel> devices, int leftOut = 0)
    {
        Reset();
        Notice = leftOut == 0 ? null : $"{BackupText.Count(leftOut, "selected device")} {(leftOut == 1 ? "has" : "have")} no backup to compare, so {(leftOut == 1 ? "it's" : "they're")} left out.";
        if (devices.Count > 0)
        {
            Reference = Side(devices[0], devices[0].Status.Latest!);
        }

        foreach (var device in devices.Skip(1).Take(MaxDevices - 1))
        {
            Others.Add(Side(device, device.Status.Latest!));
        }

        IsOpen = true;
        Selected = Others.FirstOrDefault();
        RaiseSides();
        CompareAll();
        if (devices.Count == 1)
        {
            AddRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What a change did: the version it began, against the one before.</summary>
    public async Task OpenChangeAsync(BackupItemViewModel device, ConfigChange change)
    {
        Reset();
        var cancellation = _cancellation.Token;
        IsOpen = true;
        IsLoading = true;
        RaiseSides();
        try
        {
            var versions = await _source.ReadChangeAsync(change, cancellation).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (versions is not { Previous: { } previous })
            {
                Problem = versions is null
                    ? "The backup server no longer has this version."
                    : $"This was {device.Name}'s first backup, so there's nothing earlier to compare it with.";
                return;
            }

            Reference = Side(device, previous);
            Others.Add(Side(device, versions.Current));
            Selected = Others[0];
            RaiseSides();
            CompareAll();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (ConfigBackupException ex)
        {
            _logger.LogWarning(ex, "Could not find the versions of a configuration change");
            if (!cancellation.IsCancellationRequested)
            {
                Problem = ex.Message;
            }
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                IsLoading = false;
                RaiseShown();
            }
        }
    }

    /// <summary>
    /// The list was built again, so a device compared here may have a newer version than the one that was its latest,
    /// or be named another way.
    /// </summary>
    internal void Update(IReadOnlyDictionary<int, BackupItemViewModel> devices)
    {
        foreach (var side in Sides)
        {
            if (devices.GetValueOrDefault(side.DeviceId) is { } device)
            {
                side.SetName(device.Name);
                side.Update(device.Status);
            }
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(NotTextHint));
    }

    /// <summary>Back to the list. The configurations compared aren't kept.</summary>
    public void Close()
    {
        Reset();
        IsOpen = false;
        RaiseSides();
    }

    private void Reset()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = new CancellationTokenSource();
        Others.Clear();
        Reference = null;
        Selected = null;
        Problem = null;
        Notice = null;
        IsLoading = false;
        ShowSelected();
    }

    private BackupSideViewModel Side(BackupItemViewModel device, ConfigBackup backup) =>
        new(_source, device, backup, () => _cancellation.Token, OnVersionChosen);

    private void Add(BackupItemViewModel device)
    {
        if (!HasReference)
        {
            ChangeReference(device);
            return;
        }

        if (!CanAdd)
        {
            return;
        }

        var side = Side(device, device.Status.Latest!);
        Others.Add(side);
        Selected = side;
        RaiseSides();
        _ = CompareAsync(side);
    }

    private void Remove(BackupSideViewModel? side)
    {
        var index = side is null ? -1 : Others.IndexOf(side);
        if (index < 0)
        {
            return;
        }

        side!.Forget();
        Others.RemoveAt(index);
        if (ReferenceEquals(_selected, side))
        {
            _selected = null;
            Selected = Others.Count > 0 ? Others[Math.Min(index, Others.Count - 1)] : null;
            OnPropertyChanged(nameof(Selected));
            ShowSelected();
        }

        RaiseSides();
    }

    /// <summary>One of those being compared changes places with the reference; any other device takes over from it.</summary>
    private void ChangeReference(BackupItemViewModel device)
    {
        // Whatever couldn't be compared before, this is another comparison.
        Problem = null;
        var other = Others.FirstOrDefault(s => s.DeviceId == device.DeviceId);
        if (other is not null && Reference is { } old)
        {
            var index = Others.IndexOf(other);
            var wasSelected = ReferenceEquals(_selected, other);
            other.Forget();
            Others[index] = old;
            Reference = other;
            if (wasSelected)
            {
                Selected = old;
            }
        }
        else
        {
            Reference = Side(device, device.Status.Latest!);
        }

        RaiseSides();
        CompareAll();
        if (Others.Count == 0)
        {
            AddRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnVersionChosen(BackupSideViewModel side)
    {
        RaiseSides();
        if (ReferenceEquals(side, Reference))
        {
            CompareAll();
        }
        else
        {
            _ = CompareAsync(side);
        }
    }

    private void CompareAll()
    {
        // The one on show first.
        foreach (var side in Others.OrderByDescending(s => ReferenceEquals(s, _selected)).ToList())
        {
            _ = CompareAsync(side);
        }
    }

    private async Task CompareAsync(BackupSideViewModel? side)
    {
        if (side is null || Reference is not { } reference)
        {
            return;
        }

        var cancellation = _cancellation.Token;
        var attempt = side.Begin();
        ShowIfSelected(side);
        ConfigComparison? comparison = null;
        ConfigDiffView? view = null;
        var ignoreEmptyLines = IgnoreEmptyLines;
        string? problem = null;
        try
        {
            await _turns.WaitAsync(cancellation).ConfigureAwait(true);
            try
            {
                // Another version may have been chosen while this one waited.
                if (!side.IsCurrent(attempt))
                {
                    return;
                }

                comparison = await _source.CompareAsync(reference.ToSide(), side.ToSide(), cancellation).ConfigureAwait(true);
                view = comparison.Diff is { } diff ? await Task.Run(() => diff.Build(new ConfigDiffOptions { IgnoreEmptyLines = ignoreEmptyLines }), cancellation).ConfigureAwait(true) : null;
            }
            finally
            {
                _turns.Release();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (ConfigBackupException ex)
        {
            _logger.LogWarning(ex, "Could not compare two configuration backups");
            problem = ex.Message;
        }

        if (!cancellation.IsCancellationRequested && side.Complete(attempt, comparison, view, problem))
        {
            if (ignoreEmptyLines != IgnoreEmptyLines)
            {
                side.Count(IgnoreEmptyLines);
            }

            ShowIfSelected(side);
        }
    }

    private void ShowIfSelected(BackupSideViewModel side)
    {
        if (ReferenceEquals(side, _selected))
        {
            ShowSelected();
        }
    }

    private void ShowSelected()
    {
        _expanded.Clear();
        Render();
    }

    private void Render(bool stay = false)
    {
        _view = _selected?.Comparison?.Diff?.Build(new ConfigDiffOptions { OnlyChanged = OnlyChanged, IgnoreEmptyLines = IgnoreEmptyLines, ExpandedHiddenStarts = _expanded });
        Lines = _view?.Rows.Select(r => new UnimusDiffLineViewModel(r)).ToList();
        if (stay)
        {
            ScrollRequested?.Invoke(null);
        }
        else
        {
            _changeIndex = -1;
            GoToChange(0);
        }

        RaiseShown();
    }

    private void GoToChange(int index)
    {
        if (_view is not { } view || index < 0 || index >= view.ChangeStarts.Count)
        {
            return;
        }

        _changeIndex = index;
        ScrollRequested?.Invoke(view.ChangeStarts[index]);
        RaiseChange();
    }

    private void Expand(object? parameter)
    {
        if (parameter is UnimusDiffLineViewModel { IsHidden: true } line)
        {
            _expanded.Add(line.Row.HiddenStart);
            Render(stay: true);
        }
    }

    private void Copy()
    {
        if (_lines is { } lines)
        {
            UiPlatform.Clipboard.SetText(UnimusExport.ToDiffText(lines.Select(l => l.Row)));
        }
    }

    /// <summary>The whole comparison as a standard unified diff, whatever the page has hidden.</summary>
    private void Export()
    {
        if (Reference is not { } original || _selected is not { Comparison.Diff: { } diff } revised)
        {
            return;
        }

        var text = diff.ToUnifiedDiff(
            UnimusExport.FileHeader(original.Name, original.Backup.ChangedUtc),
            UnimusExport.FileHeader(revised.Name, revised.Backup.ChangedUtc));
        var name = original.DeviceId == revised.DeviceId ? revised.Name : $"{original.Name}-{revised.Name}";
        var path = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(
            Title: "Export comparison",
            Filter: "Diff files (*.diff)|*.diff|Patch files (*.patch)|*.patch|All files (*.*)|*.*",
            FileName: UnimusExport.FileNameFor(name, revised.Backup.ChangedUtc.ToLocalTime(), ".diff")));
        if (path is null)
        {
            return;
        }

        try
        {
            // No BOM: ahead of "---" it can stop patch tools recognising the header.
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not export a comparison of two configuration backups");
            _windows.ShowError("Export failed", ex.Message);
        }
    }

    private void RaiseSides()
    {
        OnPropertyChanged(nameof(HasReference));
        OnPropertyChanged(nameof(ReferenceButtonText));
        OnPropertyChanged(nameof(HasOthers));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(AddHint));
        RaiseShown();
    }

    private void RaiseShown()
    {
        OnPropertyChanged(nameof(CanChangeReference));
        OnPropertyChanged(nameof(ShowChooseReference));
        OnPropertyChanged(nameof(ShowChooseOther));
        OnPropertyChanged(nameof(ShowComparing));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(ShowNotText));
        OnPropertyChanged(nameof(NotTextHint));
        OnPropertyChanged(nameof(ShowIdentical));
        OnPropertyChanged(nameof(IdenticalHint));
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(ShowOptions));
        RetryCommand.RaiseCanExecuteChanged();
        CopyCommand.RaiseCanExecuteChanged();
        ExportCommand.RaiseCanExecuteChanged();
        RaiseChange();
    }

    private void RaiseChange()
    {
        OnPropertyChanged(nameof(ChangePositionText));
        NextChangeCommand.RaiseCanExecuteChanged();
        PreviousChangeCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One of the configurations being compared: a device, which of its versions, and how it differs from the reference.</summary>
public sealed class BackupSideViewModel : ObservableObject
{
    private readonly IConfigBackupSource _source;
    private readonly BackupItemViewModel _device;
    private readonly Func<CancellationToken> _cancellation;
    private readonly Action<BackupSideViewModel> _versionChosen;

    private string _name;
    private ConfigBackup _backup;
    private ConfigBackup? _latest;
    private int _attempt;
    private bool _isComparing;
    private ConfigComparison? _comparison;
    private ConfigDiffView? _view;
    private string? _problem;
    private int _nextPage;
    private bool _hasMoreVersions = true;
    private string? _versionsError;
    private bool _isLoadingVersions;

    public BackupSideViewModel(IConfigBackupSource source, BackupItemViewModel device, ConfigBackup backup, Func<CancellationToken> cancellation, Action<BackupSideViewModel> versionChosen)
    {
        _source = source;
        _device = device;
        _name = device.Name;
        _backup = backup;
        _latest = device.Status.Latest;
        _cancellation = cancellation;
        _versionChosen = versionChosen;
        LoadVersionsCommand = new AsyncRelayCommand(LoadVersionsAsync, () => _hasMoreVersions);
        AddVersion(backup);
        if (_latest is { } latest)
        {
            AddVersion(latest);
        }
    }

    public int DeviceId => _device.DeviceId;

    public string Name => _name;

    public ConfigBackup Backup => _backup;

    /// <summary>"12 Dec 2026 02:00 (latest)": when this version of the configuration began.</summary>
    public string VersionText => VersionOf(_backup);

    public string VersionHint => $"First backed up {BackupText.Date(_backup.ChangedUtc)}, last backed up {BackupText.Date(_backup.LastSeenUtc)}";

    public string VersionAccessibleName => $"{Name}, version from {VersionText}. Choose another version";

    public string RemoveAccessibleName => $"Stop comparing {Name}";

    /// <summary>The versions to choose from, newest first; more are read as they're asked for.</summary>
    public ObservableCollection<BackupVersionViewModel> Versions { get; } = [];

    /// <summary>Reads the next versions, ten at a time: the server sends every one's configuration with it.</summary>
    public AsyncRelayCommand LoadVersionsCommand { get; }

    public bool HasMoreVersions => _hasMoreVersions;

    public bool IsLoadingVersions
    {
        get => _isLoadingVersions;
        private set => SetProperty(ref _isLoadingVersions, value);
    }

    public string? VersionsError => _versionsError;

    public BackupVersionViewModel? SelectedVersion
    {
        get => Versions.FirstOrDefault(v => v.Backup.Id == _backup.Id);
        set
        {
            if (value is null || value.Backup.Id == _backup.Id)
            {
                return;
            }

            _backup = value.Backup;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Backup));
            OnPropertyChanged(nameof(VersionText));
            OnPropertyChanged(nameof(VersionHint));
            OnPropertyChanged(nameof(VersionAccessibleName));
            _versionChosen(this);
        }
    }

    public bool IsComparing => _isComparing;

    public ConfigComparison? Comparison => _comparison;

    public string? Problem => _problem;

    public bool IsIdentical => _view is { HasDifferences: false };

    /// <summary>"3 changes · +3 −3", or why there is no such count.</summary>
    public string SummaryText => _isComparing ? "Comparing…"
        : _problem is not null ? "Couldn't be compared"
        : _comparison is { IsComparable: false } ? "Not text, can't be compared"
        : _view is not { } view ? string.Empty
        : !view.HasDifferences ? "Identical"
        : $"{BackupText.Count(view.ChangeStarts.Count, "change")} · +{view.AddedCount:N0} −{view.RemovedCount:N0}";

    /// <summary>What a screen reader calls the row.</summary>
    public override string ToString() => $"{Name}, version from {VersionText}, {SummaryText}";

    /// <summary>The first of the older versions, when the list to choose from is first opened.</summary>
    public void EnsureVersions()
    {
        if (_nextPage == 0)
        {
            LoadVersionsCommand.Execute(null);
        }
    }

    public ConfigSide ToSide() => new(DeviceId, Name, _device.Status.SourceDeviceId!, _backup);

    internal int Begin()
    {
        _attempt++;
        Set(true, null, null, null);
        return _attempt;
    }

    internal bool IsCurrent(int attempt) => attempt == _attempt;

    internal bool Complete(int attempt, ConfigComparison? comparison, ConfigDiffView? view, string? problem)
    {
        if (!IsCurrent(attempt))
        {
            return false;
        }

        Set(false, comparison, view, problem);
        return true;
    }

    /// <summary>Counts the differences again, with or without empty lines.</summary>
    internal void Count(bool ignoreEmptyLines)
    {
        if (_comparison?.Diff is { } diff)
        {
            Set(false, _comparison, diff.Build(new ConfigDiffOptions { IgnoreEmptyLines = ignoreEmptyLines }), null);
        }
    }

    /// <summary>
    /// Only the name is taken from the list's new row: the versions here belong to the backup server's device it was
    /// matched to when the comparison opened, and that match may since have gone.
    /// </summary>
    internal void SetName(string name)
    {
        if (SetProperty(ref _name, name, nameof(Name)))
        {
            OnPropertyChanged(nameof(VersionAccessibleName));
            OnPropertyChanged(nameof(RemoveAccessibleName));
        }
    }

    /// <summary>
    /// The list read the device again. A match to another device on the backup server is left alone: its versions
    /// can't be read as this one's.
    /// </summary>
    internal void Update(DeviceBackupStatus status)
    {
        if (status.SourceDeviceId == _device.Status.SourceDeviceId)
        {
            SetLatest(status.Latest);
        }
    }

    /// <summary>A newer version than the last one known takes over the "(latest)"; the one being compared stays.</summary>
    private void SetLatest(ConfigBackup? latest)
    {
        if (latest is null || latest.Id == _latest?.Id || latest.ChangedUtc < _latest?.ChangedUtc)
        {
            return;
        }

        _latest = latest;
        AddVersion(latest);
        for (var i = 0; i < Versions.Count; i++)
        {
            var version = Versions[i].Backup;
            if (Versions[i].Text != VersionOf(version))
            {
                Versions[i] = new BackupVersionViewModel(version, VersionOf(version));
            }
        }

        OnPropertyChanged(nameof(SelectedVersion));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(VersionAccessibleName));
    }

    /// <summary>It's no longer compared with anything.</summary>
    internal void Forget()
    {
        _attempt++;
        Set(false, null, null, null);
    }

    private string VersionOf(ConfigBackup backup) => BackupText.Date(backup.ChangedUtc) + (backup.Id == _latest?.Id ? " (latest)" : string.Empty);

    private void Set(bool isComparing, ConfigComparison? comparison, ConfigDiffView? view, string? problem)
    {
        (_isComparing, _comparison, _view, _problem) = (isComparing, comparison, view, problem);
        OnPropertyChanged(nameof(IsComparing));
        OnPropertyChanged(nameof(Comparison));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsIdentical));
        OnPropertyChanged(nameof(SummaryText));
    }

    private async Task LoadVersionsAsync()
    {
        var cancellation = _cancellation();
        SetVersionsError(null);
        IsLoadingVersions = true;
        try
        {
            var page = await _source.ReadHistoryAsync(_device.Status.SourceDeviceId!, _nextPage, cancellation).ConfigureAwait(true);
            foreach (var backup in page.Backups)
            {
                AddVersion(backup);
            }

            if (_nextPage == 0)
            {
                SetLatest(page.Backups.MaxBy(b => b.ChangedUtc));
            }

            _nextPage++;
            _hasMoreVersions = page.HasMore;
            OnPropertyChanged(nameof(HasMoreVersions));
            OnPropertyChanged(nameof(SelectedVersion));
            LoadVersionsCommand.RaiseCanExecuteChanged();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (ConfigBackupException ex)
        {
            SetVersionsError(ex.Message);
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private void SetVersionsError(string? message)
    {
        _versionsError = message;
        OnPropertyChanged(nameof(VersionsError));
    }

    /// <summary>In its place by date, once.</summary>
    private void AddVersion(ConfigBackup backup)
    {
        if (Versions.Any(v => v.Backup.Id == backup.Id))
        {
            return;
        }

        var index = Versions.TakeWhile(v => v.Backup.ChangedUtc > backup.ChangedUtc).Count();
        Versions.Insert(index, new BackupVersionViewModel(backup, VersionOf(backup)));
    }
}

/// <summary>One version of a device's configuration, to choose for a comparison.</summary>
public sealed record BackupVersionViewModel(ConfigBackup Backup, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A searchable list of devices to choose one from, for either side of a comparison.</summary>
public sealed class BackupDevicePickerViewModel : ObservableObject
{
    private readonly Func<IEnumerable<BackupItemViewModel>> _candidates;
    private readonly Action<BackupItemViewModel> _choose;
    private string _searchText = string.Empty;
    private IReadOnlyList<BackupItemViewModel> _devices = [];

    public BackupDevicePickerViewModel(Func<IEnumerable<BackupItemViewModel>> candidates, Action<BackupItemViewModel> choose)
    {
        _candidates = candidates;
        _choose = choose;
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                List();
            }
        }
    }

    public IReadOnlyList<BackupItemViewModel> Devices
    {
        get => _devices;
        private set
        {
            if (SetProperty(ref _devices, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => _devices.Count == 0;

    /// <summary>Lists what there is to choose now, with the last search cleared.</summary>
    public void Refresh()
    {
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        List();
    }

    public void Choose(BackupItemViewModel device) => _choose(device);

    private void List() => Devices = _candidates()
        .Where(d => string.IsNullOrWhiteSpace(_searchText) || d.Matches(_searchText.Trim()))
        .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();
}
