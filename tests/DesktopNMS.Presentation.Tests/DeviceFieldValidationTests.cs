using System.ComponentModel;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>What Add device, Bulk add and Edit check before asking LibreNMS, and when they say so (#43).</summary>
public sealed class DeviceFieldValidationTests
{
    [Theory]
    [InlineData("switch1.example.net", true)]
    [InlineData(" 192.0.2.10 ", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("", false)]
    [InlineData("core sw 01", false)]
    [InlineData("https://switch1.example.net", false)]
    [InlineData("-switch", false)]
    public void Hostnames_follow_LibreNMSs_own_check(string value, bool valid)
        => Assert.Equal(valid, DeviceFieldRules.Hostname(value) is null);

    [Fact]
    public void A_hostname_has_to_fit_its_column()
    {
        var label = new string('a', 42);
        Assert.Null(DeviceFieldRules.Hostname($"{label}.{label}.{label[..40]}aa"));
        Assert.Equal("Use 128 characters or fewer.", DeviceFieldRules.Hostname($"{label}.{label}.{label}a"));
    }

    [Theory]
    [InlineData("", true, null)]
    [InlineData("1", true, 1)]
    [InlineData(" 65535 ", true, 65535)]
    [InlineData("0", false, null)]
    [InlineData("65536", false, null)]
    [InlineData("-1", false, null)]
    [InlineData("snmp", false, null)]
    public void Ports_are_blank_or_1_to_65535(string value, bool valid, int? parsed)
    {
        Assert.Equal(valid, DeviceFieldRules.Port(value) is null);
        Assert.Equal(parsed, DeviceFieldRules.ParsePort(value));
    }

    [Fact]
    public void Nothing_is_marked_until_a_changed_field_is_left()
    {
        var (vm, _) = Add();

        vm.Errors.Leave(nameof(vm.Hostname));
        Assert.Null(Shown(vm, nameof(vm.Hostname)));

        vm.Hostname = "core sw";
        Assert.Null(Shown(vm, nameof(vm.Hostname)));

        vm.Errors.Leave(nameof(vm.Hostname));
        Assert.NotNull(Shown(vm, nameof(vm.Hostname)));

        // Right again: cleared at once, and not marked again while retyping.
        vm.Hostname = "core-sw";
        Assert.Null(Shown(vm, nameof(vm.Hostname)));
        vm.Hostname = "core-sw ,";
        Assert.Null(Shown(vm, nameof(vm.Hostname)));
    }

    [Fact]
    public void Add_marks_everything_at_once_and_sends_nothing()
    {
        var (vm, sent) = Add();
        vm.Options.IsSnmpV3 = true;
        vm.Options.AuthName = "librenms";
        vm.Options.Port = "70000";
        var corrections = 0;
        vm.NeedsCorrection += (_, _) => corrections++;

        Assert.True(vm.AddCommand.CanExecute(null));
        vm.AddCommand.Execute(null);

        Assert.Equal("Enter a hostname or an IP address.", Shown(vm, nameof(vm.Hostname)));
        Assert.Equal("Needed for authPriv.", Shown(vm.Options, nameof(vm.Options.AuthPass)));
        Assert.Equal("Needed for authPriv.", Shown(vm.Options, nameof(vm.Options.CryptoPass)));
        Assert.Equal("Enter a number from 1 to 65535.", Shown(vm.Options, nameof(vm.Options.Port)));
        Assert.Equal(1, corrections);
        Assert.Empty(sent);

        // Choosing a level that needs no privacy password clears its error.
        vm.Options.AuthLevel = "authNoPriv";
        Assert.Null(Shown(vm.Options, nameof(vm.Options.CryptoPass)));
        Assert.NotNull(Shown(vm.Options, nameof(vm.Options.AuthPass)));

        // So does a kind of SNMP that doesn't use the fields at all.
        vm.Options.IsPingOnly = true;
        Assert.Null(Shown(vm.Options, nameof(vm.Options.AuthPass)));
        Assert.Null(Shown(vm.Options, nameof(vm.Options.Port)));
    }

    [Fact]
    public void Add_sends_the_port_matching_and_algorithms_chosen()
    {
        var (vm, sent) = Add();
        vm.Hostname = "switch1.example.net";
        vm.Options.IsSnmpV3 = true;
        vm.Options.AuthName = "librenms";
        vm.Options.AuthPass = "auth-password";
        vm.Options.CryptoPass = "privacy-password";
        vm.Options.AuthAlgo = "SHA-256";
        vm.Options.CryptoAlgo = "AES-256";
        vm.Options.PortAssociationMode = "ifName";

        vm.AddCommand.Execute(null);

        var request = Assert.Single(sent);
        Assert.Equal(("SHA-256", "AES-256", "ifName"), (request.AuthAlgo, request.CryptoAlgo, request.PortAssociationMode));
    }

    /// <summary>A level or algorithm alone would stop LibreNMS trying its configured credentials, as the dialog promises.</summary>
    [Fact]
    public void Blank_v3_credentials_and_server_defaults_are_left_out()
    {
        var (vm, sent) = Add();
        vm.Hostname = "switch1.example.net";
        vm.Options.IsSnmpV3 = true;

        vm.AddCommand.Execute(null);

        var request = Assert.Single(sent);
        Assert.Equal("v3", request.SnmpVersion);
        Assert.Null(request.AuthLevel);
        Assert.Null(request.AuthAlgo);
        Assert.Null(request.CryptoAlgo);
        Assert.Null(request.PortAssociationMode);
    }

    [Theory]
    [InlineData(false, nameof(DeviceAddOptionsViewModel.Community))]
    [InlineData(true, nameof(DeviceAddOptionsViewModel.AuthName))]
    public void Force_add_asks_for_credentials_beside_the_field(bool v3, string field)
    {
        var (vm, sent) = Add();
        vm.Hostname = "switch1.example.net";
        vm.Options.IsSnmpV3 = v3;
        vm.Options.ForceAdd = true;

        vm.AddCommand.Execute(null);

        Assert.StartsWith("Force add needs", Shown(vm.Options, field));
        Assert.Empty(sent);

        vm.Options.ForceAdd = false;
        Assert.Null(Shown(vm.Options, field));
    }

    [Fact]
    public void Bulk_add_checks_the_shared_settings_first_but_leaves_credentials_to_the_rows()
    {
        var sent = new List<AddDeviceRequest>();
        var vm = new BulkAddDevicesViewModel(Client(sent), DeviceEditAndDeleteTests.Proxy<IWindowService>(), NullLogger<BulkAddDevicesViewModel>.Instance)
        {
            PasteText = "switch1.example.net",
        };
        vm.Options.IsSnmpV3 = true;
        vm.Options.AuthName = "librenms";
        vm.Options.PortAssociationMode = "ifAlias";
        vm.Options.Port = "0";

        vm.AddCommand.Execute(null);
        Assert.NotNull(Shown(vm.Options, nameof(vm.Options.Port)));
        Assert.Null(Shown(vm.Options, nameof(vm.Options.AuthPass)));
        Assert.Empty(sent);

        vm.Options.Port = "1161";
        vm.AddCommand.Execute(null);
        Assert.Equal((1161, "ifAlias"), (Assert.Single(sent).Port, sent[0].PortAssociationMode));
    }

    [Fact]
    public void Edit_wont_save_a_blank_hostname_or_incomplete_credentials()
    {
        var (vm, updates) = Edit();
        var corrections = 0;
        vm.EditNeedsCorrection += (_, _) => corrections++;

        vm.EditHostname = "";
        vm.EditChangeSnmp = true;
        vm.EditPort = "99999";
        Assert.Equal("Hostname and 1 more changed", vm.EditChangesSummary);
        vm.SaveEditCommand.Execute(null);

        Assert.NotNull(Shown(vm, nameof(vm.EditHostname)));
        Assert.NotNull(Shown(vm, nameof(vm.EditCommunity)));
        Assert.NotNull(Shown(vm, nameof(vm.EditPort)));
        Assert.Equal(1, corrections);
        Assert.Empty(updates);

        // Not changing SNMP after all leaves only the hostname to put right.
        vm.EditChangeSnmp = false;
        Assert.Null(Shown(vm, nameof(vm.EditCommunity)));
        Assert.NotNull(Shown(vm, nameof(vm.EditHostname)));

        vm.DiscardEditCommand.Execute(null);
        Assert.False(vm.Errors.Any);
    }

    [Fact]
    public void Edit_accepts_what_LibreNMS_already_has_and_clears_the_type_with_a_blank()
    {
        var (vm, updates) = Edit(hostname: "odd name");

        vm.EditType = "";
        vm.SaveEditCommand.Execute(null);

        Assert.False(vm.Errors.Any);
        Assert.Equal("", Assert.Single(updates)["type"]);
    }

    [Fact]
    public void Edit_checks_column_sizes()
    {
        var (vm, updates) = Edit();

        vm.EditType = new string('x', DeviceFieldRules.MaxType + 1);
        vm.EditLocation = new string('x', DeviceFieldRules.MaxLocation + 1);
        vm.SaveEditCommand.Execute(null);

        Assert.Equal("Use 20 characters or fewer.", Shown(vm, nameof(vm.EditType)));
        Assert.Equal("Use 255 characters or fewer.", Shown(vm, nameof(vm.EditLocation)));
        Assert.Empty(updates);
    }

    private static string? Shown(INotifyDataErrorInfo form, string field) => form.GetErrors(field).Cast<string>().SingleOrDefault();

    private static (AddDeviceViewModel, List<AddDeviceRequest>) Add()
    {
        var sent = new List<AddDeviceRequest>();
        return (new AddDeviceViewModel(Client(sent), DeviceEditAndDeleteTests.Proxy<IWindowService>(), NullLogger<AddDeviceViewModel>.Instance), sent);
    }

    private static ILibreNmsClient Client(List<AddDeviceRequest> sent)
    {
        var devices = DeviceEditAndDeleteTests.Proxy<IDevicesApi>((method, args) =>
        {
            if (method.Name == nameof(IDevicesApi.AddAsync))
            {
                sent.Add((AddDeviceRequest)args![0]!);
                return Task.FromResult(new AddDeviceResult("Added", 1));
            }

            return method.Name == nameof(IDevicesApi.ListAsync) ? Task.FromResult<IReadOnlyList<Device>>([]) : null;
        });
        var groups = DeviceEditAndDeleteTests.Proxy<IPollerGroupsApi>((_, _) => Task.FromResult<IReadOnlyList<PollerGroup>>([]));
        var locations = DeviceEditAndDeleteTests.Proxy<ILocationsApi>((_, _) => Task.FromResult<IReadOnlyList<Location>>([]));
        return DeviceEditAndDeleteTests.Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Devices" => devices,
            "get_PollerGroups" => groups,
            "get_Locations" => locations,
            _ => null,
        });
    }

    private static (DeviceDetailViewModel, List<IReadOnlyDictionary<string, string?>>) Edit(string hostname = "switch1.example.net")
    {
        var updates = new List<IReadOnlyDictionary<string, string?>>();
        var device = new Device { DeviceId = 42, Hostname = hostname, Type = "network", Location = "London" };
        var (vm, _, _) = DeviceEditAndDeleteTests.CreateDeviceDetail(device, onUpdate: updates.Add);
        vm.SelectEditCommand.Execute(null);
        return (vm, updates);
    }
}
