using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Maps;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace DesktopNMS.Views.Intelligence;

/// <summary>A control drawn as one surface - a map - that says what's under the pointer, as no child control can.</summary>
internal interface IIntelligenceTargetSource
{
    /// <param name="at">Where the pointer is, or null for the keyboard: what's selected.</param>
    object? IntelligenceTarget(Point? at);
}

/// <summary>
/// How one window asks Intelligence about something in it (#331). Held by the
/// window, so its rows, maps and Explain buttons share one route.
/// </summary>
/// <param name="Request">Describes an object, or null when it isn't one Intelligence can be asked about.</param>
/// <param name="IsAvailable">Intelligence is on and something can answer.</param>
/// <param name="CanStart">No answer is running.</param>
/// <param name="CurrentChat">The open chat's name when it can be added to.</param>
/// <param name="EndsCurrentChat">A new chat replaces the open one: only one is kept.</param>
/// <param name="Start">Opens the chat: the request, whether it joins the open chat, and a question to put in the box.</param>
internal sealed record IntelligenceMenuHost(
    Func<object?, IntelligenceChatRequest?> Request,
    Func<bool> IsAvailable,
    Func<bool> CanStart,
    Func<string?> CurrentChat,
    Func<bool> EndsCurrentChat,
    Func<IntelligenceChatRequest, bool, string?, Task> Start)
{
    /// <summary>Raised on by the view model when what's available changes; null where nothing changes.</summary>
    public INotifyPropertyChanged? Changes { get; init; }
}

/// <summary>Adds "Ask Intelligence" to existing row menus, or supplies a menu for cards and maps.</summary>
internal static class IntelligenceObjectMenu
{
    private const string ItemTag = "AskIntelligence";
    private const int MaxChatName = 40;

    private static readonly AttachedProperty<IntelligenceMenuHost?> HostProperty =
        AvaloniaProperty.RegisterAttached<Window, IntelligenceMenuHost?>("Host", typeof(IntelligenceObjectMenu));

    public static void Attach(Window window, IntelligenceViewModel intelligence, Func<string?> server, Action show)
        => Attach(window, new IntelligenceMenuHost(
            value => intelligence.ObjectRequest(value, server()),
            () => intelligence.ShowObjectActions,
            () => intelligence.CanStartObjectChat,
            () => intelligence.ObjectChatTitle,
            () => intelligence.IsSingleChatMode,
            async (request, currentChat, draft) => { show(); await intelligence.StartObjectChatAsync(request, currentChat, draft); }) { Changes = intelligence });

    internal static void Attach(Window window, IntelligenceMenuHost host)
    {
        window.SetValue(HostProperty, host);
        window.AddHandler(Control.ContextRequestedEvent, (_, e) => OnContextRequested(host, e), RoutingStrategies.Tunnel);
    }

    /// <summary>The route for the window <paramref name="control"/> is in, or null in one that has none.</summary>
    public static IntelligenceMenuHost? HostOf(Visual control) => TopLevel.GetTopLevel(control) is Window window ? window.GetValue(HostProperty) : null;

    /// <summary>The menu item for something on a map that builds its own menu, or null when it can't be asked about.</summary>
    public static MenuItem? ItemFor(Control control, object? subject)
    {
        if (HostOf(control) is not { } host || !host.IsAvailable() || host.Request(subject) is not { } request) return null;
        var item = NewItem();
        Fill(item, host, request);
        return item;
    }

    private static void OnContextRequested(IntelligenceMenuHost host, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source) return;
        var ancestors = source.GetVisualAncestors().OfType<Control>().Prepend(source).ToArray();

        // Custom maps open their own menu on the press, with this item already in it.
        if (ancestors.Any(c => c is DataGridColumnHeader or CustomMapCanvas)) return;
        var owner = ancestors.FirstOrDefault(c => c.ContextMenu is not null);
        var request = host.IsAvailable() ? Find(host, ancestors, e) : null;
        if (request is null)
        {
            if (owner?.ContextMenu is not { } stale || Existing(stale) is not { } old) return;
            old.IsVisible = false;

            // A menu that only ever held this item has nothing left to show.
            if (stale.Items.Count == 1) e.Handled = true;
            return;
        }

