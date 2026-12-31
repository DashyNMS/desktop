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
/// #822: a stored Unimus token or Graylog password shows the same banner as the
/// server's, with buttons a screen reader can tell apart.
/// </summary>
public sealed class SavedSecretBannerUiTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    [AvaloniaFact]
    public void How_old_a_backup_can_be_is_set_beside_Unimus()
    {
        var vm = CreateSettingsViewModel(new InMemorySettings());
        vm.SelectedSection = SettingsSection.Integrations;
        var window = new SettingsWindow(vm);
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Show();
        try
        {
            var box = window.FindControl<NumericUpDown>("BackupOverdueDaysBox")!;
            Assert.True(box.IsEffectivelyVisible);
            Assert.Equal((7, 1, 365), (box.Value, box.Minimum, box.Maximum));

            box.Value = 30;
            Assert.Equal(30, vm.BackupOverdueDays);

            // Closing with a change to save would ask about it.
            box.Value = 7;
            Assert.False(vm.HasUnsavedChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(SettingsSection.Integrations, "Unimus API token")]
    [InlineData(SettingsSection.Graylog, "Graylog password")]
    public void A_stored_secret_shows_a_banner_that_replace_and_clear_swap_for_the_box(SettingsSection section, string secret)
    {
        var vm = CreateSettingsViewModel(new InMemorySettings());
        vm.SelectedSection = section;
        var window = new SettingsWindow(vm);
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Show();
        try
        {
            AssertShown(window, $"Replace {secret}", $"Clear {secret}");

            Press(window, $"Replace {secret}");
            AssertShown(window, secret, $"Keep existing {secret}");

            Press(window, $"Keep existing {secret}");
            AssertShown(window, $"Replace {secret}", $"Clear {secret}");

            Press(window, $"Clear {secret}");
            AssertShown(window, secret);
        }
        finally
        {
            window.Close();
        }

        void AssertShown(Window shown, params string[] expected)
        {
            shown.UpdateLayout();
            Assert.Equal(expected.Order(), Named(shown).Where(n => n.Contains(secret, StringComparison.Ordinal)).Order());
        }
    }

    [AvaloniaFact]
    public void The_server_banner_has_no_clear_button()
    {
        var vm = CreateSettingsViewModel(new InMemorySettings());
        vm.SelectedSection = SettingsSection.Server;
        var window = new SettingsWindow(vm);
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.Contains("Replace API token", Named(window));
            Assert.DoesNotContain("Clear API token", Named(window));
        }
        finally
        {
            window.Close();
        }
    }

    private static string[] Named(Window window) => window.GetVisualDescendants().OfType<Control>()
        .Where(c => c is Button or TextBox && c.IsEffectivelyVisible)
        .Select(AutomationProperties.GetName)
        .OfType<string>()
        .ToArray();

    private static void Press(Window window, string name)
    {
        var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
        Assert.True(button.IsEffectivelyEnabled);
        button.Command!.Execute(button.CommandParameter);
    }

    private static SettingsViewModel CreateSettingsViewModel(
        ISettingsStore store)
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
            Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? true : null),
            session,
            client,
            Proxy<IUnimusApi>((_, _) => null),
            Proxy<IUnimusTokenProtector>((method, _) => method.Name == "get_HasStoredToken" ? true : null),
            Proxy<IUnimusDeviceResolver>((_, _) => null),
            Proxy<IGraylogApi>((_, _) => null),
            Proxy<IGraylogPasswordProtector>((method, _) => method.Name == "get_HasStoredPassword" ? true : null),
            Proxy<ICustomMapStore>((_, _) => null),
            intelligence);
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
