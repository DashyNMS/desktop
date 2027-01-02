using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Diagnostics;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Covers the device edit safety improvements from #668: typed delete
/// confirmation, unsaved-change tracking and summary, and discarding edits.
/// </summary>
public sealed class DeviceEditAndDeleteTests
{
    [Fact]
    public void A_ports_new_description_shows_in_its_row_and_above_its_graphs()
    {
        var asked = new List<string>();
        PortDescriptionEdit? answer = new("Link to core");
        var (vm, _, _) = CreateDeviceDetail(new Device { DeviceId = 1, Hostname = "sw-a" }, onDescribePort: port =>
        {
            asked.Add(port);
            return answer;
        });
        using var _ = vm;
        vm.Ports.ReplaceAll(PortItemViewModel.ForDevice([new Port { PortId = 7, DeviceId = 1, IfName = "Gi1", IfAlias = "uplink" }, new Port { PortId = 8, DeviceId = 1, IfName = "Gi2", IfAlias = "link 2" }],
            new Dictionary<int, NetworkLink>(), new Dictionary<int, IReadOnlyList<DeviceIpAddress>>(), new Dictionary<int, NeighbourMatch>(), _ => { }));
        var (row, other) = (vm.Ports[0], vm.Ports[1]);
        vm.SelectedPort = row;
        Assert.Equal(" - uplink", vm.PortGraphs.Subtitle);
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal(["7 Gi1 sw-a"], asked);
        Assert.Equal(("Link to core", " - Link to core"), (row.SecondaryName, vm.PortGraphs.Subtitle));
        Assert.Contains(nameof(row.CardAutomationName), changed);

        // One that no longer matches the search goes, but stays the picked one: the
        // grid picks another row by itself, and the pencil mustn't move to that.
        vm.PortSearchText = "link";
        Assert.Equal(2, vm.PortsView.Count);
        vm.PortsView.CollectionChanged += (_, _) => vm.PortSelection.Row = other;
        answer = new("Spare");
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal([other], vm.PortsView.OfType<PortItemViewModel>());
        Assert.Equal((row, null, " - Spare"), (vm.SelectedPort, vm.PortSelection.Row, vm.PortGraphs.Subtitle));
        vm.PortSearchText = string.Empty;
        Assert.Same(row, vm.PortSelection.Row);

        answer = new((string?)null);
        vm.PortGraphs.EditDescriptionCommand.Execute(null);
        Assert.Equal((null, false, string.Empty), (row.SecondaryName, row.HasSecondaryName, vm.PortGraphs.Subtitle));
    }

    [Fact]
    public void ConfirmDialogViewModel_without_required_text_allows_confirm_immediately()
    {
        var vm = new ConfirmDialogViewModel("Confirm", "Proceed?", false, string.Empty, confirmLabel: "Continue");

        Assert.False(vm.RequiresTypedConfirmation);
        Assert.True(vm.CanConfirm);
        Assert.True(vm.ConfirmCommand.CanExecute(null));
        Assert.True(vm.IsConfirmDefault);
        Assert.False(vm.IsCancelDefault);
    }

    [Fact]
    public void ConfirmDialogViewModel_with_required_text_stays_disabled_until_exact_match()
    {
        var vm = new ConfirmDialogViewModel(
            "Delete access-sw-14.example.net?",
            "This permanently removes the device, its history and all graphs from LibreNMS. It can't be undone.",
            showDontAskAgain: false,
            dontAskAgainLabel: string.Empty,
            confirmLabel: "Delete device")
        {
            IsDestructive = true,
            RequiredConfirmationText = "access-sw-14.example.net",
            ConfirmationPrompt = "Type the device name to confirm",
        };

        var canExecuteNotifications = 0;
        vm.ConfirmCommand.CanExecuteChanged += (_, _) => canExecuteNotifications++;

        Assert.True(vm.RequiresTypedConfirmation);
        Assert.False(vm.CanConfirm);
        Assert.False(vm.ConfirmCommand.CanExecute(null));
        Assert.False(vm.IsConfirmDefault);
        Assert.False(vm.IsCancelDefault);

        // Partial text stays disabled.
        vm.ConfirmationInput = "access-sw-14";
        Assert.False(vm.CanConfirm);
        Assert.False(vm.ConfirmCommand.CanExecute(null));

        // Case mismatch stays disabled.
        vm.ConfirmationInput = "ACCESS-SW-14.EXAMPLE.NET";
        Assert.False(vm.CanConfirm);
        Assert.False(vm.ConfirmCommand.CanExecute(null));

        // Exact match enables confirmation and unlocks Enter (IsConfirmDefault).
        vm.ConfirmationInput = "access-sw-14.example.net";
        Assert.True(vm.CanConfirm);
        Assert.True(vm.IsConfirmDefault);
        Assert.True(vm.ConfirmCommand.CanExecute(null));
        Assert.True(canExecuteNotifications >= 3);

        // Surrounding whitespace from copy-paste is tolerated.
        vm.ConfirmationInput = "  access-sw-14.example.net  ";
        Assert.True(vm.CanConfirm);

        var closedConfirmed = false;
        vm.RequestClose += (_, confirmed) => closedConfirmed = confirmed;
        vm.ConfirmCommand.Execute(null);
        Assert.True(closedConfirmed);
    }

