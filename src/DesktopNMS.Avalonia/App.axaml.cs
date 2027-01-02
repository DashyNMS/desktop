using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Sensors;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Core.Demo;
using DesktopNMS.Demo;
using DesktopNMS.Diagnostics;
using DesktopNMS.Infrastructure;
using DesktopNMS.Security;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DesktopNMS;

/// <summary>
/// The cross-platform app's start-up (#250), following the WPF app's
/// App.OnStartup: the data folder, the UI thread, services, theme, the main
/// window, then restoring the saved session or asking to sign in.
/// </summary>
public partial class App : Application
{
    /// <summary>Started again after Sign out, with the old copy's process id: wait for it, then wipe (#231).</summary>
    private const string FreshStartArgument = "--fresh-start";

    /// <summary>Into or out of demo mode: the copy that asked, by process id, to wait for.</summary>
    private const string AfterArgument = "--after";

    private ServiceProvider? _services;
    private ILogger<App>? _logger;
    private MainWindow? _mainWindow;
    private bool _startupMetricsAllowed;
    internal bool StartupMetricsAllowed => _startupMetricsAllowed;
    private MainViewModel? _mainViewModel;
    private bool _restartFresh;
    private int _exitStarted;
    private TrayIconService? _tray;
    private bool _trayUpdatePending;
    private DemoMode _demo = new(isActive: false);
    private DemoServer? _demoServer;
    private DemoResponder? _demoResponder;
    private UpdateProgressWindow? _updateProgressWindow;
    private bool _startDemoOnExit;
    private bool _leaveDemoOnExit;
    private readonly ReleaseNotesPresenter _whatsNew = new();
    private IUiTimer? _updateTimer;
    private UiStallMonitor? _uiStalls;
    private MemoryMonitor? _memory;
    private IUiTimer? _sensorDefinitionsTimer;
    private DesktopInstance? _instance;
    private NativeMenu? _macAppMenu;
    private (DiagnosticsSharingPreference Choice, int Version)? _configuredDiagnosticsSharing;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        if (OperatingSystem.IsMacOS())
        {
            var appName = Name ?? "DashyNMS";
            _macAppMenu = MacAppMenu.Create(
                about: () => OpenSettingsFromMenu(SettingsSection.About),
                checkForUpdates: () => OpenSettingsFromMenu(SettingsSection.Updates),
                settings: () => OpenSettingsFromMenu(null));
            _macAppMenu.NeedsUpdate += (_, _) => MacAppMenu.FixStandardItems(_macAppMenu, appName);
            NativeMenu.SetMenu(this, _macAppMenu);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (_macAppMenu is not null)
        {
            MacAppMenu.FixStandardItems(_macAppMenu, Name ?? "DashyNMS");
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Start(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var args = desktop.Args ?? [];
        if (!MacUpdateInstallation.CanStartDuringUpdate())
        {
            ExitBeforeStarting(desktop); return;
        }

        // Demo mode (DemoMode): the whole app on an example network, in its own
        // data folder emptied each time - the real settings are never touched.
        var isDemo = args.Any(a => a.Equals(DemoMode.Argument, StringComparison.OrdinalIgnoreCase));
        var shots = Array.FindIndex(args, a => a.Equals(DemoMode.ScreenshotsArgument, StringComparison.OrdinalIgnoreCase));
        _demo = new DemoMode(isDemo, isDemo && shots >= 0 && shots + 1 < args.Length ? Path.GetFullPath(args[shots + 1]) : null);
        var after = Array.FindIndex(args, a => a.Equals(AfterArgument, StringComparison.OrdinalIgnoreCase));
        if (after >= 0 && after + 1 < args.Length && int.TryParse(args[after + 1], out var earlierProcessId))
        {
            WaitForExit(earlierProcessId);
        }

        var development = DesktopProfile.IsDevelopment(DesktopUpdateService.RunningVersion(),
#if DEBUG
            debug: true);
#else
            debug: false);
#endif
        var profile = _demo.IsActive ? DemoMode.DataDirectory
            : DesktopProfile.ForBuild(AppPaths.DefaultDataDirectory, OperatingSystem.IsWindows(), development);
        if (!_demo.IsRenderingScreenshots)
        {
            _instance = new DesktopInstance(profile, legacyWindowsIdentity: !development && !_demo.IsActive);
            if (!_instance.TryClaim(() => Dispatcher.UIThread.Post(ShowMainOrSignIn)))
            {
                _instance.SignalExisting(); _instance.Dispose(); _instance = null;
                ExitBeforeStarting(desktop); return;
            }
        }

        // A Windows release reuses the 1.x files and DPAPI purposes directly.
        // Development and non-Windows builds retain their existing profile.
        if (_demo.IsActive)
        {
            DemoMode.Reset();
        }

        AppPaths.UseDataDirectory(profile);

        // The fresh copy after Sign out (#231): once the closing copy has
        // really gone, everything it saved goes too.
        var fresh = Array.IndexOf(args, FreshStartArgument);
        if (fresh >= 0)
        {
            if (fresh + 1 < args.Length && int.TryParse(args[fresh + 1], out var oldProcessId))
            {
                WaitForExit(oldProcessId);
            }

            // The sensor and vulnerability definitions preferences belong to the installation, so they survive.
            SensorDefinitionLocation.ResetKeepingPreference(SensorDefinitionLocation.InDataDirectory(AppPaths.DataDirectory),
                () => VulnerabilityDefinitionLocation.ResetKeepingPreference(
                    VulnerabilityDefinitionLocation.InDataDirectory(AppPaths.DataDirectory),
                    () => LocalDataReset.Wipe(AppPaths.DataDirectory, cacheDirectory: null)));
        }

        // Before any view model: they capture the UI thread on construction.
        AvaloniaUiThread.Install();
        AvaloniaUiPlatform.Install();

        _services = BuildServices(_demo);
        _logger = _services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation(_demo.IsActive ? "DashyNMS (cross-platform preview) starting in demo mode on {OS}" : "DashyNMS (cross-platform preview) starting on {OS}", System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        _logger.LogInformation("Running DashyNMS {Version} as process {ProcessId}", DesktopUpdateService.RunningVersion(), Environment.ProcessId);
        AsyncRelayCommand.UnhandledError += (_, ex) =>
        {
            _logger.LogError(ex, "A command failed");
            Program.Reports.Capture(ex, CrashOrigin.Command);
        };

        var settings = _services.GetRequiredService<ISettingsStore>();
        settings.Load();
        _startupMetricsAllowed = !_demo.IsActive && DiagnosticsConsent.Metrics(settings.Current);
        ApplyDiagnosticsSharing(settings.Current);
        settings.Changed += (_, current) => ApplyDiagnosticsSharing(current);
        // Installation definitions are independent of the account profile wiped at sign-out.
        // Older builds kept the preference beside the app (in /Applications on macOS); bring it
        // into the data folder first. Demo mode has its own folder and leaves the real one alone.
        if (!_demo.IsActive && SensorDefinitionLocation.MigrateLegacy(SensorDefinitionLocation.InDataDirectory(AppPaths.DataDirectory), LegacySensorDefinitionPaths))
        {
            _logger.LogInformation("Moved the sensor definitions preference into the data folder");
        }

        var sensorDefinitions = _services.GetRequiredService<SensorDefinitionStore>();
        DesktopSensorDefinitions.InitialiseAsync(sensorDefinitions, _logger, enableByDefault: !_demo.IsActive).GetAwaiter().GetResult();
        _ = sensorDefinitions.SynchroniseAsync(Array.Empty<string>());

        var vulnerabilityDefinitions = _services.GetRequiredService<VulnerabilityDefinitionStore>();
        DesktopVulnerabilityDefinitions.InitialiseAsync(vulnerabilityDefinitions, _logger, allowNetworkRefresh: !_demo.IsActive).GetAwaiter().GetResult();

        _sensorDefinitionsTimer = UiThread.CreateTimer(TimeSpan.FromHours(1));
        _sensorDefinitionsTimer.Tick += (_, _) =>
        {
            _ = sensorDefinitions.SynchroniseAsync();
            if (!_demo.IsActive && vulnerabilityDefinitions.Options.AutoRefresh)
            {
                _ = vulnerabilityDefinitions.SynchroniseAsync();
            }
        };
        _sensorDefinitionsTimer.Start();
        if (DesktopProfile.RestoreLegacyWindow(settings.Current)) settings.SaveQuietly();

        if (_demo.IsActive)
        {
            _demoResponder = new DemoResponder();
            _demoServer = new DemoServer(_demoResponder, _logger);
            _demoServer.Start();
            DemoMode.Seed(settings, _services.GetRequiredService<ITokenProtector>(), _services.GetRequiredService<IUnimusTokenProtector>(), _demoServer.Address, _demoResponder, _demo.IsRenderingScreenshots);
        }

        // "Try the demo" on the sign-in window: this copy closes and a demo one starts.
        _demo.StartRequested += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _startDemoOnExit = true;
            desktop.Shutdown();
        });

        ThemeSetup.Apply(this, settings.Current);
        settings.Changed += (_, current) => Dispatcher.UIThread.Post(() => ThemeSetup.Apply(this, current));
        WindowTheming.Register(this);
        DataGridSorting.Register();

        // Buttons for writes the token has been refused turn off (#51).
        PermissionGate.Source = _services.GetRequiredService<ILibreNmsClient>().Permissions;
        GridLayoutMemory.Settings = _services.GetRequiredService<ISettingsStore>();

        // Graylog and Unimus don't depend on the LibreNMS session.
        ConfigureGraylogIfEnabled();
        _services.GetRequiredService<AvaloniaAppActivity>().Start();

        // Agents given the network tools (#333) may already be running and asking. In the background: it reads their settings files.
        var otherAgents = _services.GetRequiredService<DesktopNMS.Services.Intelligence.OtherAgents.OtherAgentTools>();
        _ = Task.Run(() => otherAgents.StartAsync());

        _mainViewModel = _services.GetRequiredService<MainViewModel>();
        _mainWindow = new MainWindow(_mainViewModel, settings);
        StartupTimingObserver.Observe(_mainWindow, Program.Startup, Program.Metrics, () => _startupMetricsAllowed);
        _mainWindow.Activated += (_, _) => ScheduleWhatsNew();
        var windows = _services.GetRequiredService<WindowService>();
        windows.AttachMainWindow(_mainWindow);
        windows.ExitRequested += (_, _) => desktop.Shutdown();
        desktop.MainWindow = _mainWindow;

        // The tray (#252): closing the window can leave DashyNMS running there,
        // so it's Exit that ends the app - or closing the window when it doesn't.
        SetUpTray();
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindowLifetime.Attach(_mainWindow, () => CanLiveInTray && settings.Current.MinimiseToTrayOnClose);

        // macOS sends Reopen when the running app's Dock icon is clicked;
        // it doesn't launch a second process for DesktopInstance to signal.
        if (OperatingSystem.IsMacOS() && this.TryGetFeature<IActivatableLifetime>() is { } activatable)
        {
            activatable.Activated += OnApplicationActivated;
            desktop.Exit += (_, _) => activatable.Activated -= OnApplicationActivated;
        }

        // Nothing to sign back in with: just the sign-in window, no empty main window behind it (#231).
        var hasSavedSession = !string.IsNullOrWhiteSpace(settings.Current.ServerUrl)
                              && _services.GetRequiredService<ITokenProtector>().HasStoredToken;
        // Started hidden in the tray, with a session to restore, it stays there.
        var startHidden = settings.Current.StartMinimised
                          || args.Any(a => a.Equals("--minimised", StringComparison.OrdinalIgnoreCase) || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (hasSavedSession && !(startHidden && CanLiveInTray))
        {
            _mainWindow.Show();
        }

        if (hasSavedSession && startHidden && CanLiveInTray)
            Dispatcher.UIThread.Post(() => Program.Startup.Ready(Program.Metrics, _startupMetricsAllowed,
                MetricMode.Background), DispatcherPriority.Loaded);

        // The tray follows the app's state as it changes, not just on each
        // poll (#232): signing in, failover, a ready update, an acknowledgement.
        _mainViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.IsConnected)
                or nameof(MainViewModel.IsSigningIn)
                or nameof(MainViewModel.IsOnBackupAddress)
                or nameof(MainViewModel.IsUpdateReady)
                or nameof(MainViewModel.HasError)
                or nameof(MainViewModel.IsTokenRejected)
                or nameof(MainViewModel.CriticalCount)
                or nameof(MainViewModel.AlertBadgeCount)
                or nameof(MainViewModel.LastUpdatedText))
            {
                ScheduleTrayUpdate();
            }
        };
        var notifications = _services.GetRequiredService<IAlertNotificationService>();
        _ = _services.GetRequiredService<AdvisoryNotificationService>();
