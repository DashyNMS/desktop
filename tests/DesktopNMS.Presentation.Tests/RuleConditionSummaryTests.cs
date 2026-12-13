using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #682: the Rules tab names each rule's condition in words rather than the
/// SQL LibreNMS's own list shows.
/// </summary>
public sealed class RuleConditionSummaryTests
{
    private static AlertRule Rule(string builder, bool overrideQuery = false, bool invert = false) => new()
    {
        Id = 1,
        Name = "Example",
        Builder = builder,
        Query = overrideQuery ? "SELECT * FROM devices WHERE devices.device_id = ?" : null,
        Extra = new AlertRuleExtra { Invert = invert, Options = new AlertRuleExtraOptions { OverrideQuery = overrideQuery } },
    };

    private static string Leaf(string field, string op, string value) =>
        $$"""{"id":"{{field}}","field":"{{field}}","type":"string","input":"text","operator":"{{op}}","value":{{value}}}""";

    private static string Group(string condition, params string[] rules) =>
        $$"""{"condition":"{{condition}}","rules":[{{string.Join(",", rules)}}],"valid":true}""";

    [Fact]
    public void A_yes_no_macro_reads_as_its_state()
    {
        Assert.Equal("Device is down", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("macros.device_down", "equal", "\"1\"")))));
        Assert.Equal("Not: port is up", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("macros.port_up", "equal", "\"0\"")))));
    }

    [Fact]
    public void A_percentage_comparison_reads_with_a_symbol_and_unit()
    {
        var text = RuleConditionSummary.Describe(Rule(Group("AND", Leaf("macros.port_usage_perc", "greater_or_equal", "\"80\""))));

        Assert.Equal("Port usage ≥ 80%", text);
    }

    [Fact]
    public void Groups_join_in_words_with_nested_groups_in_brackets()
    {
        var builder = Group("AND",
            Leaf("macros.device_up", "equal", "\"1\""),
            Group("OR",
                Leaf("sensors.sensor_descr", "contains", "\"PSU\""),
                Leaf("sensors.sensor_descr", "contains", "\"power\"")));

        var text = RuleConditionSummary.Describe(Rule(builder));

        Assert.Equal("Device is up and (sensor description contains “PSU” or sensor description contains “power”)", text);
    }

    [Fact]
    public void A_field_reference_value_is_named_rather_than_backticked()
    {
        var text = RuleConditionSummary.Describe(Rule(Group("AND", Leaf("sensors.sensor_current", "greater", "\"`sensors.sensor_limit`\""))));

        Assert.Equal("Sensor value > sensor high limit", text);
    }

    [Fact]
    public void Between_and_empty_checks_read_naturally()
    {
        Assert.Equal("Uptime between 0 and 300", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("devices.uptime", "between", "[\"0\",\"300\"]")))));
        Assert.Equal("Port description is empty", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("ports.ifAlias", "is_empty", "null")))));
    }

    [Theory]
    [InlineData("access_points.radioutil", "Access point radioutil")]
    [InlineData("sensors.sensor_type", "Sensor type")]
    [InlineData("devices.sysContact", "Sys contact")]
    [InlineData("bgpPeers.bgpPeerIdentifier", "Bgp peer identifier")]
    public void An_unknown_field_is_humanised_from_its_table_and_column(string field, string expected)
    {
        Assert.Equal(expected, RuleConditionSummary.FieldName(field));
    }

    [Fact]
    public void Custom_sql_and_inverted_rules_say_so()
    {
        Assert.Equal("Custom SQL query", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("macros.device_down", "equal", "\"1\"")), overrideQuery: true)));
        Assert.Equal("Not: device is down", RuleConditionSummary.Describe(Rule(Group("AND", Leaf("macros.device_down", "equal", "\"1\"")), invert: true)));
    }

    [Fact]
    public void An_unreadable_builder_falls_back_to_the_stored_rule()
    {
        var rule = new AlertRule { Id = 2, Builder = "not json", Rule = "%devices.status = 0" };

        Assert.Equal("%devices.status = 0", RuleConditionSummary.Describe(rule));
    }
}
