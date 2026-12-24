using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Updates;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.Services.Intelligence.Agents;
using DesktopNMS.Services.Intelligence.OtherAgents;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Settings › Intelligence › Other agents (#333) as it's used: by keyboard, read aloud, and at the window's smallest size.</summary>
public sealed class OtherAgentsUiTests
{
    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public async Task Nothing_is_written_until_the_change_has_been_shown_and_confirmed(string themeName)
    {
        var home = Directory.CreateDirectory(Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp", "dnms-" + Guid.NewGuid().ToString("N")[..12])).FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".cursor"));
            var file = Path.Combine(home, ".cursor", "mcp.json");
            var launcher = Path.Combine(home, "dashynms-mcp");
            await File.WriteAllTextAsync(launcher, string.Empty);
            var settings = new InMemorySettings();
            var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
            await using var host = new McpToolHost(session, settings, Proxy<IUnimusTokenProtector>((_, _) => null), Proxy<IGraylogPasswordProtector>((_, _) => null), NullLoggerFactory.Instance);
            await using var tools = new OtherAgentTools(host, session, settings, NullLogger.Instance, false, new AgentToolsLauncher(launcher, null),
                AgentHandoff.AddressFor(home), new OtherAgentPlaces(home, Path.Combine(home, "AppData"), Path.Combine(home, "Local"), _ => null, _ => null));
            var page = Settings(settings, session, tools);
            page.SelectedSection = SettingsSection.Intelligence;

            var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
            var window = new SettingsWindow(page) { RequestedThemeVariant = variant };
            window.Resources.MergedDictionaries.Add((ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml")));
            window.Resources["MonoFont"] = FontFamily.Default;
            window.Show();
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            try
            {
                await UntilAsync(() => page.OtherAgents.Agents.Count == 1);
                var add = Button(window, "Add to Cursor");
                Assert.True(add.IsEffectivelyVisible);
                add.Focus();
                window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                await UntilAsync(() => page.OtherAgents.IsAdding && window.FocusManager?.GetFocusedElement() is Button { Content: "Cancel" });
                var change = Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(), t => AutomationProperties.GetName(t) == "What will be added");
                Assert.Contains(AgentHandoff.AddressKey, change.Text, StringComparison.Ordinal);

                // Both buttons fit at the smallest size the window goes to.
                var confirm = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Add" && b.IsEffectivelyVisible);
                Assert.True(new Rect(window.ClientSize).Contains(confirm.Bounds.TransformToAABB(confirm.GetVisualParent()!.TransformToVisual(window)!.Value)));

                // The window's shortcuts don't reach behind the panel.
                window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
                Dispatcher.UIThread.RunJobs();
                Assert.False(window.FindControl<TextBox>("SettingsSearchBox")!.IsFocused);

                // Esc leaves the panel, not Settings, and writes nothing.
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.False(page.OtherAgents.IsAdding, $"Still adding; busy {page.OtherAgents.IsBusy}");
                Assert.True(window.IsVisible);
                Assert.False(File.Exists(file), "It wrote " + (File.Exists(file) ? File.ReadAllText(file) : string.Empty));

                add.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                confirm.Command!.Execute(null);
                await UntilAsync(() => !page.OtherAgents.IsAdding && page.OtherAgents.Agents.Single().IsAdded);
                Assert.True(File.Exists(file));
                Assert.True(Button(window, "Remove from Cursor").IsEffectivelyVisible);
                Assert.False(page.HasUnsavedChanges);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static Button Button(Window window, string name)
        => Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == name && b.IsEffectivelyVisible);

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var tries = 0; ; tries++)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return;
            Assert.True(tries < 500, "It didn't finish.");
            await Task.Delay(20);
        }
    }

    private static SettingsViewModel Settings(ISettingsStore store, ISessionService session, OtherAgentTools tools)
    {
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var windows = Proxy<IWindowService>((_, _) => null);
        var intelligence = new IntelligenceViewModel(Proxy<IChatGptCredentialStore>((_, _) => null), null!, session, windows, devices, client, store,
            new AlertMonitor(client, null!, store, null!, devices, NullLogger<AlertMonitor>.Instance), Proxy<IIntelligenceChatStore>((_, _) => null), NullLogger<IntelligenceViewModel>.Instance);
        return new SettingsViewModel(store, Proxy<IStartupRegistration>((_, _) => false), Proxy<IAlertNotificationService>((_, _) => null),
            Proxy<IUpdateCheckService>((method, _) => method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult<UpdateCheckResult?>(null) : null),
            windows, session, client, Proxy<IUnimusApi>((_, _) => null), Proxy<IUnimusTokenProtector>((_, _) => null), Proxy<IUnimusDeviceResolver>((_, _) => null),
            Proxy<IGraylogApi>((_, _) => null), Proxy<IGraylogPasswordProtector>((_, _) => null), Proxy<ICustomMapStore>((_, _) => null), intelligence, otherAgents: tools);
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
            => targetMethod is null ? null : Handler?.Invoke(targetMethod, args)
                ?? (targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null);
    }
}
