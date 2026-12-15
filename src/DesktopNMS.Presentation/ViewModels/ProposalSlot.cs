using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>What a pending builder change does to the dashboard, so the canvas can say it in words as well as colour.</summary>
public enum ProposalSlotKind
{
    Add,
    Replace,
    Remove,
    /// <summary>Where a replacement stood before it moves, so a widget placed there isn't mistaken for covering it.</summary>
    Move,
}

/// <summary>
/// Where one pending builder change would sit on the canvas (#770, #771).
/// Kept by key and updated in place rather than recreated, so the canvas can
/// move a temporary placement to its proposed bounds instead of replacing it.
/// Positions come from the same placement Apply uses, so what is previewed is
/// what is saved.
/// </summary>
public sealed class ProposalSlot(string key) : ObservableObject
{
    private ProposalSlotKind _kind;
    private string _label = "";
    private string _title = "";
    private int _column;
    private int _row;
    private int _columnSpan;
    private int _rowSpan;
    private bool _animate;
    private bool _showsSample;

    internal string Key { get; } = key;
    public ProposalSlotKind Kind
    {
        get => _kind;
        set
        {
            if (!SetProperty(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsAddition));
            OnPropertyChanged(nameof(IsReplacement));
            OnPropertyChanged(nameof(IsRemoval));
            OnPropertyChanged(nameof(IsMove));
            OnPropertyChanged(nameof(DimsWidget));
        }
    }
    public bool IsAddition => Kind == ProposalSlotKind.Add;
    public bool IsReplacement => Kind == ProposalSlotKind.Replace;
    public bool IsRemoval => Kind == ProposalSlotKind.Remove;
    public bool IsMove => Kind == ProposalSlotKind.Move;
    /// <summary>Marks a current widget rather than covering it with a new one.</summary>
    public bool DimsWidget => Kind is ProposalSlotKind.Remove or ProposalSlotKind.Move;
    /// <summary>Spoken and shown, e.g. "New widget" or "Replaces Active alerts, resized".</summary>
    public string Label { get => _label; set => SetProperty(ref _label, value); }
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public int Column { get => _column; set => SetProperty(ref _column, value); }
    public int Row { get => _row; set => SetProperty(ref _row, value); }
    public int ColumnSpan { get => _columnSpan; set => SetProperty(ref _columnSpan, value); }
    public int RowSpan { get => _rowSpan; set => SetProperty(ref _rowSpan, value); }
    /// <summary>Scattered runs only here while Intelligence works on this change.</summary>
    public bool Animate { get => _animate; set => SetProperty(ref _animate, value); }
    /// <summary>The single widget's live preview and its actions sit in the slot instead of the builder.</summary>
    public bool ShowsSample { get => _showsSample; set { if (SetProperty(ref _showsSample, value)) OnPropertyChanged(nameof(ShowsOutline)); } }
    public bool ShowsOutline => !ShowsSample;
}
