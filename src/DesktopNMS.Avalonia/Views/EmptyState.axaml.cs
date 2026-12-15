using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentIcons.Common;

namespace DesktopNMS.Views;

public partial class EmptyState : UserControl
{
    public static readonly StyledProperty<Symbol> IconProperty =
        AvaloniaProperty.Register<EmptyState, Symbol>(nameof(Icon), Symbol.Info);

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));

    public static readonly StyledProperty<string?> HintProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Hint));

    public static readonly StyledProperty<string?> MetaProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Meta));

    public static readonly StyledProperty<string?> ActionTextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(ActionText));

    public static readonly StyledProperty<ICommand?> ActionCommandProperty =
        AvaloniaProperty.Register<EmptyState, ICommand?>(nameof(ActionCommand));

    public static readonly StyledProperty<string?> ActionUnavailableReasonProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(ActionUnavailableReason));

    public EmptyState()
    {
        InitializeComponent();
        UpdateActionButton();
    }

    public Symbol Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>What's missing: "No pinned devices".</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>What to do about it, if anything: "Pin a device from the Devices page to keep it here."</summary>
    public string? Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>Optional muted metadata line such as a freshness timestamp ("Last checked 12:04:31", #673).</summary>
    public string? Meta
    {
        get => GetValue(MetaProperty);
        set => SetValue(MetaProperty, value);
    }

    /// <summary>Optional single CTA label ("Go to Devices", "Set up…", #673).</summary>
    public string? ActionText
    {
        get => GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    /// <summary>Command invoked by the optional CTA button (#673).</summary>
    public ICommand? ActionCommand
    {
        get => GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    /// <summary>Why the CTA is disabled, shown as its tooltip and help text so a disabled button still explains itself.</summary>
    public string? ActionUnavailableReason
    {
        get => GetValue(ActionUnavailableReasonProperty);
        set => SetValue(ActionUnavailableReasonProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActionTextProperty || change.Property == ActionCommandProperty || change.Property == ActionUnavailableReasonProperty)
        {
            UpdateActionButton();
        }
    }

    private void UpdateActionButton()
    {
        if (ActionHost is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ActionText))
        {
            ActionHost.Content = null;
            ActionHost.IsVisible = false;
            return;
        }

        var button = ActionHost.Content as Button ?? new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 6),
        };
        button.Content = ActionText;
        button.Command = ActionCommand;
        AutomationProperties.SetName(button, ActionText);
        AutomationProperties.SetHelpText(button, ActionUnavailableReason);
        ToolTip.SetTip(button, ActionUnavailableReason);
        ToolTip.SetShowOnDisabled(button, true);

        ActionHost.Content = button;
        ActionHost.IsVisible = true;
    }
}
