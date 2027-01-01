using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs the "New/Edit group" dialog (see
/// <see cref="Views.DeviceGroupEditorWindow"/>). One class serves both modes,
/// same shape as <see cref="ConfirmDialogViewModel"/> serving several
/// notice/confirm variants - create mode is the default; <see cref="Initialize"/>
/// switches it into edit mode for a specific existing group. A static group
/// has a device list; a dynamic one has conditions (#116), built with the
/// alert rule editor's own tree. The type is chosen when a group is made and
/// stays: changing it would throw away the devices or the conditions.
/// </summary>
public sealed class DeviceGroupEditorViewModel : ObservableObject, IUnsavedChanges
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger<DeviceGroupEditorViewModel> _logger;

    /// <summary>Set by <see cref="Initialize"/> before <see cref="LoadDevicesAsync"/> (started from the constructor) gets a chance to run its first await continuation - see that method's remarks.</summary>
    private DeviceGroup? _pendingEditGroup;

    /// <summary>Null in create mode. In edit mode, the group as it was when the dialog opened - a static group is addressed by its current name even while <see cref="Name"/> is being changed to a new one.</summary>
    private DeviceGroup? _original;

    private bool _isDynamic;
    private bool _canEditConditions = true;

    /// <summary>The conditions LibreNMS holds, or null when they have to be sent.</summary>
    private string? _savedConditions;

    /// <summary>The name of a new group LibreNMS may have kept although it answered with a failure, until the list says.</summary>
    private string? _unconfirmedName;

    private string _name = string.Empty;
    private string _description = string.Empty;
    private string _deviceSearchText = string.Empty;
    private bool _isBusy;
    private string? _errorMessage;

    /// <summary>The name and description the dialog opened with, for <see cref="HasUnsavedChanges"/>.</summary>
    private string _openedWith;

    /// <summary>The members once they've loaded - empty until then, as the picker is.</summary>
    private string _openedWithDevices = string.Empty;

    private string _openedWithConditions;

    public DeviceGroupEditorViewModel(ILibreNmsClient client, ILogger<DeviceGroupEditorViewModel> logger)
    {
        _client = client;
        _logger = logger;

        DevicePickerItems = new BatchObservableCollection<DevicePickerItemViewModel>();
        DevicePickerView = new FilteredView(DevicePickerItems);
        DevicePickerView.Filter = FilterDevicePickerItem;
        DevicePickerView.Sort = FilteredView.By<DevicePickerItemViewModel, string>(i => i.Name, comparer: StringComparer.CurrentCultureIgnoreCase);

        Root = new RuleConditionGroupViewModel(forDeviceGroup: true);
        Root.ReplaceWith(new AlertConditionNode { Condition = "AND", Rules = new List<AlertConditionNode>() }); // one blank row to start

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(Name));

        _openedWith = Snapshot();
        _openedWithConditions = ConditionsJson();
        _ = LoadDevicesAsync();
        _ = LoadServerVersionAsync();
    }

    /// <summary>
    /// Switches this dialog into edit mode for an existing group -
    /// called by <see cref="Services.WindowService.ShowEditDeviceGroupDialog"/>
    /// right after resolving this view model from DI and before the dialog is
    /// shown. Safe to call before <see cref="LoadDevicesAsync"/> has finished:
    /// nothing pumps the message loop (so nothing resumes that method's first
    /// await) until the caller goes on to call ShowDialog, which happens
    /// after this returns.
    /// </summary>
    public void Initialize(DeviceGroup group)
    {
        _pendingEditGroup = group;
        _original = group;
        IsDynamic = group.IsDynamic;
        Name = group.Name;
        Description = group.Description ?? string.Empty;

        if (group.IsDynamic)
        {
            if (DeviceGroupRules.Parse(group.Rules) is { } rules)
            {
                Root.ReplaceWith(rules);
                _savedConditions = ConditionsJson();
            }
            else
            {
                CanEditConditions = false;
            }
        }

        _openedWith = Snapshot();
        _openedWithConditions = ConditionsJson();
    }

    public bool HasUnsavedChanges => Snapshot() != _openedWith
        || (IsDynamic ? ConditionsJson() != _openedWithConditions : DeviceSnapshot() != _openedWithDevices);

    public string UnsavedChangesSubject => Name;

    public bool IsSaving => IsBusy;

    private string Snapshot() => Confirmations.Snapshot(Name, Description);

    private string ConditionsJson() => JsonSerializer.Serialize(Root.ToNode());

    private string DeviceSnapshot() => Confirmations.Snapshot(DevicePickerItems.Where(d => d.IsChecked).Select(d => d.DeviceId));

    public bool IsEditMode => _original is not null;

    /// <summary>What Save needs from the token (#51) - see <see cref="Views.PermissionGate"/>.</summary>
    public ApiPermission SavePermission => IsEditMode ? ApiPermission.EditGroups : ApiPermission.CreateGroups;

    public string Title => !IsEditMode ? "New group" : IsDynamic ? "Edit dynamic group" : "Edit static group";

    /// <summary>LibreNMS fills the group by its conditions, rather than holding the devices picked here.</summary>
    public bool IsDynamic
    {
        get => _isDynamic;
        set
        {
            if (SetProperty(ref _isDynamic, value))
            {
                OnPropertyChanged(nameof(IsStatic));
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(Intro));
                ErrorMessage = null;
            }
        }
    }

    public bool IsStatic
    {
        get => !IsDynamic;
        set => IsDynamic = !value;
    }

    /// <summary>The Static / Dynamic choice shows only for a new group.</summary>
    public bool CanChooseType => !IsEditMode;

    public string Intro => IsDynamic
        ? "LibreNMS adds every device that matches these conditions, and keeps the group up to date."
        : "The group holds the devices you tick, until you change them.";

    /// <summary>The root AND/OR group of a dynamic group's conditions.</summary>
    public RuleConditionGroupViewModel Root { get; }

    /// <summary>False when the group's conditions couldn't be read in full: they're shown as they are, and a save leaves them alone.</summary>
    public bool CanEditConditions
    {
        get => _canEditConditions;
        private set => SetProperty(ref _canEditConditions, value);
    }

    /// <summary>The conditions as LibreNMS sent them, for when <see cref="CanEditConditions"/> is false.</summary>
    public string? RawConditions => _original?.Rules;

    /// <summary>LibreNMS saved a dynamic group but failed to apply its conditions, so the list needs reading again even if the dialog is then cancelled. Its other refusals change nothing.</summary>
    public bool ChangedOnServer { get; private set; }

    public event EventHandler<bool>? RequestClose;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value);
    }

    public string DeviceSearchText
    {
        get => _deviceSearchText;
        set
        {
            if (SetProperty(ref _deviceSearchText, value))
            {
                DevicePickerView.Refresh();
            }
        }
    }

    public BatchObservableCollection<DevicePickerItemViewModel> DevicePickerItems { get; }

    public FilteredView DevicePickerView { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>The conditions on offer, and the warnings on removed ones, depend on the server's version (#350).</summary>
    private async Task LoadServerVersionAsync()
    {
        if (_client.Permissions?.ServerVersion is null)
        {
            try
            {
                // Records the version on the connection's permissions as a side effect.
                await _client.System.GetAsync().ConfigureAwait(true);
            }
            catch (LibreNmsApiException ex)
            {
                _logger.LogDebug(ex, "Could not read the server's version for the group editor");
            }
        }

        RuleConditionRowViewModel.ServerVersion = _client.Permissions?.ServerVersion;
        foreach (var row in Root.Rows())
        {
            row.RefreshForServerVersion();
        }
    }

    private async Task LoadDevicesAsync()
    {
        try
        {
            var devices = await _client.Devices.ListAsync().ConfigureAwait(true);

            IReadOnlyList<int> memberIds = Array.Empty<int>();
            if (_pendingEditGroup is { IsDynamic: false } group)
            {
                memberIds = await _client.DeviceGroups.GetMemberDeviceIdsAsync(group.Id).ConfigureAwait(true);
            }

            var memberSet = memberIds.ToHashSet();

            using (DevicePickerItems.BeginBatch())
            {
                DevicePickerItems.Clear();
                foreach (var device in devices)
                {
                    DevicePickerItems.Add(new DevicePickerItemViewModel(device, memberSet.Contains(device.DeviceId)));
                }
            }

            _openedWithDevices = DeviceSnapshot();
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load devices for the group editor");
            ErrorMessage = ex.ToUserMessage();
        }
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (IsDynamic && CanEditConditions && ConditionsJson() != _savedConditions && Root.Rows().FirstOrDefault(r => r.IsMissingValue) is { } blank)
        {
            // A blank value isn't an error to LibreNMS: "contains" nothing matches every device.
            ErrorMessage = $"Enter a value for {blank.SelectedField.Field}, or remove that condition. To find devices where it's blank, use \"is empty\".";
            return;
        }

        IsBusy = true;

        try
        {
            if (IsDynamic)
            {
                await SaveDynamicAsync().ConfigureAwait(true);
                RequestClose?.Invoke(this, true);
                return;
            }

            var deviceIds = DevicePickerItems.Where(d => d.IsChecked).Select(d => d.DeviceId).ToArray();
            var description = string.IsNullOrWhiteSpace(Description) ? null : Description;

            if (_original is { } original)
            {
                await _client.DeviceGroups.UpdateAsync(original.Name, Name, description, deviceIds).ConfigureAwait(true);
            }
            else
            {
                await _client.DeviceGroups.CreateAsync(Name, description, deviceIds).ConfigureAwait(true);
            }

            RequestClose?.Invoke(this, true);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not save device group {GroupName}", Name);
            ErrorMessage = IsDynamic && ex.StatusCode == HttpStatusCode.InternalServerError
                ? await ExplainFailedConditionsAsync().ConfigureAwait(true)
                : ex.ToUserMessage();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveDynamicAsync()
    {
        if (_unconfirmedName is not null)
        {
            await FindSavedGroupAsync().ConfigureAwait(true);
        }

        var description = string.IsNullOrWhiteSpace(Description) ? null : Description;
        if (_original is { } group)
        {
            // Unchanged conditions aren't sent, so a rename can't disturb them.
            var rules = CanEditConditions && ConditionsJson() != _savedConditions ? Root.ToNode() : null;
            await _client.DeviceGroups.UpdateDynamicAsync(group, Name, description, rules).ConfigureAwait(true);
        }
        else
        {
            // The name as sent: the box stays editable while this waits.
            var name = Name;
            try
            {
                await _client.DeviceGroups.CreateDynamicAsync(name, description, Root.ToNode()).ConfigureAwait(true);
            }
            catch (LibreNmsApiException ex) when (ex.StatusCode == HttpStatusCode.InternalServerError)
            {
                _unconfirmedName = name;
                throw;
            }
        }
    }

    /// <summary>
    /// LibreNMS saves a group before it runs the conditions, so one its
    /// database rejects, such as a bad regular expression, leaves the group
    /// behind. The dialog then goes on editing that group: creating it again
    /// would only be told the name is taken.
    /// </summary>
    private async Task<string> ExplainFailedConditionsAsync()
    {
        ChangedOnServer = true;
        _savedConditions = null;
        try
        {
            if (await FindSavedGroupAsync().ConfigureAwait(true))
            {
                return "LibreNMS has the group but couldn't apply its conditions, so its devices may be wrong. Check the conditions, such as any regular expressions, and save again.";
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not check whether device group {GroupName} was saved", Name);
        }

        return "LibreNMS couldn't save these conditions. Check them, such as any regular expressions, and save again.";
    }

    /// <summary>Reads back the group a failed save left, and edits that from now on. False when there isn't one.</summary>
    private async Task<bool> FindSavedGroupAsync()
    {
        var groups = await _client.DeviceGroups.ListAsync().ConfigureAwait(true);
        var saved = _original is { } original
            ? groups.FirstOrDefault(g => g.Id == original.Id)
            : groups.FirstOrDefault(g => g.IsDynamic && string.Equals(g.Name, _unconfirmedName, StringComparison.Ordinal));
        _unconfirmedName = null;
        if (saved is null)
        {
            return false;
        }

        _original = saved;
        OnPropertyChanged(nameof(IsEditMode));
        OnPropertyChanged(nameof(CanChooseType));
        OnPropertyChanged(nameof(SavePermission));
        OnPropertyChanged(nameof(Title));
        return true;
    }

    private bool FilterDevicePickerItem(object item)
    {
        if (item is not DevicePickerItemViewModel device)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(DeviceSearchText)
            || device.Name.Contains(DeviceSearchText.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
