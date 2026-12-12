using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Verifies the navigation rail active-item styling, badge non-overlap/non-clipping,
/// and status-bar Refresh now button contrast and accessibility introduced in #669.
/// </summary>
public sealed class MainWindowShellTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static ResourceDictionary ApplyTheme(Window window)
    {
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return palette;
    }

    [AvaloniaFact]
    public void Selected_rail_button_uses_tint_and_bold_without_a_side_bar()
    {
        var window = new Window { Width = 320, Height = 200 };
        ApplyTheme(window);

        var button = new Button
        {
            Classes = { "rail", "selected" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new SymbolIcon { Symbol = Symbol.Alert },
                    new TextBlock { Text = "Alerts", VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        window.Content = button;
        window.Show();
        window.UpdateLayout();

        var borders = button.GetVisualDescendants().OfType<Border>().ToList();
        Assert.Contains(borders, b => b.Name == "Root");
        Assert.DoesNotContain(borders, b => b.Name == "Bar");
        Assert.Equal(FontWeight.SemiBold, button.FontWeight);

        window.Close();
    }

    [AvaloniaFact]
    public void Expanded_alert_badge_does_not_overlap_alerts_label_and_collapsed_badge_stays_inside_rail()
    {
        var window = new Window { Width = 400, Height = 200 };
        ApplyTheme(window);

        var label = new TextBlock { Text = "Alerts", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        var button = new Button
        {
            Classes = { "rail", "selected" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new SymbolIcon { Symbol = Symbol.Alert },
                    label,
                },
            },
        };

        var badge = new Border
        {
            Background = Brushes.Firebrick,
            CornerRadius = new CornerRadius(9),
            MinWidth = 20,
            Height = 18,
            Padding = new Thickness(6, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
            Child = new TextBlock { Text = "99+", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
        };

        var rail = new Border
        {
            Width = 208,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Child = new Panel { Children = { button, badge } },
        };

        window.Content = rail;
        window.Show();
        window.UpdateLayout();

        var labelTopLeft = label.TranslatePoint(new Point(0, 0), rail)!.Value;
        var labelRect = new Rect(labelTopLeft, label.Bounds.Size);
        var badgeTopLeft = badge.TranslatePoint(new Point(0, 0), rail)!.Value;
        var badgeRect = new Rect(badgeTopLeft, badge.Bounds.Size);

        Assert.False(labelRect.Intersects(badgeRect), $"Expanded badge {badgeRect} overlapped Alerts label {labelRect}.");
        Assert.True(badgeRect.Right <= rail.Bounds.Width, $"Expanded badge {badgeRect} clipped past rail width {rail.Bounds.Width}.");

        // Collapsed rail (57 px): corner badge right-aligned with 4 px margin must stay within rail bounds.
        label.IsVisible = false;
        rail.Width = 57;
        badge.MinWidth = 18;
        badge.Padding = new Thickness(4, 0);
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(0, 2, 4, 0);
        window.UpdateLayout();

        var collapsedTopLeft = badge.TranslatePoint(new Point(0, 0), rail)!.Value;
        var collapsedRect = new Rect(collapsedTopLeft, badge.Bounds.Size);
        Assert.True(collapsedRect.Left >= 0 && collapsedRect.Right <= rail.Bounds.Width,
            $"Collapsed badge {collapsedRect} clipped outside 57 px rail.");

        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Status_action_button_meets_wcag_aa_contrast_and_text_floor_in_both_themes(string themeName)
    {
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        var window = new Window { Width = 320, Height = 120, RequestedThemeVariant = variant };
        var palette = ApplyTheme(window);

        var refresh = new Button
        {
            Classes = { "statusAction" },
            Content = "Refresh now",
        };
        AutomationProperties.SetName(refresh, "Refresh now");
        window.Content = refresh;
        window.Show();
        window.UpdateLayout();

        Assert.True(refresh.FontSize >= 12, $"Expected FontSize >= 12, got {refresh.FontSize}.");
        Assert.Equal("Refresh now", AutomationProperties.GetName(refresh));

        Assert.True(palette.TryGetResource("LinkBrush", variant, out var linkObj));
        Assert.True(palette.TryGetResource("SurfaceBrush", variant, out var surfaceObj));
        Assert.True(palette.TryGetResource("AccentSubtleBrush", variant, out var subtleObj));
        var link = Assert.IsType<SolidColorBrush>(linkObj).Color;
        var surface = Assert.IsType<SolidColorBrush>(surfaceObj).Color;
        var subtleBrush = Assert.IsType<SolidColorBrush>(subtleObj);
        var subtle = Color.FromArgb((byte)Math.Round(subtleBrush.Color.A * subtleBrush.Opacity), subtleBrush.Color.R, subtleBrush.Color.G, subtleBrush.Color.B);

        var ratio = ThemeSetup.ContrastRatio(link, surface);
        Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
            $"Expected Refresh now contrast >= 4.5:1 in {themeName}, got {ratio:F2}:1.");

        // Pressed state: must keep full opacity on PART_ContentPresenter and meet AA over AccentSubtleBrush composited onto SurfaceBrush.
        ((IPseudoClasses)refresh.Classes).Set(":pressed", true);
        window.UpdateLayout();
        var presenter = refresh.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.Equal(1.0, presenter.Opacity);

        var pressedBackground = CompositeOver(subtle, surface);
        var pressedForeground = CompositeOver(Color.FromArgb((byte)Math.Round(link.A * presenter.Opacity), link.R, link.G, link.B), pressedBackground);
        var pressedRatio = ThemeSetup.ContrastRatio(pressedForeground, pressedBackground);
        Assert.True(pressedRatio >= ThemeSetup.MinimumTextContrast,
            $"Expected pressed Refresh now contrast >= 4.5:1 in {themeName}, got {pressedRatio:F2}:1.");

        window.Close();
    }

    private static Color CompositeOver(Color fg, Color bg)
    {
        var a = fg.A / 255.0;
        var inv = 1.0 - a;
        return Color.FromRgb(
            (byte)Math.Round(fg.R * a + bg.R * inv),
            (byte)Math.Round(fg.G * a + bg.G * inv),
            (byte)Math.Round(fg.B * a + bg.B * inv));
    }
}
