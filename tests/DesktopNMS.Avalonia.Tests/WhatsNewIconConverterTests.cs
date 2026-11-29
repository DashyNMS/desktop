using System.Globalization;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using FluentIcons.Common;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Verifies every What's New icon name registered in Presentation maps to a
/// dedicated Fluent icon in the Avalonia converter instead of falling back to Star.
/// </summary>
public sealed class WhatsNewIconConverterTests
{
    [Fact]
    public void Every_known_whats_new_icon_maps_to_a_dedicated_fluent_symbol()
    {
        foreach (var icon in WhatsNewItemViewModel.KnownIcons)
        {
            var resolved = Assert.IsType<Symbol>(
                Converters.WhatsNewIcon.Convert(icon, typeof(Symbol), null, CultureInfo.InvariantCulture));
            if (!string.Equals(icon, "star", StringComparison.OrdinalIgnoreCase))
            {
                Assert.NotEqual(Symbol.Star, resolved);
            }
        }
    }
}
