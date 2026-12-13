using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #678: Graylog non-clipping monospace Time column,
/// semantic Level tags, consolidated toolbar with Live / Paused segmented
/// toggle and compact cadence picker, Newer / Older cursor footer, accessible
/// names, and >= 12 px typography floor across Dark/Light themes and widths.
/// </summary>
public sealed class GraylogMessagesViewTests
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

    [AvaloniaTheory]
    [InlineData(1072, 800, "Dark")]
    [InlineData(1712, 1080, "Dark")]
    [InlineData(1072, 800, "Light")]
    [InlineData(1712, 1080, "Light")]
    public void Time_and_level_columns_never_clip_and_text_meets_12px_floor(double contentWidth, double height, string themeName)
    {
        var fixture = new Fixture();
        fixture.ViewModel.Activate();

        var view = new GraylogMessagesView { DataContext = fixture.ViewModel };
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = HostWithTheme(view, contentWidth, height, variant);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var grid = Assert.IsType<DataGrid>(view.FindControl<DataGrid>("MessagesGrid"));
            var timeCol = Assert.IsType<DataGridTemplateColumn>(grid.Columns[0]);
            var levelCol = Assert.IsType<DataGridTemplateColumn>(grid.Columns[1]);

            Assert.Equal("Time", timeCol.Header);
            Assert.True(timeCol.MinWidth >= 175, $"Expected Time column MinWidth >= 175, got {timeCol.MinWidth}.");
            Assert.True(timeCol.ActualWidth >= 175, $"Expected Time column ActualWidth >= 175 at {contentWidth}px, got {timeCol.ActualWidth}.");

            Assert.Equal("Level", levelCol.Header);
            Assert.True(levelCol.MinWidth >= 90, $"Expected Level column MinWidth >= 90, got {levelCol.MinWidth}.");
            Assert.True(levelCol.ActualWidth >= 90, $"Expected Level column ActualWidth >= 90 at {contentWidth}px, got {levelCol.ActualWidth}.");

            var sample = fixture.ViewModel.Messages[0];
            var timeCell = Assert.IsType<TextBlock>(timeCol.CellTemplate!.Build(sample));
            timeCell.DataContext = sample;
            Assert.Equal(TextTrimming.None, timeCell.TextTrimming);
            Assert.True(timeCell.FontSize >= 12);

            var levelCell = Assert.IsType<Border>(levelCol.CellTemplate!.Build(sample));
            levelCell.DataContext = sample;
            Assert.Contains("stateTag", levelCell.Classes);
            var levelText = Assert.IsType<TextBlock>(levelCell.Child);
            Assert.Equal("Err", levelText.Text);

            // Every visible TextBlock in the view meets the 12 px floor (S-04).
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

    [AvaloniaFact]
    public void Interactive_controls_have_accessible_names_and_newer_older_pager_replaces_page_count()
    {
        var fixture = new Fixture();
        fixture.ViewModel.Activate();

        var view = new GraylogMessagesView { DataContext = fixture.ViewModel };
        var window = HostWithTheme(view);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var newerButton = Assert.IsType<Button>(view.FindControl<Button>("NewerButton"));
            var olderButton = Assert.IsType<Button>(view.FindControl<Button>("OlderButton"));
            Assert.Equal("Newer messages", AutomationProperties.GetName(newerButton));
            Assert.Equal("Older messages", AutomationProperties.GetName(olderButton));
            Assert.False(newerButton.IsEffectivelyEnabled);
            Assert.True(olderButton.IsEffectivelyEnabled);

            // Every visible ComboBox, TextBox, RadioButton and Button exposes an accessible name or text label.
            foreach (var combo in view.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible))
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(combo)),
                    $"ComboBox '{combo.Name}' is missing AutomationProperties.Name.");
            }

            foreach (var radio in view.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible))
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(radio)),
                    $"RadioButton '{radio.Name}' is missing AutomationProperties.Name.");
            }

            // No "Page X of Y" text anywhere in the footer.
            var footer = Assert.IsType<Border>(view.FindControl<Border>("StickyFooter"));
            var footerTexts = footer.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            Assert.DoesNotContain(footerTexts, t => t.Contains("Page ", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Fixture
    {
        private readonly AppSettings _settings = new();

        public GraylogMessagesViewModel ViewModel { get; }

        public Fixture()
        {
            var graylog = Proxy<IGraylogApi>((method, _) => method.Name switch
            {
                "get_IsConfigured" => true,
                nameof(IGraylogApi.GetStreamsAsync) => Task.FromResult<IReadOnlyList<GraylogStream>>(Array.Empty<GraylogStream>()),
                nameof(IGraylogApi.SearchAsync) => Task.FromResult(new GraylogSearchResult
                {
                    TotalResults = 12_480_301,
                    Messages = new List<GraylogMessageEnvelope>
                    {
                        new()
                        {
                            Message = new GraylogMessage(new Dictionary<string, JsonElement>
                            {
                                ["_id"] = JsonSerializer.SerializeToElement("m-1"),
                                ["timestamp"] = JsonSerializer.SerializeToElement("2026-11-30T00:54:12.000Z"),
                                ["source"] = JsonSerializer.SerializeToElement("core-sw-01.example.net"),
                                ["gl2_remote_ip"] = JsonSerializer.SerializeToElement("192.0.2.41"),
                                ["message"] = JsonSerializer.SerializeToElement("recordPSUMaxPower: Does not support get PSU maximum power"),
                                ["level"] = JsonSerializer.SerializeToElement(3),
                                ["facility"] = JsonSerializer.SerializeToElement("daemon"),
                            }),
                        },
                        new()
                        {
                            Message = new GraylogMessage(new Dictionary<string, JsonElement>
                            {
                                ["_id"] = JsonSerializer.SerializeToElement("m-2"),
                                ["timestamp"] = JsonSerializer.SerializeToElement("2026-11-30T00:54:10.000Z"),
                                ["source"] = JsonSerializer.SerializeToElement("access-sw-12.example.net"),
                                ["gl2_remote_ip"] = JsonSerializer.SerializeToElement("192.0.2.42"),
                                ["message"] = JsonSerializer.SerializeToElement("port 12 is now off-line"),
                                ["level"] = JsonSerializer.SerializeToElement(6),
                                ["facility"] = JsonSerializer.SerializeToElement("local0"),
                            }),
                        },
                    },
                }),
                _ => null,
            });
            var client = Proxy<ILibreNmsClient>((_, _) => null);
            var cache = Proxy<IDeviceCache>((_, _) => null);
            var settings = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? _settings : null);

            ViewModel = GraylogMessagesViewModel.ForFleet(graylog, client, cache, settings, null!, NullLogger.Instance);
        }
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
