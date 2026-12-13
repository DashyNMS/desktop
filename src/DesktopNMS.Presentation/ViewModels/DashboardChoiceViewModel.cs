using System;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One dashboard in the Dashboard tab's switcher (#93). Carries its own Show
/// command because the switcher's flyout sits outside the view's visual tree,
/// where a binding to the page's view model can't reach.
/// </summary>
public sealed class DashboardChoiceViewModel
{
    public DashboardChoiceViewModel(string id, string name, bool isCurrent, bool isDefault, Action<string> show)
    {
        Id = id;
        Name = name;
        IsCurrent = isCurrent;
        IsDefault = isDefault;
        ShowCommand = new RelayCommand(() => show(id));
    }

    public string Id { get; }

    public string Name { get; }

    public bool IsCurrent { get; }

    public bool IsDefault { get; }

    /// <summary>What a screen reader says for the row: its name, then whether it's the one shown and whether it opens at start - the words the row shows.</summary>
    public string AutomationName => Name + (IsCurrent ? ", shown" : string.Empty) + (IsDefault ? ", opens at start" : string.Empty);

    public RelayCommand ShowCommand { get; }
}
