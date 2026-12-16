using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Whole-proposal review (#763, #764, #768): built-ins preferred whenever
/// they meet the need, explicit visuals and thresholds honoured, options
/// checked against each kind, and nothing dropped without being reported.
/// </summary>
public sealed class DashboardProposalReviewTests
{
    private static readonly IReadOnlyList<string> Kinds = WidgetCapability.All.Select(capability => capability.Kind).Append(CustomWidgetDefinition.Kind).ToArray();

    private static readonly DashboardEvidence Evidence = new("{}",
        [new() { DeviceId = 1, Hostname = "north-01.example.net" }, new() { DeviceId = 2, Hostname = "north-02.example.net" }],
        [new() { Id = 5, Name = "North site" }, new() { Id = 6, Name = "South site" }],
        [new() { Id = 7, Name = "Leeds" }],
        new Dictionary<int, DeviceGraphEvidence>());

    [Theory]
    [InlineData("alerts", "table", "severity", DashboardWidgetTypes.Alerts)]
    [InlineData("alerts", "stat", "id", DashboardWidgetTypes.AlertsGauge)]
    [InlineData("devices", "tiles", "status", DashboardWidgetTypes.DeviceStatus)]
    [InlineData("ports", "bars", "inbps", DashboardWidgetTypes.TopInterfaces)]
    [InlineData("ports", "table", "errors", DashboardWidgetTypes.TopErrors)]
    public void A_custom_widget_a_built_in_already_shows_becomes_the_built_in(string source, string visual, string field, string kind)
    {
        var review = Review(Custom(new CustomWidgetDefinition(source, visual, field, "any", "", "", "", "", 5)));

        var draft = Assert.Single(review.Drafts);
        Assert.Equal(kind, draft.Model.WidgetType);
        Assert.Equal("Busiest", draft.Title);
        Assert.StartsWith("Uses the built-in", draft.Note);
    }

    [Fact]
    public void A_scoped_custom_table_becomes_a_built_in_kept_to_the_same_group()
    {
        var review = Review(Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "", "north site", "", 10)));

        var spotlight = Assert.Single(Assert.Single(review.Drafts).Model.Spotlight);
        Assert.Equal((SpotlightKind.Group, 5, "North site"), (spotlight.Kind!.Value, spotlight.Id, spotlight.Name));
    }

    [Fact]
    public void Rankings_take_the_direction_and_enough_rows()
    {
        var draft = Assert.Single(Review(Custom(new CustomWidgetDefinition("ports", "bars", "outbps", "any", "", "", "", "", 4))).Drafts);

        Assert.Equal((5, "Out"), (draft.Model.TopCount, draft.Model.TopRankByName));
    }

    [Theory]
    [InlineData("devices", "honeycomb", "status", "any", "", "", 18)]
    [InlineData("ports", "bars", "errors", ">", "5", "", 5)]
    [InlineData("ports", "bars", "inbps", "any", "", "", 25)]
    [InlineData("alerts", "table", "name", "any", "", "Unknown site", 10)]
    [InlineData("sensors", "table", "current", "any", "", "", 10)]
    public void A_visual_threshold_size_or_scope_no_built_in_can_express_stays_custom(string source, string visual, string field, string op, string value, string group, int limit)
    {
        var draft = Assert.Single(Review(Custom(new CustomWidgetDefinition(source, visual, field, op, value, "", group, "", limit, source == "sensors" ? "dbm" : ""))).Drafts);

        Assert.Equal(CustomWidgetDefinition.Kind, draft.Model.WidgetType);
    }

    [Fact]
    public void Two_filters_at_once_stay_custom_because_a_Spotlight_would_add_them_up()
    {
        var draft = Assert.Single(Review(Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "", "North site", "Leeds", 10))).Drafts);

        Assert.Equal(CustomWidgetDefinition.Kind, draft.Model.WidgetType);
    }

    [Fact]
    public void A_device_named_by_text_stays_custom_because_a_custom_filter_matches_part_of_a_name()
    {
        var byName = Assert.Single(Review(Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "north-01", "", "", 10))).Drafts);
        var byId = Assert.Single(Review(Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "1", "", "", 10))).Drafts);

        Assert.Equal(CustomWidgetDefinition.Kind, byName.Model.WidgetType);
        Assert.Equal((DashboardWidgetTypes.Alerts, 1), (byId.Model.WidgetType, Assert.Single(byId.Model.Spotlight).Id));
    }

    [Fact]
    public void A_group_name_with_a_comma_is_one_group_as_the_custom_widget_reads_it()
    {
        var evidence = Evidence with { Groups = [new() { Id = 5, Name = "West" }, new() { Id = 6, Name = "Core" }, new() { Id = 9, Name = "West, Core" }] };
        var change = Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "", "West, Core", "", 10));

        var draft = Assert.Single(ProposalReview.Review(new DashboardProposal("edit", null, null, [change]), [], [], [], Kinds, null, ScopeDirectory.From(evidence), single: false).Drafts);

        Assert.Equal(9, Assert.Single(draft.Model.Spotlight).Id);
    }

    [Fact]
    public void A_group_filter_LibreNMS_did_not_list_is_unchecked_not_passed()
    {
        var evidence = Evidence with { Groups = null, Locations = null };
        var change = Custom(new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "North site", "", 12));

        var draft = Assert.Single(ProposalReview.Review(new DashboardProposal("edit", null, null, [change]), [], [], [], Kinds, null, ScopeDirectory.From(evidence), single: false).Drafts);

        Assert.Equal("LibreNMS didn't return its groups and locations, so this widget's scope couldn't be checked.", draft.Issue);
        Assert.False(draft.Included);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_location_name_is_unchecked_when_either_list_it_could_be_in_is_missing(bool locationsRead, bool groupsRead)
    {
        var evidence = Evidence with { Locations = locationsRead ? Evidence.Locations : null, Groups = groupsRead ? Evidence.Groups : null };
        var change = Custom(new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "Harbour", 12));

        var draft = Assert.Single(ProposalReview.Review(new DashboardProposal("edit", null, null, [change]), [], [], [], Kinds, null, ScopeDirectory.From(evidence), single: false).Drafts);

        Assert.Equal("LibreNMS didn't return its groups and locations, so this widget's scope couldn't be checked.", draft.Issue);
    }

    [Fact]
    public void A_location_name_in_neither_list_is_missing_when_both_were_read()
    {
        var change = Custom(new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "Harbour", 12));

        var draft = Assert.Single(Review(change).Drafts);

        Assert.Equal("LibreNMS has no location called Harbour, so this widget would show nothing.", draft.Issue);
    }

    [Fact]
    public void Sensors_widgets_with_different_readings_are_both_kept()
    {
        Sensor[] sensors = [new() { SensorId = 11, DeviceId = 1, SensorClass = "dbm" }, new() { SensorId = 22, DeviceId = 2, SensorClass = "dbm" }];
        WidgetSuggestion Pick(string title, int id) => Suggest(DashboardWidgetTypes.Sensors, title) with { SensorIds = [id] };

        var review = ProposalReview.Review(new DashboardProposal("edit", null, null, [Pick("A", 11), Pick("B", 22), Pick("C", 11)]), [], [], sensors, Kinds, null,
            ScopeDirectory.From(Evidence), single: false);

        Assert.Equal(["A", "B"], review.Drafts.Select(draft => draft.Title));
        Assert.Equal(1, review.Duplicates);
    }

    [Fact]
    public void A_stated_reason_keeps_a_custom_widget()
    {
        var change = Custom(new CustomWidgetDefinition("alerts", "table", "name", "any", "", "", "", "", 10)) with { CustomReason = "Needs the rule name column" };

        Assert.Equal(CustomWidgetDefinition.Kind, Assert.Single(Review(change).Drafts).Model.WidgetType);
    }

    [Fact]
    public void Scoped_sensor_readings_become_a_Sensors_widget_following_the_class()
    {
        var draft = Assert.Single(Review(Custom(new CustomWidgetDefinition("sensors", "table", "current", "any", "", "", "", "Leeds", 20, "dbm"))).Drafts);

        Assert.Equal(DashboardWidgetTypes.Sensors, draft.Model.WidgetType);
        Assert.Equal("dbm", SensorWidgetViewModel.ReadClass(draft.Model));
        Assert.Equal(7, Assert.Single(draft.Model.Spotlight).Id);
    }

    [Fact]
    public void A_custom_widget_filtering_on_a_group_LibreNMS_lacks_needs_attention()
    {
        var change = Custom(new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "Retired", "", 12));

        var draft = Assert.Single(Review(change).Drafts);
        Assert.Equal("LibreNMS has no group called Retired, so this widget would show nothing.", draft.Issue);
        Assert.False(draft.Included);
    }

    [Fact]
    public void A_new_custom_widget_identical_to_a_library_one_reuses_it()
    {
        var definition = new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "North site", "", 12);
        var library = new[] { definition.Create("North availability") };

        var draft = Assert.Single(Review(Custom(definition), library: library).Drafts);

        Assert.Equal("North availability", draft.Title);
        Assert.Equal("Reuses North availability from your widget library.", draft.Note);
    }

    [Fact]
    public void What_the_dashboard_already_covers_is_reported_not_added()
    {
        var current = new[] { new DashboardWidget { WidgetType = DashboardWidgetTypes.Alerts, Title = "Active alerts" } };
        var scoped = new WidgetSuggestion(DashboardWidgetTypes.Alerts, "North alerts", null, false, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            Spotlight: [new SpotlightRef("group", 5)]);

        var review = Review([Suggest(DashboardWidgetTypes.Alerts, "Incidents"), scoped], current);

        Assert.Equal("North alerts", Assert.Single(review.Drafts).Title);
        Assert.Equal("Incidents is already on the dashboard as Active alerts.", Assert.Single(review.Gaps));
        Assert.True(review.Complete);
        Assert.Equal(1, review.Duplicates);
    }

    [Theory]
    [InlineData("""{"kind":"TopInterfaces","hideQuiet":true}""", "Top interfaces can't use hideQuiet.")]
    [InlineData("""{"kind":"Graph","deviceId":1,"graph":"device_bits","spotlight":[{"kind":"group","id":5}]}""", "Graph can't use a Spotlight.")]
    [InlineData("""{"kind":"EventLog","count":7}""", "Event log shows 10, 25, 50 rows.")]
    [InlineData("""{"kind":"Alerts","search":"bgp"}""", "Active alerts can't use search.")]
    [InlineData("""{"kind":"Sensors","sensorClass":"dbm"}""", "Sensors needs a Spotlight to follow a sensor class.")]
    [InlineData("""{"kind":"Sensors","sensorClass":"voltage","spotlight":[{"kind":"group","id":5}]}""", "Sensors follows dbm, signal, temperature or fanspeed readings, not voltage.")]
    [InlineData("""{"kind":"DeviceStatus","spotlight":[{"kind":"port","id":5}]}""", "Keep a Spotlight to devices, groups or locations by their IDs.")]
    [InlineData("""{"kind":"Alerts","mapId":"abc123"}""", "Active alerts can't use map settings.")]
    [InlineData("""{"kind":"CustomMap"}""", "A custom map widget needs a mapId from maps.")]
    [InlineData("""{"kind":"CustomMap","mapId":"../etc"}""", "Use a mapId from maps.")]
    [InlineData("""{"kind":"CustomMap","mapId":"   "}""", "Use a mapId from maps.")]
    public void Options_a_kind_does_not_support_are_refused_and_reported(string change, string gap)
    {
        var proposal = DashboardProposal.Parse($$"""{"mode":"edit","changes":[{{change}}]}""", single: false);

        var review = ProposalReview.Review(proposal, [], [], [], Kinds, null, ScopeDirectory.From(Evidence), single: false);

        Assert.Empty(review.Drafts);
        Assert.Equal(gap, Assert.Single(review.Gaps));
        Assert.False(review.Complete);
    }

    [Fact]
    public void A_custom_map_widget_takes_its_map_and_display_options()
    {
        var proposal = DashboardProposal.Parse("""{"mode":"edit","changes":[{"kind":"CustomMap","title":"Core","mapId":"abc123","legend":false,"labels":false}]}""", single: false);

        var review = ProposalReview.Review(proposal, [], [], [], Kinds, null, ScopeDirectory.From(Evidence), single: false);

        var widget = Assert.Single(review.Drafts).Build([]);
        Assert.Equal("abc123", widget.CustomMapId);
        Assert.False(widget.CustomMapShowLegend);
        Assert.False(widget.CustomMapShowLabels);
    }

    [Fact]
    public void A_single_widget_that_can_not_be_drafted_is_an_error()
    {
        var proposal = DashboardProposal.Parse("""{"mode":"edit","changes":[{"kind":"TopInterfaces","hideQuiet":true}]}""", single: true);

        Assert.Throws<FormatException>(() => ProposalReview.Review(proposal, [], [], [], Kinds, null, ScopeDirectory.From(Evidence), single: true));
    }

    [Fact]
    public void A_built_in_is_sized_for_the_rows_it_shows()
    {
        var top3 = WidgetCapability.SizingOf(new DashboardWidget { WidgetType = DashboardWidgetTypes.TopInterfaces, TopCount = 3 });
        var top10 = WidgetCapability.SizingOf(new DashboardWidget { WidgetType = DashboardWidgetTypes.TopInterfaces, TopCount = 10 });
        var honeycomb = WidgetCapability.SizingOf(new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "", 60).Create("Fleet"));

        Assert.True(top10.Rows > top3.Rows);
        Assert.True(honeycomb.Columns > honeycomb.Rows);
        Assert.True(honeycomb.Columns * honeycomb.Rows > top10.Columns * top10.Rows);
    }

    [Fact]
    public void Disabled_features_and_unset_integrations_are_left_out_of_generation()
    {
        var kinds = WidgetCapability.Available(graylogConfigured: false, pinnedDevicesEnabled: false).Select(capability => capability.Kind).ToList();

        Assert.DoesNotContain(DashboardWidgetTypes.Graylog, kinds);
        Assert.DoesNotContain(DashboardWidgetTypes.PinnedDevices, kinds);
        Assert.Contains(DashboardWidgetTypes.EventLog, kinds);
        Assert.True(WidgetCapability.For(DashboardWidgetTypes.EventLog)!.Spotlight);
    }

    private static WidgetSuggestion Suggest(string kind, string title)
        => new(kind, title, null, false, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);

    private static WidgetSuggestion Custom(CustomWidgetDefinition definition) => Suggest(CustomWidgetDefinition.Kind, "Busiest") with { Custom = definition };

    private static ProposalReview Review(WidgetSuggestion change, IReadOnlyList<DashboardWidget>? current = null, IReadOnlyList<DashboardWidget>? library = null)
        => Review([change], current, library);

    private static ProposalReview Review(WidgetSuggestion[] changes, IReadOnlyList<DashboardWidget>? current = null, IReadOnlyList<DashboardWidget>? library = null)
        => ProposalReview.Review(new DashboardProposal("edit", null, null, changes), current ?? [], library ?? [], [], Kinds, null, ScopeDirectory.From(Evidence), single: false);
}
