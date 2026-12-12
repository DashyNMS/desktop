using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #668: chrome-less modal dialogs with owner scrim,
/// typed device-delete confirmation, warning banner in Schedule maintenance,
/// sticky save footer and Danger zone isolation in EditSection, and AA contrast
/// for the new warning/danger tokens.
/// </summary>
public sealed class DeviceEditAndDialogTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static void ApplyTheme(Window window)
    {
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Warning_tag_and_danger_button_foregrounds_meet_wcag_aa_in_both_themes(string themeName)
    {
        var palette = LoadPalette();
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        Assert.True(palette.TryGetResource("SurfaceBrush", variant, out var surfaceObj));
        Assert.True(palette.TryGetResource("WarningSoftBrush", variant, out var warnSoftObj));
        Assert.True(palette.TryGetResource("WarningTagForegroundBrush", variant, out var warnFgObj));
        Assert.True(palette.TryGetResource("CriticalTagForegroundBrush", variant, out var critFgObj));
        Assert.True(palette.TryGetResource("CriticalSoftBrush", variant, out var critSoftObj));

        var surface = Assert.IsType<SolidColorBrush>(surfaceObj).Color;
        var warnSoft = Assert.IsType<SolidColorBrush>(warnSoftObj).Color;
        var warnFg = Assert.IsType<SolidColorBrush>(warnFgObj).Color;
        var critFg = Assert.IsType<SolidColorBrush>(critFgObj).Color;
        var critSoft = Assert.IsType<SolidColorBrush>(critSoftObj).Color;

        var warnBg = CompositeOver(warnSoft, surface);
        var warnRatio = ThemeSetup.ContrastRatio(warnFg, warnBg);
        Assert.True(warnRatio >= ThemeSetup.MinimumTextContrast,
            $"Expected {themeName} WarningTagForegroundBrush ({warnFg}) on WarningSoftBrush over Surface ({warnBg}) to be >= 4.5:1, got {warnRatio:F2}:1.");

        var dangerRestRatio = ThemeSetup.ContrastRatio(critFg, surface);
        Assert.True(dangerRestRatio >= ThemeSetup.MinimumTextContrast,
            $"Expected {themeName} CriticalTagForegroundBrush ({critFg}) on Surface ({surface}) to be >= 4.5:1, got {dangerRestRatio:F2}:1.");

        var dangerHoverBg = CompositeOver(critSoft, surface);
        var dangerHoverRatio = ThemeSetup.ContrastRatio(critFg, dangerHoverBg);
        Assert.True(dangerHoverRatio >= ThemeSetup.MinimumTextContrast,
            $"Expected {themeName} CriticalTagForegroundBrush ({critFg}) on CriticalSoftBrush over Surface ({dangerHoverBg}) to be >= 4.5:1, got {dangerHoverRatio:F2}:1.");
    }

    [AvaloniaFact]
    public void ConfirmDialog_is_chromeless_and_gates_destructive_button_on_typed_name()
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

        var dialog = new ConfirmDialog(vm);
        ApplyTheme(dialog);
        dialog.Show();

        try
        {
            Assert.Equal(WindowDecorations.None, dialog.WindowDecorations);
            Assert.False(dialog.CanMinimize);
            Assert.False(dialog.CanMaximize);
            Assert.False(dialog.CanResize);

            var confirmButton = dialog.FindControl<Button>("ConfirmButton");
            var inputBox = dialog.FindControl<TextBox>("ConfirmationInputBox");
            Assert.NotNull(confirmButton);
            Assert.NotNull(inputBox);
            Assert.True(inputBox.IsVisible);
            Assert.False(confirmButton.IsEffectivelyEnabled);
            Assert.Equal("Type the device name to confirm", AutomationProperties.GetName(inputBox));

            vm.ConfirmationInput = "access-sw-14.example.net";
            Assert.True(confirmButton.IsEffectivelyEnabled);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void MaintenanceScheduleWindow_is_chromeless_and_shows_warn_notice()
    {
        var dialog = new MaintenanceScheduleWindow();
        ApplyTheme(dialog);
        dialog.Show();

        try
        {
            Assert.Equal(WindowDecorations.None, dialog.WindowDecorations);
            Assert.False(dialog.CanMinimize);
            Assert.False(dialog.CanMaximize);
            Assert.False(dialog.CanResize);

            var warnBanner = dialog.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Classes.Contains("warnNotice"));
            Assert.NotNull(warnBanner);

            var warnTag = warnBanner.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(t => t.Text?.Contains("Cannot be cancelled", StringComparison.OrdinalIgnoreCase) == true);
            Assert.NotNull(warnTag);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void Modal_AttachScrim_adds_and_removes_scrim_on_owner_overlay_layer()
    {
        var owner = new Window { Width = 800, Height = 600 };
        ApplyTheme(owner);
        owner.Show();

        try
        {
            var layer = OverlayLayer.GetOverlayLayer(owner);
            Assert.NotNull(layer);

            using (var handle = Modal.AttachScrim(owner))
            {
                Assert.NotNull(handle);
                var scrim = layer.Children.OfType<Border>().FirstOrDefault(b => b.Name == "ModalScrim");
                Assert.NotNull(scrim);
                Assert.True(scrim.IsHitTestVisible);
            }

            Assert.DoesNotContain(layer.Children.OfType<Border>(), b => b.Name == "ModalScrim");
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void EditSection_has_sticky_footer_danger_zone_and_named_inputs()
    {
        var edit = new EditSection();
        var host = new Window { Width = 1280, Height = 800, Content = edit };
        ApplyTheme(host);
        host.Show();

        try
        {
            // Sticky save bar sits outside the ScrollViewer so it stays visible at every scroll position.
            var scrollViewer = edit.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            Assert.NotNull(scrollViewer);

            var saveButton = edit.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.Content as string == "Save changes");
            var discardButton = edit.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.Content as string == "Discard");
            Assert.NotNull(saveButton);
            Assert.NotNull(discardButton);
            Assert.DoesNotContain(scrollViewer.GetVisualDescendants(), v => ReferenceEquals(v, saveButton));
            Assert.DoesNotContain(scrollViewer.GetVisualDescendants(), v => ReferenceEquals(v, discardButton));

            var errorNotice = edit.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Classes.Contains("errorNotice"));
            Assert.NotNull(errorNotice);
            Assert.DoesNotContain(scrollViewer.GetVisualDescendants(), v => ReferenceEquals(v, errorNotice));

            // Danger zone card holds Delete device… and is separate from Device management.
            var dangerCard = edit.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Classes.Contains("dangerCard"));
            Assert.NotNull(dangerCard);
            Assert.Contains(
                dangerCard.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == "Delete device…");

            // Every authored TextBox and ComboBox in EditSection has an accessible name
            // (template-internal parts like AutoCompleteBox's PART_TextBox inherit from their host).
            foreach (var box in edit.GetVisualDescendants().OfType<TextBox>().Where(b => b.TemplatedParent is null))
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(box)),
                    "Expected every TextBox in EditSection to have an AutomationProperties.Name.");
            }

            foreach (var combo in edit.GetVisualDescendants().OfType<ComboBox>())
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(combo)),
                    "Expected every ComboBox in EditSection to have an AutomationProperties.Name.");
            }
        }
        finally
        {
            host.Close();
        }
    }

    private static Color CompositeOver(Color foreground, Color background)
    {
        var a = foreground.A / 255.0;
        return Color.FromArgb(
            255,
            (byte)Math.Round(background.R + ((foreground.R - background.R) * a)),
            (byte)Math.Round(background.G + ((foreground.G - background.G) * a)),
            (byte)Math.Round(background.B + ((foreground.B - background.B) * a)));
    }
}
