using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One selectable option inside <see cref="DeviceFilterFacetDraft"/>. Uses a
/// positive selection model (unchecked = no filter; checked = include only
/// selected values) rather than the legacy inverse all-checked list (#667).
/// </summary>
public sealed class DeviceFilterOptionDraft : ObservableObject
{
    private readonly Action _onChanged;
    private bool _isChecked;

    public DeviceFilterOptionDraft(string key, string displayText, int count, bool isChecked, Action onChanged)
    {
        Key = key;
        DisplayText = displayText;
        Count = count;
        _isChecked = isChecked;
        _onChanged = onChanged;
    }

    public string Key { get; }

    public string DisplayText { get; }

    public int Count { get; }

    /// <summary>Display label with live fleet count, e.g. "Network (209)".</summary>
    public string LabelText => $"{DisplayText} ({Count})";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                _onChanged();
            }
        }
    }

    /// <summary>Updates <see cref="IsChecked"/> without firing the facet-level change callback.</summary>
    public void SetCheckedQuietly(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>
/// Draft editing state for one device filter facet (Type, Location or Group)
/// inside the Devices filter popover (#667). Changes stay local until Apply.
/// </summary>
public sealed class DeviceFilterFacetDraft : ObservableObject
{
    private readonly Action _onSelectionChanged;
    private string _searchText = string.Empty;
    private bool _isDirty;

    public DeviceFilterFacetDraft(string title, Action onSelectionChanged)
    {
        Title = title;
        _onSelectionChanged = onSelectionChanged;
        Options = new ObservableCollection<DeviceFilterOptionDraft>();
        OptionsView = new FilteredView(Options);
        OptionsView.Filter = MatchesSearch;
        ClearCommand = new RelayCommand(ClearSelection, () => SelectedCount > 0);
    }

    public string Title { get; }

    /// <summary>Tab header showing how many values are ticked in this facet, e.g. "Type (2)".</summary>
    public string HeaderText => SelectedCount > 0 ? $"{Title} ({SelectedCount})" : Title;

    public ObservableCollection<DeviceFilterOptionDraft> Options { get; }

    public FilteredView OptionsView { get; }

    public RelayCommand ClearCommand { get; }

    public int SelectedCount => Options.Count(o => o.IsChecked);

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                OptionsView.Refresh();
            }
        }
    }

    /// <summary>
    /// Populates the draft from the live <see cref="FilterFacet"/>. When no
    /// filter is active on that facet, every option starts unchecked; when a
    /// filter is active, only the currently included options start checked.
    /// </summary>
    public void LoadFrom(FilterFacet liveFacet)
    {
        SearchText = string.Empty;
        Options.Clear();
        _isDirty = false;

        var active = liveFacet.HasActiveFilter;
        foreach (var option in liveFacet.Options)
        {
            Options.Add(new DeviceFilterOptionDraft(
                option.Key,
                option.DisplayText,
                option.Count,
                isChecked: active && option.IsChecked,
                onChanged: OnOptionToggled));
        }

        RaiseSelectionChanged();
    }

    /// <summary>Commits the draft selection back into <paramref name="liveFacet"/> without refreshing the grid yet. Untouched facets are left alone so keys added by a background poll stay included.</summary>
    public void CommitTo(FilterFacet liveFacet)
    {
        if (!_isDirty)
        {
            return;
        }

        var selectedKeys = Options.Where(o => o.IsChecked).Select(o => o.Key).ToList();
        if (selectedKeys.Count == 0 || selectedKeys.Count == Options.Count)
        {
            liveFacet.SetAllChecked(true, notify: false);
        }
        else
        {
            liveFacet.IsolateAny(selectedKeys, notify: false);
        }

        _isDirty = false;
    }

    /// <summary>Unchecks every option in this facet's draft.</summary>
    public void ClearSelection()
    {
        _isDirty = true;
        foreach (var option in Options)
        {
            option.SetCheckedQuietly(false);
        }

        RaiseSelectionChanged();
    }

    private void OnOptionToggled()
    {
        _isDirty = true;
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HeaderText));
        ClearCommand.RaiseCanExecuteChanged();
        _onSelectionChanged();
    }

    private bool MatchesSearch(object item) =>
        item is DeviceFilterOptionDraft option &&
        (string.IsNullOrWhiteSpace(SearchText) || option.DisplayText.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Backing view model for the Devices filter popover (#667): holds draft
/// positive-selection checklists for Type, Location and Group with explicit
/// Apply and Reset actions so ticking options does not flicker the table
/// behind the popover.
/// </summary>
public sealed class DeviceFilterPopoverViewModel : ObservableObject
{
    private readonly FilterFacet _liveType;
    private readonly FilterFacet _liveLocation;
    private readonly FilterFacet _liveGroup;
    private readonly Action _onApplied;

    public DeviceFilterPopoverViewModel(
        FilterFacet liveType,
        FilterFacet liveLocation,
        FilterFacet liveGroup,
        Action onApplied)
    {
        _liveType = liveType;
        _liveLocation = liveLocation;
        _liveGroup = liveGroup;
        _onApplied = onApplied;

        Type = new DeviceFilterFacetDraft("Type", RaiseTotalChanged);
        Location = new DeviceFilterFacetDraft("Location", RaiseTotalChanged);
        Group = new DeviceFilterFacetDraft("Group", RaiseTotalChanged);

        ApplyCommand = new RelayCommand(Apply);
        ResetCommand = new RelayCommand(Reset, () => TotalSelectedCount > 0 || HasLiveFilters);
    }

    /// <summary>Raised after Apply or Reset commits so the host popover or dialog can close.</summary>
    public event EventHandler? Applied;

    public DeviceFilterFacetDraft Type { get; }

    public DeviceFilterFacetDraft Location { get; }

    public DeviceFilterFacetDraft Group { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand ResetCommand { get; }

    public int TotalSelectedCount => Type.SelectedCount + Location.SelectedCount + Group.SelectedCount;

    public string ApplyButtonText => TotalSelectedCount > 0 ? $"Apply ({TotalSelectedCount})" : "Apply";

    private bool HasLiveFilters =>
        _liveType.HasActiveFilter || _liveLocation.HasActiveFilter || _liveGroup.HasActiveFilter;

    /// <summary>Snapshots the current live filters into the draft when the popover opens.</summary>
    public void Open()
    {
        Type.LoadFrom(_liveType);
        Location.LoadFrom(_liveLocation);
        Group.LoadFrom(_liveGroup);
        RaiseTotalChanged();
    }

    private void Apply()
    {
        Type.CommitTo(_liveType);
        Location.CommitTo(_liveLocation);
        Group.CommitTo(_liveGroup);
        _onApplied();
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void Reset()
    {
        Type.ClearSelection();
        Location.ClearSelection();
        Group.ClearSelection();
        _liveType.SetAllChecked(true, notify: false);
        _liveLocation.SetAllChecked(true, notify: false);
        _liveGroup.SetAllChecked(true, notify: false);
        _onApplied();
        RaiseTotalChanged();
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseTotalChanged()
    {
        OnPropertyChanged(nameof(TotalSelectedCount));
        OnPropertyChanged(nameof(ApplyButtonText));
        ResetCommand.RaiseCanExecuteChanged();
    }
}
