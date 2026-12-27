using System;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Draft-backed view model for the Alerts Filters dropdown (#671, #722). Holds a
/// positive-selection copy of the device-group facet so ticking groups does
/// not mutate the live alert list until the user clicks Apply or Reset.
/// </summary>
public sealed class AlertFilterPopoverViewModel : ObservableObject
{
    private readonly FilterFacet _liveGroup;
    private readonly Action _onApplied;

    public AlertFilterPopoverViewModel(FilterFacet liveGroup, Action onApplied)
    {
        _liveGroup = liveGroup;
        _onApplied = onApplied;

        Group = new DeviceFilterFacetDraft("Group", RaiseSelectionChanged);
        ApplyCommand = new RelayCommand(Apply);
        ResetCommand = new RelayCommand(Reset, () => Group.SelectedCount > 0 || _liveGroup.HasActiveFilter);
    }

    /// <summary>Raised after Apply or Reset commits so the dropdown closes.</summary>
    public event EventHandler? Applied;

    public DeviceFilterFacetDraft Group { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand ResetCommand { get; }

    public string ApplyButtonText => Group.SelectedCount > 0 ? $"Apply ({Group.SelectedCount})" : "Apply";

    /// <summary>Snapshots the current live device-group filter into the draft when the dropdown opens, so changes left unapplied last time are gone.</summary>
    public void Open()
    {
        Group.LoadFrom(_liveGroup);
        RaiseSelectionChanged();
    }

    private void Apply()
    {
        Group.CommitTo(_liveGroup);
        _onApplied();
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void Reset()
    {
        Group.ClearSelection();
        _liveGroup.SetAllChecked(true, notify: false);
        _onApplied();
        RaiseSelectionChanged();
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(ApplyButtonText));
        ResetCommand.RaiseCanExecuteChanged();
    }
}
