using System.Net;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Xunit;
using static DesktopNMS.Presentation.Tests.DependencyTestHost;

namespace DesktopNMS.Presentation.Tests;

/// <summary>What devices depend on: the shared service, the Dependencies page and its Edit parents dialog (#306).</summary>
public sealed class DependenciesTests
{
    // ---------------------------------------------------------------- service

    [Fact]
    public async Task Adding_a_parent_sends_the_ones_it_has_too()
    {
        using var host = new DependencyTestHost().Load();

        // Someone else changed it since the last poll: LibreNMS's own answer counts, not the page's copy.
        host.Parents[Dist] = [CoreB];
        var result = await host.Dependencies.ApplyAsync([new(Dist, ParentChangeKind.Add, [Edge])], host.Dependencies.Server);

        Assert.True(result.Succeeded);
        var (deviceId, parents) = Assert.Single(host.Writes);
        Assert.Equal((Dist, true), (deviceId, parents.ToHashSet().SetEquals([CoreB, Edge])));
        Assert.True(host.Dependencies.Tree.ParentsOf(Dist).ToHashSet().SetEquals([CoreB, Edge]));
    }

    [Fact]
    public async Task Parents_changed_elsewhere_are_not_overwritten()
    {
        using var host = new DependencyTestHost().Load();
        host.Parents[Dist] = [CoreB];

        var result = await host.Dependencies.ApplyAsync([new(Dist, ParentChangeKind.Set, [Edge], ExpectedParentIds: [CoreA, CoreB])], host.Dependencies.Server);

        Assert.Empty(host.Writes);
        Assert.Contains("changed somewhere else", Assert.Single(result.Failures).Message);
    }

    [Fact]
    public async Task A_poll_already_under_way_does_not_undo_a_change()
    {
        using var host = new DependencyTestHost().Load();
        host.StartPoll();
        var before = host.Answer();

        await host.Dependencies.ApplyAsync([new(Lone, ParentChangeKind.Set, [Dist])], host.Dependencies.Server);
        host.FinishPoll(before);
        Assert.Equal([Dist], host.Dependencies.Tree.ParentsOf(Lone));

        // The next one was asked for afterwards, so it's believed.
        host.Parents[Lone] = [Edge];
        host.Poll();
        Assert.Equal([Edge], host.Dependencies.Tree.ParentsOf(Lone));
    }

    [Fact]
    public async Task A_refused_change_is_not_tried_on_every_other_device()
    {
        using var host = new DependencyTestHost().Load();
        for (var id = 20; id < 60; id++)
        {
            host.WriteErrors[id] = new LibreNmsApiException("This action is unauthorized.", HttpStatusCode.Forbidden);
        }

        var result = await host.Dependencies.ApplyAsync(Enumerable.Range(20, 40).Select(id => new ParentChange(id, ParentChangeKind.Set, [Edge])).ToList(), host.Dependencies.Server);

        Assert.Equal(40, result.Failures.Count);
        Assert.Empty(result.Saved);
        Assert.Empty(host.Writes);
        Assert.InRange(host.WriteAttempts, 1, 4);
    }

    [Fact]
    public async Task One_failure_leaves_the_rest_saved_and_names_the_device()
    {
        using var host = new DependencyTestHost().Load();
        host.WriteErrors[AccessA] = new LibreNmsApiException("Server error", HttpStatusCode.InternalServerError);

        var result = await host.Dependencies.ApplyAsync([new(AccessA, ParentChangeKind.Set, [CoreA]), new(AccessB, ParentChangeKind.Set, [CoreA])], host.Dependencies.Server);

        Assert.Equal([AccessB], result.Saved);
        Assert.StartsWith("Saved 1 of 2. access-a: ", DependencyText.Failures(host.Dependencies, result));
    }

    [Fact]
    public void Another_server_starts_from_nothing()
    {
        using var host = new DependencyTestHost().Load();
        host.StartPoll();
        var old = host.Answer();

        host.ChangeServer("other");
        host.FinishPoll(old);

        Assert.False(host.Dependencies.HasLoaded);
        Assert.Empty(host.Dependencies.Devices);
    }

    [Fact]
    public async Task Nothing_is_written_to_a_server_signed_in_to_meanwhile()
    {
        using var host = new DependencyTestHost().Load();
        host.ParentsRead = () => host.ChangeServer("other");

        var result = await host.Dependencies.ApplyAsync([new ParentChange(AccessA, ParentChangeKind.Add, [CoreA]), new ParentChange(AccessB, ParentChangeKind.Add, [CoreA])], host.Dependencies.Server);

        Assert.Empty(host.Writes);
        Assert.Empty(result.Saved);
        Assert.Equal(2, result.Failures.Count);
    }

