using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>The Geographical map's locations list, missing-coordinates warning and spoken names (#689).</summary>
public sealed class GeoMapViewModelTests
{
    [Fact]
    public void Every_location_with_a_pin_is_listed_with_devices_down_first()
    {
        using var host = new GeoMapTestHost();
        host.Load();

        Assert.Equal(["Branch-North", "HQ-DC1", "Warehouse-1"], host.Map.ListedPins.Select(p => p.Name));
        Assert.Equal(DeviceState.Down, host.Map.ListedPins[0].WorstState);
    }

    [Fact]
    public void Pins_are_named_with_their_location_devices_and_problems()
    {
        using var host = new GeoMapTestHost();
        host.Load();

        Assert.Equal("Branch-North, 2 devices, 1 down", host.Map.ListedPins[0].AccessibleName);
        Assert.Equal("Warehouse-1, 1 device", host.Map.ListedPins[2].AccessibleName);
        Assert.Equal("2 locations: Branch-North, HQ-DC1, 4 devices, 1 down", GeoPin.Describe([host.Map.ListedPins[0], host.Map.ListedPins[1]]));
        Assert.Equal("north-edge-02, Down", host.Map.ListedPins[0].Devices[0].AccessibleName);
    }

    [Theory]
    [InlineData("ware", "Warehouse-1")]
    [InlineData("north-edge", "Branch-North")]
    [InlineData("nowhere", null)]
    public void Search_filters_the_list_by_location_or_device(string term, string? expected)
    {
        using var host = new GeoMapTestHost();
        host.Load();

        host.Map.SearchText = term;

        Assert.Equal(expected is null ? [] : [expected], host.Map.ListedPins.Select(p => p.Name));
        Assert.Equal(expected is null, host.Map.HasNoSearchMatches);
        Assert.Equal(3, host.Map.Pins.Count);
    }

    [Fact]
    public void Choosing_a_location_selects_and_reveals_it_and_back_clears_it()
    {
        using var host = new GeoMapTestHost();
        host.Load();
        GeoPin? revealed = null;
        host.Map.RevealRequested += (_, pin) => revealed = pin;

        host.Map.SelectLocationCommand.Execute(host.Map.ListedPins[0]);

        Assert.True(host.Map.HasSelection);
        Assert.Equal("Branch-North", host.Map.SelectionTitle);
        Assert.Equal("2 devices · 1 down", host.Map.SelectionSummary);
        Assert.Same(host.Map.ListedPins[0], revealed);

        host.Map.ClearSelectionCommand.Execute(null);
        Assert.False(host.Map.HasSelection);
    }

    [Fact]
    public void A_poll_that_changes_nothing_keeps_the_list_and_a_change_updates_the_selection()
    {
        using var host = new GeoMapTestHost();
        host.Load();
        host.Map.SelectLocationCommand.Execute(host.Map.ListedPins[0]);
        var listed = host.Map.ListedPins;
        var selected = host.Map.SelectedPins;

        host.Poll();
        Assert.Same(listed, host.Map.ListedPins);
        Assert.Same(selected, host.Map.SelectedPins);

        host.Fleet[3] = GeoMapTestHost.At(4, "north-edge-02", 2);
        host.Poll();
        Assert.Equal("Branch-North", host.Map.SelectionTitle);
        Assert.Equal("2 devices", host.Map.SelectionSummary);
    }

    [Fact]
    public void Devices_at_a_location_without_coordinates_lead_to_the_locations_to_fix()
    {
        using var host = new GeoMapTestHost();
        host.Load();
        Assert.False(host.Map.HasUnplacedDevices);

        host.Fleet.Add(GeoMapTestHost.At(6, "store-sw-01", 4));
        host.Fleet.Add(GeoMapTestHost.At(7, "spare-sw-01", null));
        host.Poll();

        Assert.Equal("2 devices without coordinates", host.Map.UnplacedText);
        Assert.Equal("1 at a location without coordinates, 1 with no location.", host.Map.UnplacedHint);
        Assert.True(host.Map.HasLocationsToFix && host.Map.HasDevicesWithoutLocation);

        host.Map.FixLocationsCommand.Execute(null);
        Assert.Contains(host.WindowCalls, c => c.Name == nameof(IWindowService.ShowLocationsNeedingCoordinates));

        // Coordinates added there show on the way back.
        var loads = host.LocationLoads;
        host.Locations[3] = new Location { Id = 4, Name = "Store-Room", Latitude = 52.5, Longitude = -1.9 };
        host.Map.OnShown();
        Assert.Equal(loads + 1, host.LocationLoads);
        Assert.Contains(host.Map.Pins, p => p.Name == "Store-Room");
        Assert.Equal("1 device without coordinates", host.Map.UnplacedText);

        host.Map.OnShown();
        Assert.Equal(loads + 1, host.LocationLoads);
    }

    [Fact]
    public void Devices_with_no_location_at_all_are_shown_in_devices_instead()
    {
        using var host = new GeoMapTestHost();
        host.Fleet.Add(GeoMapTestHost.At(7, "spare-sw-01", null));
        host.Load();

        host.Map.ShowDevicesWithoutLocationCommand.Execute(null);

        Assert.False(host.Map.HasLocationsToFix);
        var call = Assert.Single(host.WindowCalls, c => c.Name == nameof(IWindowService.ShowDevicesByIds));
        Assert.Equal([7], (IEnumerable<int>)call.Argument!);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(0.0, 0.0, false)]
    [InlineData(95.0, 10.0, false)]
    [InlineData(0.0, 32.6, true)]
    public void Locations_says_the_same_as_the_map_about_which_have_coordinates(double? latitude, double? longitude, bool expected)
    {
        using var host = new GeoMapTestHost();
        host.Locations[0] = new Location { Id = 1, Name = "HQ-DC1", Latitude = latitude, Longitude = longitude };
        host.Load();

        var row = new LocationListItemViewModel(host.Locations[0], _ => { }, _ => { }, _ => { }, _ => { });
        Assert.Equal(expected, row.HasCoordinates);
        Assert.Equal(!expected, row.NeedsAttention);
        Assert.Equal(expected, host.Map.Pins.Any(p => p.Name == "HQ-DC1"));
    }

    [Fact]
    public void Opening_the_page_fits_the_pins_every_time()
    {
        using var host = new GeoMapTestHost();
        host.Load();
        var fits = 0;
        host.Map.FitToViewRequested += (_, _) => fits++;

        host.Map.OnShown();
        host.Map.OnShown();

        Assert.Equal(2, fits);
    }
}
