using System.Diagnostics;
using System.Net;
using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Changing and clearing a port's description (#839).</summary>
public sealed class EditPortDescriptionTests
{
    private readonly List<string> _sent = [];
    private readonly List<string> _asked = [];
    private Task<PortDescription> _current = Task.FromResult(new PortDescription("core uplink", false));
    private LibreNmsApiException? _saveError;
    private Task<IReadOnlyList<NetworkLink>> _links = Task.FromResult<IReadOnlyList<NetworkLink>>([]);
    private TaskCompletionSource? _saving;
    private PortDescriptionEdit? _answer;
    private Action? _whileOpen;

    [Fact]
    public void The_description_is_read_before_it_can_be_edited()
    {
        var reading = new TaskCompletionSource<PortDescription>();
        _current = reading.Task;
        var vm = Editor();
        var loaded = 0;
        vm.Loaded += (_, _) => loaded++;

        vm.LoadCommand.Execute(null);
        Assert.Equal((true, false, "Loading…"), (vm.IsLoading, vm.CanEdit, vm.ProgressText));
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.HasUnsavedChanges);

        reading.SetResult(new PortDescription("core uplink", false));
        Assert.Equal((false, true, "", "core uplink", 1), (vm.IsLoading, vm.CanEdit, vm.ProgressText, vm.Description, loaded));
        Assert.Equal("Gi1 on sw-a", vm.PortText);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.IsAwaitingPoll);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_port_without_one_starts_empty_and_says_if_it_was_just_cleared(bool awaiting)
    {
        _current = Task.FromResult(new PortDescription(null, awaiting));
        var vm = Editor();
        vm.LoadCommand.Execute(null);

        Assert.Equal((string.Empty, awaiting, true), (vm.Description, vm.IsAwaitingPoll, vm.CanEdit));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "This action is unauthorized.", "isn't allowed")]
    [InlineData(HttpStatusCode.BadRequest, "Invalid port ID.", "can't find this port")]
    [InlineData(HttpStatusCode.NotFound, "This API route doesn't exist.", "Updating LibreNMS")]
    [InlineData(HttpStatusCode.InternalServerError, "Server Error", "Server Error")]
    public void A_description_that_cant_be_read_cant_be_saved_over_and_can_be_tried_again(HttpStatusCode status, string message, string shown)
    {
        _current = Task.FromException<PortDescription>(new LibreNmsApiException("x", status, message));
        var vm = Editor();
        vm.LoadCommand.Execute(null);

        Assert.Contains(shown, vm.ErrorMessage);
        Assert.Equal((false, true), (vm.CanEdit, vm.CanRetry));
        Assert.False(vm.SaveCommand.CanExecute(null));

        _current = Task.FromResult(new PortDescription("core uplink", false));
        vm.LoadCommand.Execute(null);
        Assert.Equal((true, false, false), (vm.CanEdit, vm.CanRetry, vm.HasError));
    }

    [Theory]
    [InlineData("  Link to core ", "set 7 Link to core", "Link to core")]
    [InlineData("  ", "clear 7", null)]
    public void Saving_sets_it_and_an_empty_one_clears_it(string typed, string sent, string? now)
    {
        var (vm, finished) = Loaded();
        vm.Description = typed;
        Assert.True(vm.HasUnsavedChanges);

        vm.SaveCommand.Execute(null);

        Assert.Equal([sent], _sent);
        Assert.Equal([new PortDescriptionEdit(now)], finished);
    }

    /// <summary>Sending it back would stop LibreNMS updating it from the device.</summary>
    [Fact]
    public void Saving_without_a_change_sends_nothing()
    {
        var (vm, finished) = Loaded();

        vm.SaveCommand.Execute(null);

        Assert.Empty(_sent);
        Assert.Equal([null], finished);
    }

    [Theory]
    [InlineData("0", "can't store \"0\"")]
    [InlineData(" repoll ", "can't store \"repoll\"")]
    [InlineData(null, "Use 255 characters or fewer.")]
    public void What_LibreNMS_cant_store_is_pointed_out(string? typed, string error)
    {
        var (vm, finished) = Loaded();
        var invalid = 0;
        vm.Invalid += (_, _) => invalid++;
        vm.Description = typed ?? new string('x', 256);

        vm.SaveCommand.Execute(null);

        Assert.Equal(1, invalid);
        Assert.Contains(error, Assert.Single(vm.Errors.Get(nameof(vm.Description)).Cast<string>()));
        Assert.Empty(_sent);
        Assert.Empty(finished);
    }

    [Fact]
    public void A_refused_save_keeps_what_was_typed_and_says_why()
    {
        var (vm, finished) = Loaded();
        vm.Description = "new";
        _saveError = new LibreNmsApiException("LibreNMS's API only lets admins change port descriptions.", HttpStatusCode.Forbidden) { IsAdminOnlyInApi = true };

        vm.SaveCommand.Execute(null);

        Assert.Contains("only lets admins", vm.ErrorMessage);
        Assert.Equal(("new", true, true, false), (vm.Description, vm.CanEdit, vm.HasUnsavedChanges, vm.CanRetry));
        Assert.Empty(finished);
    }

    [Fact]
    public void Nothing_can_be_typed_during_a_save()
    {
        var (vm, finished) = Loaded();
        vm.Description = "new";
        _saving = new TaskCompletionSource();

        vm.SaveCommand.Execute(null);
        Assert.Equal((true, false, "Saving…"), (vm.IsSaving, vm.CanEdit, vm.ProgressText));
        Assert.Empty(finished);

        _saving.SetResult();
        Assert.Single(finished);
    }

    [Fact]
    public void All_ports_shows_the_new_description_at_once_even_after_a_refresh_meanwhile()
    {
        var ports = new List<Port> { Port() };
        var vm = new FleetPortsViewModel(Client(() => [.. ports]), Session(), Settings(), Proxy<IDeviceCache>((_, _) => null), Proxy<IDeviceGroupMembershipService>((method, _) => method.Name switch { "get_GroupNames" => Array.Empty<string>(), "get_HasLoaded" => false, _ => null }),
            Windows(), Proxy<IFleetLinks>((_, _) => _links), NullLogger<FleetPortsViewModel>.Instance);
        vm.OnShown();
        vm.Selected = vm.Ports.Single();
        Assert.True(vm.PortGraphs.CanEditDescription);

        _answer = new("Link to core");
        _whileOpen = () =>
        {
            ports[0] = Port();
            vm.RefreshCommand.Execute(null);
        };
        vm.PortGraphs.EditDescriptionCommand.Execute(null);

        Assert.Equal(["7 Gi1 sw-a"], _asked);
        Assert.Equal("Link to core", vm.Ports.Single().Description);
        Assert.Equal(" on sw-a · Link to core", vm.PortGraphs.Subtitle);

        _whileOpen = null;
        _answer = new((string?)null);
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal((string.Empty, " on sw-a"), (vm.Ports.Single().Description, vm.PortGraphs.Subtitle));

        // A refresh that read the ports before the change finishes after it, with the old text.
        var slow = new TaskCompletionSource<IReadOnlyList<NetworkLink>>();
        _links = slow.Task;
        ports[0] = Port();
        vm.RefreshCommand.Execute(null);
        Assert.True(vm.IsBusy);
        _answer = new("Spare");
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        slow.SetResult([]);
        Assert.False(vm.IsBusy);
        Assert.Equal(("Spare", " on sw-a · Spare"), (vm.Ports.Single().Description, vm.PortGraphs.Subtitle));

        // The next one shows what LibreNMS has, whatever was changed before.
        ports[0] = Port();
        vm.RefreshCommand.Execute(null);
        Assert.Equal("core uplink", vm.Ports.Single().Description);

        // One that no longer matches the search goes.
        vm.SearchText = "uplink";
        Assert.Equal(1, vm.PortsView.Count);
        _answer = new("Spare");
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal(0, vm.PortsView.Count);
        vm.SearchText = string.Empty;
        _answer = new("core uplink");
        vm.PortGraphs.EditDescriptionCommand.Execute(null);

        // Cancelled.
        _answer = null;
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal(" on sw-a · core uplink", vm.PortGraphs.Subtitle);
    }

    [Fact]
    public void Neighbours_shows_it_on_every_neighbour_on_the_port()
    {
        var port = Port();
        Neighbour On(string name, int portId) => new(name, null, null, null, "lldp", 1, portId, null, true);
        var snapshot = new NeighbourSnapshot([On("phone", 7), On("pc", 7), On("ap", 99)], new Dictionary<int, Port> { [7] = port }, new Dictionary<string, string>(), DateTimeOffset.Now);
        using var vm = new NeighboursViewModel(Proxy<INeighbourDirectory>((_, _) => Task.FromResult(snapshot)), Client(() => []), Session(), Settings(),
            Proxy<IDeviceCache>((_, _) => null), Windows(), NullLogger<NeighboursViewModel>.Instance);
        vm.OnShown();

        // LibreNMS doesn't know the access point's port, so there's nothing to describe.
        vm.SelectedItem = vm.Items.Single(i => i.Name == "ap");
        Assert.False(vm.PortGraphs.CanEditDescription);

        vm.SelectedItem = vm.Items.Single(i => i.Name == "phone");
        Assert.True(vm.PortGraphs.CanEditDescription);
        _answer = new("Desk 4");
        vm.PortGraphs.EditDescriptionCommand.Execute(null);

        Assert.Equal(["Desk 4", "Desk 4"], vm.Items.Where(i => i.Name != "ap").Select(i => i.PortDescriptionText));
        Assert.Equal("phone", vm.SelectedItem?.Name);
        Assert.EndsWith(" · Desk 4", vm.PortGraphs.Subtitle);

        // Refresh joins a fetch the map began before the change, which read the old text.
        snapshot = snapshot with { Ports = new Dictionary<int, Port> { [7] = Port() } };
        vm.RefreshCommand.Execute(null);
        Assert.EndsWith(" · Desk 4", vm.PortGraphs.Subtitle);

        // One that began since shows what LibreNMS has.
        snapshot = snapshot with { Ports = new Dictionary<int, Port> { [7] = Port() }, FetchStarted = Stopwatch.GetTimestamp() };
        vm.RefreshCommand.Execute(null);
        Assert.EndsWith(" · core uplink", vm.PortGraphs.Subtitle);
    }

    private (EditPortDescriptionViewModel Vm, List<PortDescriptionEdit?> Finished) Loaded()
    {
        var vm = Editor();
        var finished = new List<PortDescriptionEdit?>();
        vm.Finished += (_, edit) => finished.Add(edit);
        vm.LoadCommand.Execute(null);
        return (vm, finished);
    }

    private EditPortDescriptionViewModel Editor()
    {
        var vm = new EditPortDescriptionViewModel(Client(() => []), NullLogger<EditPortDescriptionViewModel>.Instance);
        vm.Initialize(7, "Gi1", "sw-a");
        return vm;
    }

    private static Port Port() => new() { PortId = 7, DeviceId = 1, IfName = "Gi1", IfAlias = "core uplink", IfOperStatus = "up" };

    private Task Save(string what)
    {
        _sent.Add(what);
        return _saveError is { } error ? Task.FromException(error) : _saving?.Task ?? Task.CompletedTask;
    }

    private ILibreNmsClient Client(Func<IReadOnlyList<Port>> list)
    {
        var ports = Proxy<IPortsApi>((method, args) => method.Name switch
        {
            nameof(IPortsApi.GetDescriptionAsync) => _current,
            nameof(IPortsApi.SetDescriptionAsync) => Save($"set {args![0]} {args[1]}"),
            nameof(IPortsApi.ClearDescriptionAsync) => Save($"clear {args![0]}"),
            nameof(IPortsApi.ListAllStatusAsync) => Task.FromResult(list()),
            nameof(IPortsApi.GetStatisticsAsync) => Task.FromResult<PortStatistics?>(null),
            _ => null,
        });
        var devices = Proxy<IDevicesApi>((_, _) => Task.FromResult<IReadOnlyList<Device>>([new() { DeviceId = 1, Hostname = "sw-a", Status = true }]));
        var graphs = Proxy<IGraphsApi>((_, _) => throw new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Ports" => ports,
            "get_Devices" => devices,
            "get_Graphs" => graphs,
            _ => null,
        });
    }

    private IWindowService Windows() => Proxy<IWindowService>((method, args) =>
    {
        if (method.Name != nameof(IWindowService.ShowEditPortDescriptionDialog))
        {
            return null;
        }

        _asked.Add(string.Join(' ', args!));
        _whileOpen?.Invoke();
        return _answer;
    });

    private static ISessionService Session() => Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.Hostname };
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
