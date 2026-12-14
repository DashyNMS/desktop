using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Services.Intelligence;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Names to IDs, from the evidence a proposal was made with (#764, #768).
/// A custom widget's device, group or location filter can only become a
/// built-in's Spotlight when every name matches exactly one thing - anything
/// less and the custom widget stays, rather than guessing or widening.
/// </summary>
internal sealed class ScopeDirectory(IReadOnlyList<Device>? devices, IReadOnlyList<DeviceGroup>? groups, IReadOnlyList<Location>? locations)
{
    public static ScopeDirectory From(DashboardEvidence? evidence) => new(evidence?.Devices, evidence?.Groups, evidence?.Locations);

    /// <summary>
    /// The custom filter as Spotlight entries: empty for no filter, null when
    /// it can't be expressed - an unknown or ambiguous name, or two fields at
    /// once, which a custom widget intersects but a Spotlight would add up.
    /// </summary>
    public List<SpotlightTarget>? Resolve(CustomWidgetDefinition custom)
    {
        var fields = new[] { custom.Devices, custom.Group, custom.Location }.Count(field => !string.IsNullOrWhiteSpace(field));
        if (fields == 0)
        {
            return [];
        }

        if (fields > 1)
        {
            return null;
        }

        var targets = new List<SpotlightTarget>();
        foreach (var name in Split(custom.Devices))
        {
            var matches = devices?.Where(device => int.TryParse(name, out var id) ? device.DeviceId == id : Names(device).Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (matches is not [var device]) return null;
            targets.Add(SpotlightTarget.Device(device.DeviceId, device.BestName));
        }

        foreach (var name in Split(custom.Group))
        {
            if (groups?.Where(group => string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)).ToList() is not [var group]) return null;
            targets.Add(SpotlightTarget.Group(group.Id, group.Name ?? name));
        }

        foreach (var name in Split(custom.Location))
        {
            if (locations?.Where(location => string.Equals(location.Name, name, StringComparison.OrdinalIgnoreCase)).ToList() is not [var location]) return null;
            targets.Add(SpotlightTarget.Location(location.Id, location.Name ?? name));
        }

        return targets;
    }

    /// <summary>Group and location names a custom widget filters on that LibreNMS doesn't have - it would show nothing, which looks like no problems (#768).</summary>
    public IEnumerable<string> Unknown(CustomWidgetDefinition custom)
    {
        if (groups is not null)
        {
            foreach (var name in Split(custom.Group).Where(name => !groups.Any(group => string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase))))
            {
                yield return $"no group called {name}";
            }
        }

        if (locations is not null)
        {
            foreach (var name in Split(custom.Location).Where(name => !locations.Any(location => string.Equals(location.Name, name, StringComparison.OrdinalIgnoreCase))))
            {
                yield return $"no location called {name}";
            }
        }
    }

    private static IEnumerable<string> Names(Device device) => new[] { device.BestName, device.Hostname, device.SysName }.OfType<string>();

    private static IEnumerable<string> Split(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// Custom definitions a built-in already shows (#764): the same data, scope
/// and presentation, so the built-in - live, drill-down, kept up to date -
/// is used instead. A requested visual a built-in can't draw (a honeycomb),
/// a threshold it can't express, or more rows than it shows keeps the custom widget.
/// </summary>
internal static class NativePreference
{
    public static DashboardWidget? For(CustomWidgetDefinition custom, ScopeDirectory directory)
    {
        // "errors > 0" is Top errors hiding quiet ports; any other threshold has no built-in equivalent.
        var quietOnly = custom is { Source: "ports", Field: "errors", Operator: ">", Value: "0" };
        if (custom.Operator != "any" && !quietOnly)
        {
            return null;
        }

        if (directory.Resolve(custom) is not { } spotlight)
        {
            return null;
        }

        var rows = TopWidgetViewModel.CountChoices.FirstOrDefault(choice => choice >= custom.Limit);
        DashboardWidget? native = (custom.Source, custom.Visual, custom.Field) switch
        {
            ("alerts", "table", _) => new() { WidgetType = DashboardWidgetTypes.Alerts },
            ("alerts", "stat" or "tiles", _) => new() { WidgetType = DashboardWidgetTypes.AlertsGauge },
            ("devices", "stat" or "tiles", "status") => new() { WidgetType = DashboardWidgetTypes.DeviceStatus },
            ("ports", "bars" or "table", "inbps" or "outbps") when rows > 0 => new()
            {
                WidgetType = DashboardWidgetTypes.TopInterfaces, TopCount = rows, TopRankByName = custom.Field == "inbps" ? "In" : "Out",
            },
            ("ports", "bars" or "table", "errors") when rows > 0 => new()
            {
                WidgetType = DashboardWidgetTypes.TopErrors, TopCount = rows, TopHideQuiet = quietOnly || custom.Operator == "any",
            },

            // A Sensors widget follows a class only within a Spotlight; across the whole fleet the custom table stays.
            ("sensors", "table", "current") when spotlight.Count > 0
                && (custom.SensorClass.Length == 0 || SensorCategoryRegistry.KnownClasses.Contains(custom.SensorClass)) => new() { WidgetType = DashboardWidgetTypes.Sensors },
            _ => null,
        };
        if (native is null)
        {
            return null;
        }

        native.Spotlight = spotlight;
        if (native.WidgetType == DashboardWidgetTypes.Sensors)
        {
            SensorWidgetViewModel.WriteClass(native, custom.SensorClass);
        }

        return native;
    }
}

/// <summary>
/// A proposal turned into drafts, with everything it asked for but couldn't
/// have, so nothing is dropped silently (#768). <see cref="Complete"/> is false
/// when something requested is missing; a duplicate left out is reported but
/// doesn't count, as nothing asked for is lost.
/// </summary>
internal sealed record ProposalReview(IReadOnlyList<WidgetDraft> Drafts, IReadOnlyList<string> Gaps, bool Complete, int Duplicates)
{
    /// <summary>
    /// Drafts each change, then makes the deterministic corrections (#764):
    /// a built-in instead of an equivalent custom widget, a library widget
    /// instead of a new identical one, and no second copy of what's already
    /// covered. A change that can't be drafted becomes a gap in a whole-dashboard
    /// proposal; a single widget has nothing else to show, so it's an error.
    /// </summary>
    public static ProposalReview Review(DashboardProposal proposal, IReadOnlyList<DashboardWidget> current, IReadOnlyList<DashboardWidget> library,
        IReadOnlyList<Sensor> sensors, IReadOnlyList<string> kinds, DashboardWidget? replacing, ScopeDirectory directory, bool single)
    {
        var gaps = (proposal.Gaps ?? []).Where(gap => !string.IsNullOrWhiteSpace(gap)).Select(gap => gap.Trim()).ToList();
        var unmet = gaps.Count;
        var duplicates = 0;
        var drafts = new List<WidgetDraft>();
        var targeted = proposal.Changes.Select(change => change.Target).OfType<int>().Where(index => index >= 0 && index < current.Count)
            .Select(index => current[index].Id).ToHashSet();
        var covered = current.Where(widget => !targeted.Contains(widget.Id)).GroupBy(Coverage).ToDictionary(group => group.Key, group => group.First().Title);
        foreach (var change in proposal.Changes)
        {
            WidgetDraft draft;
            try
            {
                draft = Prefer(change.Draft(current, library, sensors, kinds, replacing), library, directory, sensors, kinds);
            }
            catch (FormatException error) when (!single)
            {
                gaps.Add(change.Title is { } title ? $"{title}: {error.Message}" : error.Message);
                unmet++;
                continue;
            }

            if (!single && !draft.Remove && draft.Target is null)
            {
                var key = Coverage(draft.Model);
                if (covered.TryGetValue(key, out var existing))
                {
                    gaps.Add(existing == draft.Title ? $"{draft.Title} is already on the dashboard." : $"{draft.Title} is already on the dashboard as {existing}.");
                    duplicates++;
                    continue;
                }

                covered[key] = draft.Title;
            }

            drafts.Add(draft);
        }

        return new ProposalReview(drafts, gaps, unmet == 0, duplicates);
    }

    /// <summary>The built-in or library widget to use instead of a new custom one, when one shows the same thing.</summary>
    private static WidgetDraft Prefer(WidgetDraft draft, IReadOnlyList<DashboardWidget> library, ScopeDirectory directory, IReadOnlyList<Sensor> sensors, IReadOnlyList<string> kinds)
    {
        if (draft.Remove || !draft.IsCustom || CustomWidgetDefinition.Read(draft.Build(sensors)) is not { } custom)
        {
            return draft;
        }

        if (draft.CustomReason is null && NativePreference.For(custom, directory) is { } native && kinds.Contains(native.WidgetType))
        {
            var name = WidgetCapability.For(native.WidgetType)!.Name;
            return draft.Rebase(native, draft.Title, $"Uses the built-in {name} widget, which shows the same data live.");
        }

        if (draft.Target is null && library.FirstOrDefault(saved => CustomWidgetDefinition.Read(saved) == custom) is { } reused)
        {
            return draft.Rebase(reused, reused.Title, $"Reuses {reused.Title} from your widget library.");
        }

        var unknown = directory.Unknown(custom).ToList();
        if (unknown.Count > 0)
        {
            draft.Issue = $"LibreNMS has {string.Join(" and ", unknown)}, so this widget would show nothing.";
            draft.Included = false;
        }

        return draft;
    }

    /// <summary>What a widget shows, ignoring where it is and what it's called - two widgets with the same coverage duplicate each other.</summary>
    internal static string Coverage(DashboardWidget widget)
    {
        var copy = widget.Clone();
        copy.Id = string.Empty;
        copy.Title = string.Empty;
        copy.Column = copy.Row = copy.ColumnSpan = copy.RowSpan = 0;
        copy.Spotlight = copy.Spotlight.OrderBy(target => target.KindName, StringComparer.OrdinalIgnoreCase).ThenBy(target => target.Id)
            .Select(target => new SpotlightTarget { KindName = target.KindName.ToLowerInvariant(), Id = target.Id, Name = string.Empty }).ToList();
        copy.Sensors = copy.Sensors.OrderBy(sensor => sensor.SensorId).Select(sensor => new PinnedSensor { SensorId = sensor.SensorId }).ToList();
        return JsonSerializer.Serialize(copy);
    }
}
