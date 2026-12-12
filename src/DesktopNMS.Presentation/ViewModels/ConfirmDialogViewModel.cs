using System;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs the themed dialog shown by <see cref="Services.IWindowService.Confirm"/>,
/// <see cref="Services.IWindowService.ConfirmWithOptOut"/>, <see cref="Services.IWindowService.ShowInformation"/>
/// and <see cref="Services.IWindowService.ShowError"/> - in place of a plain
/// <see cref="System.Windows.MessageBox"/>, which does not pick up the app's
/// own dark/light theme and stands out against the rest of the UI. The
/// Cancel button and "confirm" wording only make sense for the first two;
/// <see cref="ShowCancel"/>/<see cref="ConfirmLabel"/> adapt it for a plain
/// OK-only notice instead.
/// </summary>
public sealed class ConfirmDialogViewModel : ObservableObject
{
    private string _confirmationInput = string.Empty;

    public ConfirmDialogViewModel(
        string title,
        string message,
        bool showDontAskAgain,
        string dontAskAgainLabel,
        bool showCancel = true,
        string confirmLabel = "Confirm",
        bool isError = false)
    {
        Title = title;
        Message = message;
        ShowDontAskAgain = showDontAskAgain;
        DontAskAgainLabel = dontAskAgainLabel;
        ShowCancel = showCancel;
        ConfirmLabel = confirmLabel;
        IsError = isError;

        ConfirmCommand = new RelayCommand(() => RequestClose?.Invoke(this, true), () => CanConfirm);
        CancelCommand = new RelayCommand(() => RequestClose?.Invoke(this, false));
    }

    /// <summary>True (confirmed) or false (cancelled) - the code-behind maps this straight onto <see cref="System.Windows.Window.DialogResult"/>.</summary>
    public event EventHandler<bool>? RequestClose;

    public string Title { get; }

    public string Message { get; }

    public bool ShowDontAskAgain { get; }

    public string DontAskAgainLabel { get; }

    /// <summary>False for a plain OK-only notice (see <see cref="Services.IWindowService.ShowInformation"/>/<see cref="Services.IWindowService.ShowError"/>) - no Cancel button, and the Confirm button becomes the Escape/Cancel target too.</summary>
    public bool ShowCancel { get; }

    public string ConfirmLabel { get; }

    /// <summary>Names the safe way out when "Cancel" would be ambiguous - "Keep editing" on a discard prompt (#670), where cancelling could read as cancelling the edits.</summary>
    public string CancelLabel { get; init; } = "Cancel";

    /// <summary>Tints the title red for an error notice - same red the rest of the app already uses for error banners/text.</summary>
    public bool IsError { get; }

    /// <summary>An action nothing in DashyNMS can undo (#66): the confirm button turns red, and Cancel - not it - takes Enter.</summary>
    public bool IsDestructive { get; init; }

    /// <summary>
    /// When set (#668), the user must type this exact text (trimmed) before
    /// <see cref="ConfirmCommand"/> enables — preventing accidental single-click
    /// deletion of high-impact items such as devices.
    /// </summary>
    public string? RequiredConfirmationText { get; init; }

    /// <summary>Label shown above the typed-confirmation input box.</summary>
    public string ConfirmationPrompt { get; init; } = "Type the name to confirm";

    /// <summary>True when the user must type <see cref="RequiredConfirmationText"/> to unlock the confirm button.</summary>
    public bool RequiresTypedConfirmation => !string.IsNullOrEmpty(RequiredConfirmationText);

    /// <summary>What the user has typed into the confirmation box so far.</summary>
    public string ConfirmationInput
    {
        get => _confirmationInput;
        set
        {
            if (SetProperty(ref _confirmationInput, value))
            {
                OnPropertyChanged(nameof(CanConfirm));
                OnPropertyChanged(nameof(IsConfirmDefault));
                ConfirmCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True once no typed confirmation is required or the input matches <see cref="RequiredConfirmationText"/> exactly.</summary>
    public bool CanConfirm => !RequiresTypedConfirmation
        || string.Equals(_confirmationInput.Trim(), RequiredConfirmationText!.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// Cancel takes Enter for plain destructive prompts (#66), but not while
    /// typing into a confirmation box so pressing Enter cannot unexpectedly
    /// dismiss the dialog mid-entry.
    /// </summary>
    public bool IsCancelDefault => IsDestructive && !RequiresTypedConfirmation;

    /// <summary>
    /// Confirm takes Enter for non-destructive prompts, or for a typed-confirmation
    /// prompt once the required name has been matched verbatim (#668).
    /// </summary>
    public bool IsConfirmDefault => !IsDestructive || (RequiresTypedConfirmation && CanConfirm);

    /// <summary>Screen-reader explanation for why the confirm button is disabled before the typed name matches.</summary>
    public string? ConfirmHelpText => RequiresTypedConfirmation
        ? $"Type {RequiredConfirmationText} above to enable this button."
        : null;

    /// <summary>
    /// Read by the caller after the dialog closes, regardless of whether it
    /// was confirmed or cancelled - checking the box is a standalone "stop
    /// asking me" declaration, not conditional on this one answer.
    /// </summary>
    public bool DontAskAgain { get; set; }

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }
}
