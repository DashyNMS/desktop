using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #683: the template editor previews a template with sample values, and the
/// Templates tab's detail pane lists and filters a template's attached rules.
/// </summary>
public sealed class AlertTemplatePreviewTests
{
    [Fact]
    public void Known_variables_are_filled_with_samples()
    {
        var text = AlertTemplatePreview.Render("{{ $alert->hostname }}: {{$alert->name}}");

        Assert.Equal("core-sw-01.example.net: Port utilisation over 80%", text);
    }

    [Fact]
    public void Blade_control_lines_are_left_out_and_unknown_echoes_kept()
    {
        var text = AlertTemplatePreview.Render("Rule: {{ $alert->name }}\n@foreach ($alert->faults as $key => $value)\n  {{ $value['string'] }}\n@endforeach");

        Assert.Equal($"Rule: Port utilisation over 80%{Environment.NewLine}  {{{{ $value['string'] }}}}", text);
    }

    [Fact]
    public void Unescaped_echoes_are_filled_too()
        => Assert.Equal("Severity: warning", AlertTemplatePreview.Render("Severity: {!! $alert->severity !!}"));

    [Fact]
    public void Every_variable_inserts_as_a_blade_echo()
        => Assert.All(AlertTemplatePreview.Variables, v => Assert.Equal($"{{{{ {v.Token} }}}}", v.Insertion));

    [Fact]
    public void Samples_use_documentation_names_only()
        => Assert.All(AlertTemplatePreview.Variables, v => Assert.DoesNotMatch(@"\b(?!192\.0\.2\.)\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b", v.Sample));

    [Fact]
    public void Attached_rules_filter_by_name_or_severity()
    {
        var item = new AlertTemplateItemViewModel(
            new AlertTemplate { Id = 1, Name = "Default Alert Template" },
            [new AttachedRuleItem("Device offline", AlertSeverity.Critical), new AttachedRuleItem("UPS on battery", AlertSeverity.Warning)],
            _ => { });

        Assert.Equal("2 rules attached", item.RuleCountText);

        item.RuleFilter = "ups";
        Assert.Equal(["UPS on battery"], item.FilteredRules.Select(r => r.Name));
        Assert.Equal("1 of 2", item.RuleCountLabel);
        Assert.Equal("Default Alert Template, 2 rules attached", item.ToString());

        item.RuleFilter = "critical";
        Assert.Equal(["Device offline"], item.FilteredRules.Select(r => r.Name));

        Assert.Equal("Critical: Device offline", item.FilteredRules[0].ToString());

        item.RuleFilter = "nothing";
        Assert.True(item.HasNoMatchingRules);
    }

    [Fact]
    public void Titles_show_only_when_set()
    {
        var plain = new AlertTemplateItemViewModel(new AlertTemplate { Id = 2, Name = "Ports" }, [], _ => { });
        var titled = new AlertTemplateItemViewModel(new AlertTemplate { Id = 3, Name = "Chat", Title = "{{ $alert->name }}" }, [], _ => { });

        Assert.False(plain.HasTitles);
        Assert.Equal("0 rules attached", plain.RuleCountText);
        Assert.True(titled.HasTitles);
        Assert.False(titled.HasRecoveryTitle);
    }
}
