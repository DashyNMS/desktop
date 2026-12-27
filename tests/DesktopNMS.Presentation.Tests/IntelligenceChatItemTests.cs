using System.Globalization;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>When a chat was last used, as its row says it (#692).</summary>
public sealed class IntelligenceChatItemTests
{
    [Theory]
    [InlineData("2026-12-22T14:05:00", "Today · 14:05")]
    [InlineData("2026-12-21T04:14:00", "Yesterday · 04:14")]
    [InlineData("2026-11-19T13:00:00", "19 Nov · 13:00")]
    [InlineData("2025-11-19T13:00:00", "19 Nov 2025")]
    [InlineData("2026-12-23T00:01:00", "Today · 00:01")]
    public void A_date_is_relative_to_today(string at, string shown)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try
        {
            Assert.Equal(shown, IntelligenceChatItemViewModel.When(DateTime.Parse(at, CultureInfo.InvariantCulture), new DateOnly(2026, 12, 22)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_pinned_chats_date_moves_on_when_the_day_turns()
    {
        var chat = new IntelligenceChatItemViewModel(new SavedIntelligenceChat { IsPinned = true, Messages = [new() { Text = "Hello" }] });
        Assert.StartsWith("Today", chat.LastActivity);
        var changed = new List<string?>();
        chat.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        chat.RefreshActivityGroup(DateOnly.FromDateTime(DateTime.Now).AddDays(1));

        Assert.Equal([nameof(chat.LastActivity)], changed);
        Assert.StartsWith("Yesterday", chat.LastActivity);
    }
}
