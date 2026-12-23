using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// A colour setting: a hex box plus a swatch. <see cref="Value"/> only
/// changes once the box holds a complete colour, so half-typed text never
/// reaches the map; the box keeps whatever's being typed meanwhile. With a
/// <see cref="DefaultValue"/>, a button puts that colour back (#786).
/// </summary>
public partial class ColourField : UserControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ColourField, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<string> ValueProperty =
        AvaloniaProperty.Register<ColourField, string>(nameof(Value), string.Empty, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> DefaultValueProperty =
        AvaloniaProperty.Register<ColourField, string?>(nameof(DefaultValue));

    /// <summary>What an empty box says - "Mixed" where several nodes differ (#786).</summary>
    public static readonly StyledProperty<string?> PlaceholderProperty =
        AvaloniaProperty.Register<ColourField, string?>(nameof(Placeholder));

    /// <summary>Off where the row already says what the colour is for; the label still names the box for a screen reader.</summary>
    public static readonly StyledProperty<bool> ShowLabelProperty =
        AvaloniaProperty.Register<ColourField, bool>(nameof(ShowLabel), true);

    private bool _updatingText;

    public ColourField()
    {
        InitializeComponent();
        Input.TextChanged += (_, _) =>
        {
            if (!_updatingText && CustomMapColours.TryNormalise(Input.Text) is { } colour)
            {
                Value = colour;
            }

            UpdateReset();
        };
        ResetButton.Click += (_, _) =>
        {
            if (DefaultValue is { } colour)
            {
                Value = colour;
                Input.Text = colour; // half-typed text goes too, even where the colour itself never changed
            }
        };
    }

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public string? DefaultValue { get => GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }

    public string? Placeholder { get => GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }

    public bool ShowLabel { get => GetValue(ShowLabelProperty); set => SetValue(ShowLabelProperty, value); }

    public string Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == LabelProperty)
        {
            LabelText.Text = change.GetNewValue<string>();
            AutomationProperties.SetName(Input, $"{LabelText.Text} colour");
            AutomationProperties.SetName(ResetButton, $"Reset {LabelText.Text} colour");
        }
        else if (change.Property == ShowLabelProperty)
        {
            LabelText.IsVisible = ShowLabel;
        }
        else if (change.Property == PlaceholderProperty)
        {
            Input.PlaceholderText = Placeholder;
        }
        else if (change.Property == DefaultValueProperty)
        {
            UpdateReset();
        }
        else if (change.Property == ValueProperty)
        {
            var value = change.GetNewValue<string>() ?? string.Empty;

            // Don't overwrite what's being typed if it already means this colour.
            if (!string.Equals(CustomMapColours.TryNormalise(Input.Text), value, StringComparison.OrdinalIgnoreCase))
            {
                _updatingText = true;
                Input.Text = value;
                _updatingText = false;
            }

            Swatch.Background = Color.TryParse(value, out var colour) ? new SolidColorBrush(colour) : Brushes.Transparent;
            UpdateReset();
        }
    }

    private void UpdateReset()
    {
        ResetButton.IsVisible = DefaultValue is not null;
        ResetButton.IsEnabled = !string.Equals(Value, DefaultValue, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(CustomMapColours.TryNormalise(Input.Text), DefaultValue, StringComparison.OrdinalIgnoreCase);
        ToolTip.SetTip(ResetButton, $"Reset to the default, {DefaultValue}");
    }
}
