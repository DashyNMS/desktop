using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Intelligence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>The saved chats beside a conversation (#692): titles that can be read and rows that say what they are.</summary>
public sealed class IntelligenceChatListViewTests
{
    /// <summary>Headless text has stand-in widths, so this holds the layout to two lines and the row's whole width, not to a count of letters.</summary>
    [AvaloniaFact]
    public void A_title_wraps_to_two_lines_across_the_row()
    {
        const string title = "Which switch ports have errors rising this week, and why";
        var (window, list) = Show(title);
        try
        {
            var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(), item => item.DataContext is IntelligenceChatItemViewModel);
            var text = Assert.Single(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == title);

            Assert.Equal(2, text.TextLayout.TextLines.Count);
            Assert.True(text.Bounds.Width >= row.Bounds.Width - row.Padding.Left - row.Padding.Right - 1, $"{text.Bounds.Width} of {row.Bounds.Width}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_row_and_its_delete_button_are_named_by_the_chat()
    {
        var (window, list) = Show("Which ports are down?");
        try
        {
            var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(), item => item.DataContext is IntelligenceChatItemViewModel);
            Assert.Equal("Which ports are down?", AutomationProperties.GetName(row));
            Assert.Equal("Three ports are down.", AutomationProperties.GetHelpText(row));
            var delete = Assert.Single(row.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible);
            Assert.Equal("Delete chat: Which ports are down?", AutomationProperties.GetName(delete));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>As wide as the sidebar gives it: 260, less its edge.</summary>
    private static (Window Window, IntelligenceChatList List) Show(string title)
    {
        var saved = new SavedIntelligenceChat { Title = title, Messages = [new() { IsUser = true, Text = title }, new() { Text = "Three ports are down." }] };
        var list = new IntelligenceChatList { DataContext = Model(new Store(saved)).Chats };
        var window = new Window { Content = list, Width = 259, Height = 600 };
        window.Show();
        window.UpdateLayout();
        return (window, list);
    }

    private static IntelligenceViewModel Model(IIntelligenceChatStore store)
    {
        var settings = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? new AppSettings() : null);
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>();
        var credentials = new ChatGptCredentials { Subject = "synthetic-account", AccessToken = "synthetic", RefreshToken = "synthetic" };
        var connection = new LibreNmsConnection(new Uri("https://nms.example.net/"), "synthetic");
        return new IntelligenceViewModel(Proxy<IChatGptCredentialStore>((method, _) => method.Name == "Load" ? credentials : null), null!,
            Proxy<ISessionService>((method, _) => method.Name == "get_Connection" ? connection : null), Proxy<IWindowService>(), devices, client, settings,
            new AlertMonitor(client, null!, settings, null!, devices, NullLogger<AlertMonitor>.Instance), store, NullLogger<IntelligenceViewModel>.Instance);
    }

    private sealed class Store(SavedIntelligenceChat chat) : IIntelligenceChatStore
    {
        public SavedChatCollection Load(string scope) => new(chat.Id, [chat]);
        public void Save(string scope, SavedIntelligenceChat saved, bool makeActive = true) { }
        public void Delete(string scope, Guid id) { }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler?.Invoke(method!, args)
            ?? (method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
