using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class AlertTemplateEditorWindow : Window
{
    private readonly AlertTemplateEditorViewModel? _viewModel;

    /// <summary>For the designer.</summary>
    public AlertTemplateEditorWindow()
    {
        InitializeComponent();
    }

    public AlertTemplateEditorWindow(AlertTemplateEditorViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;
        UnsavedChangesGuard.Attach(this, viewModel, () => Saved);
        Opened += (_, _) => NameBox.Focus();
        TemplateBox.GotFocus += (_, _) => _templateHadCaret = true;
    }

    /// <summary>Set once the template box has had the caret, so a variable picked before then goes at the end rather than the start.</summary>
    private bool _templateHadCaret;

    /// <summary>True once saved; closing any other way changes nothing.</summary>
    public bool Saved { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Puts the clicked variable at the template's caret, replacing any
    /// selection - or at the end if the template hasn't had the caret yet -
    /// and hands focus back so typing carries on from it (#683).
    /// </summary>
    private void OnInsertVariable(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not AlertTemplateVariable variable)
        {
            return;
        }

        var text = TemplateBox.Text ?? string.Empty;
        var start = _templateHadCaret ? Math.Min(TemplateBox.SelectionStart, TemplateBox.SelectionEnd) : text.Length;
        var end = _templateHadCaret ? Math.Max(TemplateBox.SelectionStart, TemplateBox.SelectionEnd) : text.Length;
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);

        TemplateBox.Text = text[..start] + variable.Insertion + text[end..];
        TemplateBox.Focus();
        TemplateBox.SelectionStart = TemplateBox.SelectionEnd = TemplateBox.CaretIndex = start + variable.Insertion.Length;
    }

    private void OnRequestClose(object? sender, bool saved)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Saved = saved;
        Close();
    }
}
