using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Help;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Demo;
using DesktopNMS.Services.Help;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.Help;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services;

/// <summary>
/// The Avalonia app's <see cref="IWindowService"/> (#250): the main window,
/// sign-in and the themed dialogs.
/// </summary>
public sealed class WindowService(IServiceProvider services, ILogger<WindowService> logger) : IWindowService
{
    private static readonly string[] ExternalToolSchemes = ["ssh", "telnet", "rdp", "vnc", "http", "https"];

    private MainWindow? _mainWindow;
    private HelpWindow? _helpWindow;
    private SettingsWindow? _settingsWindow;
    private SettingsViewModel? _settingsViewModel;
    private Action<SettingsViewModel>? _arrangeSettings;

    /// <summary>Raised by Exit - the app decides how to close.</summary>
    public event EventHandler? ExitRequested;

    public void AttachMainWindow(MainWindow window)
    {
        _mainWindow = window;
        AttachIntelligenceMenu(window, snapshotServer: false);
    }

    private void AttachIntelligenceMenu(Window window, bool snapshotServer)
    {
        var intelligence = services.GetRequiredService<IntelligenceViewModel>();
        var server = intelligence.ObjectServer;
        DesktopNMS.Views.Intelligence.IntelligenceObjectMenu.Attach(window, intelligence,
            () => snapshotServer ? server : intelligence.ObjectServer, () => ShowMainTab(MainTab.Intelligence));
    }

    private MainViewModel Main => services.GetRequiredService<MainViewModel>();

    // ------------------------------------------------------------ main window

    public void ShowMain()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    public void HideMain() => _mainWindow?.Hide();

    public void ShowMainTab(MainTab tab)
    {
        Main.SelectedTab = tab;
        ShowMain();
    }

    public void ShowDevicesTab()
    {
        ShowMain();
        Main.SelectDevicesTabCommand.Execute(null);
    }

    public void ShowAlertsForDevice(int deviceId, string deviceName)
    {
        Main.ShowAlertsForDevice(deviceId, deviceName);
        ShowMain();
    }

    public void ShowAlertsWithSeverity(AlertSeverity? severity)
    {
        Main.ShowAlertsWithSeverity(severity);
        ShowMain();
    }

    public void ShowDevicesFilteredByLocation(string location)
    {
        services.GetRequiredService<DeviceListViewModel>().FilterByLocationOnly(location);
        ShowDevicesTab();
    }

    public void ShowDevicesFilteredByLocations(IReadOnlyCollection<string> locations)
    {
        services.GetRequiredService<DeviceListViewModel>().FilterByLocationsOnly(locations);
        ShowDevicesTab();
    }

    public void ShowDevicesFilteredByGroup(string groupName)
    {
        services.GetRequiredService<DeviceListViewModel>().FilterByGroupOnly(groupName);
        ShowDevicesTab();
    }

    public void ShowDevicesWithState(DeviceState state)
    {
        services.GetRequiredService<DeviceListViewModel>().FilterByStateOnly(state);
        ShowDevicesTab();
    }

    public void ShowDevicesByIds(IReadOnlyCollection<int> deviceIds)
    {
        services.GetRequiredService<DeviceListViewModel>().FilterByDeviceIdsOnly(deviceIds);
        ShowDevicesTab();
    }

    public void ShowLocationsNeedingCoordinates()
    {
        Main.Locations.SearchText = string.Empty;
        Main.Locations.ShowOnlyNeedingAttention = true;
        ShowMainTab(MainTab.Locations);

        // The tab loads once; a location the map has just flagged may be newer than that.
        if (Main.Locations.RefreshCommand.CanExecute(null))
        {
            Main.Locations.RefreshCommand.Execute(null);
        }
    }

    public void ShowVulnerabilities(VulnerabilityNavigationFilter? filter = null)
    {
        ShowMain();
        Main.SelectVulnerabilitiesTabCommand.Execute(null);
        Main.Vulnerabilities?.ApplyNavigationFilter(filter);
    }

