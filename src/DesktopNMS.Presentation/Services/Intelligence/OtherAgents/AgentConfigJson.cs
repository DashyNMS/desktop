using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopNMS.Services.Intelligence.OtherAgents;

/// <summary>
/// Puts one MCP server into an agent's JSON configuration, or takes it out
/// (#333), leaving every other character as it was. These files are the
/// user's: rewriting one from its parsed values would drop the comments VS
/// Code allows, and reorder or reformat what they laid out by hand.
/// </summary>
/// <remarks>
/// Every edit is read back and compared with the original before it's
/// returned, so a layout this doesn't foresee is refused rather than damaged.
/// </remarks>
internal static class AgentConfigJson
{
    private static readonly JsonReaderOptions Reading = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>A name given twice is refused: which one the agent goes by isn't for this to guess.</summary>
    private static readonly JsonDocumentOptions Parsing = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false };
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The server called <paramref name="name"/> under <paramref name="section"/>, or null when there isn't one.</summary>
    /// <exception cref="FormatException">The file isn't one this can edit.</exception>
    public static JsonNode? Entry(string text, string section, string name)
        => Parse(text) is { } root && Section(root, section) is { } servers && servers.TryGetPropertyValue(name, out var entry) ? entry ?? JsonValue.Create(string.Empty) : null;

    /// <summary><paramref name="text"/> with the server added, or replaced if it's there.</summary>
    /// <exception cref="FormatException">The file isn't one this can edit.</exception>
    public static string Add(string text, string section, string name, JsonObject entry)
    {
        var expected = Parse(text) ?? [];
        var servers = Section(expected, section);
        if (servers is null) expected[section] = servers = [];
        servers[name] = entry.DeepClone();
        if (string.IsNullOrWhiteSpace(text)) return expected.ToJsonString(Indented) + "\n";

        var bytes = Encoding.UTF8.GetBytes(text);
        var root = Members(bytes, 0, bytes.Length);
        var style = Style.Of(text, bytes, root);
        string edited;
        if (root.Items.FirstOrDefault(m => m.Name == section) is not { } held)
        {
            edited = Insert(bytes, root, style, section, new JsonObject { [name] = entry.DeepClone() });
        }
        else
        {
            var inside = Members(bytes, held.ValueStart, held.ValueEnd);
            edited = inside.Items.FirstOrDefault(m => m.Name == name) is { } old
                ? Splice(bytes, (old.ValueStart, old.ValueEnd, style.Render(entry, LineIndent(bytes, old.NameStart))))
                : Insert(bytes, inside, style, name, entry);
        }

        return Checked(edited, expected);
    }

    /// <summary><paramref name="text"/> without the server; unchanged when it isn't there.</summary>
    /// <exception cref="FormatException">The file isn't one this can edit.</exception>
    public static string Remove(string text, string section, string name)
    {
        if (Parse(text) is not { } expected || Section(expected, section) is not { } servers || !servers.Remove(name)) return text;

        var bytes = Encoding.UTF8.GetBytes(text);
        var held = Members(bytes, 0, bytes.Length).Items.First(m => m.Name == section);
        var inside = Members(bytes, held.ValueStart, held.ValueEnd);
        var index = inside.Items.FindIndex(m => m.Name == name);
        var entry = inside.Items[index];
        var start = BeforeSpace(bytes, entry.NameStart);
        var following = AfterTrivia(bytes, entry.ValueEnd);
        if (bytes[following] == ',') return Checked(Splice(bytes, (start, following + 1, string.Empty)), expected);
        if (index == 0) return Checked(Splice(bytes, (start, entry.ValueEnd, string.Empty)), expected);

        // The last of several: the comma that led to it goes too.
        var comma = AfterTrivia(bytes, inside.Items[index - 1].ValueEnd);
        return Checked(comma >= start
            ? Splice(bytes, (comma, entry.ValueEnd, string.Empty))
            : Splice(bytes, (comma, comma + 1, string.Empty), (start, entry.ValueEnd, string.Empty)), expected);
    }

    /// <summary>What <see cref="Add"/> puts in the file, for the user to read first.</summary>
    public static string Preview(string section, string name, JsonObject entry)
    {
        var lines = new JsonObject { [section] = new JsonObject { [name] = entry.DeepClone() } }.ToJsonString(Indented).Split('\n');
        return string.Join("\n", lines[1..^1].Select(line => line[2..]));
    }

    private static string Insert(byte[] bytes, Braces into, Style style, string name, JsonObject value)
    {
        var outer = LineIndent(bytes, into.Open);
        var indent = into.Items.Count > 0 && StartsItsLine(bytes, into.Items[0].NameStart) ? LineIndent(bytes, into.Items[0].NameStart) : outer + style.Unit;
        var property = JsonSerializer.Serialize(name, Indented) + ": " + style.Render(value, indent);
        var at = BeforeSpace(bytes, into.Close);
        var closing = bytes.AsSpan(at, into.Close - at).Contains((byte)'\n') ? string.Empty : style.NewLine + outer;
        if (into.Items.Count == 0) return Splice(bytes, (at, at, style.NewLine + indent + property + closing));

        var last = into.Items[^1].ValueEnd;
        return bytes[AfterTrivia(bytes, last)] == ','
            ? Splice(bytes, (at, at, style.NewLine + indent + property + "," + closing))
            : Splice(bytes, (last, last, ","), (at, at, style.NewLine + indent + property + closing));
    }

    private static string Checked(string edited, JsonObject expected)
        => JsonNode.DeepEquals(Parse(edited), expected) ? edited : throw new FormatException("The edit didn't leave the rest of the file as it was.");

    private static JsonObject? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonNode.Parse(text, documentOptions: Parsing) as JsonObject ?? throw new FormatException("The file isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new FormatException("The file isn't valid JSON.", ex);
        }
    }

    private static JsonObject? Section(JsonObject root, string section)
        => !root.TryGetPropertyValue(section, out var node) ? null
            : node as JsonObject ?? throw new FormatException("The file's servers aren't a JSON object.");

    /// <summary>The members of the object between two offsets, each with where it is.</summary>
    private static Braces Members(byte[] bytes, int start, int end)
    {
        var reader = new Utf8JsonReader(bytes.AsSpan(start, end - start), Reading);
        var items = new List<Member>();
        reader.Read();
        var open = start + (int)reader.TokenStartIndex;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString()!;
            var nameStart = start + (int)reader.TokenStartIndex;
            reader.Read();
            var valueStart = start + (int)reader.TokenStartIndex;
            reader.Skip();
            items.Add(new Member(name, nameStart, valueStart, start + (int)reader.BytesConsumed));
        }

        return new Braces(open, start + (int)reader.TokenStartIndex, items);
    }

    /// <summary>Replaces each range, given in order.</summary>
    private static string Splice(byte[] bytes, params (int Start, int End, string Text)[] changes)
    {
        var result = new StringBuilder();
        var from = 0;
        foreach (var (start, end, text) in changes)
        {
            result.Append(Encoding.UTF8.GetString(bytes, from, start - from)).Append(text);
            from = end;
        }

        return result.Append(Encoding.UTF8.GetString(bytes, from, bytes.Length - from)).ToString();
    }

    private static bool IsSpace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static int BeforeSpace(byte[] bytes, int at)
    {
        while (at > 0 && IsSpace(bytes[at - 1])) at--;
        return at;
    }

    /// <summary>The next character that isn't a space or in a comment. There always is one: the closing brace.</summary>
    private static int AfterTrivia(byte[] bytes, int at)
    {
        while (true)
        {
            if (IsSpace(bytes[at]))
            {
                at++;
            }
            else if (bytes[at] == '/' && bytes[at + 1] == '/')
            {
                while (bytes[at] is not ((byte)'\r' or (byte)'\n')) at++;
            }
            else if (bytes[at] == '/' && bytes[at + 1] == '*')
            {
                at += 2;
                while (bytes[at] != '*' || bytes[at + 1] != '/') at++;
                at += 2;
            }
            else
            {
                return at;
            }
        }
    }

    private static int LineStart(byte[] bytes, int at)
    {
        while (at > 0 && bytes[at - 1] != '\n') at--;
        return at;
    }

    private static bool StartsItsLine(byte[] bytes, int at) => LineStart(bytes, at) is var line && line > 0 && LineIndent(bytes, at).Length == at - line;

    private static string LineIndent(byte[] bytes, int at)
    {
        var start = LineStart(bytes, at);
        var end = start;
        while (bytes[end] is (byte)' ' or (byte)'\t') end++;
        return Encoding.UTF8.GetString(bytes, start, end - start);
    }

    private sealed record Member(string Name, int NameStart, int ValueStart, int ValueEnd);

    private sealed record Braces(int Open, int Close, List<Member> Items);

    /// <summary>The file's own line endings and indentation.</summary>
    private sealed record Style(string NewLine, string Unit)
    {
        public static Style Of(string text, byte[] bytes, Braces root)
        {
            var unit = root.Items.Count > 0 && StartsItsLine(bytes, root.Items[0].NameStart) ? LineIndent(bytes, root.Items[0].NameStart) : string.Empty;
            return new Style(text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n", unit.Length > 0 ? unit : "  ");
        }

        public string Render(JsonObject value, string indent)
            => string.Join(NewLine + indent, value.ToJsonString(Indented).Split('\n').Select(line =>
            {
                var depth = (line.Length - line.TrimStart(' ').Length) / 2;
                return string.Concat(Enumerable.Repeat(Unit, depth)) + line[(depth * 2)..];
            }));
    }
}
