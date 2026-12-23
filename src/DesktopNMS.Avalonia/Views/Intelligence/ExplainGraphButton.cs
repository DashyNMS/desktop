using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace DesktopNMS.Views.Intelligence;

/// <summary>
/// The quiet "Explain this graph" on a graph's toolbar (#331): opens a chat with
/// the graph and its window attached and the question ready to send. Hidden
/// while Intelligence can't answer, as the menu item is.
/// </summary>
/// <remarks>It asks about its DataContext, read when clicked, so it's always the window on show.</remarks>
public sealed class ExplainGraphButton : Button
{
    private IntelligenceMenuHost? _host;

    public ExplainGraphButton()
    {
        Classes.Add("icon");
        Classes.Add("small");
        IsVisible = false;
        Content = new SymbolIcon { Symbol = Symbol.Sparkle, FontSize = 14 };
        ToolTip.SetTip(this, "Explain this graph");
        AutomationProperties.SetName(this, "Explain this graph");
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = IntelligenceObjectMenu.HostOf(this);
        if (_host?.Changes is { } changes) changes.PropertyChanged += OnChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_host?.Changes is { } changes) changes.PropertyChanged -= OnChanged;
        _host = null;
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_host is { } host && host.CanStart() && host.Request(DataContext) is { } request)
        {
            // Where only one chat is kept, a new one would end it: the graph joins it instead.
            _ = host.Start(request, host.EndsCurrentChat(), IntelligenceSubjectQuestions.ExplainGraph);
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IntelligenceViewModel.ShowObjectActions) or nameof(IntelligenceViewModel.CanStartObjectChat)) Refresh();
    }

    private void Refresh()
    {
        IsVisible = _host?.IsAvailable() == true;
        IsEnabled = _host?.CanStart() == true;
    }
}
