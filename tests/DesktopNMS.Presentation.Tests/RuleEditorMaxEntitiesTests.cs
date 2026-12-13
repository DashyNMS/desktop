using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #682: Max entities is hidden while Notify per entity is off, so a value
/// left invalid there must not block Save - and still must while it shows.
/// </summary>
public sealed class RuleEditorMaxEntitiesTests
{
    private const string Builder = """{"condition":"AND","rules":[{"id":"macros.device_down","field":"macros.device_down","type":"integer","input":"radio","operator":"equal","value":"1"}],"valid":true}""";

    private static (RuleEditorViewModel Editor, List<AlertRuleWriteRequest> Saved) Editor()
    {
        var saved = new List<AlertRuleWriteRequest>();
        var rules = Proxy<IAlertRulesApi>((method, args) =>
        {
            if (method.Name == nameof(IAlertRulesApi.UpdateAsync))
            {
                saved.Add((AlertRuleWriteRequest)args![0]!);
            }

            return method.ReturnType == typeof(Task) ? Task.CompletedTask : null;
        });
        var permissions = new ApiPermissions();
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Rules" => rules,
            "get_Permissions" => permissions,
            _ => null,
        });

        var editor = new RuleEditorViewModel(client, NullLogger<RuleEditorViewModel>.Instance);
        editor.Initialize(new AlertRule
        {
            Id = 9,
            Name = "Device down",
            SeverityText = "critical",
            Builder = Builder,
            NotifyPerEntity = false,
            MaxEntities = 5,
        });
        return (editor, saved);
    }

    [Fact]
    public async Task An_invalid_hidden_max_entities_does_not_block_save()
    {
        var (editor, saved) = Editor();
        editor.NotifyPerEntity = true;
        editor.MaxEntitiesText = "0";
        editor.NotifyPerEntity = false;

        editor.SaveCommand.Execute(null); // the stubbed API completes at once, so this runs to the end
        await Task.Yield();

        Assert.Null(editor.ErrorMessage);
        var request = Assert.Single(saved);
        Assert.Equal(default, request.MaxEntities); // the stored 5 is kept, not changed
    }

    [Fact]
    public async Task An_invalid_shown_max_entities_still_blocks_save()
    {
        var (editor, saved) = Editor();
        editor.NotifyPerEntity = true;
        editor.MaxEntitiesText = "0";

        editor.SaveCommand.Execute(null); // the stubbed API completes at once, so this runs to the end
        await Task.Yield();

        Assert.Contains("Max entities", editor.ErrorMessage);
        Assert.Empty(saved);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