    /// <summary>The first try was saved, but LibreNMS's answer to it was lost.</summary>
    [Fact]
    public async Task A_change_LibreNMS_already_has_counts_as_saved()
    {
        using var host = new DependencyTestHost().Load();
        host.Parents[AccessA] = [CoreA];

        var result = await host.Dependencies.ApplyAsync([new(AccessA, ParentChangeKind.Set, [CoreA], ExpectedParentIds: [Dist])], host.Dependencies.Server);

        Assert.True(result.Succeeded);
        Assert.Equal(0, host.WriteAttempts);
        Assert.Equal([CoreA], host.Dependencies.Tree.ParentsOf(AccessA));
    }

    /// <summary>Settings can be opened, and another server signed in to, while a dialog is up on macOS.</summary>
    [Fact]
    public void A_dialog_opened_for_one_server_saves_nothing_to_another()
    {
        using var host = new DependencyTestHost().Load();
        var editor = host.Editor(ParentChangeKind.Set, Lone);
        editor.Options.Single(o => o.DeviceId == Edge).IsChecked = true;

        host.ChangeServer("other");
        host.Poll();
        editor.SaveCommand.Execute(null);

        Assert.Empty(host.Writes);
        Assert.Contains("another server", editor.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parents_added_by_someone_else_meanwhile_are_not_removed_from_many_devices(bool clear)
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        if (clear)
        {
            page.ToggleSelection(page.Devices.Single(d => d.DeviceId == AccessA));
            page.ToggleSelection(page.Devices.Single(d => d.DeviceId == AccessB));
            host.Parents[AccessA] = [Dist, CoreB];
            page.ClearParentsCommand.Execute(null);
        }
        else
        {
            var editor = host.Editor(ParentChangeKind.Set, AccessA, AccessB);
            host.Parents[AccessA] = [Dist, CoreB];
            editor.Options.Single(o => o.DeviceId == CoreA).IsChecked = true;
            editor.SaveCommand.Execute(null);
        }

        Assert.Equal([AccessB], host.Writes.Select(w => w.DeviceId));
        Assert.Equal([Dist, CoreB], host.Parents[AccessA]);
    }

    [Fact]
    public void Parents_that_were_not_reported_are_not_replaced()
    {
        using var host = new DependencyTestHost().Load();
        host.Dependencies.Find(AccessA)!.ParentIds = null;

        var editor = host.Editor(ParentChangeKind.Set, AccessA, AccessB);

        Assert.Equal((true, true, false), (editor.HasError, editor.ShowRetry, editor.SaveCommand.CanExecute(null)));
    }

    [Fact]
    public void A_failed_change_is_not_ticked_again_out_of_sight()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        host.WriteErrors[AccessA] = new LibreNmsApiException("no", HttpStatusCode.InternalServerError);
        page.ToggleSelection(page.Devices.Single(d => d.DeviceId == AccessA));
        host.ParentsRead = () => page.SearchText = "lone";

        page.ClearParentsCommand.Execute(null);

        Assert.True(page.HasError);
        Assert.Equal(0, page.SelectedCount);
    }

    [Fact]
    public void Losing_the_last_location_shows_every_device_again()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        page.Scope.SelectedLocation = page.Scope.Locations.Single(l => l.GroupName == "Branch");
        host.Fleet.ForEach(d => d.Location = null);
        host.Poll();

