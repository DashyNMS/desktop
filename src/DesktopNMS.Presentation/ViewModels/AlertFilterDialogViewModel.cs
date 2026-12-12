using System;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Draft-backed view model for <c>AlertFiltersWindow</c> (#671). Holds a
/// positive-selection copy of the device-group facet so ticking groups does
/// not mutate the live alert list until the user clicks Apply or Reset.
/// </summary>
public sealed class AlertFilterDialogViewModel : ObservableObject
{
    private readonly FilterFacet _liveGroup;
    private readonly Action _onApplied;

    public AlertFilterDialogViewModel(FilterFacet liveGroup, Action onApplied)
    {
        _liveGroup = liveGroup;
        _onApplied = onApplied;

        Group = new DeviceFilterFacetDraft("Group", RaiseSelectionChanged);
        ApplyCommand = new RelayCommand(Apply);
        ResetCommand = new RelayCommand(Reset, () => Group.SelectedCount > 0 || _liveGroup.HasActiveFilter);
    }

    /// <summary>Raised after Apply or Reset commits so the modal dialog closes.</summary>
    public event EventHandler? Applied;

    public DeviceFilterFacetDraft Group { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand ResetCommand { get; }

    public string ApplyButtonText => Group.SelectedCount > 0 ? $"Apply ({Group.SelectedCount})" : "Apply";

    /// <summary>Snapshots the current live device-group filter into the draft when the dialog opens.</summary>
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
