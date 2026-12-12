using Avalonia.Controls;
using Avalonia.Threading;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Asks before an editor dialog closes with unsaved edits (#670). Esc, Cancel and
/// the close button all end in <see cref="Window.Close()"/>, so guarding Closing
/// covers every way out except saving and the app itself shutting down, which
/// should never stall on a prompt.
/// </summary>
public static class UnsavedChangesGuard
{
    /// <param name="saved">Whether the editor has just saved, when closing loses nothing.</param>
    public static void Attach(Window window, IUnsavedChanges editor, Func<bool> saved)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(saved);

        var discarding = false;
        window.Closing += (_, e) =>
        {
            if (discarding || saved() || e.CloseReason != WindowCloseReason.WindowClosing || !editor.HasUnsavedChanges)
            {
                return;
            }

            // Ask once the close has been turned down, not inside it: a modal
            // loop nested in Closing would leave the window half-closed.
            e.Cancel = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (ConfirmDiscard(window, editor.UnsavedChangesSubject))
                {
                    discarding = true;
                    window.Close();
                }
            });
        };
    }

    private static bool ConfirmDiscard(Window owner, string subject)
    {
        var prompt = new ConfirmDialog(new ConfirmDialogViewModel(
            "Discard unsaved changes?",
            Confirmations.DiscardEditsMessage(subject),
            showDontAskAgain: false,
            dontAskAgainLabel: string.Empty,
            confirmLabel: "Discard changes")
        {
            IsDestructive = true,
            CancelLabel = "Keep editing",
        });
        Modal.Show(prompt, owner);
        return prompt.Confirmed;
    }
}
