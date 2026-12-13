using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #685: a group row never leaves Pattern blank, and a dynamic group says
/// it's managed in LibreNMS - which is why it has no Edit.
/// </summary>
public sealed class GroupListItemTests
{
    private static GroupListItemViewModel Item(string type, string? rules = null, int? members = null) =>
        new(new DeviceGroup { Id = 1, Name = "Core switches", Type = type, Rules = rules }, _ => { }, _ => { }, _ => { }, _ => { })
        {
            MemberCount = members,
        };

    [Fact]
    public void A_static_group_says_its_devices_are_chosen()
    {
        var item = Item("static", members: 9);

        Assert.True(item.IsStatic);
        Assert.True(item.IsEditableAsStatic);
        Assert.Equal("Chosen manually (9 devices)", item.PatternText);
        Assert.False(item.HasPattern);
        Assert.Equal("Chosen manually (1 device)", Item("static", members: 1).PatternText);
    }

    [Fact]
    public void A_dynamic_group_is_managed_in_librenms_and_cannot_be_edited_here()
    {
        var item = Item("dynamic");

        Assert.True(item.IsDynamic);
        Assert.False(item.IsEditableAsStatic);
        Assert.False(item.EditCommand.CanExecute(null));
        Assert.StartsWith("Managed in LibreNMS", item.TypeToolTip);
        Assert.Equal("No rule", item.PatternText);
    }

    [Fact]
    public void Row_actions_are_named_after_the_group()
    {
        var item = Item("static");

        Assert.Equal("Edit Core switches", item.EditName);
        Assert.Equal("More actions for Core switches", item.MoreActionsName);
    }
}