    [Fact]
    public void Edit_tracks_unsaved_changes_summary_and_discards_cleanly()
    {
        var device = SampleDevice();
        var (vm, _, _) = CreateDeviceDetail(device);

        vm.SelectEditCommand.Execute(null);

        Assert.False(vm.HasUnsavedEditChanges);
        Assert.Equal(string.Empty, vm.EditChangesSummary);
        Assert.False(vm.SaveEditCommand.CanExecute(null));
        Assert.False(vm.DiscardEditCommand.CanExecute(null));
        Assert.True(vm.ShowEditCleanState);

        // Single field change.
        vm.EditDisplayName = "Core Switch North";
        Assert.True(vm.HasUnsavedEditChanges);
        Assert.Equal("Display name changed", vm.EditChangesSummary);
        Assert.True(vm.SaveEditCommand.CanExecute(null));
        Assert.True(vm.DiscardEditCommand.CanExecute(null));
        Assert.False(vm.ShowEditCleanState);

        // Multiple field changes.
        vm.EditDisabled = true;
        Assert.Equal("Display name and 1 more changed", vm.EditChangesSummary);
        Assert.Contains("Display name", vm.EditChangesTooltip);
        Assert.Contains("Disabled", vm.EditChangesTooltip);

        // Discard restores every draft field and clears dirty state.
        vm.DiscardEditCommand.Execute(null);
        Assert.Equal(string.Empty, vm.EditDisplayName);
        Assert.False(vm.EditDisabled);
        Assert.False(vm.HasUnsavedEditChanges);
        Assert.Equal(string.Empty, vm.EditChangesSummary);
        Assert.False(vm.SaveEditCommand.CanExecute(null));
        Assert.False(vm.DiscardEditCommand.CanExecute(null));
    }

