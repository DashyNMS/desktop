using System.Diagnostics;
using System.Net;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Devices → Backups and its comparisons (#870).</summary>
public sealed class BackupsPageTests : BackupTestHost
{
    [Fact]
    public void What_needs_looking_at_comes_first()
    {
        LoadFleet();
        var vm = Shown();

        Assert.Equal(["failed Failed", "overdue Overdue", "never No backup", "twin Several matches", "missing Not found", "core-a OK", "core-b OK"], Rows(vm));
        Assert.Equal("7 devices · 2 OK · 1 failed · 1 overdue · 3 without a backup", vm.SummaryText);
        Assert.Equal((7, 1, 1, 1, 2, 2), (vm.AllCount, vm.FailedCount, vm.OverdueCount, vm.NoBackupCount, vm.UnmatchedCount, vm.OkCount));
        Assert.Equal("7 shown", vm.StatusBarText);
        Assert.Equal(["Never", "Matches more than one device", "Not on the backup server"], new[] { "never", "twin", "missing" }.Select(n => Row(vm, n).LastBackupDetail));
        Assert.Equal("10 days ago", Row(vm, "overdue").LastBackupDetail);
    }

    [Fact]
    public async Task Loading_empty_and_failed_each_say_so_and_only_that()
    {
        var answer = new TaskCompletionSource<IReadOnlyList<Device>>();
        _listing = answer.Task;
        var vm = Shown();
        Assert.True(vm.LoadState.IsLoading);
        Assert.False(vm.ShowNoDevices || vm.ShowFailed || vm.ShowNoMatches);

        answer.SetResult([]);
        await Until(() => !vm.IsBusy);
        Assert.True(vm.ShowNoDevices);
        Assert.False(vm.ShowFailed || vm.ShowNoMatches || vm.ShowDevicesTable);

        vm.ShowsChanges = true;
        Assert.True(vm.ShowNoDevices);
        Assert.False(vm.ShowNoChanges || vm.ShowNoMatches || vm.ShowChangesFailed);
        vm.ShowsDevices = true;

        _listing = null;
        _source.ReadError = new ConfigBackupException("The backup server didn't answer.");
        Refresh(vm);
        Assert.True(vm.ShowFailed);
        Assert.Equal("The backup server didn't answer.", vm.ErrorMessage);
        Assert.False(vm.ShowNoDevices || vm.ShowNoMatches);

        _source.ReadError = null;
        _error = new LibreNmsApiException("no", HttpStatusCode.Forbidden);
        Refresh(vm);
        Assert.True(vm.ShowNotAllowed);
    }

    [Fact]
    public void A_failed_refresh_keeps_the_rows_and_says_they_are_old()
    {
        LoadFleet();
        var vm = Shown();
        _source.ReadError = new ConfigBackupException("No answer.");

        Refresh(vm);

        Assert.Equal(7, vm.DevicesView.Count);
        Assert.True(vm.ShowStaleBanner);
        Assert.False(vm.ShowFailed);
    }

    [Fact]
    public void Chips_search_group_and_location_narrow_the_devices()
    {
        LoadFleet();
        _groups[6] = ["Core"];
        _groups[1] = ["Core"];
        var vm = Shown();

        vm.Filter = BackupFilter.Unmatched;
        Assert.Equal(["twin Several matches", "missing Not found"], Rows(vm));
        Assert.Equal("2 of 7 shown", vm.StatusBarText);
        vm.SearchText = "core-a";
        Assert.True(vm.ShowNoMatches);

        vm.ClearFiltersCommand.Execute(null);
        vm.SearchText = "192.0.2.7";
        Assert.Equal(["core-b OK"], Rows(vm));
        vm.ClearFiltersCommand.Execute(null);

        vm.Scope.SelectedGroup = vm.Scope.Groups.Single(g => g.GroupName == "Core");
        Assert.Equal(["failed Failed", "core-a OK"], Rows(vm));
        Assert.Equal((2, 1, 0, 1), (vm.AllCount, vm.FailedCount, vm.UnmatchedCount, vm.OkCount));
        vm.ClearFiltersCommand.Execute(null);

        vm.Scope.SelectedLocation = vm.Scope.Locations.Single(l => l.GroupName == "Leeds");
        Assert.Equal(["core-b OK"], Rows(vm));
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasAnyFilterApplied);
        Assert.Equal(7, vm.DevicesView.Count);
    }

    [Fact]
    public void Several_backups_are_counted_before_and_after_they_start()
    {
        LoadFleet();
        _source.Start = ids => new ConfigBackupStart(ids.Count - 1, 1, 0, 0);
        var vm = Shown();
        vm.ToggleSelectAllCommand.Execute(null);
        Assert.Equal("7 selected", vm.TickedText);
        Assert.True(vm.SelectAllState);

        vm.BackUpSelectedCommand.Execute(null);

        Assert.StartsWith("Confirm Back up now Starts a backup of 5 devices now. 2 selected devices can't be matched to one on the backup server, so they're left out. Back up 5 devices", _windows.Single());
        Assert.Equal(["u1", "u2", "u3", "u6", "u7"], _source.Started.Single().Order());
        Assert.Equal("4 backups started, 1 refused. One is usually refused because it's already running. This page refreshes in a minute to show them.", vm.Notice);
        Assert.True(vm.NoticeIsProblem);
        Assert.False(vm.ShowBulkBar);
        Assert.Equal("1:00", vm.NextRefreshText);
    }

    [Fact]
    public void Devices_matched_to_the_same_one_are_counted_once()
    {
        LoadFleet();
        _source.Statuses[7] = _source.Statuses[7] with { SourceDeviceId = "u6" };
        var vm = Shown();
        vm.ToggleSelection(Row(vm, "core-a"));
        vm.ToggleSelection(Row(vm, "core-b"));
        vm.ToggleSelection(Row(vm, "failed"));

        vm.BackUpSelectedCommand.Execute(null);

        Assert.StartsWith("Confirm Back up now Starts a backup of 2 devices now. Selected devices matched to the same one on the backup server are backed up once. Back up 2 devices", _windows.Single());
        Assert.Equal(["u1", "u6"], _source.Started.Single().Order());
        Assert.False(vm.ShowBulkBar);
    }

    [Fact]
    public async Task Devices_ticked_while_backups_start_stay_ticked()
    {
        LoadFleet();
        var answer = new TaskCompletionSource<ConfigBackupStart>();
        _source.StartLater = _ => answer.Task;
        var vm = Shown();
        vm.ToggleSelection(Row(vm, "core-a"));
        vm.ToggleSelection(Row(vm, "core-b"));
        vm.BackUpSelectedCommand.Execute(null);
        vm.ToggleSelection(Row(vm, "failed"));

        answer.SetResult(new ConfigBackupStart(2, 0, 0, 0));
        await Until(() => !vm.IsStarting);

        Assert.Equal(["failed"], vm.Devices.Where(d => d.IsSelected).Select(d => d.Name));
    }

    [Fact]
    public async Task Another_backup_server_stops_a_start_and_hears_nothing_of_it()
    {
        LoadFleet();
        _settings.Current.Unimus.Url = "https://unimus.example.net";
        var answer = new TaskCompletionSource<ConfigBackupStart>();
        var token = CancellationToken.None;
        _source.StartLater = t =>
        {
            token = t;
            return answer.Task;
        };
        var vm = Shown();
        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));
        Assert.False(token.IsCancellationRequested);

        _source.RaiseConfigurationChanged();
        Assert.True(token.IsCancellationRequested);
        _settings.Current.Unimus.Url = "https://other.example.net";
        _settings.RaiseChanged();
        answer.SetException(new ConfigBackupException("The token was turned down."));
        await Until(() => !vm.IsStarting);
        Assert.Null(vm.Notice);
    }

    [Fact]
    public async Task The_same_server_set_up_again_says_a_start_was_cut_short()
    {
        LoadFleet();
        _source.StartLater = async t =>
        {
            await Task.Delay(Timeout.Infinite, t);
            return new ConfigBackupStart(1, 0, 0, 0);
        };
        var vm = Shown();
        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));

        _source.RaiseConfigurationChanged();
        await Until(() => !vm.IsStarting);

        Assert.Equal("The backup may not have started, because the backup server's settings changed.", vm.Notice);
        Assert.True(vm.NoticeIsProblem);
    }

    [Fact]
    public void An_open_comparison_ignores_versions_of_a_device_it_was_not_opened_on()
    {
        LoadFleet();
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        var side = vm.Compare.Reference!;

        _source.Statuses[6] = _source.Statuses[6] with { SourceDeviceId = "u9", Latest = Backup("9", 1, 0, "other") };
        Refresh(vm);
        Assert.Equal(["6"], side.Versions.Select(v => v.Backup.Id));

        _source.Statuses[6] = _source.Statuses[6] with { SourceDeviceId = "u6", Latest = Backup("6-new", 1, 0, "newer") };
        Refresh(vm);
        Assert.Contains(side.Versions, v => v.Backup.Id == "6-new");
    }

    [Fact]
    public void Backup_history_is_read_in_a_window_opened_before_the_backup_server_was_set_up()
    {
        var (configured, reads) = (false, 0);
        var unimus = Proxy<IUnimusApi>((method, _) =>
        {
            if (method.Name == nameof(IUnimusApi.GetBackupsAsync))
            {
                reads++;
                return Task.FromResult(new UnimusBackupPage { Backups = [new UnimusBackup { Id = 1 }] });
            }

            return method.Name == "get_IsConfigured" ? configured : null;
        });
        var vm = DeviceEditAndDeleteTests.CreateDeviceDetail(Device(6, "core-a"), unimus: unimus, unimusDevices: Proxy<IUnimusDeviceResolver>((_, _) => Task.FromResult<int?>(6))).ViewModel;
        Assert.Empty(vm.ConfigBackups);

        configured = true;
        vm.ShowConfigHistory();
        vm.ShowConfigHistory();

        Assert.True(vm.IsConfigSelected);
        Assert.Single(vm.ConfigBackups);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void Declining_starts_nothing_and_keeps_the_ticks()
    {
        LoadFleet();
        _confirms = false;
        var vm = Shown();
        vm.ToggleSelectAllCommand.Execute(null);

        vm.BackUpSelectedCommand.Execute(null);

        Assert.Empty(_source.Started);
        Assert.Equal(7, vm.TickedCount);
        Assert.Null(vm.Notice);
    }

    [Fact]
    public void One_backup_starts_without_asking()
    {
        LoadFleet();
        var vm = Shown();

        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));

        Assert.Empty(_windows);
        Assert.Equal("Backup started for core-a. This page refreshes in a minute to show it.", vm.Notice);
        Assert.False(vm.NoticeIsProblem);
        Assert.False(vm.BackUpDeviceCommand.CanExecute(Row(vm, "missing")));

        _source.Start = _ => new ConfigBackupStart(0, 1, 0, 0);
        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));
        Assert.Equal("The backup for core-a was refused. One is usually refused because it's already running.", vm.Notice);
        Assert.True(vm.NoticeIsProblem);

        _source.Start = _ => throw new ConfigBackupException("The token was turned down.");
        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));
        Assert.Equal("The backup couldn't be started. The token was turned down.", vm.Notice);
        Assert.False(vm.IsStarting);
    }

    [Fact]
    public void A_row_the_filters_hide_is_unticked()
    {
        LoadFleet();
        var vm = Shown();
        vm.ToggleSelection(Row(vm, "core-a"));
        vm.ToggleSelection(Row(vm, "failed"));
        Assert.Null(vm.SelectAllState);

        vm.SearchText = "core";

        Assert.Equal("1 selected", vm.TickedText);
        vm.SearchText = string.Empty;
        Assert.False(Row(vm, "failed").IsSelected);
        Refresh(vm);
        Assert.True(Row(vm, "core-a").IsSelected);
    }

    [Fact]
    public async Task Recent_changes_are_newest_first_and_open_their_differences()
    {
        LoadFleet();
        var (older, newer) = (Backup("6-old", 30, 3, ConfigLine), Backup("6-new", 2, 0, ConfigLine, "ntp server 192.0.2.70"));
        _source.Changes = [new(7, "u7", Backup("7-new", 5, 0, "a"), null), new(6, "u6", newer, older)];
        _source.Change = _ => new ConfigChangeVersions(newer, older);
        var vm = Shown();

        vm.ShowsChanges = true;

        Assert.True(vm.ShowChangesTable);
        Assert.Equal(["core-a", "core-b"], vm.ChangesView.OfItems<ConfigChangeItemViewModel>().Select(c => c.DeviceName));
        vm.SeeChangeCommand.Execute(vm.ChangesView[0]);
        await Until(() => vm.Compare.HasLines);
        Assert.False(vm.ShowsList);
        Assert.Equal("What changed on core-a", vm.Compare.Title);
        Assert.Equal(("6-old", "6-new"), (vm.Compare.Reference!.Backup.Id, vm.Compare.Selected!.Backup.Id));
        Assert.Equal("1 change · +1 −0", vm.Compare.Selected.SummaryText);

        vm.Compare.CloseCommand.Execute(null);
        Assert.True(vm.ShowsList);
        Assert.Null(vm.Compare.Lines);
    }

    [Fact]
    public void No_changes_and_changes_that_could_not_be_read_are_told_apart()
    {
        LoadFleet();
        var vm = Shown();
        vm.ShowsChanges = true;
        Assert.True(vm.ShowNoChanges);
        Assert.False(vm.ShowNoMatches || vm.ShowChangesFailed || vm.ShowChangesTable);

        _source.ChangesError = new ConfigBackupException("Took too long.");
        Refresh(vm);

        Assert.True(vm.ShowChangesFailed);
        Assert.Equal("Took too long.", vm.ChangesError);
        Assert.False(vm.ShowNoChanges || vm.ShowNoMatches);
        vm.ShowsDevices = true;
        Assert.True(vm.ShowDevicesTable);
    }

    [Fact]
    public async Task A_first_backup_and_a_version_since_gone_say_so()
    {
        LoadFleet();
        var vm = Shown();
        _source.Change = change => new ConfigChangeVersions(change.Backup, null);
        vm.SeeChangeCommand.Execute(Row(vm, "core-a"));
        await Until(() => vm.Compare.Problem is not null);
        Assert.Equal("This was core-a's first backup, so there's nothing earlier to compare it with.", vm.Compare.Problem);
        Assert.False(vm.Compare.ShowComparing || vm.Compare.ShowChooseReference);

        _source.Change = _ => null;
        vm.SeeChangeCommand.Execute(Row(vm, "core-a"));
        await Until(() => vm.Compare.Problem?.Contains("no longer") == true);
    }

    [Fact]
    public async Task The_others_are_each_compared_with_the_first()
    {
        LoadFleet();
        var vm = Shown();
        var compare = vm.Compare;
        compare.Open([Row(vm, "core-a"), Row(vm, "core-b"), Row(vm, "overdue"), Row(vm, "failed")]);
        await Until(() => compare.Others.All(o => !o.IsComparing));

        Assert.Equal("3 devices against core-a", compare.Subtitle);
        Assert.Equal(["1 change · +1 −1", "Identical", "Not text, can't be compared"], compare.Others.Select(o => o.SummaryText));
        Assert.Contains("(latest)", compare.Reference!.VersionText);
        Assert.True(compare.HasLines);
        Assert.Equal("1 of 1", compare.ChangePositionText);

        compare.Selected = compare.Others[1];
        Assert.True(compare.ShowIdentical);
        Assert.False(compare.HasLines);

        compare.Selected = compare.Others[2];
        Assert.True(compare.ShowNotText);
        Assert.Equal("failed's backup is a binary file, so there are no lines to compare.", compare.NotTextHint);
        Assert.False(compare.ExportCommand.CanExecute(null));

        compare.RemoveCommand.Execute(compare.Others[2]);
        Assert.Equal("overdue", compare.Selected!.Name);
    }

    [Fact]
    public async Task Either_side_can_be_an_older_version()
    {
        LoadFleet();
        _source.History["u7"] = [Backup("7-old", 90, 60, "hostname core-a", ConfigLine)];
        _source.History["u6"] = [Backup("6-old", 90, 60, "different")];
        var vm = Shown();
        var compare = vm.Compare;
        compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => compare.HasLines);

        var other = compare.Others[0];
        other.EnsureVersions();
        await Until(() => other.Versions.Count == 2);
        Assert.False(other.HasMoreVersions);
        other.SelectedVersion = other.Versions[1];
        await Until(() => compare.ShowIdentical);
        Assert.Equal(("6", "7-old"), _source.Compared.Last());

        compare.Reference!.EnsureVersions();
        await Until(() => compare.Reference.Versions.Count == 2);
        compare.Reference.SelectedVersion = compare.Reference.Versions[1];
        await Until(() => compare.HasLines);
        Assert.Equal(("6-old", "7-old"), _source.Compared.Last());
    }

    [Fact]
    public async Task Another_reference_changes_places_or_takes_over()
    {
        LoadFleet();
        var vm = Shown();
        var compare = vm.Compare;
        compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);

        compare.ReferencePicker.Refresh();
        Assert.DoesNotContain(compare.ReferencePicker.Devices, d => d.Name is "core-a" or "missing");
        compare.ReferencePicker.Choose(Row(vm, "core-b"));
        Assert.Equal(("core-b", "core-a"), (compare.Reference!.Name, compare.Others.Single().Name));
        await Until(() => compare.HasLines);
        Assert.Equal(("7", "6"), _source.Compared.Last());

        compare.ReferencePicker.Choose(Row(vm, "overdue"));
        Assert.Equal(("overdue", "core-a"), (compare.Reference!.Name, compare.Others.Single().Name));

        compare.AddPicker.Refresh();
        compare.AddPicker.SearchText = "core";
        Assert.Equal(["core-b"], compare.AddPicker.Devices.Select(d => d.Name));
        compare.AddPicker.Choose(compare.AddPicker.Devices[0]);
        Assert.Equal("core-b", compare.Selected!.Name);
    }

    [Fact]
    public async Task A_comparison_that_fails_says_why_and_can_be_tried_again()
    {
        LoadFleet();
        _source.CompareError = new ConfigBackupException("Took too long.");
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.ShowFailed);
        Assert.Equal("Took too long.", vm.Compare.Selected!.Problem);

        _source.CompareError = null;
        vm.Compare.RetryCommand.Execute(null);
        await Until(() => vm.Compare.HasLines);
        Assert.False(vm.Compare.ShowFailed);
    }

    [Fact]
    public void Comparing_leaves_out_devices_without_a_backup_and_stops_at_twenty()
    {
        LoadFleet();
        var vm = Shown();
        var asked = 0;
        vm.Compare.AddRequested += (_, _) => asked++;
        vm.ToggleSelection(Row(vm, "core-a"));
        vm.ToggleSelection(Row(vm, "never"));
        vm.CompareCommand.Execute(null);
        Assert.Equal("1 selected device has no backup to compare, so it's left out.", vm.Compare.Notice);
        Assert.True(vm.Compare.ShowChooseOther);
        Assert.Equal(1, asked);
        vm.Compare.Close();

        vm.ClearSelectionCommand.Execute(null);
        vm.CompareCommand.Execute(null);
        Assert.True(vm.Compare.ShowChooseReference);
        vm.Compare.Close();

        LoadMany(25);
        Refresh(vm);
        vm.ToggleSelectAllCommand.Execute(null);
        vm.CompareCommand.Execute(null);
        Assert.False(vm.Compare.IsOpen);
        Assert.Contains("Compare up to 20 devices at a time. 25 are selected.", _windows.Single());
    }

    [Fact]
    public async Task The_first_ticked_on_screen_is_the_reference()
    {
        LoadFleet();
        _devices.Reverse();
        var vm = Shown();
        vm.ToggleSelection(Row(vm, "core-b"));
        vm.ToggleSelection(Row(vm, "core-a"));

        vm.CompareCommand.Execute(null);

        Assert.Equal("core-a", vm.Compare.Reference!.Name);
        await Until(() => vm.Compare.HasLines);
    }

    [Fact]
    public async Task Another_comparison_can_follow_one_that_had_nothing_to_compare()
    {
        LoadFleet();
        var vm = Shown();
        _source.Change = change => new ConfigChangeVersions(change.Backup, null);
        vm.SeeChangeCommand.Execute(Row(vm, "core-a"));
        await Until(() => vm.Compare.Problem is not null);
        Assert.Equal("Choose a device…", vm.Compare.ReferenceButtonText);

        vm.Compare.ReferencePicker.Choose(Row(vm, "core-a"));
        Assert.Null(vm.Compare.Problem);
        Assert.True(vm.Compare.ShowChooseOther);
        Assert.Equal("Change reference…", vm.Compare.ReferenceButtonText);
        vm.Compare.AddPicker.Choose(Row(vm, "core-b"));
        await Until(() => vm.Compare.HasLines);
    }

    [Fact]
    public async Task Differences_that_are_only_empty_lines_can_be_ignored_and_brought_back()
    {
        LoadFleet();
        _source.Configs["6"] = ["a", ""];
        _source.Configs["7"] = ["a"];
        var vm = Shown();
        var compare = vm.Compare;
        compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => compare.HasLines);
        Assert.Equal("1 change · +0 −1", compare.Selected!.SummaryText);

        compare.IgnoreEmptyLines = true;
        Assert.True(compare.ShowIdentical && compare.ShowOptions);
        Assert.False(compare.HasLines);
        Assert.Equal("Identical", compare.Selected.SummaryText);

        compare.IgnoreEmptyLines = false;
        Assert.True(compare.HasLines);
        Assert.Equal("1 change · +0 −1", compare.Selected.SummaryText);
    }

    [Fact]
    public async Task A_newer_backup_takes_over_as_the_latest_while_a_comparison_is_open()
    {
        LoadFleet();
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.HasLines);

        _source.Statuses[7] = _source.Statuses[7] with { Latest = Backup("7-new", 1, 0, "x") };
        Refresh(vm);

        var side = vm.Compare.Others[0];
        Assert.Equal("7", side.Backup.Id);
        Assert.DoesNotContain("(latest)", side.VersionText);
        Assert.Contains("(latest)", side.Versions[0].Text);
        Assert.DoesNotContain("(latest)", side.Versions[1].Text);
    }

    [Fact]
    public async Task Backups_started_during_a_refresh_are_still_looked_for_a_minute_later()
    {
        LoadFleet();
        var vm = Shown();
        var answer = new TaskCompletionSource<IReadOnlyList<Device>>();
        _listing = answer.Task;
        vm.RefreshCommand.Execute(null);

        vm.BackUpDeviceCommand.Execute(Row(vm, "core-a"));
        answer.SetResult(_devices);
        await Until(() => !vm.IsBusy);

        Assert.True(vm.NextRefreshText is "1:00" or "0:59", vm.NextRefreshText);

        // Nor does refreshing by hand before then put it off.
        Refresh(vm);
        await Until(() => !vm.IsBusy);
        Assert.True(vm.NextRefreshText is "1:00" or "0:59", vm.NextRefreshText);
    }

    [Fact]
    public async Task Another_backup_server_clears_the_page_and_other_settings_leave_it()
    {
        LoadFleet();
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.HasLines);

        // Settings sets the connection up again on every save.
        _source.RaiseConfigurationChanged();
        _settings.RaiseChanged();
        Assert.True(vm.Compare.IsOpen);
        Assert.Equal(7, vm.Devices.Count);

        // An answer still on its way from the old server is dropped too.
        var answer = new TaskCompletionSource<IReadOnlyList<Device>>();
        _listing = answer.Task;
        vm.RefreshCommand.Execute(null);
        _source.RaiseConfigurationChanged();
        _settings.Current.Unimus.Url = "https://other.example.net/";
        _settings.RaiseChanged();
        answer.SetResult(_devices);
        await Until(() => !vm.IsBusy);

        Assert.False(vm.Compare.IsOpen);
        Assert.Empty(vm.Devices);
    }

    [Fact]
    public void How_old_is_overdue_and_how_devices_are_named_follow_settings_at_once()
    {
        LoadFleet();
        var vm = Shown();
        Assert.Equal(1, vm.OverdueCount);

        _settings.Current.BackupOverdueDays = 30;
        _settings.RaiseChanged();

        Assert.Equal((0, 3), (vm.OverdueCount, vm.OkCount));

        _devices[5].SysName = "renamed";
        _settings.Current.DeviceNameStyle = DeviceNameStyle.SysName;
        _settings.RaiseChanged();
        Assert.Contains(vm.Devices, d => d.Name == "renamed");
    }

    [Fact]
    public async Task An_open_comparison_follows_how_devices_are_named()
    {
        LoadFleet();
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.HasLines);
        var (reference, version) = (vm.Compare.Reference!, vm.Compare.Reference!.Backup);
        _devices.Single(d => d.DeviceId == reference.DeviceId).SysName = "renamed";
        var raised = new List<string?>();
        vm.Compare.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        _settings.Current.DeviceNameStyle = DeviceNameStyle.SysName;
        _settings.RaiseChanged();

        Assert.Same(reference, vm.Compare.Reference);
        Assert.Equal(("renamed", version), (reference.Name, reference.Backup));
        Assert.Equal("1 device against renamed", vm.Compare.Subtitle);
        Assert.Contains(nameof(vm.Compare.Subtitle), raised);
        Assert.True(vm.Compare.HasLines);
    }

    [Fact]
    public void History_and_details_open_from_a_row()
    {
        LoadFleet();
        var vm = Shown();
        vm.OpenHistoryCommand.Execute(Row(vm, "core-a"));
        vm.OpenDeviceCommand.Execute(Row(vm, "missing"));

        Assert.Equal(["ShowDeviceBackups 6", "ShowDeviceDetail 5"], _windows.Select(w => w.Trim()));
        Assert.False(vm.OpenHistoryCommand.CanExecute(Row(vm, "missing")));
    }

    [Fact]
    public void Backups_is_there_only_while_a_backup_server_is_set_up()
    {
        LoadFleet();
        _source.IsConfigured = false;
        var backups = Create();
        using var host = new AlertListTestHost(backups: backups, backupSource: _source);

        // Started somewhere with nothing to leave: the host's Dashboard is only a stand-in.
        typeof(MainViewModel).GetField("_selectedTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(host.Main, MainTab.Groups);
        Assert.False(host.Main.ShowBackups);
        Assert.False(host.Main.SelectBackupsTabCommand.CanExecute(null));

        _source.IsConfigured = true;
        _source.RaiseConfigurationChanged();
        Assert.True(host.Main.ShowBackups);
        host.Main.SelectBackupsTabCommand.Execute(null);
        Assert.True(host.Main.IsBackupsTabSelected && host.Main.IsDevicesFamilyTabSelected);

        // Turned off while it's showing: Devices takes over, which in this host is a stand-in that can't start.
        _source.IsConfigured = false;
        Assert.Throws<NullReferenceException>(_source.RaiseConfigurationChanged);
        Assert.False(host.Main.ShowBackups);
        Assert.Equal(MainTab.Devices, host.Main.SelectedTab);
    }

    [Fact]
    public async Task Configuration_text_never_reaches_the_log()
    {
        LoadFleet();
        var vm = Shown();
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.HasLines);
        Assert.Contains(vm.Compare.Lines!, l => l.Text.Contains(ConfigLine));

        _source.CompareError = new ConfigBackupException("Took too long.");
        vm.Compare.RetryCommand.Execute(null);
        vm.Compare.Open([Row(vm, "core-a"), Row(vm, "core-b")]);
        await Until(() => vm.Compare.ShowFailed);
        _source.ReadError = new ConfigBackupException("No answer.");
        Refresh(vm);

        Assert.NotEmpty(_log.Lines);
        Assert.All(_log.Lines, line => Assert.DoesNotContain(ConfigLine, line));
    }

    [Fact]
    public void A_thousand_devices_stay_quick()
    {
        LoadMany(1000);
        var vm = Shown();
        Assert.Equal(1000, vm.DevicesView.Count);

        var watch = Stopwatch.StartNew();
        vm.SearchText = "device-9";
        vm.SearchText = string.Empty;
        vm.Filter = BackupFilter.Ok;
        vm.ToggleSelectAllCommand.Execute(null);
        Refresh(vm);
        watch.Stop();

        Assert.Equal(1000, vm.TickedCount);

        // Generous for a busy build machine: it takes a few milliseconds.
        Assert.True(watch.ElapsedMilliseconds < 1500, $"Took {watch.ElapsedMilliseconds} ms");
    }
}
