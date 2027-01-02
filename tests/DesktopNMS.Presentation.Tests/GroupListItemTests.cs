using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #685: a group row never leaves Pattern blank. Either type can be edited
/// (#116), and the type's tooltip says how the group gets its devices.
/// </summary>
public sealed class GroupListItemTests
{
    private static GroupListItemViewModel Item(string type, string? rules = null, int? members = null) =>
        new(new DeviceGroup { Id = 1, Name = "Core switches", Type = type, Rules = rules }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { })
        {
            MemberCount = members,
        };

    [Fact]
    public void A_static_group_says_its_devices_are_chosen()
    {
        var item = Item("static", members: 9);

        Assert.True(item.IsStatic);
        Assert.True(item.CanEdit);
        Assert.Equal("Chosen manually (9 devices)", item.PatternText);
        Assert.False(item.HasPattern);
        Assert.Equal("Chosen manually (1 device)", Item("static", members: 1).PatternText);
    }

    [Fact]
    public void A_dynamic_group_can_be_edited_and_says_how_it_gets_its_devices()
    {
        var item = Item("dynamic");

        Assert.True(item.IsDynamic);
        Assert.True(item.CanEdit);
        Assert.True(item.EditCommand.CanExecute(null));
        Assert.Contains("matches its conditions", item.TypeToolTip);
        Assert.Equal("No rule", item.PatternText);
    }

    [Fact]
    public void A_group_of_no_known_type_cannot_be_edited()
        => Assert.False(Item("").CanEdit);

    [Fact]
    public void Row_actions_are_named_after_the_group()
    {
        var item = Item("static");

        Assert.Equal("Edit Core switches", item.EditName);
        Assert.Equal("More actions for Core switches", item.MoreActionsName);
    }
}
