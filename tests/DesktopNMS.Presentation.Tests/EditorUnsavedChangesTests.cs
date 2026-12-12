using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Covers #670's unsaved-changes check: an editor dialog compares against what it
/// opened with, so Esc or Cancel only asks before discarding real edits.
/// </summary>
public sealed class EditorUnsavedChangesTests
{
    [Fact]
    public void Location_editor_is_clean_until_a_field_changes_and_clean_again_once_restored()
    {
        var editor = new LocationEditorViewModel(Proxy<ILibreNmsClient>(), NullLogger<LocationEditorViewModel>.Instance);
        editor.Initialize(new Location { Id = 4, Name = "Branch North", Latitude = 51.5, Longitude = -0.12, FixedCoordinates = true });

        Assert.False(editor.HasUnsavedChanges);

        editor.Latitude = "52";
        Assert.True(editor.HasUnsavedChanges);
        Assert.Equal("Branch North", editor.UnsavedChangesSubject);

        editor.Latitude = "51.5";
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Device_group_editor_counts_a_ticked_device_as_a_change_but_not_the_initial_load()
    {
        var devices = new[]
        {
            new Device { DeviceId = 1, Hostname = "core-sw-01.example.net" },
            new Device { DeviceId = 2, Hostname = "access-sw-14.example.net" },
        };
        var devicesApi = Proxy<IDevicesApi>((method, _) => method.Name == nameof(IDevicesApi.ListAsync)
            ? Task.FromResult<IReadOnlyList<Device>>(devices)
            : null);
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Devices" ? devicesApi : null);

        var editor = new DeviceGroupEditorViewModel(client, NullLogger<DeviceGroupEditorViewModel>.Instance);

        Assert.Equal(2, editor.DevicePickerItems.Count);
        Assert.False(editor.HasUnsavedChanges);

        editor.DevicePickerItems[1].IsChecked = true;
        Assert.True(editor.HasUnsavedChanges);

        editor.DevicePickerItems[1].IsChecked = false;
        editor.Description = "Edge switches";
        Assert.True(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Rule_editor_is_clean_before_its_targets_load()
    {
        // The client answers nothing, so the device, group and location picker never fills.
        var editor = new RuleEditorViewModel(Proxy<ILibreNmsClient>(), NullLogger<RuleEditorViewModel>.Instance);

        Assert.False(editor.HasUnsavedChanges);

        editor.Name = "BGP session down";
        Assert.True(editor.HasUnsavedChanges);
    }

    [Theory]
    [InlineData("Branch North", "Your edits to \"Branch North\" will be lost. This can't be undone.")]
    [InlineData("  ", "Your edits will be lost. This can't be undone.")]
    [InlineData(null, "Your edits will be lost. This can't be undone.")]
    public void Discard_prompt_names_what_is_lost(string? subject, string expected)
        => Assert.Equal(expected, Confirmations.DiscardEditsMessage(subject));

    [Fact]
    public void Snapshot_keeps_adjacent_fields_apart_and_ignores_id_order()
    {
        Assert.NotEqual(Confirmations.Snapshot("a", "bc"), Confirmations.Snapshot("ab", "c"));
        Assert.Equal(Confirmations.Snapshot(new[] { 3, 1 }), Confirmations.Snapshot(new[] { 1, 3 }));
        Assert.Equal(Confirmations.Snapshot(1.5), Confirmations.Snapshot(1.5d));
    }

    [Fact]
    public void Confirm_dialog_cancel_reads_cancel_unless_a_discard_prompt_names_it()
    {
        var plain = new ConfirmDialogViewModel("Delete rule", "Delete it?", showDontAskAgain: false, dontAskAgainLabel: string.Empty);
        var discard = new ConfirmDialogViewModel("Discard unsaved changes?", "Your edits will be lost.", showDontAskAgain: false, dontAskAgainLabel: string.Empty)
        {
            CancelLabel = "Keep editing",
        };

        Assert.Equal("Cancel", plain.CancelLabel);
        Assert.Equal("Keep editing", discard.CancelLabel);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            if (Handler?.Invoke(targetMethod, args) is { } result) return result;
            var t = targetMethod.ReturnType;
            if (t == typeof(Task)) return Task.CompletedTask;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = t.GetGenericArguments()[0];
                var defaultValue = inner.IsValueType ? Activator.CreateInstance(inner) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [defaultValue]);
            }

            return t.IsValueType && t != typeof(void) ? Activator.CreateInstance(t) : null;
        }
    }
}
