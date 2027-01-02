using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views;

/// <summary>
/// Joins an input to its form's <see cref="FieldErrors"/> (#43):
/// <code>&lt;TextBox Text="{Binding Port}" views:FieldCheck.Field="Port" /&gt;</code>
/// Leaving the input checks it, and what's wrong is also its help text, so a
/// screen reader says it. The binding itself shows the error underneath.
/// </summary>
public sealed class FieldCheck
{
    public static readonly AttachedProperty<string?> FieldProperty =
        AvaloniaProperty.RegisterAttached<FieldCheck, Control, string?>("Field");

    /// <summary>Takes the error out of the input's help text.</summary>
    private static readonly AttachedProperty<IDisposable?> ErrorHelpProperty =
        AvaloniaProperty.RegisterAttached<FieldCheck, Control, IDisposable?>("ErrorHelp");

    /// <summary>The mouse button is down, or a finger is, somewhere in the app.</summary>
    private static bool _pressing;

    /// <summary>Fields left by the press under way, to check once it ends.</summary>
    private static readonly List<(IChecksFields Form, string Field)> LeftByPress = [];

    static FieldCheck()
    {
        // An error takes up a line, moving what's below it. Shown between pressing
        // and releasing Cancel, it would move the button away and lose the click.
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, _) => _pressing = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, _) => OnPressEnded(), RoutingStrategies.Tunnel, handledEventsToo: true);

        // Scrolling by touch takes the press over, and its release never comes.
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, _) => OnPressEnded(), RoutingStrategies.Tunnel, handledEventsToo: true);

        FieldProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            control.RemoveHandler(InputElement.LostFocusEvent, OnLostFocus);
            control.AddHandler(InputElement.LostFocusEvent, OnLostFocus);
        });

        DataValidationErrors.ErrorsProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (GetField(control) is not null)
            {
                // Over the input's own help text rather than in place of it, so that comes back once the error is gone.
                control.GetValue(ErrorHelpProperty)?.Dispose();
                control.SetValue(ErrorHelpProperty, DataValidationErrors.GetErrors(control)?.FirstOrDefault()?.ToString() is { } error
                    ? control.SetValue(AutomationProperties.HelpTextProperty, error, BindingPriority.Animation)
                    : null);
            }
        });
    }

    public static string? GetField(Control element) => element.GetValue(FieldProperty);

    public static void SetField(Control element, string? value) => element.SetValue(FieldProperty, value);

    /// <summary>Moves to the first input with an error, opening the section it's folded away in.</summary>
    public static void FocusFirst(Control form)
    {
        var first = form.GetLogicalDescendants().OfType<Control>()
            .FirstOrDefault(c => GetField(c) is not null && DataValidationErrors.GetHasErrors(c));
        if (first is null)
        {
            return;
        }

        foreach (var section in first.GetLogicalAncestors().OfType<Expander>())
        {
            section.IsExpanded = true;
        }

        // After layout: a section that has only just opened has nowhere to scroll to yet.
        Dispatcher.UIThread.Post(
            () =>
            {
                first.BringIntoView();
                first.Focus();
            },
            DispatcherPriority.Loaded);
    }

    private static void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control { DataContext: IChecksFields form } control && GetField(control) is { } field)
        {
            if (_pressing)
            {
                LeftByPress.Add((form, field));
            }
            else
            {
                form.Errors.Leave(field);
            }
        }
    }

    private static void OnPressEnded()
    {
        _pressing = false;
        if (LeftByPress.Count == 0)
        {
            return;
        }

        // Posted, so the click this release makes comes first.
        var left = LeftByPress.ToList();
        LeftByPress.Clear();
        Dispatcher.UIThread.Post(() => left.ForEach(f => f.Form.Errors.Leave(f.Field)));
    }
}
