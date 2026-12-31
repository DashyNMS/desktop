using System.Net;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using Xunit;
using static DesktopNMS.Presentation.Tests.DependencyTestHost;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Working out parents from the discovered links (#307).</summary>
public sealed class SuggestParentsTests
{
    [Fact]
    public async Task Suggests_only_what_is_not_set_and_says_why()
    {
        using var host = Linked();
        host.Ports.Add(new Port { PortId = 77, DeviceId = Dist, IfName = "Gi1/0/7" });
        host.Links.Add(Link(Dist, Lone, port: 77));
        var dialog = host.Suggester();
        await dialog.Work;

        Assert.Equal(["edge"], dialog.Roots.Where(r => r.IsChecked).Select(r => r.Name));
        var only = Assert.Single(dialog.Suggestions);
        Assert.Equal(("lone", "dist", "Seen on dist port Gi1/0/7", "High", "None", true),
            (only.Name, only.Choice.Name, only.WhyText, only.MatchText, only.NowText, only.IsSelected));

        dialog.SaveCommand.Execute(null);
        Assert.Equal((Lone, Dist), (host.Writes.Single().DeviceId, host.Writes.Single().ParentIds.Single()));

        // Run again, there's nothing left that differs.
        var again = host.Suggester();
        await again.Work;
        Assert.True(again.ShowNone);
    }

    [Fact]
    public async Task A_parent_already_set_is_replaced_only_when_ticked_and_confirmed()
    {
        using var host = Linked(h => h.Parents[AccessA] = [Edge]);
        var dialog = host.Suggester();
        await dialog.Work;
        var item = dialog.Suggestions.Single(s => s.DeviceId == AccessA);
        Assert.Equal((false, "Replaces edge"), (item.IsSelected, item.NowText));

        dialog.SelectHighCommand.Execute(null);
        Assert.False(item.IsSelected);

        item.IsSelected = true;
        host.Confirms = false;
        dialog.SaveCommand.Execute(null);
        Assert.Empty(host.Writes);

        host.Confirms = true;
        dialog.SaveCommand.Execute(null);
        Assert.Equal([Dist], host.Writes.Single(w => w.DeviceId == AccessA).ParentIds);
    }

    [Fact]
    public async Task Choices_that_would_make_a_loop_are_stopped()
    {
        using var host = Linked(h => h.Parents.Clear());
        var dialog = host.Suggester();
        await dialog.Work;
        foreach (var root in dialog.Roots.ToList())
        {
            root.IsChecked = root.DeviceId == Edge;
        }

        await dialog.Work;

        // core-a behind access-a, which is behind dist, which is behind core-a.
        var core = dialog.Suggestions.Single(s => s.DeviceId == CoreA);
        core.Choice = core.Choices.Single(c => c.DeviceId == AccessA);
        Assert.Equal(("Chosen by you", true), (core.WhyText, core.IsSelected));
        foreach (var other in dialog.Suggestions)
        {
            other.IsSelected = true;
        }

        dialog.SaveCommand.Execute(null);

        Assert.Empty(host.Writes);
        Assert.True(dialog.ShowError);
    }

    [Fact]
    public async Task Choosing_other_roots_works_it_out_again_and_keeps_what_was_skipped()
    {
        using var host = Linked(h => h.Links.Add(Link(Dist, Lone)));
        var dialog = host.Suggester();
        await dialog.Work;
        dialog.Suggestions.Single(s => s.DeviceId == Lone).IsSelected = false;

        dialog.Roots.Single(r => r.DeviceId == CoreA).IsChecked = true;
        await dialog.Work;
        Assert.False(dialog.Suggestions.Single(s => s.DeviceId == Lone).IsSelected);

        foreach (var root in dialog.Roots.ToList())
        {
            root.IsChecked = false;
        }

        await dialog.Work;
        Assert.Equal((true, "Choose at least one root"), (dialog.ShowNone, dialog.NoneTitle));
    }

    [Fact]
    public async Task With_nothing_set_the_best_connected_devices_are_offered_as_roots()
    {
        using var host = Linked(h => h.Parents.Clear());
        var dialog = host.Suggester();
        await dialog.Work;

        Assert.Contains(dialog.Roots, r => r.IsChecked);
        Assert.Equal(dialog.Roots.Where(r => r.IsChecked).Max(r => r.LinkCount), dialog.Roots.Max(r => r.LinkCount));
    }

    /// <summary>The only parent set so far is an access switch's, and what that hangs off isn't the top.</summary>
    [Fact]
    public async Task A_network_only_partly_set_up_starts_from_its_best_connected_device()
    {
        using var host = Linked(h =>
        {
            h.Parents.Clear();
            h.Parents[AccessA] = [Dist];
            for (var id = 20; id < 26; id++)
            {
                h.Fleet.Add(At(id, $"sw-{id}"));
                h.Links.Add(Link(CoreA, id));
            }
        });
        var dialog = host.Suggester();
        await dialog.Work;

        Assert.Equal(["core-a"], dialog.Roots.Where(r => r.IsChecked).Select(r => r.Name));

        // It has a device behind it already, so moving it is left to the user.
        var dist = dialog.Suggestions.Single(s => s.DeviceId == Dist);
        Assert.Equal(("core-a", "Root", false), (dist.Choice.Name, dist.NowText, dist.IsSelected));
        dialog.SelectHighCommand.Execute(null);
        Assert.False(dist.IsSelected);
        Assert.True(dialog.Suggestions.Single(s => s.DeviceId == 20).IsSelected);
        Assert.DoesNotContain(dialog.Suggestions, s => s.DeviceId == CoreA);
    }

    [Fact]
    public async Task A_busy_new_switch_does_not_become_the_top_of_a_network_already_set_up()
    {
        using var host = Linked(h =>
        {
            h.Links.Add(Link(Dist, Lone));
            for (var id = 20; id < 50; id++)
            {
                h.Fleet.Add(At(id, $"ap-{id}"));
                h.Links.Add(Link(Lone, id));
            }
        });
        var dialog = host.Suggester();
        await dialog.Work;

        Assert.Equal(["edge"], dialog.Roots.Where(r => r.IsChecked).Select(r => r.Name));
        Assert.Equal("dist", dialog.Suggestions.Single(s => s.DeviceId == Lone).Choice.Name);
        Assert.All(dialog.Suggestions.Where(s => s.DeviceId != Lone), s => Assert.Equal("lone", s.Choice.Name));
        Assert.Equal(31, dialog.Suggestions.Count);
    }

    [Fact]
    public async Task What_was_not_saved_stays_ticked_to_try_again()
    {
        using var host = Linked(h =>
        {
            foreach (var id in new[] { Dist, AccessA, AccessB })
            {
                h.Parents.Remove(id);
            }

            h.Links.RemoveAll(l => l.LocalDeviceId == CoreB);
            h.WriteErrors[Dist] = new LibreNmsApiException("timed out", HttpStatusCode.GatewayTimeout);
        });
        var dialog = host.Suggester();
        await dialog.Work;
        foreach (var root in dialog.Roots.ToList())
        {
            root.IsChecked = root.DeviceId == Edge;
        }

        await dialog.Work;
        Assert.Equal(3, dialog.SelectedCount);

        dialog.SaveCommand.Execute(null);
        for (var wait = 0; dialog.SaveCommand.IsRunning && wait < 500; wait++)
        {
            await Task.Delay(10);
        }

        var left = Assert.Single(dialog.Suggestions, s => s.IsSelected);
        Assert.Equal((Dist, true), (left.DeviceId, dialog.ShowError));
        Assert.DoesNotContain(dialog.Suggestions, s => s.DeviceId is AccessA or AccessB);

        // Other roots can bring back one that was saved, but not ticked: it would replace what was just set.
        foreach (var root in dialog.Roots.ToList())
        {
            root.IsChecked = root.DeviceId == AccessA;
        }

        await dialog.Work;
        Assert.All(dialog.Suggestions.Where(s => s.ReplacesExisting), s => Assert.False(s.IsSelected));
        foreach (var root in dialog.Roots.ToList())
        {
            root.IsChecked = root.DeviceId == Edge;
        }

        await dialog.Work;
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Links_that_cannot_be_read_are_reported_and_can_be_tried_again()
    {
        using var host = Linked(h => h.LinksError = new LibreNmsApiException("no", HttpStatusCode.InternalServerError));
        var dialog = host.Suggester();
        await dialog.Work;
        Assert.True(dialog.ShowFailed);
        Assert.False(dialog.ShowNone);

        host.LinksError = null;
        dialog.RetryCommand.Execute(null);
        for (var wait = 0; dialog.RetryCommand.IsRunning && wait < 500; wait++)
        {
            await Task.Delay(10);
        }

        Assert.Equal((false, false, false), (dialog.IsLoading, dialog.ShowFailed, dialog.ShowError));

        // The one device nothing is linked to, guessed from its location.
        Assert.Equal((Lone, "Low", false), dialog.Suggestions.Select(s => (s.DeviceId, s.MatchText, s.IsSelected)).Single());
    }

    [Fact]
    public async Task Suggestions_for_one_server_are_not_saved_to_another()
    {
        using var host = Linked(h => h.Links.Add(Link(Dist, Lone)));
        var dialog = host.Suggester();
        await dialog.Work;
        Assert.Equal(1, dialog.SelectedCount);

        host.ChangeServer("other");
        host.Poll();
        dialog.SaveCommand.Execute(null);
        for (var wait = 0; dialog.SaveCommand.IsRunning && wait < 500; wait++)
        {
            await Task.Delay(10);
        }

        Assert.Empty(host.Writes);
        Assert.Contains("another server", dialog.ErrorMessage);
    }

    /// <summary>Links that match what's set, so only what a test changes is suggested.</summary>
    private static DependencyTestHost Linked(Action<DependencyTestHost>? setUp = null)
    {
        var host = new DependencyTestHost();
        host.Links.AddRange([Link(Edge, CoreA), Link(Edge, CoreB), Link(CoreA, Dist), Link(CoreB, Dist), Link(Dist, AccessA), Link(Dist, AccessB), Link(Edge, BranchRouter), Link(BranchRouter, BranchSwitch)]);
        setUp?.Invoke(host);
        return host.Load();
    }
}