    public async Task<string?> PickJsonFileAsync(string title, string? initialPath = null)
    {
        var owner = Owner();
        if (owner?.StorageProvider is not { CanOpen: true } provider)
        {
            return null;
        }

        var options = new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("JSON files") { Patterns = ["*.json"] },
                Avalonia.Platform.Storage.FilePickerFileTypes.All,
            ],
        };

        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            try
            {
                var dir = Directory.Exists(initialPath) ? initialPath : Path.GetDirectoryName(initialPath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    options.SuggestedStartLocation = await provider.TryGetFolderFromPathAsync(new Uri(dir)).ConfigureAwait(true);
                }
            }
            catch (Exception)
            {
            }
        }

        var files = await provider.OpenFilePickerAsync(options).ConfigureAwait(true);
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public void ShowNeighbour(string viewId, string? name, string? mac = null)
    {
        ShowMain();
        Main.SelectNeighboursTabCommand.Execute(null);
        Main.Neighbours.Show(viewId, name, mac);
    }

    public void ShowNeighbour(Neighbour neighbour)
    {
        ShowMain();
        Main.SelectNeighboursTabCommand.Execute(null);
        Main.Neighbours.Show(neighbour);
    }

    public void ShowGraylogMessage(GraylogMessage message)
    {
        Main.SelectGraylogTabCommand.Execute(null);
        services.GetRequiredService<LogsViewModel>().Graylog.ShowMessage(message);
        ShowMain();
    }

    public void AddPortGraphToDashboard(int deviceId, string ifName, string graphType, string title)
        => services.GetRequiredService<IDashboardLayoutService>().AddPortGraph(deviceId, ifName, graphType, title);

    public void ShowSettingsSection(SettingsSection section)
    {
        ShowMain();
        Main.OpenSettingsAt(section);
    }

    public void ShowVulnerabilityDefinitions(string? operatingSystem = null)
    {
        // Opening Settings waits for it to close, so what to show in it goes in first.
        _arrangeSettings = settings => settings.BrowseVulnerabilityDefinitions(operatingSystem);
        ShowSettingsSection(SettingsSection.VulnerabilityDefinitions);
    }

    public void Exit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    // --------------------------------------------------------------- sign-in

    public bool ShowSignInDialog()
    {
        var window = new ConnectionWindow(services.GetRequiredService<ConnectionViewModel>());
        DesktopNMS.Infrastructure.StartupTimingObserver.Observe(window, Program.Startup, Program.Metrics,
            () => (Avalonia.Application.Current as App)?.StartupMetricsAllowed == true);
        Modal.Show(window, Owner());
        return window.Succeeded;
    }

    // --------------------------------------------------------- settings, about

    /// <summary>Settings → Server's Sign out: the main window's own, which asks first and then restarts the app.</summary>
    private void OnSignOutRequested(object? sender, EventArgs e)
        => services.GetRequiredService<MainViewModel>().SignOutCommand.Execute(null);

    public bool ShowSettingsDialog(SettingsSection? section = null)
    {
        var arrange = _arrangeSettings;
        _arrangeSettings = null;
        if (_settingsWindow is { IsVisible: true } openWindow && _settingsViewModel is { } openViewModel)
        {
            if (section is { } target)
            {
                openViewModel.NavigateToSection(target, triggerUpdateCheck: target == SettingsSection.Updates);
            }

            arrange?.Invoke(openViewModel);

            if (openWindow.WindowState == WindowState.Minimized)
            {
                openWindow.WindowState = WindowState.Normal;
            }

            openWindow.Activate();
            return false;
        }

        var viewModel = services.GetRequiredService<SettingsViewModel>();
        if (section is { } open)
        {
            viewModel.NavigateToSection(open, triggerUpdateCheck: false);
        }

        arrange?.Invoke(viewModel);

        var window = new SettingsWindow(viewModel);
        _settingsWindow = window;
        _settingsViewModel = viewModel;
        viewModel.Applied += OnSettingsApplied;
        viewModel.SignOutRequested += OnSignOutRequested;
        var session = services.GetRequiredService<ISessionService>();
        EventHandler sessionChanged = (_, _) => UiThread.Dispatcher.Post(viewModel.OnSessionStateChanged);
        session.StateChanged += sessionChanged;
        window.Closed += (_, _) =>
        {
            viewModel.Applied -= OnSettingsApplied;
            viewModel.SignOutRequested -= OnSignOutRequested;
            session.StateChanged -= sessionChanged;
            if (ReferenceEquals(_settingsWindow, window))
            {
                _settingsWindow = null;
                _settingsViewModel = null;
            }
        };
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
        return window.Saved;
    }

    private void OnSettingsApplied(object? sender, EventArgs e)
    {
        if (Main.IsConnected)
        {
            Main.RefreshAfterSettingsChange();
        }
    }

    public bool ShowWhatsNew()
    {
        if (services.GetRequiredService<DemoMode>().IsActive
            || BundledWhatsNew.ForVersion(services.GetRequiredService<IUpdateCheckService>().CurrentVersion) is not { } notes)
        {
            return false;
        }

        var window = new WhatsNewWindow { DataContext = new WhatsNewViewModel(notes, new Uri(UpdateReleases.ReleasePageUrl(notes.Version)), OpenUrl) };
        Modal.Show(window, Owner());

        // However it was closed, these notes have been seen.
        var settings = services.GetRequiredService<ISettingsStore>();
        settings.Current.WhatsNewShownVersion = notes.Version;
        settings.SaveQuietly();
        return true;
    }

    public void ShowHelp(HelpTopic topic)
    {
        // The main window, unless something modal is over it or there's no session to show.
        var blocked = _mainWindow is not { IsVisible: true } || Main.IsSigningIn || Modal.IsOpen;
        if (!blocked)
        {
            Main.OpenHelp(topic);
            ShowMain();
            return;
        }

        if (_helpWindow is not { IsVisible: true } || _helpWindow.DataContext is not HelpViewModel model)
        {
            model = new HelpViewModel(services.GetRequiredService<HelpGuideService>(), this, mayRefresh: !services.GetRequiredService<DemoMode>().IsActive);
            _helpWindow = new HelpWindow(model);
            WindowPlacementMemory.Attach(_helpWindow, services.GetRequiredService<ISettingsStore>());
        }

        model.Open(topic);
        model.OnShown();

        // No owner: closing the dialog it was opened from leaves it to be read.
        _helpWindow.Show();
        if (_helpWindow.WindowState == WindowState.Minimized)
        {
            _helpWindow.WindowState = WindowState.Normal;
        }

        _helpWindow.Activate();
    }

    public void ShowLicences()
        => Modal.Show(new LicencesWindow { DataContext = new LicencesViewModel(OpenUrl) }, Owner());

    // --------------------------------------------------------------- dialogs

    public void ShowError(string title, string message) => ShowNotice(title, message, isError: true);

    public void ShowInformation(string title, string message) => ShowNotice(title, message, isError: false);

    public bool Confirm(string title, string message, string confirmLabel, bool destructive = false)
        => ShowConfirm(new ConfirmDialogViewModel(title, message, showDontAskAgain: false, dontAskAgainLabel: string.Empty, confirmLabel: confirmLabel) { IsDestructive = destructive });

    public bool ConfirmTyped(string title, string message, string confirmLabel, string requiredText, string inputPrompt = "Type the name to confirm")
        => ShowConfirm(new ConfirmDialogViewModel(title, message, showDontAskAgain: false, dontAskAgainLabel: string.Empty, confirmLabel: confirmLabel)
        {
            IsDestructive = true,
            RequiredConfirmationText = requiredText,
            ConfirmationPrompt = inputPrompt,
        });

    public (bool Confirmed, bool DontAskAgain) ConfirmWithOptOut(string title, string message, string confirmLabel, string dontAskAgainLabel = "Don't ask me again")
    {
        var viewModel = new ConfirmDialogViewModel(title, message, showDontAskAgain: true, dontAskAgainLabel, confirmLabel: confirmLabel);
        var confirmed = ShowConfirm(viewModel);
        return (confirmed, viewModel.DontAskAgain);
    }

    public bool ConfirmTrustCertificate(string service, CertificateDetails certificate)
    {
        var (title, message) = CertificateTrust.DescribeForPrompt(certificate, service);
        return ShowConfirm(new ConfirmDialogViewModel(title, message, showDontAskAgain: false, dontAskAgainLabel: string.Empty, confirmLabel: "Trust this certificate", isError: certificate.ReplacesTrustedCertificate));
    }

    private void ShowNotice(string title, string message, bool isError)
        => ShowConfirm(new ConfirmDialogViewModel(title, message, showDontAskAgain: false, dontAskAgainLabel: string.Empty, showCancel: false, confirmLabel: "OK", isError: isError));

    private bool ShowConfirm(ConfirmDialogViewModel viewModel)
    {
        var window = new ConfirmDialog(viewModel);
        Modal.Show(window, Owner());
        return window.Confirmed;
    }

    /// <summary>The window a dialog belongs over: whichever DashyNMS window is active, else the main one.</summary>
    private Window? Owner()
        => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? (_mainWindow is { IsVisible: true } ? _mainWindow : null)
            : null;

    // --------------------------------------------------------------- outside

    public void OpenUrl(Uri url)
    {
        // Only ever open http/https: the URL comes from the LibreNMS server, so
        // it is not something to hand to the OS unchecked.
        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
        {
            logger.LogWarning("Refused to open a non-web URL: {Url}", url);
            return;
        }

        Launch(url, "Could not open the browser");
    }

    public void OpenExternalTool(Uri uri)
    {
        if (!ExternalToolSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            logger.LogWarning("Refused to open an unsupported external tool scheme: {Uri}", uri);
            return;
        }

        Launch(uri, "Could not open");
    }

    private void Launch(Uri uri, string failureTitle)
    {
        var launcher = (Owner() ?? _mainWindow)?.Launcher;
        if (launcher is null)
        {
            return;
        }

        _ = LaunchAsync();

        async Task LaunchAsync()
        {
            try
            {
                if (!await launcher.LaunchUriAsync(uri).ConfigureAwait(true))
                {
                    ShowError(failureTitle, $"Nothing on {PlatformText.ThisComputer} opens {uri.Scheme}:// links.");
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not open {Uri}", uri);
                ShowError(failureTitle, ex.Message);
            }
        }
    }

    // ------------------------------------------------------------ device windows

    /// <summary>One window per device: opening a device that's already open brings its window forward.</summary>
    private readonly Dictionary<int, DeviceView> _openDeviceWindows = new();

    public void ShowDeviceDetail(int deviceId)
    {
        // The main window supplies the taskbar entry, including when a device
        // is opened from the tray while the main window is hidden.
        ShowMain();
        if (_openDeviceWindows.TryGetValue(deviceId, out var existing))
        {
            existing.Activate();
            return;
        }

        var settings = services.GetRequiredService<ISettingsStore>();
        var history = new DeviceBrowseHistory(deviceId);
        var window = new DeviceView(CreateDeviceDetailViewModel(deviceId, history), settings);
        AttachIntelligenceMenu(window, snapshotServer: true);

        // Back, forward and the breadcrumbs (#58) move this same window.
        history.NavigateRequested += (_, index) => NavigateDeviceWindow(window, history, history.Entries[index].DeviceId, index);

        window.Closed += (_, _) =>
        {
            // Whichever device the window ended up on.
            foreach (var key in _openDeviceWindows.Where(kv => ReferenceEquals(kv.Value, window)).Select(kv => kv.Key).ToList())
            {
                _openDeviceWindows.Remove(key);
            }

            if (window.DataContext is DeviceDetailViewModel current)
            {
                current.OpenDeviceRequested -= OnOpenDeviceRequested;
                current.Dispose();
            }
        };

        _openDeviceWindows[deviceId] = window;
        // All device windows belong to the main window, even when opened from
        // another device. Nesting owners would close one device with another.
        if (_mainWindow is { IsVisible: true } owner)
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }
    }

    private DeviceDetailViewModel CreateDeviceDetailViewModel(int deviceId, DeviceBrowseHistory history)
    {
        var viewModel = new DeviceDetailViewModel(
            deviceId,
            services.GetRequiredService<DeviceMonitor>(),
            services.GetRequiredService<SensorMonitor>(),
            services.GetRequiredService<AlertMonitor>(),
            services.GetRequiredService<IDeviceCache>(),
            services.GetRequiredService<ILibreNmsClient>(),
            services.GetRequiredService<IAlertRuleCache>(),
            services.GetRequiredService<ISessionService>(),
            services.GetRequiredService<ISettingsStore>(),
            this,
            services.GetRequiredService<IUnimusApi>(),
            services.GetRequiredService<IUnimusDeviceResolver>(),
            services.GetRequiredService<IGraylogApi>(),
            services.GetRequiredService<IFleetLinks>(),
            services.GetRequiredService<ILogger<DeviceDetailViewModel>>(),
            services.GetRequiredService<DesktopNMS.Diagnostics.IAppMetrics>(),
            services.GetService<DesktopNMS.Core.Services.IDeviceLogoCache>(),
            services.GetService<IAdvisoryService>(),
            services.GetService<IDependencies>())
        {
            History = history,
        };

        viewModel.OpenDeviceRequested += OnOpenDeviceRequested;
        return viewModel;
    }

    /// <summary>A link in a device window (a neighbour) opens that device in the same window, with the way back.</summary>
    private void OnOpenDeviceRequested(object? sender, int deviceId)
    {
        if (sender is DeviceDetailViewModel { History: { } history } source
            && _openDeviceWindows.TryGetValue(source.DeviceId, out var window))
        {
            NavigateDeviceWindow(window, history, deviceId, historyIndex: null);
        }
        else
        {
            ShowDeviceDetail(deviceId);
        }
    }

    /// <summary>
    /// Moves a device window to another device (#58): a new stop in its history,
    /// or back or forward to one it's been to, on the section it was left on. A
    /// device already open in another window is brought forward there instead.
    /// </summary>
    private void NavigateDeviceWindow(DeviceView window, DeviceBrowseHistory history, int deviceId, int? historyIndex)
    {
        if (_openDeviceWindows.TryGetValue(deviceId, out var other) && !ReferenceEquals(other, window))
        {
            other.Activate();
            return;
        }

        if (window.DataContext is not DeviceDetailViewModel previous || previous.DeviceId == deviceId)
        {
            return;
        }

        history.UpdateCurrent(previous.Name, previous.SelectedSection);
        if (historyIndex is { } index)
        {
            history.GoTo(index);
        }
        else
        {
            history.Visit(deviceId);
        }

        var next = CreateDeviceDetailViewModel(deviceId, history);
        if (history.Current.Section != DeviceDetailSection.Overview)
        {
            next.SelectedSection = history.Current.Section;
        }

        _openDeviceWindows.Remove(previous.DeviceId);
        _openDeviceWindows[deviceId] = window;
        window.ShowViewModel(next);

        previous.OpenDeviceRequested -= OnOpenDeviceRequested;
        previous.Dispose();
    }

    /// <summary>Opens a device (or brings its window forward) and acts on its view model there.</summary>
    private void ShowDevice(int deviceId, Action<DeviceDetailViewModel> then)
    {
        ShowDeviceDetail(deviceId);
        if (_openDeviceWindows.TryGetValue(deviceId, out var window) && window.DataContext is DeviceDetailViewModel viewModel)
        {
            then(viewModel);
        }
    }

    public void ShowDeviceGraph(int deviceId, string graphName) => ShowDevice(deviceId, vm => vm.ShowGraph(graphName));

    public void ShowDevicePortGraph(int deviceId, string ifName, string graphType) => ShowDevice(deviceId, vm => vm.ShowPortGraph(ifName, graphType));

    public void ShowDevicePortGraph(int deviceId, string ifName, string graphType, DesktopNMS.Core.Models.GraphTimeRange window) => ShowDevice(deviceId, vm =>
    {
        vm.Graphs.TimeRange.ShowWindow(window);
        vm.ShowPortGraph(ifName, graphType);
    });

    public void ShowDeviceWireless(int deviceId) => ShowDevice(deviceId, vm => vm.SelectWirelessCommand.Execute(null));

    public void ShowDevicePort(int deviceId, int portId) => ShowDevice(deviceId, vm => vm.ShowPort(portId));

    public void ShowDeviceTransceiver(int deviceId, int? entityPhysicalIndex) => ShowDevice(deviceId, vm => vm.ShowTransceiver(entityPhysicalIndex));

    public void ShowDevicePorts(int deviceId) => ShowDevice(deviceId, vm => vm.SelectPortsCommand.Execute(null));

    public void ShowDeviceGraphs(int deviceId) => ShowDevice(deviceId, vm => vm.SelectGraphsCommand.Execute(null));

    public void ShowDeviceEventLog(int deviceId, int? eventId = null) => ShowDevice(deviceId, vm =>
    {
        vm.SelectEventLogCommand.Execute(null);
        if (eventId is { } id)
        {
            vm.ShowEventLogEntry(id);
        }
    });

    public void ShowDeviceAlerts(int deviceId, int? alertLogId = null) => ShowDevice(deviceId, vm =>
    {
        vm.SelectAlertsCommand.Execute(null);
        if (alertLogId is { } id)
        {
            vm.ShowAlertLogEntry(id);
        }
    });

    public void ShowDeviceBackups(int deviceId) => ShowDevice(deviceId, vm => vm.ShowConfigHistory());

    public void ShowDeviceVulnerabilities(int deviceId, string? cveId = null) => ShowDevice(deviceId, vm =>
    {
        vm.SelectVulnerabilitiesCommand.Execute(null);
        vm.Vulnerabilities?.SelectCve(cveId);
    });

    public void ShowDeviceGraylog(int deviceId, GraylogMessage? message = null) => ShowDevice(deviceId, vm =>
    {
        vm.SelectGraylogCommand.Execute(null);
        if (message is not null)
        {
            vm.Graylog.ShowMessage(message);
        }
    });

    public void CloseDeviceDetail(int deviceId)
    {
        if (_openDeviceWindows.TryGetValue(deviceId, out var window))
        {
            window.Close();
        }
    }


    public NeighbourViewDefinition? ShowNeighbourViewEditor(NeighbourViewDefinition? existing)
    {
        var viewModel = services.GetRequiredService<NeighbourViewEditorViewModel>();
        if (existing is not null)
        {
            viewModel.Initialize(existing);
        }

        var window = new NeighbourViewEditorWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved ? viewModel.Result : null;
    }


    /// <summary>Live: DeviceListViewModel is a singleton, so its filters are the ones filtering the grid.</summary>
    public void ShowDeviceFiltersDialog()
    {
        var window = new DeviceFiltersWindow { DataContext = services.GetRequiredService<DeviceListViewModel>() };
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
    }

    /// <summary>Live: the Network Search page is a singleton, so its facets are the ones filtering its list.</summary>
    public void ShowNetworkSearchFiltersDialog()
    {
        var window = new NetworkSearchFiltersWindow { DataContext = services.GetRequiredService<NetworkSearchViewModel>() };
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
    }

    public bool ShowAddDeviceDialog()
    {
        var window = new AddDeviceWindow(services.GetRequiredService<AddDeviceViewModel>());
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());

        // "Add several…" closes it and opens Bulk add devices in its place.
        return window.SwitchToBulkAdd ? ShowBulkAddDevicesDialog() : window.Added;
    }

    public bool ShowBulkAddDevicesDialog()
    {
        var viewModel = services.GetRequiredService<BulkAddDevicesViewModel>();
        var window = new BulkAddDevicesWindow(viewModel);
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
        return viewModel.AnyAdded;
    }

    public bool ShowAddDeviceGroupDialog() => ShowDeviceGroupEditor(services.GetRequiredService<DeviceGroupEditorViewModel>());

    public bool ShowEditDeviceGroupDialog(DeviceGroup group)
    {
        var viewModel = services.GetRequiredService<DeviceGroupEditorViewModel>();
        viewModel.Initialize(group);
        return ShowDeviceGroupEditor(viewModel);
    }

    private bool ShowDeviceGroupEditor(DeviceGroupEditorViewModel viewModel)
    {
        var window = new DeviceGroupEditorWindow(viewModel);
        Modal.Show(window, Owner());
        return window.ChangedOnServer;
    }

    public bool ShowAddDevicesToGroupDialog(IReadOnlyList<int> deviceIds)
    {
        var viewModel = services.GetRequiredService<AddDevicesToGroupViewModel>();
        viewModel.Initialize(deviceIds);
        var window = new AddDevicesToGroupWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public string? ShowNewPortGroupDialog()
    {
        var window = new NewPortGroupWindow(services.GetRequiredService<NewPortGroupViewModel>());
        Modal.Show(window, Owner());
        return window.CreatedName;
    }

    public PortDescriptionEdit? ShowEditPortDescriptionDialog(int portId, string portName, string deviceName)
    {
        var viewModel = services.GetRequiredService<EditPortDescriptionViewModel>();
        viewModel.Initialize(portId, portName, deviceName);
        var window = new EditPortDescriptionWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Edit;
    }

    public bool ShowAddPortsToGroupDialog(PortGroup group, IReadOnlyList<FleetPortItemViewModel> ports)
    {
        var viewModel = services.GetRequiredService<AddPortsToGroupViewModel>();
        viewModel.Initialize(group, ports);
        var window = new AddPortsToGroupWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public bool ShowEditParentsDialog(IReadOnlyList<int> deviceIds, ParentChangeKind kind)
    {
        var viewModel = services.GetRequiredService<EditParentsViewModel>();
        viewModel.Initialize(deviceIds, kind);
        var window = new EditParentsWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public bool ShowSuggestParentsDialog()
    {
        var viewModel = services.GetRequiredService<SuggestParentsViewModel>();
        viewModel.Initialize();
        var window = new SuggestParentsWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public bool ShowAddLocationDialog() => ShowLocationEditor(services.GetRequiredService<LocationEditorViewModel>());

    public bool ShowEditLocationDialog(DesktopNMS.Core.Models.Location location)
    {
        var viewModel = services.GetRequiredService<LocationEditorViewModel>();
        viewModel.Initialize(location);
        return ShowLocationEditor(viewModel);
    }

    private bool ShowLocationEditor(LocationEditorViewModel viewModel)
    {
        var window = new LocationEditorWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public bool ShowAddRuleDialog() => ShowRuleEditor(services.GetRequiredService<RuleEditorViewModel>());

    public bool ShowEditRuleDialog(AlertRule rule)
    {
        var viewModel = services.GetRequiredService<RuleEditorViewModel>();
        viewModel.Initialize(rule);
        return ShowRuleEditor(viewModel);
    }

    public bool ShowDuplicateRuleDialog(AlertRule rule)
    {
        var viewModel = services.GetRequiredService<RuleEditorViewModel>();
        viewModel.InitializeAsCopy(rule);
        return ShowRuleEditor(viewModel);
    }

    private bool ShowRuleEditor(RuleEditorViewModel viewModel)
    {
        var window = new RuleEditorWindow(viewModel);
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
        return window.Saved;
    }

    public string? ShowScheduleMaintenanceDialog(int deviceId, string deviceName) => ShowScheduleMaintenanceDialog([new MaintenanceTarget(deviceId, deviceName)]);

    /// <summary>What was scheduled, to confirm, or nothing if it was cancelled.</summary>
    public string? ShowScheduleMaintenanceDialog(IReadOnlyList<MaintenanceTarget> devices) => ShowScheduleMaintenance(viewModel => viewModel.Initialize(devices));

    public string? ShowScheduleMaintenanceDialog(MaintenanceScope scope) => ShowScheduleMaintenance(viewModel => viewModel.Initialize(scope));

    private string? ShowScheduleMaintenance(Action<MaintenanceScheduleViewModel> initialize)
    {
        var viewModel = services.GetRequiredService<MaintenanceScheduleViewModel>();
        initialize(viewModel);
        var window = new MaintenanceScheduleWindow(viewModel);
        Modal.Show(window, Owner());
        return window.Saved ? viewModel.ConfirmationMessage : null;
    }

    public bool ShowAddAlertTemplateDialog() => ShowAlertTemplateEditor(services.GetRequiredService<AlertTemplateEditorViewModel>());

    public bool ShowEditAlertTemplateDialog(AlertTemplate template)
    {
        var viewModel = services.GetRequiredService<AlertTemplateEditorViewModel>();
        viewModel.Initialize(template);
        return ShowAlertTemplateEditor(viewModel);
    }

    private bool ShowAlertTemplateEditor(AlertTemplateEditorViewModel viewModel)
    {
        var window = new AlertTemplateEditorWindow(viewModel);
        WindowPlacementMemory.Attach(window, services.GetRequiredService<ISettingsStore>());
        Modal.Show(window, Owner());
        return window.Saved;
    }

}
