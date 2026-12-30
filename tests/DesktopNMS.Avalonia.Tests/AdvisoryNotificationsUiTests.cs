using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Core.Updates;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence.Agents;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless Avalonia UI tests for #750: Settings › Notifications advisory
/// controls, lock-screen privacy checkbox, accessibility names, and theme rendering.
/// </summary>
public sealed class AdvisoryNotificationsUiTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Settings_notifications_shows_advisory_and_privacy_controls_in_both_themes(string themeName)
    {
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }

        var settings = new InMemorySettings();
        var prefs = new InMemoryAdvisoryPrefs(AdvisoryNotificationOptions.Default);
        var advisories = new DisabledAdvisoryService();
        var vm = CreateSettingsViewModel(settings, prefs, advisories);
        vm.SelectedSection = SettingsSection.Notifications;

        var window = new SettingsWindow(vm)
        {
            RequestedThemeVariant = variant,
        };
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Show();
        try
        {
            var checkBoxes = window.GetVisualDescendants().OfType<CheckBox>().ToList();
            var comboBoxes = window.GetVisualDescendants().OfType<ComboBox>().ToList();

            var advisoryToggle = Assert.Single(checkBoxes, c =>
                string.Equals(AutomationProperties.GetName(c), "Notify once for newly matched advisories", StringComparison.Ordinal));
            var kevToggle = Assert.Single(checkBoxes, c =>
                string.Equals(AutomationProperties.GetName(c), "Only notify for CISA Known Exploited Vulnerabilities", StringComparison.Ordinal));
            var privacyToggle = Assert.Single(checkBoxes, c =>
                string.Equals(AutomationProperties.GetName(c), "Hide device and sensitive details in notifications", StringComparison.Ordinal));
            var severityPicker = Assert.Single(comboBoxes, c =>
                string.Equals(AutomationProperties.GetName(c), "Minimum advisory severity", StringComparison.Ordinal));

            Assert.Equal(false, advisoryToggle.IsChecked);
            Assert.Equal(false, kevToggle.IsChecked);
            Assert.Equal(false, privacyToggle.IsChecked);
            Assert.False(severityPicker.IsEffectivelyEnabled);
            Assert.False(kevToggle.IsEffectivelyEnabled);

            // Opting in enables severity picker + KEV toggle and shows the disabled-checks hint.
            vm.AdvisoryNotificationsEnabled = true;
            Assert.True(severityPicker.IsEffectivelyEnabled);
            Assert.True(kevToggle.IsEffectivelyEnabled);
            Assert.True(vm.ShowVulnerabilityChecksDisabledHint);
        }
        finally
        {
            if (vm.HasUnsavedChanges && vm.RevertCommand.CanExecute(null))
            {
                vm.RevertCommand.Execute(null);
            }
            window.Close();
        }
    }

    /// <summary>Settings over nothing but <paramref name="definitions"/>, for the definitions viewer's tests (#823).</summary>
    internal static SettingsViewModel CreateSettingsViewModel(VulnerabilityDefinitionStore definitions) =>
        CreateSettingsViewModel(new InMemorySettings(), new InMemoryAdvisoryPrefs(AdvisoryNotificationOptions.Default), new DisabledAdvisoryService(), definitions);

    private static SettingsViewModel CreateSettingsViewModel(
        ISettingsStore store,
        IAdvisoryNotificationPreferencesStore advisoryPrefs,
        IAdvisoryService advisories,
        VulnerabilityDefinitionStore? definitions = null)
    {
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var updates = Proxy<IUpdateCheckService>((method, _) =>
            method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult<UpdateCheckResult?>(null) : null);
        var intelligence = new IntelligenceViewModel(
            Proxy<IChatGptCredentialStore>((_, _) => null),
            null!,
            session,
            Proxy<IWindowService>((_, _) => null),
            devices,
            client,
            store,
            new AlertMonitor(client, null!, store, null!, devices, NullLogger<AlertMonitor>.Instance),
            Proxy<IIntelligenceChatStore>((_, _) => null),
            NullLogger<IntelligenceViewModel>.Instance);

        return new SettingsViewModel(
            store,
            Proxy<IStartupRegistration>((_, _) => false),
            Proxy<IAlertNotificationService>((_, _) => null),
            updates,
            Proxy<IWindowService>((_, _) => null),
            session,
            client,
            Proxy<IUnimusApi>((_, _) => null),
            Proxy<IUnimusTokenProtector>((_, _) => false),
            Proxy<IUnimusDeviceResolver>((_, _) => null),
            Proxy<IGraylogApi>((_, _) => null),
            Proxy<IGraylogPasswordProtector>((_, _) => false),
            Proxy<ICustomMapStore>((_, _) => null),
            intelligence,
            vulnerabilityDefinitions: definitions,
            advisoryNotificationPreferences: advisoryPrefs,
            advisories: advisories);
    }

    private sealed class InMemorySettings : ISettingsStore
    {
        public AppSettings Current { get; private set; } = new();
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Replace(AppSettings updated) { Current = updated; Changed?.Invoke(this, updated); }
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
    }

    private sealed class InMemoryAdvisoryPrefs(AdvisoryNotificationOptions initial) : IAdvisoryNotificationPreferencesStore
    {
        public AdvisoryNotificationOptions Current { get; private set; } = initial;
        public event EventHandler<AdvisoryNotificationOptions>? Changed;
        public void Save(AdvisoryNotificationOptions options)
        {
            Current = options.Normalise();
            Changed?.Invoke(this, Current);
        }
    }

    private sealed class DisabledAdvisoryService : IAdvisoryService
    {
        public AdvisorySnapshot Snapshot { get; } = new(false, false, null, null, null, null, false, []);
        public bool IsEnabled => false;
        public bool IsRefreshing => false;
        public string? ProgressText => null;
        public string? ErrorMessage => null;
        public bool IsDemoMode => false;
        public bool HasConnection => true;
        public string? ActiveScopeKey => "acct-a|https://nms.example.net";
        public event EventHandler? Changed { add { } remove { } }
        public Task EnableAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(bool manual = true, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Disable() { }
        public DeviceAdvisoryResult? GetDeviceResult(int deviceId) => null;
        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }
        public void Dispose() { }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FuncProxy>();
        ((FuncProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private class FuncProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            var result = Handler?.Invoke(targetMethod, args);
            if (result is not null) return result;
            return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}
