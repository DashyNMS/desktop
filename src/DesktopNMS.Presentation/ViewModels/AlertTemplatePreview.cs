using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DesktopNMS.ViewModels;

/// <summary>One variable the template editor offers to insert (#683): the Blade text, what it means, and the sample the preview shows for it.</summary>
public sealed record AlertTemplateVariable(string Token, string Description, string Sample)
{
    /// <summary>What's inserted at the caret: the variable inside Blade's echo braces.</summary>
    public string Insertion => $"{{{{ {Token} }}}}";

    /// <summary>The picker button's spoken name: "Insert $alert->hostname, Hostname".</summary>
    public string AccessibleName => $"Insert {Token}, {Description}";
}

/// <summary>
/// The alert template editor's variable picker and preview (#683). LibreNMS
/// renders templates with Blade on the server, so the preview can't run them:
/// it fills each known <c>{{ $alert->… }}</c> echo with a sample value and
/// leaves Blade's control lines (<c>@if</c>, <c>@foreach</c>…) out, which is
/// enough to see the wording and layout an alert will have.
/// </summary>
public static partial class AlertTemplatePreview
{
    /// <summary>
    /// The common variables from LibreNMS's alert template documentation, in
    /// the order an alert usually reads. Samples use documentation names and
    /// addresses only.
    /// </summary>
    public static IReadOnlyList<AlertTemplateVariable> Variables { get; } =
    [
        new("$alert->title", "Alert title", "Port utilisation over 80% on core-sw-01.example.net"),
        new("$alert->name", "Rule name", "Port utilisation over 80%"),
        new("$alert->severity", "Severity", "warning"),
        new("$alert->state", "State (0 ok, 1 alerting, 2 acknowledged)", "1"),
        new("$alert->hostname", "Hostname", "core-sw-01.example.net"),
        new("$alert->sysName", "System name", "core-sw-01"),
        new("$alert->display", "Display name", "core-sw-01"),
        new("$alert->ip", "IP address", "192.0.2.10"),
        new("$alert->location", "Location", "Data centre, rack 4"),
        new("$alert->hardware", "Hardware", "C9300-48P"),
        new("$alert->os", "Operating system", "iosxe"),
        new("$alert->version", "OS version", "17.9.4"),
        new("$alert->sysDescr", "System description", "Cisco IOS XE Software, Version 17.09.04"),
        new("$alert->uptime_short", "Uptime", "12d 4h 3m"),
        new("$alert->timestamp", "When it was raised", "2026-12-13 09:04:31"),
        new("$alert->elapsed", "How long it has been raised", "3m 12s"),
        new("$alert->description", "Device description", "Core switch"),
        new("$alert->notes", "Device notes", "Primary core"),
        new("$alert->proc", "Procedure URL", "https://wiki.example.net/runbooks/port-usage"),
        new("$alert->uid", "Alert id", "4821"),
        new("$alert->rule_id", "Rule id", "12"),
        new("$alert->transport", "Transport", "mail"),
    ];

    private static readonly IReadOnlyDictionary<string, string> Samples =
        Variables.ToDictionary(v => v.Token, v => v.Sample, StringComparer.Ordinal);

    /// <summary>Echoes: <c>{{ … }}</c> or the unescaped <c>{!! … !!}</c>.</summary>
    [GeneratedRegex(@"\{\{\s*(.+?)\s*\}\}|\{!!\s*(.+?)\s*!!\}", RegexOptions.Singleline)]
    private static partial Regex Echo();

    /// <summary>A line that is only a Blade directive, such as <c>@if ($alert->state == 1)</c> or <c>@endforeach</c>.</summary>
    [GeneratedRegex(@"^\s*@\w+(\s*\(.*\))?\s*$")]
    private static partial Regex DirectiveLine();

    /// <summary>The template with known variables filled in and control lines left out; unknown echoes stay as written.</summary>
    public static string Render(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        var lines = template.Replace("\r\n", "\n").Split('\n').Where(line => !DirectiveLine().IsMatch(line));
        var text = string.Join(Environment.NewLine, lines);
        return Echo().Replace(text, match =>
        {
            var expression = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim();
            return Samples.TryGetValue(expression, out var sample) ? sample : match.Value;
        });
    }
}
