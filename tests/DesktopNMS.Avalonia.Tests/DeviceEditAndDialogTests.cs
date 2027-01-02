using DesktopNMS.Core.Demo;
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using Microsoft.Extensions.Logging.Abstractions;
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

    /// <summary>#838: a group's or location's dialog says how many devices it covers, and reads it out; a device's has no such line.</summary>
    [AvaloniaFact]
    public async Task Maintenance_for_a_group_says_what_it_covers()
    {
        using var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        client.Connect(new DemoResponder().Connection());

        foreach (var forGroup in new[] { true, false })
        {
            var viewModel = new MaintenanceScheduleViewModel(client, NullLogger<MaintenanceScheduleViewModel>.Instance);
            if (forGroup)
            {
                viewModel.Initialize(new MaintenanceScope(MaintenanceScopeKind.Group, 1, "Core network"));
            }
            else
            {
                viewModel.Initialize(1, "core-sw-01");
            }

            await viewModel.CoverageLoad;
            var dialog = new MaintenanceScheduleWindow(viewModel);
            ApplyTheme(dialog);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var coverage = dialog.FindControl<TextBlock>("CoverageText")!;
                Assert.Equal(forGroup, coverage.IsEffectivelyVisible);
                if (forGroup)
                {
                    Assert.Equal("Covers 6 devices in this group, and any that join it during the window.", coverage.Text);
                    Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(coverage));
                }

                // #881: asked, never assumed, and only for a window that starts now.
                var acknowledge = dialog.FindControl<CheckBox>("AcknowledgeCheck")!;
                Assert.False(acknowledge.IsChecked);
                Assert.True(acknowledge.IsEffectivelyEnabled);
                viewModel.IsScheduledForLater = true;
                Dispatcher.UIThread.RunJobs();
                Assert.False(acknowledge.IsEffectivelyEnabled);
                Assert.Equal("Only for maintenance that starts now.", AutomationProperties.GetHelpText(acknowledge));
            }
            finally
            {
                dialog.Close();
            }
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

    /// <summary>Pressing Add marks a bad port folded away in Advanced, opens it and moves there (#43).</summary>
    [AvaloniaFact]
    public void Add_device_shows_errors_under_their_fields_and_moves_to_the_first()
    {
        var vm = new AddDeviceViewModel(DispatchProxy.Create<ILibreNmsClient, NoClient>(), DispatchProxy.Create<IWindowService, NoClient>(), NullLogger<AddDeviceViewModel>.Instance);
        var dialog = new AddDeviceWindow(vm);
        ApplyTheme(dialog);
        dialog.Show();

        try
        {
            TextBox Box(string field) => dialog.GetLogicalDescendants().OfType<TextBox>().Single(b => FieldCheck.GetField(b) == field);
            var host = Box("Hostname");
            var advanced = dialog.GetLogicalDescendants().OfType<Expander>().Single();
            Dispatcher.UIThread.RunJobs();

            host.Text = "core sw";
            Assert.False(DataValidationErrors.GetHasErrors(host));
            dialog.GetLogicalDescendants().OfType<TextBox>().First(b => FieldCheck.GetField(b) == "Community").Focus();
            Assert.True(DataValidationErrors.GetHasErrors(host));
            Assert.Contains("spaces", AutomationProperties.GetHelpText(host));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(host.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.Contains("spaces") == true);

            host.Text = "core-sw";
            Assert.False(DataValidationErrors.GetHasErrors(host));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(host)));

            vm.Options.Port = "70000";
            Assert.False(advanced.IsExpanded);
            vm.AddCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(advanced.IsExpanded);
            Assert.True(DataValidationErrors.GetHasErrors(Box("Port")));
            Assert.True(Box("Port").IsFocused);
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>The error a click makes appear mustn't move the button away before the click lands (#43).</summary>
    [AvaloniaTheory]
    [InlineData("Cancel")]
    [InlineData("Add device")]
    [InlineData(null)]
    public void Clicking_away_from_a_bad_field_still_clicks(string? button)
    {
        var vm = new AddDeviceViewModel(DispatchProxy.Create<ILibreNmsClient, NoClient>(), DispatchProxy.Create<IWindowService, NoClient>(), NullLogger<AddDeviceViewModel>.Instance);
        var dialog = new AddDeviceWindow(vm);
        ApplyTheme(dialog);
        var closed = false;
        var corrections = 0;
        dialog.Closed += (_, _) => closed = true;
        vm.NeedsCorrection += (_, _) => corrections++;
        dialog.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            var host = dialog.GetLogicalDescendants().OfType<TextBox>().Single(b => FieldCheck.GetField(b) == "Hostname");
            host.Focus();
            host.Text = "core sw";
            Dispatcher.UIThread.RunJobs();

            Control target = button is null
                ? dialog.GetLogicalDescendants().OfType<TextBox>().First(b => FieldCheck.GetField(b) == "Community")
                : dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == button);
            var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(host.IsFocused);
            Assert.False(DataValidationErrors.GetHasErrors(host));
            dialog.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(button == "Cancel", closed);
            Assert.Equal(button == "Add device" ? 1 : 0, corrections);
            if (button != "Cancel")
            {
                Assert.True(DataValidationErrors.GetHasErrors(host));
            }
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>A touch scroll ends without a release; leaving fields by keyboard after it still checks them (#43).</summary>
    [AvaloniaFact]
    public void A_press_that_never_ends_doesnt_hold_errors_back()
    {
        var vm = new AddDeviceViewModel(DispatchProxy.Create<ILibreNmsClient, NoClient>(), DispatchProxy.Create<IWindowService, NoClient>(), NullLogger<AddDeviceViewModel>.Instance);
        var dialog = new AddDeviceWindow(vm);
        ApplyTheme(dialog);
        dialog.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            var host = dialog.GetLogicalDescendants().OfType<TextBox>().Single(b => FieldCheck.GetField(b) == "Hostname");
            dialog.MouseDown(new Point(5, 5), MouseButton.Left);
            host.Focus();
            host.Text = "core sw";
            dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(host.IsFocused);
            Assert.True(DataValidationErrors.GetHasErrors(host));
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>Answers nothing: the dialog's suggestions never arrive, and nothing should be sent.</summary>
    public class NoClient : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var type = method!.ReturnType;
            if (type == typeof(void))
            {
                return null;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var pending = Activator.CreateInstance(typeof(TaskCompletionSource<>).MakeGenericType(type.GetGenericArguments()))!;
                return pending.GetType().GetProperty("Task")!.GetValue(pending);
            }

            return type.IsInterface
                ? typeof(DispatchProxy).GetMethods().Single(m => m.Name == nameof(Create) && m.GetGenericArguments().Length == 2).MakeGenericMethod(type, typeof(NoClient)).Invoke(null, null)
                : type.IsValueType ? Activator.CreateInstance(type) : null;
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
