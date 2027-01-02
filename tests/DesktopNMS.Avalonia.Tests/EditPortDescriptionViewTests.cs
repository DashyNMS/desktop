using System.Net;
using System.Net.Http;
using System.Reflection;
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
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for the pencil under a table of ports, and the dialog it opens (#839).</summary>
public sealed class EditPortDescriptionViewTests
{
    private readonly List<string> _sent = [];
    private LibreNmsApiException? _readError;

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void The_dialog_starts_in_the_box_and_Enter_saves(string theme)
    {
        var window = Dialog();
        Show(window, theme, () =>
        {
            var box = window.FindControl<TextBox>("DescriptionBox")!;
            Assert.Equal("core uplink", box.Text);
            Assert.True(box.IsFocused);
            Assert.Equal("Description", AutomationProperties.GetName(box));
            Assert.Contains("not the device", AutomationProperties.GetHelpText(box));
            Assert.Contains("next poll", AutomationProperties.GetHelpText(box));

            // An error is read out instead, until it's put right.
            box.Text = "repoll";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle(window);
            Assert.Contains("can't store", AutomationProperties.GetHelpText(box));
            Assert.Empty(_sent);

            box.Text = "Link to core";
            Settle(window);
            Assert.Contains("not the device", AutomationProperties.GetHelpText(box));
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle(window);

            Assert.Equal(["Link to core"], _sent);
            Assert.Equal(new PortDescriptionEdit("Link to core"), window.Edit);
            Assert.False(window.IsVisible);
        });
    }

    [AvaloniaFact]
    public void A_failed_read_says_why_and_offers_another_try()
    {
        _readError = new LibreNmsApiException("x", HttpStatusCode.BadRequest, "Invalid port ID.");
        var window = Dialog();
        Show(window, "Dark", () =>
        {
            var (box, retry, save) = (window.FindControl<TextBox>("DescriptionBox")!, window.FindControl<Button>("RetryButton")!, window.FindControl<Button>("SaveButton")!);
            Assert.True(retry.IsEffectivelyVisible);
            Assert.False(box.IsEffectivelyEnabled);
            Assert.False(save.IsEffectivelyEnabled);

            _readError = null;
            retry.Command!.Execute(null);
            Settle(window);
            Assert.False(retry.IsEffectivelyVisible);
            Assert.True(box.IsFocused);
            Assert.True(save.IsEffectivelyEnabled);
        });
    }

    [AvaloniaFact]
    public void The_pencil_shows_for_a_port_LibreNMS_knows_and_is_off_with_the_reason_once_refused()
    {
        var permissions = new ApiPermissions();
        var before = PermissionGate.Source;
        PermissionGate.Source = permissions;
        try
        {
            var settings = new AppSettings();
            var vm = new PortGraphsPanelViewModel(Client(), Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null), NullLogger.Instance);
            var view = new PortGraphsPanel { DataContext = vm };
            var window = new Window { Width = 900, Height = 480, Content = view };
            Show(window, "Dark", () =>
            {
                var pencil = view.FindControl<Button>("EditDescriptionButton")!;
                vm.Show(1, null, "phone", " - port 99 on sw-a", "unknown");
                Settle(window);
                Assert.False(pencil.IsEffectivelyVisible);

                // A long description can't push it out of the smallest window.
                vm.Show(1, "Gi1", "Gi1", " - " + new string('x', 255), portId: 7);
                Settle(window);
                Assert.True(pencil.IsEffectivelyVisible);
                Assert.Equal("Edit port description", AutomationProperties.GetName(pencil));
                Assert.InRange(pencil.TranslatePoint(new(pencil.Bounds.Width, 0), view)!.Value.X, 0, view.Bounds.Width);

                // A wide window has room for more of it.
                var header = view.FindControl<DockPanel>("HeaderText")!;
                var narrow = header.Bounds.Width;
                window.Width = 1700;
                Settle(window);
                Assert.True(header.Bounds.Width > narrow + 200);

                Assert.True(permissions.Learn(HttpMethod.Patch, "ports/7/description", new LibreNmsApiException("refused", HttpStatusCode.Forbidden)));
                Settle(window);
                Assert.False(pencil.IsEnabled);
                Assert.Equal(permissions.Reason(ApiPermission.EditPorts), ToolTip.GetTip(pencil));
            });
        }
        finally
        {
            PermissionGate.Source = before;
        }
    }

    private EditPortDescriptionWindow Dialog()
    {
        var vm = new EditPortDescriptionViewModel(Client(), NullLogger<EditPortDescriptionViewModel>.Instance);
        vm.Initialize(7, "Gi1", "sw-a");
        return new EditPortDescriptionWindow(vm);
    }

    private static void Show(Window window, string theme, Action test)
    {
        window.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
        window.Show();
        Settle(window);
        try
        {
            test();
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private ILibreNmsClient Client()
    {
        var ports = Proxy<IPortsApi>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IPortsApi.GetDescriptionAsync):
                    return _readError is { } error ? Task.FromException<PortDescription>(error) : Task.FromResult(new PortDescription("core uplink", false));
                case nameof(IPortsApi.SetDescriptionAsync):
                    _sent.Add((string)args![1]!);
                    return Task.CompletedTask;
                default:
                    return Task.FromResult<PortStatistics?>(null);
            }
        });
        var graphs = Proxy<IGraphsApi>((_, _) => throw new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch { "get_Ports" => ports, "get_Graphs" => graphs, _ => null });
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
