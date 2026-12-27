using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DesktopNMS.Core.Updates;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Results beside Test connection, and What's New cards that open in full (#693).</summary>
public sealed class IntegrationSettingsViewTests
{
    [AvaloniaFact]
    public void A_test_result_is_a_tag_with_what_to_fix()
    {
        var status = new IntegrationTestStatus { DataContext = IntegrationTestResult.None };
        var window = new Window { Width = 500, Height = 200, Content = status };
        window.Show();
        try
        {
            var tag = status.FindControl<Border>("ResultTag")!;
            var detail = status.FindControl<SelectableTextBlock>("ResultDetail")!;
            var announcement = status.FindControl<TextBlock>("Announcement")!;
            Assert.False(tag.IsEffectivelyVisible);

            status.DataContext = IntegrationTestResult.Passed("Connected · 3 streams");
            window.UpdateLayout();
            Assert.True(tag.IsEffectivelyVisible);
            Assert.Contains("up", tag.Classes);
            Assert.False(detail.IsEffectivelyVisible);

            status.DataContext = IntegrationTestResult.Failed("Graylog turned down the username or password.");
            window.UpdateLayout();
            Assert.Contains("down", tag.Classes);
            Assert.DoesNotContain("up", tag.Classes);
            Assert.True(detail.IsEffectivelyVisible);
            Assert.Equal("Not connected. Graylog turned down the username or password.", announcement.Text);
            Assert.True(announcement.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Only_a_long_change_offers_more_and_opening_it_leaves_the_next_row_as_it_was()
    {
        var notes = WhatsNewNotes.Parse($"# 2.1.0\n\n## New\n- **Long.** {string.Join(' ', Enumerable.Repeat("Several words about one change.", 40))}\n- **Short.** One line.\n- **Next.** One line.\n- **Last.** One line.\n")!;
        var window = new WhatsNewWindow { DataContext = new WhatsNewViewModel(notes, new Uri("https://example.net/"), _ => { }) };
        window.Show();
        try
        {
            window.UpdateLayout();
            ClampedTextBlock[] Texts() => window.GetVisualDescendants().OfType<ClampedTextBlock>().ToArray();
            var more = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Content is "Show more");
            Assert.Equal("Show more: Long", AutomationProperties.GetName(more));
            Assert.Equal(4, Texts()[0].TextLayout.TextLines.Count);
            var closed = Texts()[0].Bounds.Height;
            double NextCard() => Texts()[2].FindAncestorOfType<Border>()!.Bounds.Height;
            var next = NextCard();

            more.Command!.Execute(null);
            window.UpdateLayout();
            Assert.True(Texts()[0].Bounds.Height > closed * 2);
            Assert.Equal(next, NextCard());
            Assert.True(more.IsEffectivelyVisible);
            Assert.Equal("Show less", more.Content);

            more.Command.Execute(null);
            window.UpdateLayout();
            Assert.Equal(closed, Texts()[0].Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }
}
