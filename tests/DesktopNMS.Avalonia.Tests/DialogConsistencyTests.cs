using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #670: every dialog shares one chrome (title and close
/// only), one of three widths, one title style and one footer strip, and an
/// editor asks before Esc or Cancel throws away its edits.
/// </summary>
public sealed class DialogConsistencyTests
{
    /// <summary>The 420 / 560 / 760 / 1080 px scale; 452 is the small width plus the chrome-less dialogs' shadow margin.</summary>
    private static readonly double[] ScaleWidths = [420, 452, 560, 760, 1080];

    public static TheoryData<Type> Dialogs() => new()
    {
        typeof(AddDeviceWindow),
        typeof(AddDevicesToGroupWindow),
        typeof(AddPortsToGroupWindow),
        typeof(AlertTemplateEditorWindow),
        typeof(ConfirmDialog),
        typeof(DeviceFiltersWindow),
        typeof(EditPortDescriptionWindow),
        typeof(DeviceGroupEditorWindow),
        typeof(DiagnosticsSharingWindow),
        typeof(LicencesWindow),
        typeof(LocationEditorWindow),
        typeof(MaintenanceScheduleWindow),
        typeof(NeighbourViewEditorWindow),
        typeof(NetworkSearchFiltersWindow),
        typeof(NewPortGroupWindow),
        typeof(UpdateProgressWindow),
    };

    private static void ApplyTheme(Window window)
    {
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Dialogs))]
    public void Dialog_has_title_and_close_only_and_a_scale_width(Type type)
    {
        var dialog = (Window)Activator.CreateInstance(type)!;
        ApplyTheme(dialog);
        dialog.Show();

        try
        {
            Assert.Contains("dialog", dialog.Classes);
            Assert.False(dialog.CanMinimize, $"{type.Name} can minimise");
            Assert.False(dialog.CanMaximize, $"{type.Name} can maximise");
            Assert.False(dialog.ShowInTaskbar, $"{type.Name} is on the taskbar");

            Assert.Contains(dialog.Width, ScaleWidths);

            // One title style: the dialog's first heading is TextBlock.heading, never a one-off size.
            var title = dialog.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("heading"));
            Assert.Equal(16, title.FontSize);
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>
    /// Every Window in the app's XAML that isn't a top-level window joins the
    /// shared dialog style, so the windows too entangled to load headless here
    /// (Settings, Bulk add, the rule editor...) are held to the same rule.
    /// </summary>
    [Fact]
    public void Every_dialog_window_in_the_app_uses_the_shared_dialog_style()
    {
        string[] topLevel = ["MainWindow", "DeviceView", "HelpWindow", "TrayFlyoutWindow", "GraphFullScreenWindow"];
        var views = FindViewsFolder();
        var dialogs = Directory.EnumerateFiles(views, "*.axaml", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetFileNameWithoutExtension(path), Root: XDocument.Load(path).Root!))
            .Where(file => file.Root.Name.LocalName == "Window" && !topLevel.Contains(file.Name))
            .ToList();

        Assert.True(dialogs.Count >= 18, $"Expected at least 18 dialogs, found {dialogs.Count}.");
        foreach (var (name, root) in dialogs)
        {
            var classes = ((string?)root.Attribute("Classes") ?? string.Empty).Split(' ');
            Assert.True(classes.Contains("dialog"), $"{name} doesn't use the shared dialog style.");
            Assert.True(classes.Intersect(["sm", "md", "lg", "xl"]).Any() || name == "BulkAddDevicesWindow",
                $"{name} has no width from the dialog scale.");
            Assert.Null(root.Attribute("CanMinimize"));
            Assert.Null(root.Attribute("CanMaximize"));
            Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName == "TextBlock"
                && double.TryParse((string?)e.Attribute("FontSize"), out var size) && size > 16);
        }
    }

    private static string FindViewsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var views = Path.Combine(dir.FullName, "src", "DesktopNMS.Avalonia", "Views");
            if (Directory.Exists(views))
            {
                return views;
            }
        }

        throw new DirectoryNotFoundException("Couldn't find src/DesktopNMS.Avalonia/Views above the test output.");
    }

    [AvaloniaFact]
    public void A_dialog_with_no_owner_keeps_a_taskbar_entry_and_minimise()
    {
        var dialog = new LocationEditorWindow();
        ApplyTheme(dialog);
        Modal.ShowStandalone(dialog);
        dialog.Show();

        try
        {
            Assert.True(dialog.ShowInTaskbar);
            Assert.True(dialog.CanMinimize);
            Assert.False(dialog.CanMaximize);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void Editor_closes_straight_away_with_nothing_changed()
    {
        var editor = new FakeEditor();
        var window = new Window();
        ApplyTheme(window);
        window.Show();
        UnsavedChangesGuard.Attach(window, editor, () => false);

        window.Close();

        Assert.False(window.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Editor_with_edits_asks_and_only_closes_on_discard(bool discard)
    {
        var editor = new FakeEditor { HasUnsavedChanges = true, UnsavedChangesSubject = "Branch North" };
        var window = new Window();
        ApplyTheme(window);
        window.Show();
        UnsavedChangesGuard.Attach(window, editor, () => false);

        ConfirmDialogViewModel? prompt = null;
        window.Close();
        Assert.True(window.IsVisible);

        // Answers the prompt from inside its modal loop, as a click would.
        Dispatcher.UIThread.Post(() =>
        {
            var dialog = window.OwnedWindows.OfType<ConfirmDialog>().Single();
            prompt = (ConfirmDialogViewModel)dialog.DataContext!;
            (discard ? prompt.ConfirmCommand : prompt.CancelCommand).Execute(null);
        }, DispatcherPriority.Background);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(prompt);
        Assert.Equal("Discard unsaved changes?", prompt.Title);
        Assert.Equal("Your edits to \"Branch North\" will be lost. This can't be undone.", prompt.Message);
        Assert.Equal("Discard changes", prompt.ConfirmLabel);
        Assert.Equal("Keep editing", prompt.CancelLabel);
        Assert.True(prompt.IsDestructive);
        Assert.Equal(!discard, window.IsVisible);

        if (window.IsVisible)
        {
            editor.HasUnsavedChanges = false;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Saved_editor_closes_without_asking()
    {
        var editor = new FakeEditor { HasUnsavedChanges = true };
        var window = new Window();
        ApplyTheme(window);
        window.Show();
        UnsavedChangesGuard.Attach(window, editor, () => true);

        window.Close();

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public void Editor_stays_open_without_asking_while_a_save_is_in_flight()
    {
        var editor = new FakeEditor { HasUnsavedChanges = true, IsSaving = true };
        var window = new Window();
        ApplyTheme(window);
        window.Show();
        UnsavedChangesGuard.Attach(window, editor, () => false);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.IsVisible);
        Assert.Empty(window.OwnedWindows);

        editor.IsSaving = false;
        editor.HasUnsavedChanges = false;
        window.Close();
    }

    private sealed class FakeEditor : IUnsavedChanges
    {
        public bool HasUnsavedChanges { get; set; }

        public string UnsavedChangesSubject { get; set; } = string.Empty;

        public bool IsSaving { get; set; }
    }
}
