using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace DesktopNMS.Views;

/// <summary>Says a secret is stored and offers to replace it, the same for the server and every integration (#822).</summary>
public sealed partial class SavedSecretBanner : UserControl
{
    public static readonly StyledProperty<string?> SecretNameProperty = AvaloniaProperty.Register<SavedSecretBanner, string?>(nameof(SecretName));

    public static readonly StyledProperty<string?> StatusProperty = AvaloniaProperty.Register<SavedSecretBanner, string?>(nameof(Status));

    public static readonly StyledProperty<string?> DescriptionProperty = AvaloniaProperty.Register<SavedSecretBanner, string?>(nameof(Description));

    public static readonly StyledProperty<ICommand?> ReplaceCommandProperty = AvaloniaProperty.Register<SavedSecretBanner, ICommand?>(nameof(ReplaceCommand));

    public static readonly StyledProperty<ICommand?> ClearCommandProperty = AvaloniaProperty.Register<SavedSecretBanner, ICommand?>(nameof(ClearCommand));

    public SavedSecretBanner()
    {
        InitializeComponent();
    }

    /// <summary>Which secret the buttons act on, for their accessible names.</summary>
    public string? SecretName
    {
        get => GetValue(SecretNameProperty);
        set => SetValue(SecretNameProperty, value);
    }

    /// <summary>The tag, such as Saved.</summary>
    public string? Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    /// <summary>What is saved.</summary>
    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>Shows the box for a new secret.</summary>
    public ICommand? ReplaceCommand
    {
        get => GetValue(ReplaceCommandProperty);
        set => SetValue(ReplaceCommandProperty, value);
    }

    /// <summary>Removes the secret. Left unset where it can only be replaced, which hides the button.</summary>
    public ICommand? ClearCommand
    {
        get => GetValue(ClearCommandProperty);
        set => SetValue(ClearCommandProperty, value);
    }
}
