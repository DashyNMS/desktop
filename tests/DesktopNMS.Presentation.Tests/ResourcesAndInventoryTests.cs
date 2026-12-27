using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Device Details' Resources and Inventory (#696): what needs attention comes first, and what other sections list is left out.</summary>
public sealed class ResourcesAndInventoryTests
{
    [Fact]
    public void Storage_shows_the_three_fullest_until_asked_for_all()
    {
        var page = Page();
        page.ShowStorage([Volume("/boot", 16), Volume("/", 86), Volume("/unread", null), Volume("/var", 19), Volume("/tmp", 1)]);

        Assert.Equal(["/", "/var", "/boot"], page.VisibleStorage.Select(s => s.Description));
        Assert.Equal("Showing the 3 fullest of 5", page.StorageShownText);
        Assert.Equal("Show all 5", page.ShowAllStorageText);

        var raised = new List<string?>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.VisibleStorage))
            {
                raised.Add(e.PropertyName);
            }
        };
        page.ToggleAllStorageCommand.Execute(null);

        Assert.Equal(["/", "/var", "/boot", "/tmp", "/unread"], page.VisibleStorage.Select(s => s.Description));
        Assert.Equal("Show fewer", page.ShowAllStorageText);
        Assert.Single(raised);
    }

    [Fact]
    public void Three_file_systems_need_no_show_all()
    {
        var page = Page();
        page.ShowStorage([Volume("/", 10), Volume("/var", 20), Volume("/boot", 30)]);

        Assert.False(page.CanShowAllStorage);
        Assert.Equal(3, page.VisibleStorage.Count);
    }

    [Theory]
    [InlineData(79.9, "2", false, false)]
    [InlineData(80.0, "2 · 1 over its limit", true, false)]
    [InlineData(90.0, "2 · 1 over its limit", false, true)]
    public void The_storage_card_takes_the_colour_of_its_worst_file_system(double percent, string count, bool warning, bool critical)
    {
        var page = Page();
        page.ShowStorage([Volume("/", percent), Volume("/boot", 5)]);

        Assert.Equal(count, page.StorageCountText);
        Assert.Equal(warning, page.IsStorageWarning);
        Assert.Equal(critical, page.IsStorageCritical);
    }

    [Theory]
    [InlineData(65.0, 60.0, AlertSeverity.Warning, "Amber from 60%, the limit set in LibreNMS, and red from 90%.")]
    [InlineData(85.0, 90.0, AlertSeverity.Ok, "Red from 90%.")]
    [InlineData(92.0, 93.0, AlertSeverity.Ok, "Amber from 93%, the limit set in LibreNMS, and red from 95%.")]
    [InlineData(94.0, 93.0, AlertSeverity.Warning, "Amber from 93%, the limit set in LibreNMS, and red from 95%.")]
    [InlineData(95.0, 99.0, AlertSeverity.Critical, "Red from 95%.")]
    [InlineData(85.0, null, AlertSeverity.Warning, "Amber from 80%, red from 90%.")]
    public void A_limit_set_in_LibreNMS_wins_over_the_usual_80_percent(double percent, double? limit, AlertSeverity severity, string text)
    {
        var volume = new StorageItemViewModel(Volume("/", percent, limit));

        Assert.Equal(severity, volume.Severity);
        Assert.Equal(text, volume.LimitText);
    }

    [Theory]
    [InlineData(85.0, null, AlertSeverity.Ok)]
    [InlineData(85.0, 75.0, AlertSeverity.Warning)]
    [InlineData(90.0, null, AlertSeverity.Critical)]
    public void Overview_gives_a_bar_the_colour_Resources_does(double percent, double? limit, AlertSeverity cpu)
    {
        var page = Page();
        page.Processors.ReplaceAll([new ProcessorItemViewModel(new ProcessorSensor { Description = "CPU", UsagePercent = percent, WarningPercent = limit })]);
        page.Mempools.ReplaceAll([new MempoolItemViewModel(new MempoolSensor { Description = "RAM", UsagePercent = 92, WarningPercent = 93 })]);
        page.ShowStorage([Volume("/", 65, 60), Volume("/boot", 5)]);

        Assert.Equal(cpu, page.Processors[0].Severity);
        Assert.Equal([cpu, AlertSeverity.Ok, AlertSeverity.Warning], page.OverviewResources.Select(r => r.Severity));
        Assert.Equal([page.Mempools[0].Severity, page.Storage[0].Severity], page.OverviewResources.Skip(1).Select(r => r.Severity));
    }

    [Fact]
    public void Overview_judges_average_CPU_by_the_strictest_limit()
    {
        var page = Page();
        page.Processors.ReplaceAll([
            new ProcessorItemViewModel(new ProcessorSensor { Description = "Core 1", UsagePercent = 60, WarningPercent = 85 }),
            new ProcessorItemViewModel(new ProcessorSensor { Description = "Core 2", UsagePercent = 80, WarningPercent = 70 })]);

        var cpu = Assert.Single(page.OverviewResources);
        Assert.Equal("70%", cpu.ValueText);
        Assert.Equal(AlertSeverity.Warning, cpu.Severity);
    }

    [Fact]
    public void A_refresh_keeps_what_was_chosen()
    {
        var page = Page();
        StorageVolume[] volumes = [Volume("/", 1), Volume("/a", 2), Volume("/b", 3), Volume("/c", 4)];
        page.ShowStorage(volumes);
        page.ToggleAllStorageCommand.Execute(null);
        page.ShowStorage(volumes);
        Assert.Equal(4, page.VisibleStorage.Count);

        page.Inventory.Show(Switch());
        page.Inventory.HideSensors = false;
        page.Inventory.ToggleCommand.Execute(page.Inventory.Rows[1]);
        page.Inventory.Show(Switch());
        Assert.Equal(["Chassis", "CPU", "Fan"], page.Inventory.Rows.Select(r => r.Name));
        Assert.False(page.Inventory.HideSensors);
        Assert.Equal("Expand CPU", page.Inventory.Rows[1].ToggleName);
    }

    [Fact]
    public void A_bar_says_what_its_colour_means()
    {
        Assert.Equal("/var, 86%, warning", new StorageItemViewModel(Volume("/var", 86)).AccessibleName);
        Assert.Equal("/var, 20%", new StorageItemViewModel(Volume("/var", 20)).AccessibleName);
        Assert.Equal("/var, no reading", new StorageItemViewModel(Volume("/var", null)).AccessibleName);
    }

    [Fact]
    public void Inventory_leaves_out_sensors_and_ports_until_asked()
    {
        var inventory = Page().Inventory;
        inventory.Show(Switch());

        Assert.Equal(["Chassis", "CPU", "Fan"], inventory.Rows.Select(r => r.Name));
        Assert.False(inventory.Rows[1].HasVisibleChildren);
        Assert.Equal("6 entries · 2 sensors · 1 chassis · 1 CPU · 1 fan · 1 port", inventory.SummaryText);

        inventory.HideSensors = false;
        Assert.Equal(["Chassis", "CPU", "Temp 1", "Temp 2", "Fan"], inventory.Rows.Select(r => r.Name));

        inventory.HidePorts = false;
        Assert.Equal(6, inventory.Rows.Count);
    }

    [Fact]
    public void A_search_says_when_hidden_entries_were_not_searched()
    {
        var inventory = Page().Inventory;
        inventory.Show(Switch());

        inventory.SearchText = "temp";
        Assert.Empty(inventory.Rows);
        Assert.Equal("Nothing shown matches your search. Turn off Hide ports or Hide sensors to search those too.", inventory.EmptyMessageText);

        inventory.HideSensors = false;
        Assert.Equal(["Chassis", "CPU", "Temp 1", "Temp 2"], inventory.Rows.Select(r => r.Name));
    }

    [Fact]
    public void Hiding_sensors_keeps_one_that_holds_other_hardware()
    {
        var inventory = Page().Inventory;
        inventory.Show([Entry(1, 0, "chassis", "Chassis"), Entry(2, 1, "sensor", "Probe"), Entry(3, 2, "module", "Module")]);

        Assert.Equal(["Chassis", "Probe", "Module"], inventory.Rows.Select(r => r.Name));
    }

    private static IReadOnlyList<InventoryEntry> Switch() =>
    [
        Entry(1, 0, "chassis", "Chassis"),
        Entry(2, 1, "cpu", "CPU"),
        Entry(3, 2, "sensor", "Temp 1"),
        Entry(4, 2, "sensor", "Temp 2"),
        Entry(5, 1, "fan", "Fan"),
        Entry(6, 1, "port", "Te1/1/1"),
    ];

    private static InventoryEntry Entry(int index, int parent, string kind, string name) =>
        new() { Id = index, Index = index, ContainedIn = parent, ParentRelPos = index, Class = kind, Name = name };

    private static StorageVolume Volume(string name, double? percent, double? limit = null) =>
        new() { Description = name, UsagePercent = percent, WarningPercent = limit };

    private static DeviceDetailViewModel Page() =>
        DeviceEditAndDeleteTests.CreateDeviceDetail(new Device { DeviceId = 7, Hostname = "sw-01.example.net" }).ViewModel;
}