#if WINDOWS
        ToastIdentity.EnsureStartMenuShortcut(_logger);
        _services.GetRequiredService<AlertNotificationService>().Initialise();
#else
        if (_services.GetRequiredService<INativeNotificationBackend>() is MacNotificationBackend macNotifications)
        {
            try { macNotifications.Initialise(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Native notifications require the macOS app bundle"); }
        }
#endif
        notifications.ActionRequested += (_, action) => Dispatcher.UIThread.Post(() => _ = HandleNotificationActionAsync(action));
        _services.GetRequiredService<AlertMonitor>().Polled += (_, result) => Dispatcher.UIThread.Post(() =>
        {
            if (!_demo.IsActive) notifications.Handle(result);
            UpdateTrayStatus();
        });

        _mainViewModel.SignedOut += async (_, _) =>
        {
            notifications.ClearHistory();
            if (notifications is NativeAlertNotifications native)
                await Task.WhenAny(native.WhenIdle, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(true);

            // Leaving the demo: nothing real to wipe, just the normal app again.
            if (_demo.IsActive)
            {
                _leaveDemoOnExit = true;
                desktop.Shutdown();
                return;
            }

            _restartFresh = true;
            desktop.Shutdown();
        };

        desktop.Exit += (_, _) => OnExit();
        // A dispatcher turn proves UI initialisation completed after claiming
        // the profile. Network sign-in is deliberately outside update health.
        if (!_demo.IsActive && OperatingSystem.IsMacOS())
        {
            Dispatcher.UIThread.Post(() =>
            {
                MacUpdateInstallation.ConfirmStartup();
                if (MacUpdateInstallation.ReadRecoveryNotice() is { Length: > 0 } message)
                    windows.ShowInformation("Update did not complete", message);
            }, DispatcherPriority.Loaded);
        }
        SetUpUpdates(desktop);

        // Restoring the session touches the network, so it must not hold up the window.
        Dispatcher.UIThread.Post(async () =>
        {
            if (!_demo.IsActive && Program.Reports.IsAvailable &&
                DiagnosticsConsent.NeedsChoice(settings.Current))
            {
                var preference = await new DiagnosticsSharingWindow(DiagnosticsConsent.Errors(settings.Current)).ChooseAsync(_mainWindow);
                if (preference is { } choice)
                {
                    var updated = settings.Current.Clone();
                    updated.DiagnosticsSharing = choice;
                    updated.DiagnosticsConsentVersion = DiagnosticsConsent.CurrentVersion;
                    settings.Replace(updated);
                }
            }
            await RestoreSessionAsync(desktop);
        }, DispatcherPriority.Background);
    }

    private void ApplyDiagnosticsSharing(AppSettings settings)
    {
        var choice = (settings.DiagnosticsSharing, settings.DiagnosticsConsentVersion);
        if (_configuredDiagnosticsSharing == choice) return;
        _configuredDiagnosticsSharing = choice;
        var sessions = Program.Sessions ??= new SessionHealth(Program.Reports, AppPaths.DataDirectory);
        var sessionsAllowed = !_demo.IsActive && DiagnosticsConsent.Sessions(settings);
        if (!sessionsAllowed) sessions.Configure(false);
        if (_demo.IsActive || !DiagnosticsConsent.Metrics(settings)) Program.Metrics.Configure(false);
        Program.Reports.ConfigureMetrics(AppPaths.DataDirectory,
            !_demo.IsActive && DiagnosticsConsent.Errors(settings),
            !_demo.IsActive && DiagnosticsConsent.Launches(settings),
            !_demo.IsActive && DiagnosticsConsent.Metrics(settings), sessionsAllowed);
        sessions.Configure(sessionsAllowed);
        Program.Metrics.Configure(!_demo.IsActive && DiagnosticsConsent.Metrics(settings));
        ApiMetrics.Configure(_services!.GetRequiredService<LibreNmsTransport>(), Program.Metrics);
        var activity = _services!.GetRequiredService<AvaloniaAppActivity>();
        _uiStalls ??= new UiStallMonitor(Program.Metrics, activity, UiThread.Dispatcher,
            foregroundOnUi: () => activity.IsForegroundOnUiThread);
        _uiStalls.Configure();
        _memory ??= new MemoryMonitor(Program.Metrics, activity);
        _memory.Configure();
        if (!_demo.IsActive) Program.Reports.RecordUsage();
        _ = Program.Reports.SendPendingAsync();
    }

    private async Task RestoreSessionAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_services is null || _mainViewModel is null || _mainWindow is null)
        {
            return;
        }

        var session = _services.GetRequiredService<ISessionService>();
        var windows = _services.GetRequiredService<IWindowService>();

        _mainViewModel.IsSigningIn = true;
        ConnectionTestResult? restored;
        Program.Startup.PauseForSessionRestore();
        try
        {
            restored = await session.TryRestoreAsync().ConfigureAwait(true);

            // The saved session's certificate isn't trusted yet: ask here,
            // rather than dropping to sign-in and asking for the token again.
            if (restored?.UntrustedCertificate is { } certificate)
            {
                windows.ShowMain();
                if (windows.ConfirmTrustCertificate("LibreNMS", certificate))
                {
                    session.TrustCertificate(certificate);
                    restored = await session.TryRestoreAsync().ConfigureAwait(true);
                }
            }
        }
        finally
        {
            _mainViewModel.IsSigningIn = false;
            Program.Startup.ResumeAfterSessionRestore();
        }

        if (restored is not { Succeeded: true })
        {
            if (restored is { Succeeded: false })
            {
                _logger?.LogInformation("Saved session unusable: {Error}", restored.ErrorMessage);
            }

            // Dismissing sign-in leaves the app in the tray, where there is one
            // to come back from (#252); otherwise it closes the app.
            if (!windows.ShowSignInDialog())
            {
                if (CanLiveInTray)
                {
                    _mainWindow.Hide();
                    UpdateTrayStatus();
                }
                else
                {
                    desktop.Shutdown();
                }

                return;
            }
        }

        // A restored session started hidden stays in the tray.
        if (_mainWindow.IsVisible || restored is not { Succeeded: true })
        {
            windows.ShowMain();
        }

        _services.GetRequiredService<AlertMonitor>().Start();
        _mainViewModel.OnConnected();
        ScheduleWhatsNew();
        UpdateTrayStatus();
        ConfigureUnimusIfEnabled();

        // Rendering the README screenshots: the tour, then close.
        if (_demo.ScreenshotFolder is { } folder && _demoResponder is not null && _logger is not null)
        {
            try
            {
                await new ScreenshotTour(folder, _mainViewModel, windows, _demoResponder, _logger,
                    _services.GetRequiredService<ICustomMapStore>(), _services.GetRequiredService<IDashboardLayoutService>()).RunAsync(_mainWindow).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rendering the screenshots failed");
            }

            desktop.Shutdown();
            return;
        }
    }

    // ----------------------------------------------------------------- tray

    private async Task HandleNotificationActionAsync(ToastActionRequest request)
    {
        if (_mainViewModel is null || _services is null) return;
        try
        {
            if (request.Action == ToastAction.OpenUpdates)
            {
                _services.GetRequiredService<IWindowService>().ShowMain();
                _services.GetRequiredService<IWindowService>().ShowSettingsDialog(SettingsSection.Updates);
                return;
            }
            if (request.Action == ToastAction.InstallUpdate)
            {
                await _mainViewModel.InstallUpdateAsync().ConfigureAwait(true);
                return;
            }

            if (!_mainViewModel.IsConnected) { ShowMainOrSignIn(); return; }

            if (request.Action == ToastAction.OpenAdvisory)
            {
                if (_mainViewModel.OpenAdvisoryFromNotification(request.AdvisoryScopeKey, request.AdvisoryDeviceId, request.AdvisoryCveId))
                {
                    _services.GetRequiredService<IWindowService>().ShowMain();
                }
                else
                {
                    _logger?.LogInformation("Ignored advisory notification click for an inactive account or disabled vulnerability scope");
                }
                return;
            }

            if (request.Action == ToastAction.Acknowledge && request.Alert is { } acknowledge)
                await _mainViewModel.AcknowledgeAsync(acknowledge).ConfigureAwait(true);
            else
            {
                ShowTabOrSignIn(MainTab.Alerts);
                if (request.Alert is { } alert) _mainViewModel.SelectAlert(alert);
            }
        }
        catch (Exception ex) { _logger?.LogWarning(ex, "A notification action failed"); }
    }

    /// <summary>Whether the app can carry on with no window open: there's a tray icon, on a platform where there's always a tray to find it in (#252).</summary>
    private bool CanLiveInTray => PlatformText.CanHideToTray && _tray?.IsShown == true && !_demo.IsRenderingScreenshots;

    private void SetUpTray()
    {
        if (_services is null || Current is not { } app)
        {
            return;
        }

        var tray = _services.GetRequiredService<TrayViewModel>();
        _tray = _services.GetRequiredService<TrayIconService>();
        _tray.Initialise(app);
        _tray.Opening += (_, _) => UpdateTrayStatus();

        // Signed out, everything but Exit leads to the sign-in window (#231).
        var windows = _services.GetRequiredService<IWindowService>();
        tray.OpenRequested += (_, _) => ShowMainOrSignIn();
        tray.DashboardRequested += (_, _) => ShowTabOrSignIn(MainTab.Dashboard);
        tray.AlertsRequested += (_, _) => ShowTabOrSignIn(MainTab.Alerts);
        tray.DevicesRequested += (_, _) => ShowTabOrSignIn(MainTab.Devices);
        tray.RefreshRequested += (_, _) => _mainViewModel?.RequestRefresh();
        tray.AlertRequested += (_, alert) =>
        {
            ShowTabOrSignIn(MainTab.Alerts);
            _mainViewModel?.SelectAlert(alert);
        };
        tray.InstallUpdateRequested += (_, _) =>
        {
            if (_mainViewModel?.InstallUpdateCommand.CanExecute(null) == true)
            {
                _mainViewModel.InstallUpdateCommand.Execute(null);
            }
        };
        tray.SettingsRequested += (_, _) =>
        {
            if (_mainViewModel?.IsConnected != true)
            {
                ShowMainOrSignIn();
                return;
            }

            windows.ShowMain();
            _mainViewModel.SettingsCommand.Execute(null);
        };
        tray.HelpRequested += (_, _) =>
        {
            if (_mainViewModel?.IsConnected == true)
            {
                windows.ShowMain();
            }

            windows.ShowHelp(DesktopNMS.Services.Help.HelpTopics.Home);
        };
        tray.SignInOrOutRequested += (_, _) =>
        {
            // The same item reads "Sign in…" while signed out.
            if (_mainViewModel?.SignOutCommand.CanExecute(null) != true)
            {
                ShowMainOrSignIn();
                return;
            }

            windows.ShowMain();
            _mainViewModel.SignOutCommand.Execute(null);
        };
        tray.ExitRequested += (_, _) => windows.Exit();
    }

    /// <summary>A tab from the tray: there when signed in, otherwise the sign-in window (#231).</summary>
    private void ShowTabOrSignIn(MainTab tab)
    {
        if (_mainViewModel?.IsConnected == true)
        {
            _services?.GetRequiredService<IWindowService>().ShowMainTab(tab);
        }
        else
        {
            ShowMainOrSignIn();
        }
    }

    private bool _signInOpen;

    private void OnApplicationActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Reopen)
        {
            Dispatcher.UIThread.Post(ShowMainOrSignIn);
        }
    }

    /// <summary>
    /// Opens Settings from the macOS application menu (#855), posting off AppKit's
    /// menu callback so a modal Settings window does not hold the menu bar highlighted.
    /// Works signed in, signed out, and with the main window hidden or closed.
    /// </summary>
    private void OpenSettingsFromMenu(SettingsSection? section)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_services is null || _mainViewModel is null)
            {
                return;
            }

            if (_mainViewModel.IsConnected)
            {
                _mainViewModel.OpenSettingsAt(section);
            }
            else if (_services.GetRequiredService<IWindowService>().ShowSettingsDialog(section)
                     && _mainViewModel.IsConnected)
            {
                // Session restoration may have finished while Settings was open.
                _mainViewModel.RefreshAfterSettingsChange();
            }
        });
    }

    /// <summary>The tray's Open and Dock reopen: the main window when signed in, otherwise sign-in.</summary>
    private void ShowMainOrSignIn()
    {
        if (_services is null || _mainViewModel is null || _mainWindow is null)
        {
            return;
        }

        var windows = _services.GetRequiredService<IWindowService>();
        if (_mainViewModel.IsConnected)
        {
            windows.ShowMain();
            return;
        }

        if (_mainViewModel.IsSigningIn || _signInOpen)
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var window = desktop.Windows.OfType<ConnectionWindow>().FirstOrDefault(w => w.IsVisible);
                if (window is not null)
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }
                    window.Activate();
                }
                else if (_mainViewModel.IsSigningIn)
                {
                    windows.ShowMain();
                }
            }
            return;
        }

        _signInOpen = true;
        try
        {
            if (!windows.ShowSignInDialog())
            {
                return;
            }
        }
        finally
        {
            _signInOpen = false;
        }

        windows.ShowMain();
        _services.GetRequiredService<AlertMonitor>().Start();
        _mainViewModel.OnConnected();
        ScheduleWhatsNew();
        ConfigureUnimusIfEnabled();
        UpdateTrayStatus();
    }

    /// <summary>Check at launch and while monitoring continues in the background.</summary>
    private void SetUpUpdates(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_services is null || _demo.IsActive) return;
        var updates = _services.GetRequiredService<IUpdateCheckService>();
        updates.InstallStarted += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _logger?.LogInformation("Update handoff accepted; requesting full shutdown of process {ProcessId}", Environment.ProcessId);
            desktop.Shutdown();
        });
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
        {
            void RefreshProgress()
            {
                if (updates.InstallProgress is not { } progress)
                {
                    _updateProgressWindow?.Finish();
                    _updateProgressWindow = null;
                    return;
                }
                _updateProgressWindow ??= new UpdateProgressWindow();
                _updateProgressWindow.SetProgress(progress);
                if (!_updateProgressWindow.IsVisible) _updateProgressWindow.Show();
            }
            updates.InstallProgressChanged += (_, _) =>
            {
                if (Dispatcher.UIThread.CheckAccess()) RefreshProgress();
                else Dispatcher.UIThread.Post(RefreshProgress);
            };
        }
        updates.OnStartup();
        _updateTimer = UiThread.CreateTimer(TimeSpan.FromHours(6));
        _updateTimer.Tick += (_, _) => _ = updates.CheckAsync(notifyIfNewer: true);
        _updateTimer.Start();
        _ = updates.CheckAsync(notifyIfNewer: true);
    }

    /// <summary>After an upgrade, wait for a connected, visible window before showing the notes.</summary>
    private void ScheduleWhatsNew()
    {
        if (_services is null) return;
        var settings = _services.GetRequiredService<ISettingsStore>();
        var version = _services.GetRequiredService<IUpdateCheckService>().CurrentVersion;
        _whatsNew.TrySchedule(BundledWhatsNew.Current, version,
            () => settings.Current.WhatsNewShownVersion,
            () => !_demo.IsActive && !_signInOpen
                && _mainViewModel is { IsConnected: true, IsSigningIn: false }
                && _mainWindow is { IsVisible: true } && _mainWindow.WindowState != WindowState.Minimized,
            action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background),
            () => _services.GetRequiredService<IWindowService>().ShowWhatsNew());
    }

    private void UpdateTrayStatus()
    {
        if (_tray is null || _mainViewModel is not { } main || _services is null)
        {
            return;
        }

        _trayUpdatePending = false;

        var connection = main.IsSigningIn
            ? TrayConnection.SigningIn
            : !main.IsConnected
                ? TrayConnection.SignedOut
                : main.IsTokenRejected
                    ? TrayConnection.TokenRejected
                    : main.HasError ? TrayConnection.Unreachable : TrayConnection.Connected;

        _services.GetRequiredService<TrayViewModel>().Update(new TraySnapshot(
            connection,
            main.IsOnBackupAddress,
            main.CriticalCount,
            // Warnings only count when Settings counts them (#269).
            main.CountFrom == DesktopNMS.Core.Models.AlertSeverity.Critical ? 0 : main.WarningCount,
            main.AcknowledgedCount,
            main.AlertBadgeCount,
            main.AlertBadgeIsCritical,
            main.LastUpdatedAt is { } at ? DateTimeOffset.Now - at : null,
            main.NextRefreshText,
            main.Alerts.ToList(),
            main.IsUpdateReady ? main.UpdateReadyText : null,
            main.CountFrom, main.UpdateActionText));
    }

    /// <summary>Several properties change together: the tray catches up once, after them.</summary>
    private void ScheduleTrayUpdate()
    {
        if (_trayUpdatePending)
        {
            return;
        }

        _trayUpdatePending = true;
        Dispatcher.UIThread.Post(UpdateTrayStatus, DispatcherPriority.Background);
    }

    private void OnExit()
    {
        // Quit can reach the lifetime by more than one route (the app menu,
        // the tray, closing the main window). A second Exit would dispose the
        // service provider again, or start a second copy after Sign out (#492).
        if (Interlocked.Exchange(ref _exitStarted, 1) != 0)
        {
            return;
        }

        _logger?.LogInformation("Application shutdown started for process {ProcessId}", Environment.ProcessId);
        _uiStalls?.Dispose();
        _memory?.Dispose();
        Program.Metrics.Flush();
        _updateTimer?.Stop();
        _sensorDefinitionsTimer?.Stop();
        // Stop the asynchronous services first, so UI-owned tray resources
        // are then disposed synchronously on this thread by the container.
        _services?.GetService<DesktopNMS.Services.Intelligence.OtherAgents.OtherAgentTools>()?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _services?.GetService<McpToolHost>()?.StopAsync().GetAwaiter().GetResult();
        _logger?.LogInformation("Network tools stopped; disposing application services for process {ProcessId}", Environment.ProcessId);
        _services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _instance?.Dispose();
        _demoServer?.Dispose();

        if (_leaveDemoOnExit)
        {
            DemoMode.Reset();
        }

        if (_startDemoOnExit || _leaveDemoOnExit)
        {
            StartAnotherCopy(_startDemoOnExit ? DemoMode.Argument : null);
        }

        // Sign out (#231): a new copy wipes what this one saved once it's gone,
        // and starts at sign-in.
        if (_restartFresh && Environment.ProcessPath is { } exe)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe) { ArgumentList = { FreshStartArgument, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) } });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Couldn't start again after signing out");
            }
        }
    }

    /// <summary>Into or out of demo mode: a new copy, which waits for this one to exit.</summary>
    private void StartAnotherCopy(string? argument)
    {
        if (Environment.ProcessPath is not { Length: > 0 } exe)
        {
            return;
        }

        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (argument is not null)
            {
                start.ArgumentList.Add(argument);
            }

            start.ArgumentList.Add(AfterArgument);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Process.Start(start);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Couldn't start DashyNMS again for the demo");
        }
    }

    /// <summary>
    /// Leaves before the main loop has run: a second copy, or a launch during an update.
    /// Shutting down here, inside OnFrameworkInitializationCompleted, would stop the
    /// dispatcher before Avalonia starts its main loop, which then throws
    /// "the Dispatcher shut down" and aborts the process. Queued instead, the shutdown
    /// runs as the loop's first job and the process exits normally.
    /// </summary>
    private static void ExitBeforeStarting(IClassicDesktopStyleApplicationLifetime desktop)
        => Dispatcher.UIThread.Post(() => desktop.Shutdown(), DispatcherPriority.Send);

    private static void WaitForExit(int processId)
    {
        try
        {
            using var old = Process.GetProcessById(processId);
            old.WaitForExit(TimeSpan.FromSeconds(20));
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    private void ConfigureGraylogIfEnabled()
    {
        var services = _services!;
        var settings = services.GetRequiredService<ISettingsStore>().Current.Graylog;
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Server))
        {
            return;
        }

        var password = services.GetRequiredService<IGraylogPasswordProtector>().Load();
        if (GraylogConnection.FromSettings(settings, password, out var error) is { } connection)
        {
            services.GetRequiredService<IGraylogApi>().Configure(connection);
        }
        else
        {
            _logger?.LogWarning("Graylog is enabled but can't be connected to: {Error}", error);
        }
    }

    private void ConfigureUnimusIfEnabled()
    {
        var services = _services!;
        var settings = services.GetRequiredService<ISettingsStore>().Current.Unimus;
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Url))
        {
            return;
        }

        var token = services.GetRequiredService<IUnimusTokenProtector>().Load();
        if (string.IsNullOrWhiteSpace(token))
        {
            _logger?.LogWarning("Unimus is enabled but no API token is stored");
            return;
        }

        if (!UnimusConnection.TryParseWebRoot(settings.Url, out var webRoot, out var error) || webRoot is null)
        {
            _logger?.LogWarning("Unimus's configured URL is invalid: {Error}", error);
            return;
        }

        services.GetRequiredService<IUnimusApi>().Configure(new UnimusConnection(webRoot, token, settings.AllowUntrustedCertificate, trustedCertificates: settings.TrustedCertificates));
    }

    /// <summary>Where builds up to 2.0.0-preview.14 kept sensor definitions: beside the .app, AppImage or executable.</summary>
    private static SensorDefinitionPaths LegacySensorDefinitionPaths() => SensorDefinitionPaths.ForInstallation(AppContext.BaseDirectory,
        OperatingSystem.IsMacOS(), OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPIMAGE") : null);

    /// <summary>
    /// Everything the shared view models need, registered as the WPF app's
    /// App.BuildServices does - with this app's own window service, and
    /// stand-ins for what isn't here yet (PreviewPlatformServices).
    /// </summary>
    private static ServiceProvider BuildServices(DemoMode demo)
    {
        var services = new ServiceCollection();
        services.AddSingleton(demo);
        services.AddSingleton<ICrashReporter>(Program.Reports);
        services.AddSingleton<IAppMetrics>(Program.Metrics);

        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddDebug();
            builder.AddProvider(new FileLoggerProvider(LogLevel.Information));
        });

        services.AddDesktopNmsCore();
        services.AddSingleton<DesktopNMS.Core.SignIn.IWebSignIn, AvaloniaWebSignIn>();
        services.AddSingleton(_ => new SensorDefinitionStore(SensorDefinitionLocation.InDataDirectory(AppPaths.DataDirectory)));
        services.AddSingleton(_ => new VulnerabilityDefinitionStore(VulnerabilityDefinitionLocation.InDataDirectory(AppPaths.DataDirectory)));

        // Secrets are encrypted per OS (#154): DPAPI on Windows, a key in the
        // macOS Keychain or the Linux Secret Service elsewhere.
        services.AddSingleton<ISecretProtector>(sp => SecretProtectors.ForThisPlatform(sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<ITokenProtector, TokenProtector>();
        services.AddSingleton<IUnimusTokenProtector, UnimusTokenProtector>();
        services.AddSingleton<IGraylogPasswordProtector, GraylogPasswordProtector>();
        services.AddSingleton<IChatGptCredentialStore, ChatGptCredentialStore>();
        services.AddSingleton<IIntelligenceChatStore, IntelligenceChatStore>();
        services.AddSingleton<DesktopNMS.Core.SignIn.ICertificateProbe, DesktopNMS.Core.SignIn.CertificateProbe>();

        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<IConnectionState>(sp => sp.GetRequiredService<ISessionService>());
        services.AddSingleton<IDeviceCache, DeviceCache>();
        services.AddSingleton<IAlertRuleCache, AlertRuleCache>();
        services.AddSingleton<IDeviceGroupMembershipService, DeviceGroupMembershipService>();
        services.AddSingleton<IMapLayoutStore, MapLayoutStore>();
        services.AddSingleton<MapTileService>();
        services.AddSingleton<IMapTileService>(sp => sp.GetRequiredService<MapTileService>());
        services.AddSingleton<IMapTiles>(sp => sp.GetRequiredService<MapTileService>());
        services.AddSingleton<ICustomMapStore, CustomMapStore>();
        services.AddSingleton<IUnimusDeviceResolver, UnimusDeviceResolver>();
        services.AddSingleton<AvaloniaAppActivity>();
        services.AddSingleton<IAppActivity>(sp => sp.GetRequiredService<AvaloniaAppActivity>());
        services.AddSingleton<AlertMonitor>();
        services.AddSingleton<SensorMonitor>();
        services.AddSingleton<DeviceMonitor>();
#if WINDOWS
        services.AddSingleton<ITrayNotifier, WindowsBalloonNotifier>();
        services.AddSingleton<AlertNotificationService>();
        services.AddSingleton<IAlertNotificationService>(sp => sp.GetRequiredService<AlertNotificationService>());
#else
        services.AddSingleton<INativeNotificationBackend>(sp => OperatingSystem.IsMacOS()
            ? new MacNotificationBackend(sp.GetRequiredService<ILogger<MacNotificationBackend>>())
            : new LinuxNotificationBackend(sp.GetRequiredService<ILogger<LinuxNotificationBackend>>()));
        services.AddSingleton<IAlertNotificationService, NativeAlertNotifications>();
#endif
        services.AddSingleton<IStartupRegistration, PlatformStartupRegistration>();
        services.AddSingleton<IUpdateInstallation, PlatformUpdateInstallation>();
        services.AddSingleton<IUpdateAnnouncements, PlatformUpdateAnnouncements>();
        services.AddSingleton<IUpdateCheckService, DesktopUpdateService>();
        services.AddSingleton<WindowService>();
        services.AddSingleton<IWindowService>(sp => sp.GetRequiredService<WindowService>());
        services.AddSingleton<ISelfActionTracker, SelfActionTracker>();
        services.AddSingleton<NotificationRuleService>();
        services.AddSingleton<IDashboardLayoutService, DashboardLayoutService>();
        services.AddSingleton<IFleetLinks, FleetLinks>();
        services.AddSingleton<IDependencies, Dependencies>();
        services.AddSingleton<IFleetPorts, FleetPorts>();
        services.AddSingleton<INeighbourDirectory, NeighbourDirectory>();
        services.AddSingleton<McpToolHost>();
        services.AddSingleton<DesktopNMS.Services.Intelligence.OtherAgents.OtherAgentTools>();

        // Agent providers (#316): each runs in an empty folder of DashyNMS's own, so it never sees a project.
        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.IAgentProvider>(sp => new DesktopNMS.Services.Intelligence.Agents.CodexAgentProvider(
            System.IO.Path.Combine(AppPaths.DataDirectory, "intelligence", "agents", "codex"),
            sp.GetRequiredService<ILogger<DesktopNMS.Services.Intelligence.Agents.CodexAgentProvider>>()));
        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.IAgentProvider>(sp => new DesktopNMS.Services.Intelligence.Agents.ClaudeCodeAgentProvider(
            System.IO.Path.Combine(AppPaths.DataDirectory, "intelligence", "agents", "claude-code"),
            sp.GetRequiredService<ILogger<DesktopNMS.Services.Intelligence.Agents.ClaudeCodeAgentProvider>>()));
        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.IAgentProvider>(sp => new DesktopNMS.Services.Intelligence.Agents.CopilotAgentProvider(
            System.IO.Path.Combine(AppPaths.DataDirectory, "intelligence", "agents", "copilot"),
            sp.GetRequiredService<ILogger<DesktopNMS.Services.Intelligence.Agents.CopilotAgentProvider>>()));
        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.IAgentProvider>(sp => new DesktopNMS.Services.Intelligence.Agents.GeminiAgentProvider(
            System.IO.Path.Combine(AppPaths.DataDirectory, "intelligence", "agents", "gemini"),
            sp.GetRequiredService<ILogger<DesktopNMS.Services.Intelligence.Agents.GeminiAgentProvider>>()));

        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.ILocalModelKeyStore, LocalModelKeyStore>();
        services.AddSingleton<DesktopNMS.Services.Intelligence.Agents.IAgentProvider>(sp => new DesktopNMS.Services.Intelligence.Agents.LocalAgentProvider(
            sp.GetRequiredService<DesktopNMS.Services.Intelligence.Agents.ILocalModelKeyStore>(),
            sp.GetRequiredService<ILogger<DesktopNMS.Services.Intelligence.Agents.LocalAgentProvider>>()));

        services.AddSingleton<IAdvisoryNotificationPreferencesStore, AdvisoryNotificationPreferencesStore>();
        services.AddSingleton<IAdvisoryService, AdvisoryService>();
        services.AddSingleton<AdvisoryNotificationService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<TrayViewModel>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<DeviceListViewModel>();
        services.AddSingleton<VulnerabilitiesViewModel>();
        services.AddSingleton<PollerStatusViewModel>();
        services.AddSingleton<PollerPerformanceViewModel>();
        services.AddSingleton<FleetPortsViewModel>();
        services.AddSingleton<PortGroupsViewModel>();
        services.AddSingleton<RoutingPresence>();
        services.AddSingleton<RoutingPageServices>();
        services.AddSingleton<BgpPageViewModel>();
        services.AddSingleton<OspfPageViewModel>();
        services.AddSingleton<VrfsPageViewModel>();
        services.AddSingleton<RoutingPages>();
        services.AddSingleton<FleetWirelessViewModel>();
        services.AddSingleton<BackupsViewModel>();
        services.AddSingleton<DependenciesViewModel>();
        services.AddSingleton<DependencyMapViewModel>();
        services.AddSingleton<HealthViewModel>();
        // Saving a chat as Markdown or PDF (#315); the PDF is drawn with Avalonia's Skia.
        services.AddSingleton<IIntelligenceChatPdfWriter, IntelligenceChatPdfWriter>();
        services.AddSingleton(provider => new IntelligenceChatExporter(provider.GetRequiredService<IIntelligenceChatPdfWriter>()));
        services.AddSingleton<IntelligenceViewModel>();
        services.AddSingleton<NetworkSearchViewModel>();
        // The user guide for this version (#604). The demo contacts nothing, so its pages are the bundled ones.
        services.AddSingleton(_ => DesktopNMS.Services.Help.BundledHelp.CreateService(DesktopUpdateService.RunningVersion()));
        services.AddSingleton(provider => new HelpViewModel(provider.GetRequiredService<DesktopNMS.Core.Help.HelpGuideService>(),
            provider.GetRequiredService<IWindowService>(), mayRefresh: !demo.IsActive));
        services.AddSingleton<IDashboardIntelligence, DashboardIntelligence>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<GroupsViewModel>();
        services.AddSingleton<LocationsViewModel>();
        services.AddSingleton<NeighboursViewModel>();
        services.AddSingleton<RulesViewModel>();
        services.AddSingleton<TemplatesViewModel>();
        services.AddSingleton<NetworkMapViewModel>();
        services.AddSingleton<GeoMapViewModel>();
        services.AddSingleton<CustomMapLiveSource>();
        services.AddSingleton<CustomMapsViewModel>();
        services.AddSingleton<CustomMapViewers>();
        services.AddSingleton<LogsViewModel>();
        services.AddTransient<ConnectionViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<AddDeviceViewModel>();
        services.AddTransient<BulkAddDevicesViewModel>();
        services.AddTransient<DeviceGroupEditorViewModel>();
        services.AddTransient<AddDevicesToGroupViewModel>();
        services.AddTransient<NewPortGroupViewModel>();
        services.AddTransient<AddPortsToGroupViewModel>();
        services.AddTransient<EditPortDescriptionViewModel>();
        services.AddTransient<EditParentsViewModel>();
        services.AddTransient<SuggestParentsViewModel>();
        services.AddTransient<LocationEditorViewModel>();
        services.AddTransient<NeighbourViewEditorViewModel>();
        services.AddTransient<MaintenanceScheduleViewModel>();
        services.AddTransient<RuleEditorViewModel>();
        services.AddTransient<AlertTemplateEditorViewModel>();
        return services.BuildServiceProvider();
    }
}
