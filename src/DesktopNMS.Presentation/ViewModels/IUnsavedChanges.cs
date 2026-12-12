namespace DesktopNMS.ViewModels;

/// <summary>
/// An editor dialog that can tell whether closing it now would lose edits (#670),
/// so Esc or the close button asks first rather than silently dropping them. Each
/// editor compares against what it opened with, rather than tracking every
/// keystroke, so typing something and then undoing it by hand counts as unchanged.
/// </summary>
public interface IUnsavedChanges
{
    /// <summary>Whether anything differs from what the dialog opened with.</summary>
    bool HasUnsavedChanges { get; }

    /// <summary>What the edits belong to, named in the discard prompt; blank for something not yet named.</summary>
    string UnsavedChangesSubject { get; }

    /// <summary>Whether a save is still on its way, when closing would neither keep nor lose the edits for certain.</summary>
    bool IsSaving { get; }
}
