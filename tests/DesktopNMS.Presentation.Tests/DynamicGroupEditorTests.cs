using System.Net;
using System.Reflection;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #116: a dynamic group is made and edited with the alert rule editor's
/// conditions, and a save sends only what changed.
/// </summary>
public sealed class DynamicGroupEditorTests
{
    private const string Rules = """
        {"condition":"AND","rules":[{"id":"devices.hostname","field":"devices.hostname","type":"string","input":"text","operator":"begins_with","value":"core-"}],"valid":true}
        """;

    private readonly List<(string Method, object?[] Args)> _calls = [];
    private IReadOnlyList<DeviceGroup> _groups = [];
    private LibreNmsApiException? _failure;
    private LibreNmsApiException? _listFailure;
    private Action? _onCreate;

    private DeviceGroupEditorViewModel Editor(DeviceGroup? group = null)
    {
        var groupsApi = Stub.Of<IDeviceGroupsApi>((method, args) =>
        {
            _calls.Add((method.Name, args ?? []));
            if (method.Name == nameof(IDeviceGroupsApi.CreateDynamicAsync))
            {
                _onCreate?.Invoke();
            }

            return method.Name switch
            {
                nameof(IDeviceGroupsApi.ListAsync) => _listFailure is null ? Task.FromResult(_groups) : Task.FromException<IReadOnlyList<DeviceGroup>>(_listFailure),
                nameof(IDeviceGroupsApi.CreateDynamicAsync) => _failure is null ? Task.FromResult<int?>(9) : Task.FromException<int?>(_failure),
                nameof(IDeviceGroupsApi.UpdateDynamicAsync) => _failure is null ? Task.CompletedTask : Task.FromException(_failure),
                _ => null,
            };
        });
        var client = Stub.Of<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_DeviceGroups" => groupsApi,
            "get_Devices" => Stub.Of<IDevicesApi>((m, _) => m.Name == nameof(IDevicesApi.ListAsync) ? Task.FromResult<IReadOnlyList<Device>>([]) : null),
            "get_System" => Stub.Of<ISystemApi>(),
            _ => null,
        });

        var editor = new DeviceGroupEditorViewModel(client, NullLogger<DeviceGroupEditorViewModel>.Instance);
        if (group is not null)
        {
            editor.Initialize(group);
        }

        return editor;
    }

    private static DeviceGroup Dynamic(string? rules = Rules) => new() { Id = 4, Name = "Core", Description = "Core devices", Type = "dynamic", Rules = rules };

    private static RuleConditionRowViewModel Row(DeviceGroupEditorViewModel editor) => editor.Root.Rows().First();

    /// <summary>Done by the time it returns, as the stubs answer at once.</summary>
    private static void Save(DeviceGroupEditorViewModel editor) => editor.SaveCommand.Execute(null);

    private object?[] Call(string method) => Assert.Single(_calls, c => c.Method == method).Args;

    [Fact]
    public void A_new_group_keeps_its_name_when_the_type_changes()
    {
        var editor = Editor();
        editor.Name = "Core";
        editor.Description = "Core devices";

        editor.IsDynamic = true;

        Assert.True(editor.HasUnsavedChanges);
        Assert.True(editor.CanChooseType);
        Assert.Equal(("Core", "Core devices"), (editor.Name, editor.Description));
        Assert.Single(editor.Root.Rows());
    }

    [Fact]
    public void Looking_at_the_other_type_is_not_a_change_to_discard()
    {
        var editor = Editor();

        editor.IsDynamic = true;
        Assert.False(editor.HasUnsavedChanges);

        Row(editor).Value = "core-";
        Assert.True(editor.HasUnsavedChanges);
    }

    [Fact]
    public void A_new_dynamic_group_is_created_with_its_conditions()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";
        Row(editor).Value = "core-01.example.net";
        bool? closed = null;
        editor.RequestClose += (_, saved) => closed = saved;

        Save(editor);

        var args = Call(nameof(IDeviceGroupsApi.CreateDynamicAsync));
        Assert.Equal("Core", args[0]);
        Assert.Null(args[1]);
        var rules = Assert.IsType<AlertConditionNode>(args[2]);
        Assert.Equal("devices.hostname", Assert.Single(rules.Rules!).Field);
        Assert.True(closed);
    }

    [Fact]
    public void A_blank_value_is_refused_because_it_could_match_every_device()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";

        Save(editor);

        Assert.Contains("devices.hostname", editor.ErrorMessage);
        Assert.DoesNotContain(_calls, c => c.Method == nameof(IDeviceGroupsApi.CreateDynamicAsync));
    }

    [Fact]
    public void Editing_shows_the_conditions_and_a_rename_leaves_them_alone()
    {
        var group = Dynamic();
        var editor = Editor(group);

        Assert.True(editor.IsDynamic);
        Assert.False(editor.CanChooseType);
        Assert.Equal("core-", Row(editor).Value);
        Assert.False(editor.HasUnsavedChanges);

        editor.Name = "Core routers";
        Assert.True(editor.HasUnsavedChanges);
        Save(editor);

        var args = Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync));
        Assert.Same(group, args[0]);
        Assert.Equal("Core routers", args[1]);
        Assert.Null(args[3]);
    }

    [Fact]
    public void Changed_conditions_are_sent()
    {
        var editor = Editor(Dynamic());

        Row(editor).Value = "edge-";
        Assert.True(editor.HasUnsavedChanges);
        Save(editor);

        var rules = Assert.IsType<AlertConditionNode>(Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync))[3]);
        Assert.Equal("edge-", Assert.Single(Assert.Single(rules.Rules!).ValueList));
    }

    [Fact]
    public void Conditions_it_cannot_read_are_shown_and_left_alone()
    {
        var editor = Editor(Dynamic("not json"));

        Assert.False(editor.CanEditConditions);
        Assert.Equal("not json", editor.RawConditions);

        editor.Description = "Changed";
        Save(editor);

        Assert.Null(Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync))[3]);
    }

    [Fact]
    public void A_group_saved_without_its_conditions_working_is_edited_rather_than_made_twice()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";
        Row(editor).Value = "(";
        _failure = new LibreNmsApiException("Server Error", HttpStatusCode.InternalServerError);
        _groups = [Dynamic()];

        Save(editor);

        Assert.True(editor.IsEditMode);
        Assert.False(editor.CanChooseType);
        Assert.True(editor.ChangedOnServer);
        Assert.Contains("couldn't apply its conditions", editor.ErrorMessage);

        // Saved again, the conditions go too, whether or not they changed.
        _failure = null;
        Save(editor);

        Assert.NotNull(Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync))[3]);
        Assert.Single(_calls, c => c.Method == nameof(IDeviceGroupsApi.CreateDynamicAsync));
    }

    [Fact]
    public void A_group_that_could_not_be_looked_up_is_found_before_saving_again()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";
        Row(editor).Value = "(";
        _failure = new LibreNmsApiException("Server Error", HttpStatusCode.InternalServerError);
        _listFailure = new LibreNmsApiException("Timed out");
        _groups = [Dynamic()];

        Save(editor);
        Assert.False(editor.IsEditMode);

        (_failure, _listFailure) = (null, null);
        Save(editor);

        Assert.Equal(4, Assert.IsType<DeviceGroup>(Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync))[0]).Id);
        Assert.Single(_calls, c => c.Method == nameof(IDeviceGroupsApi.CreateDynamicAsync));
    }

    [Fact]
    public void The_group_left_behind_is_found_by_the_name_that_was_sent()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";
        Row(editor).Value = "(";
        _failure = new LibreNmsApiException("Server Error", HttpStatusCode.InternalServerError);
        _groups = [new() { Id = 7, Name = "Edge", Type = "dynamic", Rules = Rules }, Dynamic()];
        _onCreate = () => editor.Name = "Edge";

        Save(editor);
        _failure = null;
        Save(editor);

        Assert.Equal(4, Assert.IsType<DeviceGroup>(Call(nameof(IDeviceGroupsApi.UpdateDynamicAsync))[0]).Id);
    }

    [Fact]
    public void A_refusal_shows_what_librenms_said_and_changes_nothing()
    {
        var editor = Editor();
        editor.IsDynamic = true;
        editor.Name = "Core";
        Row(editor).Value = "core-";
        _failure = new LibreNmsApiException("The name has already been taken.", HttpStatusCode.UnprocessableEntity);

        Save(editor);

        Assert.True(editor.HasError);
        Assert.False(editor.IsEditMode);
        Assert.False(editor.ChangedOnServer);
    }

    [Fact]
    public void Only_an_alert_rule_is_offered_macros()
    {
        var group = new RuleConditionGroupViewModel(forDeviceGroup: true);
        group.AddGroupCommand.Execute(null);
        var rule = new RuleConditionGroupViewModel();
        rule.AddGroupCommand.Execute(null);

        // Nested, so the setting has to carry down the tree.
        Assert.DoesNotContain(group.Rows().Single().Fields, f => f.Field.StartsWith("macros.", StringComparison.Ordinal));
        Assert.Contains(rule.Rows().Single().Fields, f => f.Field.StartsWith("macros.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_dragged_condition_moves_into_a_group_but_a_group_not_into_itself()
    {
        var root = new RuleConditionGroupViewModel(forDeviceGroup: true);
        root.AddRuleCommand.Execute(null);
        root.AddGroupCommand.Execute(null);
        var nested = root.Children.OfType<RuleConditionGroupViewModel>().Single();
        var first = (RuleConditionRowViewModel)root.Children[0];
        first.Value = "core-";

        Assert.True(root.Move(first, nested, placeAfter: false, intoGroup: true));

        Assert.Same(nested, Assert.Single(root.Children));
        Assert.Equal("core-", Assert.IsType<RuleConditionRowViewModel>(nested.Children[0]).Value);
        Assert.False(root.Move(nested, nested.Children[0], placeAfter: false, intoGroup: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dragging_a_nested_groups_only_condition_out_keeps_it_and_drops_the_emptied_group(bool intoOuter)
    {
        // A condition, then a group holding only a group holding only the dragged condition.
        var root = new RuleConditionGroupViewModel(forDeviceGroup: true);
        root.AddRuleCommand.Execute(null);
        root.AddGroupCommand.Execute(null);
        var outer = root.Children.OfType<RuleConditionGroupViewModel>().Single();
        outer.AddGroupCommand.Execute(null);
        outer.Children.RemoveAt(0);
        var inner = outer.Children.OfType<RuleConditionGroupViewModel>().Single();
        inner.Rows().Single().Value = "core-";

        Assert.True(root.Move(inner.Children[0], intoOuter ? outer : inner, placeAfter: false, intoGroup: intoOuter));

        Assert.Contains(outer, root.Children);
        Assert.Equal("core-", Assert.IsType<RuleConditionRowViewModel>(Assert.Single(outer.Children)).Value);
    }

    [Fact]
    public void Dragging_out_of_a_group_that_then_goes_still_lands_beside_the_target()
    {
        var root = new RuleConditionGroupViewModel(forDeviceGroup: true);
        root.AddGroupCommand.Execute(null);
        root.AddRuleCommand.Execute(null);
        root.AddRuleCommand.Execute(null);
        foreach (var (row, value) in root.Rows().Zip(["x", "y", "z"]))
        {
            row.Value = value;
        }

        Assert.True(root.Move(root.Rows().First(), root.Children[1], placeAfter: false, intoGroup: false));

        Assert.All(root.Children, c => Assert.IsType<RuleConditionRowViewModel>(c));
        Assert.Equal(["x", "y", "z"], root.Rows().Select(r => r.Value));
    }

    [Theory]
    [InlineData(0, 2, true, "b,c,a")]
    [InlineData(0, 1, true, "b,a,c")]
    [InlineData(2, 0, false, "c,a,b")]
    [InlineData(1, 2, false, "a,b,c")]
    public void A_condition_dragged_within_its_group_lands_beside_the_target(int from, int to, bool after, string expected)
    {
        var root = new RuleConditionGroupViewModel(forDeviceGroup: true);
        foreach (var value in new[] { "a", "b", "c" })
        {
            root.AddRuleCommand.Execute(null);
            root.Rows().Last().Value = value;
        }

        Assert.True(root.Move(root.Children[from], root.Children[to], after, intoGroup: false));

        Assert.Equal(expected, string.Join(",", root.Rows().Select(r => r.Value)));
    }

    public class Stub : DispatchProxy
    {
        private Func<MethodInfo, object?[]?, object?>? _handler;

        public static T Of<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
        {
            var proxy = Create<T, Stub>();
            ((Stub)(object)proxy)._handler = handler;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (_handler?.Invoke(method!, args) is { } result) return result;
            var type = method!.ReturnType;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = type.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [inner.IsValueType ? Activator.CreateInstance(inner) : null]);
            }

            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }
}
