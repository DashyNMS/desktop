using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #679: Neighbours table skeleton during initial load,
/// hidden state counts until loaded, labelled New view button, single-line
/// clamped descriptions with inline expansion, non-clipping Errors and MAC
/// columns with one-click Copy MAC, accessible names, and >= 12 px typography.
/// </summary>
public sealed class NeighboursViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, double width = 1072, double height = 800, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            Content = content,
        };
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return window;
    }

    [AvaloniaFact]
    public void Shows_table_skeleton_and_hides_state_counts_while_loading()
    {
        var tcs = new TaskCompletionSource<NeighbourSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = CreateViewModel(tcs.Task);
        vm.OnShown();

        var view = new NeighboursView { DataContext = vm };
        var window = HostWithTheme(view);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var skeleton = Assert.IsType<Border>(view.FindControl<Border>("SkeletonView"));
            var countsPanel = Assert.IsType<StackPanel>(view.FindControl<StackPanel>("StateCountsPanel"));
            var grid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("NeighboursGrid"));
            var newViewButton = Assert.IsType<Button>(view.FindControl<Button>("NewViewButton"));

            Assert.True(skeleton.IsVisible);
            Assert.False(countsPanel.IsVisible);
            Assert.False(grid.IsVisible);
            Assert.Equal("New neighbourhood", AutomationProperties.GetName(newViewButton));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1072, 800, "Dark")]
    [InlineData(1712, 1080, "Dark")]
    [InlineData(1072, 800, "Light")]
    [InlineData(1712, 1080, "Light")]
    public void Loaded_table_keeps_equal_one_line_rows_non_clipping_mac_and_12px_floor(double contentWidth, double height, string themeName)
    {
        var n1 = new Neighbour(
            Name: "ap-lobby",
            Description: "Cisco IOS Software\nVersion 17.9.4\nCopyright Example\nLine 4",
            RemotePort: "eth0",
            Mac: "aa:bb:cc:dd:ee:01",
            Protocol: "lldp",
            SwitchDeviceId: 1,
            SwitchPortId: 10,
            RemoteDeviceId: null,
            Active: true);
        var ports = new Dictionary<int, Port>
        {
            [10] = new Port { PortId = 10, DeviceId = 1, IfName = "Gi1/0/1", IfOperStatus = "up", IfAdminStatus = "up" },
        };
        var snapshot = new NeighbourSnapshot(
            new[] { n1 },
            ports,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            DateTimeOffset.UtcNow);

        using var vm = CreateViewModel(Task.FromResult(snapshot));
        vm.OnShown();

        var view = new NeighboursView { DataContext = vm };
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = HostWithTheme(view, contentWidth, height, variant);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var skeleton = Assert.IsType<Border>(view.FindControl<Border>("SkeletonView"));
            var countsPanel = Assert.IsType<StackPanel>(view.FindControl<StackPanel>("StateCountsPanel"));
            var grid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("NeighboursGrid"));

            Assert.False(skeleton.IsVisible);
            Assert.True(countsPanel.IsVisible);
            Assert.True(grid.IsVisible);

            var descCol = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "Description");
            var errorsCol = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "Errors");
            var macCol = grid.Columns.OfType<DataGridTemplateColumn>().Single(c => (string?)c.Header == "MAC");

            Assert.True(errorsCol.MinWidth >= 88);
            Assert.True(macCol.MinWidth >= 180);

            var sample = Assert.Single(vm.Items);
            var descCell = Assert.IsType<Grid>(descCol.CellTemplate!.Build(sample));
            descCell.DataContext = sample;
            var descText = descCell.Children.OfType<TextBlock>().Single();
            Assert.Equal(1, descText.MaxLines);
            Assert.Equal(TextTrimming.CharacterEllipsis, descText.TextTrimming);

            var macCell = Assert.IsType<Grid>(macCol.CellTemplate!.Build(sample));
            macCell.DataContext = sample;
            var macText = macCell.Children.OfType<TextBlock>().Single();
            var copyButton = macCell.Children.OfType<Button>().Single();
            Assert.Equal(TextTrimming.None, macText.TextTrimming);
            Assert.Contains("Copy MAC address", AutomationProperties.GetName(copyButton));

            foreach (var tb in view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                Assert.True(tb.FontSize >= 12, $"TextBlock '{tb.Text}' has FontSize {tb.FontSize} < 12.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static NeighboursViewModel CreateViewModel(Task<NeighbourSnapshot> snapshotTask)
    {
        var directory = Proxy<INeighbourDirectory>((method, _) =>
            method.Name == nameof(INeighbourDirectory.GetAsync) ? snapshotTask : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var appSettings = new AppSettings();
        var settings = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? appSettings : null);
        var devices = Proxy<IDeviceCache>((_, _) => null);
        var windows = Proxy<IWindowService>((_, _) => null);

        return new NeighboursViewModel(directory, client, session, settings, devices, windows, NullLogger<NeighboursViewModel>.Instance);
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
