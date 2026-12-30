using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Builds and normalises the macOS application menu (#855). Setting a menu on
/// <see cref="Avalonia.Application"/> replaces Avalonia's default "About Avalonia"
/// item while letting Avalonia append the native Services, Hide, Hide Others,
/// Show All and Quit items; <see cref="FixStandardItems"/> then corrects
/// Avalonia's non-standard shortcut for Hide Others and adds the app name to Quit.
/// </summary>
public static class MacAppMenu
{
    public const string AboutHeader = "About DashyNMS";
    public const string CheckForUpdatesHeader = "Check for Updates…";
    public const string SettingsHeader = "Settings…";
    public const string HelpMenuHeader = "Help";
    public const string DashyNmsHelpHeader = "DashyNMS Help";
    public const string HelpWithThisPageHeader = "Help with This Page";

    private const string HideOthersHeader = "Hide Others";
    private const string DefaultQuitHeader = "Quit";

    /// <summary>Creates DashyNMS's items for the macOS application menu.</summary>
    public static NativeMenu Create(Action about, Action checkForUpdates, Action settings)
    {
        var aboutItem = new NativeMenuItem(AboutHeader);
        aboutItem.Click += (_, _) => about();

        var checkForUpdatesItem = new NativeMenuItem(CheckForUpdatesHeader);
        checkForUpdatesItem.Click += (_, _) => checkForUpdates();

        var settingsItem = new NativeMenuItem(SettingsHeader)
        {
            Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta),
        };
        settingsItem.Click += (_, _) => settings();

        return new NativeMenu
        {
            aboutItem,
            checkForUpdatesItem,
            new NativeMenuItemSeparator(),
            settingsItem,
        };
    }

    /// <summary>Creates the macOS Help menu shared by top-level windows.</summary>
    public static NativeMenu CreateHelpMenu(ICommand helpCommand, ICommand helpForPageCommand)
        => new()
        {
            new NativeMenuItem(HelpMenuHeader)
            {
                Menu = new NativeMenu
                {
                    new NativeMenuItem(DashyNmsHelpHeader) { Command = helpCommand },
                    new NativeMenuItem(HelpWithThisPageHeader) { Command = helpForPageCommand },
                },
            },
        };

    /// <summary>
    /// Corrects the standard macOS items Avalonia appends to the application menu:
    /// Hide Others uses Option-Command-H (Avalonia defaults to Option-Command-Q),
    /// and Quit includes the application name.
    /// </summary>
    public static void FixStandardItems(NativeMenu menu, string appName)
    {
        var quitHeader = $"Quit {appName}";
        var hideOthersGesture = new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt);

        foreach (var item in menu.Items.OfType<NativeMenuItem>())
        {
            if (string.Equals(item.Header, HideOthersHeader, StringComparison.Ordinal))
            {
                if (item.Gesture != hideOthersGesture)
                {
                    item.Gesture = hideOthersGesture;
                }
            }
            else if (string.Equals(item.Header, DefaultQuitHeader, StringComparison.Ordinal))
            {
                item.Header = quitHeader;
            }
        }
    }
}