        owner ??= ancestors.FirstOrDefault(c => c is DataGridRow or Button or ListBoxItem or IIntelligenceTargetSource) ?? source;
        var created = owner.ContextMenu is null;
        owner.ContextMenu ??= new ContextMenu();
        var menu = owner.ContextMenu;
        var item = Existing(menu);
        if (item is null)
        {
            item = NewItem();
            menu.Items.Insert(0, item);
        }

        item.IsVisible = true;
        Fill(item, host, request);
        if (!created) return;

        // Routed handlers are collected before dispatch. A menu attached during
        // this request cannot receive it, so open the first request ourselves.
        menu.Placement = e.TryGetPosition(owner, out _) ? PlacementMode.Pointer : PlacementMode.Bottom;
        menu.Open(owner);
        e.Handled = true;
    }

    /// <summary>
    /// The nearest thing that can be asked about. One with no object of its own,
    /// such as a log line in a device's window, takes the object around it.
    /// </summary>
    private static IntelligenceChatRequest? Find(IntelligenceMenuHost host, IReadOnlyList<Control> ancestors, ContextRequestedEventArgs e)
    {
        IntelligenceChatRequest? found = null;
        for (var i = 0; i < ancestors.Count; i++)
        {
            var control = ancestors[i];
            var value = control is IIntelligenceTargetSource source ? source.IntelligenceTarget(e.TryGetPosition(control, out var at) ? at : null)
                : control.Tag is SpotlightOption or IntelligenceSubject ? control.Tag
                : IsWithinSubject(ancestors, i) ? null
                : control.DataContext;
            if (host.Request(value) is not { } request) continue;
            if (found is null) found = request;
            else if (request.Target is { } target) found = found with { Target = target };
            if (found.Target is not null) break;
        }

        return found;
    }

    /// <summary>
    /// Something further out with the same DataContext says what it shows, so
    /// that comes before the DataContext: a backup's text is about the backup,
    /// though everything in it inherits the device's window.
    /// </summary>
    private static bool IsWithinSubject(IReadOnlyList<Control> ancestors, int index)
    {
        for (var i = index + 1; i < ancestors.Count && ReferenceEquals(ancestors[i].DataContext, ancestors[index].DataContext); i++)
        {
            if (ancestors[i].Tag is SpotlightOption or IntelligenceSubject) return true;
        }

        return false;
    }

    private static MenuItem? Existing(ContextMenu menu) => menu.Items.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Tag, ItemTag));

    private static MenuItem NewItem() => new() { Tag = ItemTag, Icon = new SymbolIcon { Symbol = Symbol.Sparkle } };

    /// <summary>One click for a new chat - or, with a conversation open, a choice between a new one and that one.</summary>
    private static void Fill(MenuItem item, IntelligenceMenuHost host, IntelligenceChatRequest request)
    {
        var canStart = host.CanStart();
        item.Items.Clear();
        item.Command = null;
        ToolTip.SetTip(item, canStart ? "Ask about this. Nothing is sent until you ask." : "Available when the current answer finishes");
        if (host.CurrentChat() is not { } chat)
        {
            item.Header = "Ask Intelligence";
            item.Command = new AsyncRelayCommand(() => host.Start(request, false, null), host.CanStart);
            return;
        }

        item.Header = "Ask Intelligence…";
        item.Items.Add(new MenuItem
        {
            Header = host.EndsCurrentChat() ? "In a new chat (ends this one)" : "In a new chat",
            Command = new AsyncRelayCommand(() => host.Start(request, false, null), host.CanStart),
        });

        // A TextBlock, as an underscore in a plain header is read as an access key.
        var name = chat.Length > MaxChatName ? chat[..(MaxChatName - 1)].TrimEnd() + "…" : chat;
        item.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = $"In “{name}”" },
            Command = new AsyncRelayCommand(() => host.Start(request, true, null), host.CanStart),
        });
    }
}
