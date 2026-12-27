using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Whether the person has asked their system for less motion (#719), which
/// Avalonia doesn't report: Windows' Animation effects, macOS's Reduce motion
/// and the desktop's animations setting on Linux. A system that can't be asked
/// counts as not having it on.
/// </summary>
internal static class ReducedMotion
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const uint GetClientAreaAnimation = 0x1042;

    private static Task<bool>? _linuxSetting;
    private static bool _waited;

    /// <summary>
    /// Starts reading the setting on Linux, where asking means running a
    /// command: once, off the UI thread, and early enough in startup to have
    /// the answer by the time a window wants it.
    /// </summary>
    public static void Prime()
    {
        if (OperatingSystem.IsLinux())
        {
            _linuxSetting ??= Task.Run(ReadLinux);
        }
    }

    /// <summary>Stands in for the system's setting in tests.</summary>
    internal static bool? Override { get; set; }

    /// <summary>Read each time on Windows and macOS, so a change applies without a restart.</summary>
    public static bool IsOn
    {
        get
        {
            if (Override is { } forced)
            {
                return forced;
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var animates = true;
                    return SystemParametersInfo(GetClientAreaAnimation, 0, ref animates, 0) && !animates;
                }

                if (OperatingSystem.IsMacOS())
                {
                    var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
                    return workspace != IntPtr.Zero && SendBool(workspace, sel_registerName("accessibilityDisplayShouldReduceMotion"));
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }

            // Usually long finished. A slow command holds things up once, briefly, and never again.
            if (_linuxSetting is { IsCompleted: false } reading && !_waited)
            {
                _waited = true;
                reading.Wait(TimeSpan.FromMilliseconds(250));
            }

            return _linuxSetting is { IsCompletedSuccessfully: true, Result: true };
        }
    }

    private static bool ReadLinux()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("gsettings", ["get", "org.gnome.desktop.interface", "enable-animations"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!output.Wait(TimeSpan.FromSeconds(5)))
            {
                // Stuck, so don't leave it running for as long as the app does.
                process.Kill();
                return false;
            }

            return output.Result.Trim() == "false";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // No gsettings, so no setting to follow.
            return false;
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] ref bool value, uint update);

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr receiver, IntPtr selector);
}
