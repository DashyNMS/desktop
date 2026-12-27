using System;
using System.Linq;
using DesktopNMS.Core.Intelligence;

namespace DesktopNMS.ViewModels;

/// <summary>One saved chat in the chat list, and the provider account and network it's saved under.</summary>
public sealed class IntelligenceChatItemViewModel(SavedIntelligenceChat data, string? scope = null) : ObservableObject
{
    public SavedIntelligenceChat Data { get; } = data;

    /// <summary>Where it's saved: its provider's account and the LibreNMS server (#316). Changes only when the chat moves provider.</summary>
    internal string? Scope { get; set; } = scope;

    /// <summary>
    /// Something was typed, picked or added since the app started. A model picked
    /// for an empty chat leaves nothing else to tell by, and mustn't be swapped
    /// for the default's when the chat is opened again (#829).
    /// </summary>
    internal bool WasEdited { get; set; }
    public string Title => Data.Title;
    public bool IsPinned => Data.IsPinned;
    public string PinLabel => IsPinned ? "Unpin chat" : "Pin chat";
    private IntelligenceChatActivityGroup _activityGroup = IntelligenceChatActivityGroups.ForDate(
        DateOnly.FromDateTime(data.UpdatedAt.ToLocalTime().DateTime), DateOnly.FromDateTime(DateTime.Now), data.IsPinned);
    public IntelligenceChatActivityGroup ActivityGroup => _activityGroup;
    public void RefreshActivityGroup(DateOnly today)
    {
        SetProperty(ref _activityGroup,
            IntelligenceChatActivityGroups.ForDate(DateOnly.FromDateTime(Data.UpdatedAt.ToLocalTime().DateTime), today, IsPinned), nameof(ActivityGroup));

        // "Today" becomes "Yesterday" once the day turns, while a pinned chat's group stays as it was.
        if (_shownOn != today)
        {
            _shownOn = today;
            OnPropertyChanged(nameof(LastActivity));
        }
    }

    private DateOnly _shownOn = DateOnly.FromDateTime(DateTime.Now);
    private bool _isRenaming;
    public bool IsRenaming { get => _isRenaming; set => SetProperty(ref _isRenaming, value); }
    public string LastActivity => Data.Messages.Count == 0 ? string.Empty
        : When(Data.UpdatedAt.ToLocalTime().DateTime, _shownOn);

    /// <summary>The date in full, for the tooltip, as <see cref="LastActivity"/> leaves parts out.</summary>
    public string LastActivityInFull => Data.Messages.Count == 0 ? string.Empty
        : "Latest message: " + Data.UpdatedAt.ToLocalTime().ToString("f");

    /// <summary>"Today · 14:05", "Yesterday · 04:14", "19 Nov · 13:00", or "19 Nov 2025" in another year (#692).</summary>
    internal static string When(DateTime at, DateOnly today)
    {
        var day = DateOnly.FromDateTime(at);
        return day >= today ? $"Today · {at:t}"
            : day == today.AddDays(-1) ? $"Yesterday · {at:t}"
            : day.Year == today.Year ? $"{at:d MMM} · {at:t}"
            : $"{at:d MMM yyyy}";
    }
    public string Preview
    {
        get
        {
            var message = Data.Messages.LastOrDefault(message => !string.IsNullOrWhiteSpace(message.Text));
            if (message is null) return "Start a conversation";
            var references = message.StatusCards.SelectMany(IntelligenceInlineReferences.FromSnapshot)
                .Concat(message.PriorReferences).DistinctBy(reference => reference.Key).ToArray();
            return IntelligenceInlineMarkup.ToPreviewText(message.Text, references);
        }
    }
    public void Refresh()
    {
        RefreshActivityGroup(DateOnly.FromDateTime(DateTime.Now));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PinLabel));
        OnPropertyChanged(nameof(LastActivity));
        OnPropertyChanged(nameof(LastActivityInFull));
    }
}