    [Fact]
    public async Task Delete_requires_typed_device_name_and_aborts_when_cancelled()
    {
        var device = SampleDevice();
        var deleteCalled = false;
        string? promptedTitle = null;
        string? promptedRequiredText = null;
        string? promptedMessage = null;

        var (vm, _, _) = CreateDeviceDetail(
            device,
            onConfirmTyped: (title, message, _, requiredText, _) =>
            {
                promptedTitle = title;
                promptedMessage = message;
                promptedRequiredText = requiredText;
                return false;
            },
            onDelete: () => deleteCalled = true);

        vm.DeleteCommand.Execute(null);
        await Task.Delay(50);

        Assert.Equal("Delete access-sw-14.example.net?", promptedTitle);
        Assert.Equal("access-sw-14.example.net", promptedRequiredText);
        Assert.Contains("history", promptedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("graphs", promptedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(deleteCalled);
    }

    [Fact]
    public async Task Delete_calls_api_and_closes_window_once_typed_confirmation_succeeds()
    {
        var device = SampleDevice();
        var deleted = new TaskCompletionSource<bool>();
        var closedDeviceId = 0;

        var (vm, _, _) = CreateDeviceDetail(
            device,
            onConfirmTyped: (_, _, _, _, _) => true,
            onDelete: () => deleted.TrySetResult(true),
            onCloseDeviceDetail: id => closedDeviceId = id);

        vm.DeleteCommand.Execute(null);
        Assert.True(await deleted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);

        Assert.Equal(device.DeviceId, closedDeviceId);
    }

    private static Device SampleDevice() => new()
    {
        DeviceId = 42,
        Hostname = "198.51.100.14",
        SysName = "access-sw-14.example.net",
        Display = "access-sw-14.example.net",
        DisplayTemplate = string.Empty,
        Type = "network",
        Location = "Branch-North",
        Contact = "noc@example.net",
        PollerGroup = 0,
    };

    internal static (DeviceDetailViewModel ViewModel, IWindowService Windows, ILibreNmsClient Client) CreateDeviceDetail(
        Device device,
        Func<string, string, string, string, string, bool>? onConfirmTyped = null,
        Action? onDelete = null,
        Action<int>? onCloseDeviceDetail = null,
        bool answersPolls = true,
        IDependencies? dependencies = null,
        IUnimusApi? unimus = null,
        IUnimusDeviceResolver? unimusDevices = null,
        Action<IReadOnlyDictionary<string, string?>>? onUpdate = null,
        Func<string, PortDescriptionEdit?>? onDescribePort = null)
    {
        var devicesApi = Proxy<IDevicesApi>((method, args) => method.Name switch
        {
            nameof(IDevicesApi.UpdateFieldsAsync) => Update((IReadOnlyDictionary<string, string?>)args![1]!),
            nameof(IDevicesApi.DeleteAsync) => DeleteTask(),
            nameof(IDevicesApi.ListAsync) => !answersPolls ? new TaskCompletionSource<IReadOnlyList<Device>>().Task : Task.FromResult<IReadOnlyList<Device>>([device]),
            _ => null,
        });

        Task Update(IReadOnlyDictionary<string, string?> fields)
        {
            onUpdate?.Invoke(fields);
            return Task.CompletedTask;
        }

        Task<string> DeleteTask()
        {
            onDelete?.Invoke();
            return Task.FromResult("Deleted");
        }

        var pollerGroupsApi = Proxy<IPollerGroupsApi>((method, _) =>
            method.Name == nameof(IPollerGroupsApi.ListAsync)
                ? Task.FromResult<IReadOnlyList<PollerGroup>>([])
                : null);

        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Devices" => devicesApi,
            "get_PollerGroups" => pollerGroupsApi,
            _ => null,
        });

        var settings = new Settings();
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            nameof(IDeviceCache.Get) => device,
            "get_All" => new[] { device },
            _ => null,
        });

        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);

        var windows = Proxy<IWindowService>((method, args) => method.Name switch
        {
            nameof(IWindowService.ConfirmTyped) => onConfirmTyped?.Invoke(
                (string)args![0]!, (string)args[1]!, (string)args[2]!, (string)args[3]!, (string)args[4]!) ?? false,
            nameof(IWindowService.CloseDeviceDetail) => InvokeClose((int)args![0]!),
            nameof(IWindowService.ShowEditPortDescriptionDialog) => onDescribePort?.Invoke(string.Join(' ', args!)),
            _ => null,
        });

        object? InvokeClose(int id)
        {
            onCloseDeviceDetail?.Invoke(id);
            return null;
        }

        var activity = Proxy<IAppActivity>();
        var alertMonitor = new AlertMonitor(client, session, settings, Proxy<INotificationStateStore>(), cache, NullLogger<AlertMonitor>.Instance);
        var deviceMonitor = new DeviceMonitor(client, session, settings, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        var sensorMonitor = CreateSensorMonitor(client, session, settings, cache, alertMonitor, activity);

        var vm = new DeviceDetailViewModel(
            device.DeviceId,
            deviceMonitor,
            sensorMonitor,
            alertMonitor,
            cache,
            client,
            Proxy<IAlertRuleCache>(),
            session,
            settings,
            windows,
            unimus ?? Proxy<IUnimusApi>(),
            unimusDevices ?? Proxy<IUnimusDeviceResolver>(),
            Proxy<IGraylogApi>(),
            Proxy<IFleetLinks>(),
            NullLogger<DeviceDetailViewModel>.Instance,
            Proxy<IAppMetrics>(),
            dependencies: dependencies);

        return (vm, windows, client);
    }

    private static SensorMonitor CreateSensorMonitor(
        ILibreNmsClient client,
        ISessionService session,
        ISettingsStore settings,
        IDeviceCache cache,
        AlertMonitor alertMonitor,
        IAppActivity activity)
    {
        var ctor = typeof(SensorMonitor).GetConstructors().OrderBy(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var pt = p.ParameterType;
            if (pt.IsInstanceOfType(client)) return (object?)client;
            if (pt.IsInstanceOfType(session)) return session;
            if (pt.IsInstanceOfType(settings)) return settings;
            if (pt.IsInstanceOfType(cache)) return cache;
            if (pt.IsInstanceOfType(alertMonitor)) return alertMonitor;
            if (pt.IsInstanceOfType(activity)) return activity;
            if (pt == typeof(Microsoft.Extensions.Logging.ILogger<SensorMonitor>)) return NullLogger<SensorMonitor>.Instance;
            if (pt.IsInterface)
            {
                return typeof(DeviceEditAndDeleteTests).GetMethod(nameof(Proxy), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(pt)
                    .Invoke(null, [null])!;
            }

            return pt.IsValueType ? Activator.CreateInstance(pt) : null;
        }).ToArray();

        return (SensorMonitor)ctor.Invoke(args);
    }

    internal static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            if (Handler?.Invoke(targetMethod, args) is { } result) return result;
            var t = targetMethod.ReturnType;
            if (t == typeof(Task)) return Task.CompletedTask;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = t.GetGenericArguments()[0];
                var defaultValue = inner.IsValueType ? Activator.CreateInstance(inner) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [defaultValue]);
            }

            return t.IsValueType && t != typeof(void) ? Activator.CreateInstance(t) : null;
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings)
        {
            Current = settings;
            Save();
        }
    }
}