        Assert.False(page.Scope.IsActive);
        Assert.Equal(host.Fleet.Count, page.DevicesView.Count);
    }

    [Fact]
    public void Deleting_the_chosen_group_shows_every_device_again()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        page.OnShown();
        host.RaiseMembershipChanged();
        page.Scope.SelectedGroup = page.Scope.Groups.Single(g => g.GroupName == "Access");
        Assert.Equal(2, page.DevicesView.Count);

        host.Groups.Clear();
        host.RaiseMembershipChanged();

        Assert.False(page.Scope.IsActive);
        Assert.Equal(host.Fleet.Count, page.DevicesView.Count);
    }

    [Fact]
    public void Changing_every_device_says_there_are_none_left_to_choose()
    {
        using var host = new DependencyTestHost().Load();
        var editor = host.Editor(ParentChangeKind.Set, host.Fleet.Select(d => d.DeviceId).ToArray());
        Assert.Equal((true, false), (editor.ShowNoOptions, editor.ShowRetry));

        host.ReportsParents = false;
        editor = host.Editor(ParentChangeKind.Set, Dist);
        Assert.Equal((false, true), (editor.ShowNoOptions, editor.ShowRetry));
    }

    [Fact]
    public void Suggesting_waits_for_the_devices()
    {
        using var host = new DependencyTestHost();
        using var page = host.Page();
        using var map = host.Map();
        Assert.False(page.SuggestParentsCommand.CanExecute(null) || map.SuggestParentsCommand.CanExecute(null));

        host.Poll();
        Assert.True(page.SuggestParentsCommand.CanExecute(null) && map.SuggestParentsCommand.CanExecute(null));

        host.ReportsParents = false;
        host.Poll();
        Assert.False(page.SuggestParentsCommand.CanExecute(null) || map.SuggestParentsCommand.CanExecute(null));
    }

    /// <summary>A new list, even of the same devices, would make new buttons and drop the keyboard's place.</summary>
    [Fact]
    public void A_refresh_that_changes_nothing_leaves_the_side_lists_alone()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        using var map = host.Map();
        page.Show(CoreA);
        var (behind, noParent) = (page.Behind, map.NoParentDevices);
        Assert.NotEmpty(behind);
        Assert.NotEmpty(noParent);

        host.Poll();
        Assert.Same(behind, page.Behind);
        Assert.Same(noParent, map.NoParentDevices);

        host.Fleet.Single(d => d.DeviceId == Dist).Status = false;
        host.Poll();
        Assert.NotSame(behind, page.Behind);
    }

    /// <summary>Signing in starts a poll at once, before the UI thread gets to the change of server.</summary>
    [Fact]
    public void The_first_poll_after_signing_in_is_kept()
    {
        using var host = new DependencyTestHost();
        host.ChangeServer("signed-in", host.StartPoll);
        host.FinishPoll(host.Answer());

        Assert.True(host.Dependencies.HasLoaded);
        Assert.Equal(host.Fleet.Count, host.Dependencies.Devices.Count);
    }

    [Fact]
    public void Behind_a_down_device_is_unreachable_unless_in_maintenance()
    {
        using var host = new DependencyTestHost(h => h.Maintenance.Add(BranchSwitch)).Load();
        Assert.Equal((false, DeviceState.Maintenance), (host.Dependencies.IsUnreachable(BranchSwitch), host.Dependencies.StateOf(BranchSwitch)));

        host.Maintenance.Clear();
        host.Poll();
        Assert.True(host.Dependencies.IsUnreachable(BranchSwitch));
        Assert.False(host.Dependencies.IsUnreachable(BranchRouter));
    }

    // ------------------------------------------------------------------- page

    [Fact]
    public void The_page_lists_every_device_with_its_parents_and_how_many_are_behind_it()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();

        Assert.Equal("9 devices · 1 root · 1 with no parent · 0 loops", page.SummaryText);
        var rows = page.DevicesView.OfItems<DependencyItemViewModel>().ToDictionary(d => d.Name, d => (d.ParentsText, d.BehindCount, d.StateText));
        Assert.Equal(("Root", 7, "Up"), rows["edge"]);
        Assert.Equal(("core-a, core-b", 2, "Up"), rows["dist"]);
        Assert.Equal(("No parent", 0, "Up"), rows["lone"]);
        Assert.Equal(("edge", 1, "Down"), rows["branch-rtr"]);
        Assert.Equal(("branch-rtr", 0, "Unreachable"), rows["branch-sw"]);
    }

    [Fact]
    public void The_gaps_are_found_by_their_chips()
    {
        using var host = new DependencyTestHost(h =>
        {
            h.Fleet.Add(At(20, "off", disabled: true));
            h.Parents[AccessB] = [20];
            h.Parents[AccessA] = [404];
            h.Parents[CoreA] = [Dist];
        }).Load();
        using var page = host.Page();

        Assert.Equal((1, 2, 2), (page.NoParentCount, page.LoopCount, page.BrokenCount));
        Assert.Equal(["lone"], Shown(DependencyFilter.NoParent));
        Assert.Equal(["core-a", "dist"], Shown(DependencyFilter.InLoop));
        Assert.Equal(["access-a", "access-b"], Shown(DependencyFilter.BrokenParent));
        Assert.Equal(["Parent missing", "Parent disabled"], page.DevicesView.OfItems<DependencyItemViewModel>().Select(d => d.ProblemText));
        Assert.True(page.DevicesView.OfItems<DependencyItemViewModel>().First().Parents.Single().IsMissing);

        string[] Shown(DependencyFilter filter)
        {
            page.Filter = filter;
            return page.DevicesView.OfItems<DependencyItemViewModel>().Select(d => d.Name).ToArray();
        }
    }

    [Fact]
    public void Search_group_and_location_narrow_the_table_and_the_export()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();

        // Matches a parent's name as well as its own.
        page.SearchText = "core-a";
        Assert.Equal(["core-a", "dist"], page.DevicesView.OfItems<DependencyItemViewModel>().Select(d => d.Name));

        page.ClearFiltersCommand.Execute(null);
        page.Scope.SelectedLocation = page.Scope.Locations.Single(l => l.GroupName == "Branch");
        Assert.Equal((2, "2 of 9 shown", true), (page.DevicesView.Count, page.StatusBarText, page.HasAnyFilterApplied));

        page.Scope.Reset();
        page.Scope.SelectedGroup = page.Scope.Groups.Single(g => g.GroupName == "Access");
        Assert.Equal((2, 2, 0), (page.DevicesView.Count, page.AllCount, page.NoParentCount));
    }

    [Fact]
    public void Only_rows_in_sight_stay_ticked()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        page.ToggleSelectAllCommand.Execute(null);
        Assert.Equal((9, true), (page.SelectedCount, page.SelectAllState));

        page.SearchText = "access";

        Assert.Equal((2, true), (page.SelectedCount, page.SelectAllState));
        page.AddParentCommand.Execute(null);
        var (_, arguments) = host.WindowCalls.Single(c => c.Name == nameof(IWindowService.ShowEditParentsDialog));
        Assert.Equal([AccessA, AccessB], ((IReadOnlyList<int>)arguments[0]!).Order());
        Assert.Equal(ParentChangeKind.Add, arguments[1]);
        Assert.False(page.ShowBulkBar);
    }

    [Fact]
    public void Clearing_parents_asks_first()
    {
        using var host = new DependencyTestHost { Confirms = false }.Load();
        using var page = host.Page();
        page.ToggleSelection(page.Devices.Single(d => d.Name == "dist"));

        page.ClearParentsCommand.Execute(null);
        Assert.Empty(host.Writes);

        host.Confirms = true;
        page.ClearParentsCommand.Execute(null);
        Assert.Equal((Dist, 0), (host.Writes.Single().DeviceId, host.Writes.Single().ParentIds.Length));

        // Still a root while access switches hang off it.
        Assert.Equal("Root", page.Devices.Single(d => d.Name == "dist").ParentsText);
    }

    [Fact]
    public void A_refresh_keeps_the_selected_row_and_the_ticks()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        page.Selected = page.Devices.Single(d => d.Name == "dist");
        page.ToggleSelection(page.Devices.Single(d => d.Name == "lone"));

        host.Fleet.Single(d => d.DeviceId == CoreA).Status = false;
        host.Fleet.Add(At(30, "new-ap"));
        host.Poll();

        Assert.Equal(("dist", 1, 10), (page.Selected!.Name, page.SelectedCount, page.Devices.Count));
        Assert.Equal("2 devices behind it", page.BehindText);
    }

    [Fact]
    public void Following_a_parent_to_a_row_the_filters_hide_clears_them()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        DependencyItemViewModel? scrolledTo = null;
        page.ScrollRequested += (_, item) => scrolledTo = item;
        page.SearchText = "access-a";

        page.ShowDeviceCommand.Execute(page.DevicesView.OfItems<DependencyItemViewModel>().Single().Parents[0]);

        Assert.Equal(("dist", "dist", string.Empty), (page.Selected!.Name, scrolledTo!.Name, page.SearchText));
    }

    [Fact]
    public void A_server_that_leaves_dependencies_out_is_not_taken_for_one_with_none_set()
    {
        using var host = new DependencyTestHost { ReportsParents = false }.Load();
        using var page = host.Page();

        Assert.True(page.ShowNotReported);
        Assert.False(page.ShowTable);
    }

    // ----------------------------------------------------------------- dialog

    [Fact]
    public void A_parent_that_would_make_a_loop_cannot_be_ticked()
    {
        using var host = new DependencyTestHost().Load();
        var editor = host.Editor(ParentChangeKind.Set, CoreA);

        Assert.DoesNotContain(editor.Options, o => o.DeviceId == CoreA);
        Assert.Equal([Dist, AccessA, AccessB], editor.Options.Where(o => !o.CanToggle).Select(o => o.DeviceId).Order());
        Assert.Contains("would make a loop", editor.Options.Single(o => o.DeviceId == Dist).SecondLine);
        Assert.True(editor.Options.Single(o => o.DeviceId == Edge).IsChecked);
    }

    [Fact]
    public void Editing_one_device_saves_what_is_ticked_and_closes()
    {
        using var host = new DependencyTestHost().Load();
        var editor = host.Editor(ParentChangeKind.Set, Dist);
        bool? closed = null;
        editor.RequestClose += (_, saved) => closed = saved;
        Assert.False(editor.SaveCommand.CanExecute(null));

        editor.Options.Single(o => o.DeviceId == CoreB).IsChecked = false;
        Assert.True(editor.HasUnsavedChanges);
        editor.SaveCommand.Execute(null);

        Assert.Equal([CoreA], host.Writes.Single().ParentIds);
        Assert.True(closed);
    }

    [Fact]
    public void A_deleted_parent_is_listed_so_it_can_be_taken_off()
    {
        using var host = new DependencyTestHost(h => h.Parents[Lone] = [404, Edge]).Load();
        var editor = host.Editor(ParentChangeKind.Set, Lone);

        var gone = editor.Options.Single(o => o.DeviceId == 404);
        Assert.True(gone is { IsChecked: true, CanToggle: true });
        gone.IsChecked = false;
        editor.SaveCommand.Execute(null);
        Assert.Equal([Edge], host.Writes.Single().ParentIds);
    }

    [Fact]
    public void Trying_a_bulk_change_again_leaves_out_what_was_saved()
    {
        using var host = new DependencyTestHost().Load();
        host.WriteErrors[AccessB] = new LibreNmsApiException("Server error", HttpStatusCode.InternalServerError);
        var editor = host.Editor(ParentChangeKind.Set, AccessA, AccessB);
        editor.Options.Single(o => o.DeviceId == CoreA).IsChecked = true;

        editor.SaveCommand.Execute(null);
        Assert.True(editor.HasError);
        host.WriteErrors.Clear();
        editor.SaveCommand.Execute(null);

        Assert.Equal([AccessA, AccessB], host.Writes.Select(w => w.DeviceId));
    }

    // --------------------------------------------------------- Device Details

    [Fact]
    public void Device_details_can_be_walked_up_and_down_a_level()
    {
        using var host = new DependencyTestHost(h =>
        {
            for (var id = 100; id < 120; id++)
            {
                h.Fleet.Add(At(id, $"ap-{id}"));
                h.Parents[id] = [Dist];
            }
        }).Load();
        var (vm, _, _) = DeviceEditAndDeleteTests.CreateDeviceDetail(host.Fleet.Single(d => d.DeviceId == Dist), dependencies: host.Dependencies);
        using var detail = vm;
        int? opened = null;
        vm.OpenDeviceRequested += (_, id) => opened = id;
        var card = vm.DependencyCard!;

        Assert.Equal("core-a, core-b", vm.DependencyParentsText);
        Assert.True(vm.EditParentsCommand.CanExecute(null));
        Assert.Equal(["core-a", "core-b"], card.Parents.Select(p => p.Name));
        Assert.Equal((6, true, "Show all 22"), (card.Children.Count, card.HasMoreChildren, card.MoreChildrenText));
        card.ShowAllChildrenCommand.Execute(null);
        Assert.Equal((22, false), (card.Children.Count, card.HasMoreChildren));

        // Up two levels, without leaving the device.
        card.MoveCommand.Execute(card.Parents[0]);
        card.MoveCommand.Execute(card.Parents[0]);
        Assert.Equal(("edge", true, false, null), (card.Current.Name, card.IsElsewhere, card.HasParents, opened));
        Assert.Equal(["branch-rtr", "core-a", "core-b"], card.Children.Select(c => c.Name));
        card.OpenCommand.Execute(null);
        Assert.Equal(Edge, opened);

        // Down again another way, then back to where it started.
        card.MoveCommand.Execute(card.Children[0]);
        Assert.Equal(("branch-rtr", "Unreachable"), (card.Current.Name, card.Children.Single().CardText));
        card.BackCommand.Execute(null);
        Assert.Equal(("dist", false, 6), (card.Current.Name, card.IsElsewhere, card.Children.Count));
    }

    [Fact]
    public void Device_details_shows_no_dependencies_for_a_device_with_none()
    {
        using var host = new DependencyTestHost().Load();
        using var card = new DeviceDependenciesViewModel(Lone, host.Dependencies, _ => { });
        Assert.False(card.IsShown);

        host.Parents[Lone] = [404, Dist];
        host.Poll();
        Assert.True(card.IsShown);

        // One no longer in LibreNMS is named but leads nowhere.
        Assert.Equal([false, true], card.Parents.Select(p => card.MoveCommand.CanExecute(p)));
    }
}
