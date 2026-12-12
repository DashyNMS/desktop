using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// When DashyNMS asks before acting (#66), so every view asks the same way:
/// <list type="bullet">
/// <item>Anything nothing in DashyNMS can undo - deleting from LibreNMS,
/// deleting a map, widget or neighbourhood, forgetting a stored password,
/// discarding unsaved changes, signing out - always asks, as a destructive
/// confirmation naming the thing in quotes and ending "This can't be undone."</item>
/// <item>A server action applied to a selection asks only when it covers more
/// than <see cref="BulkThreshold"/> items.</item>
/// <item>A single, reversible action (acknowledge, enable/disable one rule,
/// rediscover one device) just happens.</item>
/// </list>
/// The confirm button always names the action - see <see cref="Services.IWindowService.Confirm"/>.
/// </summary>
public static class Confirmations
{
    /// <summary>A selection larger than this asks before a bulk server action runs.</summary>
    public const int BulkThreshold = 5;

    /// <summary>The standard closing line for a destructive confirmation.</summary>
    public const string CannotBeUndone = "This can't be undone.";

    /// <summary>
    /// The consequence line for closing an editor with unsaved edits (#670): what
    /// is lost, named when it has a name, so the prompt reads as more than a
    /// generic "are you sure".
    /// </summary>
    public static string DiscardEditsMessage(string? subject)
        => string.IsNullOrWhiteSpace(subject)
            ? $"Your edits will be lost. {CannotBeUndone}"
            : $"Your edits to \"{subject.Trim()}\" will be lost. {CannotBeUndone}";

    /// <summary>
    /// A stable text form of an editor's fields, for <see cref="ViewModels.IUnsavedChanges"/>
    /// to compare with what it opened with. Unit separators keep "a" + "bc" apart from "ab" + "c".
    /// </summary>
    public static string Snapshot(params object?[] parts)
        => string.Join('\u001f', parts.Select(p => p switch
        {
            null => string.Empty,
            IEnumerable<int> ids => string.Join(',', ids.Order()),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => p.ToString(),
        }));
}
