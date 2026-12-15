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
internal sealed class ScopeDirectory(IReadOnlyList<Device>? devices, IReadOnlyList<DeviceGroup>? groups, IReadOnlyList<Location>? locations, bool sampled = true)
{
    /// <summary>Without any evidence (a provider route that supplies none) names can't be checked here, and aren't reported as unchecked.</summary>
    public static ScopeDirectory From(DashboardEvidence? evidence) => new(evidence?.Devices, evidence?.Groups, evidence?.Locations, evidence is not null);

    /// <summary>
    /// The custom filter as Spotlight entries: empty for no filter, null when
    /// a Spotlight wouldn't cover exactly the same devices - two fields at
    /// once, which a custom widget intersects but a Spotlight would add up; a
    /// device named by text, which a custom widget matches as a substring; or
    /// a name that isn't exactly one group or location. Names are read as the
    /// custom widget reads them: the whole text first, then split at commas.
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
        foreach (var token in Split(custom.Devices))
        {
            if (!int.TryParse(token, out var id) || devices?.FirstOrDefault(device => device.DeviceId == id) is not { } device) return null;
            targets.Add(SpotlightTarget.Device(device.DeviceId, device.BestName));
        }

        foreach (var name in Read(custom.Group, GroupNames))
        {
            if (groups?.Where(group => Same(group.Name, name)).ToList() is not [var group]) return null;
            targets.Add(SpotlightTarget.Group(group.Id, group.Name ?? name));
        }

        foreach (var name in Read(custom.Location, LocationNames.Concat(GroupNames)))
        {
            if (locations?.Where(location => Same(location.Name, name)).ToList() is not [var location]) return null;
            targets.Add(SpotlightTarget.Location(location.Id, location.Name ?? name));
        }

        return targets;
    }

    /// <summary>
    /// Why a custom widget's group or location filter would show nothing, or
    /// couldn't be checked, or null when it's fine (#768). A location name
    /// that is a group counts, as the custom widget falls back to groups - so
    /// a name found in neither list is only called missing when both were read;
    /// with either lookup failed it might be in the one that wasn't, and is unchecked.
    /// </summary>
    public string? Problem(CustomWidgetDefinition custom)
    {
        var group = custom.Group.Trim();
        var location = custom.Location.Trim();
        if (!sampled)
        {
            return null;
        }

        const string Unchecked = "LibreNMS didn't return its groups and locations, so this widget's scope couldn't be checked.";
        if (group.Length > 0 && groups is null)
        {
            return Unchecked;
        }

        var places = LocationNames.Concat(GroupNames).ToList();
        var missingPlaces = Read(location, places).Where(name => !places.Any(known => Same(known, name))).ToList();
        if (missingPlaces.Count > 0 && (locations is null || groups is null))
        {
            return Unchecked;
        }

        var unknown = Read(group, GroupNames).Where(name => !GroupNames.Any(known => Same(known, name))).Select(name => $"no group called {name}")
            .Concat(missingPlaces.Select(name => $"no location called {name}"))
            .ToList();
        return unknown.Count == 0 ? null : $"LibreNMS has {string.Join(" and ", unknown)}, so this widget would show nothing.";
    }

    private IEnumerable<string> GroupNames => groups?.Select(group => group.Name).OfType<string>() ?? [];

    private IEnumerable<string> LocationNames => locations?.Select(location => location.Name).OfType<string>() ?? [];

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The names a filter means: the whole text when something is called exactly that, else each comma-separated part.</summary>
    private static IEnumerable<string> Read(string text, IEnumerable<string> known)
        => text.Trim() is { Length: > 0 } whole && known.Any(name => Same(name, whole)) ? [whole] : Split(text);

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
        IReadOnlyList<Sensor> sensors, IReadOnlyList<string> kinds, DashboardWidget? replacing, ScopeDirectory directory, bool single,
        IReadOnlyList<WidgetDraft>? pending = null)
    {
        // Pending additions a refinement may revise, each matched once: same kind and title, else the only one of its kind.
        // Several of a kind with no title match is ambiguous: when they were scoped and the reply gives no Spotlight, ask.
        var unmatched = (pending ?? []).Where(draft => draft.Included && !draft.Remove && draft.Target is null).ToList();
        var ambiguous = false;
        DashboardWidget? Revises(WidgetSuggestion change)
        {
            ambiguous = false;
            if (change.Target is not null || change.Library is not null || change.Remove || change.Kind is not { } kind) return null;
            var sameKind = unmatched.Where(draft => draft.Model.WidgetType == kind).ToList();
            var match = sameKind.FirstOrDefault(draft => string.Equals(draft.Title, change.Title, StringComparison.OrdinalIgnoreCase))
                ?? (sameKind.Count == 1 ? sameKind[0] : null);
            ambiguous = match is null && change.Spotlight is null && sameKind.Count > 1 && sameKind.Any(draft => draft.Model.Spotlight.Count > 0);
            if (match is null) return null;
            unmatched.Remove(match);
            try
            {
                return match.Build(sensors);
            }
            catch (FormatException)
            {
                return match.Model;
            }
        }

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
                draft = Prefer(change.Draft(current, library, sensors, kinds, replacing, Revises(change)), library, directory, sensors, kinds);
                if (ambiguous)
                {
                    draft.ScopeQuestion = $"Intelligence didn't say which of your pending {WidgetCapability.For(draft.Model.WidgetType)?.Name ?? draft.Model.WidgetType} widgets this revises, so their Spotlight wasn't carried over. Refine again naming the widget.";
                    draft.Issue = draft.ScopeQuestion;
                    draft.Included = false;
                }
            }
            catch (FormatException error) when (!single)
            {
                gaps.Add(change.Title is { } title ? $"{title}: {error.Message}" : error.Message);
                unmet++;
                continue;
            }

            if (!single && !draft.Remove && draft.Target is null)
            {
                var key = Coverage(draft.Build(sensors));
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

        if (directory.Problem(custom) is { } problem)
        {
            draft.Issue = problem;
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
