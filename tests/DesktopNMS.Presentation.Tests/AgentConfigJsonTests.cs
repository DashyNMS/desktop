using System.Text.Json.Nodes;
using DesktopNMS.Services.Intelligence.OtherAgents;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Adding DashyNMS to an agent's JSON configuration (#333) leaves the user's own layout, comments and servers alone.</summary>
public sealed class AgentConfigJsonTests
{
    private static JsonObject Entry => new() { ["command"] = "/Applications/Dashy NMS/dashynms-mcp", ["env"] = new JsonObject { ["DASHYNMS_HANDOFF"] = "/home/user/mcp.sock" } };

    public static TheoryData<string> Files => new()
    {
        "{}",
        "{ }\n",
        "{\n}",
        "{\"mcpServers\":{}}",
        "{\n  \"mcpServers\": {}\n}\n",
        "{\"theme\":\"dark\",\"mcpServers\":{\"other\":{\"command\":\"x\"}},\"n\":1.50}",
        "{\n  \"theme\": \"dark\"\n}\n",
        "{\r\n    \"mcpServers\": {\r\n        \"other\": {\r\n            \"command\": \"C:\\\\tools\\\\x.exe\"\r\n        }\r\n    },\r\n    \"last\": true\r\n}\r\n",
        "{\n\t// mine\n\t\"mcpServers\": {\n\t\t\"other\": { \"command\": \"x\" }, // keep, this\n\t\t/* and } this */\n\t},\n}\n",
        "{\n  \"mcpServers\": {\n    \"other\": { \"command\": \"x\" } // no comma\n  }\n}",
        "{\n  \"mcpServers\": {\n    // \"dashynms\": {}\n  },\n  \"note\": \"{ \\\"mcpServers\\\": {} } — é\"\n}",
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void Adding_then_removing_gives_back_every_character_that_was_there(string before)
    {
        var added = AgentConfigJson.Add(before, "mcpServers", "dashynms", Entry);
        Assert.True(JsonNode.DeepEquals(Entry, AgentConfigJson.Entry(added, "mcpServers", "dashynms")));

        var removed = AgentConfigJson.Remove(added, "mcpServers", "dashynms");
        Assert.Null(AgentConfigJson.Entry(removed, "mcpServers", "dashynms"));

        // Lines may be opened out inside braces that were empty or on one line, but nothing else.
        if (before.Contains("mcpServers\":", StringComparison.Ordinal)) Assert.Equal(Unspaced(before), Unspaced(removed));
        if (before.Contains("\"other\"", StringComparison.Ordinal) && before.Contains('\n', StringComparison.Ordinal)) Assert.Equal(before, removed);

        static string Unspaced(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    }

    [Fact]
    public void An_entry_is_laid_out_as_the_rest_of_the_file_is()
    {
        var added = AgentConfigJson.Add("{\r\n\t\"servers\": {\r\n\t\t\"other\": {}\r\n\t}\r\n}\r\n", "servers", "dashynms", new JsonObject { ["command"] = "x" });
        Assert.Equal("{\r\n\t\"servers\": {\r\n\t\t\"other\": {},\r\n\t\t\"dashynms\": {\r\n\t\t\t\"command\": \"x\"\r\n\t\t}\r\n\t}\r\n}\r\n", added);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n")]
    public void An_empty_file_becomes_one_with_just_the_entry(string before)
        => Assert.Equal("{\n  \"mcpServers\": {\n    \"dashynms\": {\n      \"command\": \"x\"\n    }\n  }\n}\n",
            AgentConfigJson.Add(before, "mcpServers", "dashynms", new JsonObject { ["command"] = "x" }));

    [Fact]
    public void An_earlier_entry_is_replaced_where_it_is()
    {
        const string Before = "{\n  \"mcpServers\": {\n    \"dashynms\": { \"command\": \"old\" }, // first\n    \"other\": {}\n  }\n}";
        Assert.Equal("{\n  \"mcpServers\": {\n    \"dashynms\": {\n      \"command\": \"new\"\n    }, // first\n    \"other\": {}\n  }\n}",
            AgentConfigJson.Add(Before, "mcpServers", "dashynms", new JsonObject { ["command"] = "new" }));
        Assert.Equal("{\n  \"mcpServers\": { // first\n    \"other\": {}\n  }\n}", AgentConfigJson.Remove(Before, "mcpServers", "dashynms"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"mcpServers\": ")]
    [InlineData("{ \"mcpServers\": [] }")]
    [InlineData("{ \"mcpServers\": {}, \"mcpServers\": {} }")]
    [InlineData("{} {}")]
    [InlineData("mcpServers: {}")]
    public void A_file_it_cannot_read_is_refused_rather_than_rewritten(string before)
    {
        Assert.Throws<FormatException>(() => AgentConfigJson.Add(before, "mcpServers", "dashynms", Entry));
        Assert.Throws<FormatException>(() => AgentConfigJson.Entry(before, "mcpServers", "dashynms"));
    }

    [Fact]
    public void A_line_comment_ends_at_a_carriage_return()
    {
        const string text = "{\"mcpServers\":{\"other\":{}// keep\r}}";
        var added = AgentConfigJson.Add(text, "mcpServers", "dashynms", new System.Text.Json.Nodes.JsonObject { ["command"] = "x" });
        Assert.Contains("// keep", added, StringComparison.Ordinal);
        Assert.NotNull(AgentConfigJson.Entry(added, "mcpServers", "dashynms"));
        Assert.Null(AgentConfigJson.Entry(AgentConfigJson.Remove(added, "mcpServers", "dashynms"), "mcpServers", "dashynms"));
    }
}
