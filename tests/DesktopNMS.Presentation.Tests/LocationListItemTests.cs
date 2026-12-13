using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #686: a location's coordinates read as a status, and a pin stacked on
/// another location's is flagged.
/// </summary>
public sealed class LocationListItemTests
{
    private static LocationListItemViewModel Item(double? lat, double? lon, bool locked = true) =>
        new(new Location { Id = 1, Name = "HQ-DC1", Latitude = lat, Longitude = lon, FixedCoordinates = locked }, _ => { }, _ => { }, _ => { });

    [Theory]
    [InlineData(51.5007, -0.1246, true, "Locked")]
    [InlineData(51.5007, -0.1246, false, "Not locked")]
    [InlineData(null, null, true, "No coordinates")]
    [InlineData(51.5007, null, true, "No coordinates")]
    public void Coordinates_read_as_a_status(double? lat, double? lon, bool locked, string expected)
    {
        Assert.Equal(expected, Item(lat, lon, locked).CoordinatesStatus);
    }

    [Fact]
    public void Missing_or_shared_coordinates_need_attention()
    {
        Assert.True(Item(null, null).NeedsAttention);

        var shared = Item(51.5007, -0.1246);
        Assert.False(shared.NeedsAttention);

        shared.SharedWith = ["HQ-Floor1", "HQ-Floor2", "HQ-Floor3", "HQ-Floor4"];
        Assert.True(shared.SharesCoordinates);
        Assert.True(shared.NeedsAttention);
        Assert.Equal("Same coordinates as HQ-Floor1, HQ-Floor2, HQ-Floor3 and 1 more: their pins stack on the geographical map.", shared.SharedToolTip);
    }

    [Fact]
    public void Row_actions_are_named_after_the_location()
    {
        var item = Item(1, 1);

        Assert.Equal("Edit HQ-DC1", item.EditName);
        Assert.Equal("Delete HQ-DC1", item.DeleteName);
    }
}
