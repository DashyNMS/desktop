using System.Globalization;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// A port's discards under its errors graph (#756): inbound and outbound,
/// each with its total, the change since the poll before and LibreNMS's rate.
/// A rise is flagged, since discards happening now matter more than a total
/// built up since boot; a value LibreNMS doesn't report reads "–", never 0.
/// </summary>
public sealed class PortDiscardsViewModel : ObservableObject
{
    private bool _isLoading;
    private string? _message;
    private PortDiscardLineViewModel? _in;
    private PortDiscardLineViewModel? _out;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>In place of the lines: why there are none ("Not reported by LibreNMS yet.", "Couldn't read discards.").</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => _message is not null;

    public PortDiscardLineViewModel? In
    {
        get => _in;
        private set => SetProperty(ref _in, value);
    }

    public PortDiscardLineViewModel? Out
    {
        get => _out;
        private set
        {
            if (SetProperty(ref _out, value))
            {
                OnPropertyChanged(nameof(HasLines));
            }
        }
    }

    public bool HasLines => _out is not null;

    /// <summary>Either direction rose since the poll before.</summary>
    public bool IsRising => _in?.IsRising == true || _out?.IsRising == true;

    public void BeginLoad()
    {
        Clear();
        IsLoading = true;
    }

    public void Show(PortDiscards discards)
    {
        IsLoading = false;
        if (!discards.IsReported)
        {
            In = null;
            Out = null;
            Message = "Not reported by LibreNMS yet.";
        }
        else
        {
            Message = null;
            In = new PortDiscardLineViewModel("In", "Inbound", discards.In);
            Out = new PortDiscardLineViewModel("Out", "Outbound", discards.Out);
        }

        OnPropertyChanged(nameof(IsRising));
    }

    public void ShowUnavailable(string message)
    {
        IsLoading = false;
        In = null;
        Out = null;
        Message = message;
        OnPropertyChanged(nameof(IsRising));
    }

    public void Clear()
    {
        IsLoading = false;
        In = null;
        Out = null;
        Message = null;
        OnPropertyChanged(nameof(IsRising));
    }
}

/// <summary>One direction's discards: "In  48,213  +300  1/s".</summary>
public sealed class PortDiscardLineViewModel
{
    public PortDiscardLineViewModel(string label, string direction, PortCounter counter)
    {
        Label = label;
        IsRising = counter.Increased;
        TotalText = counter.Total is { } total ? total.ToString("N0", CultureInfo.CurrentCulture) : "–";
        ChangeText = counter.WasReset ? "reset"
            : counter.Change is { } change ? "+" + change.ToString("N0", CultureInfo.CurrentCulture)
            : "–";
        RateText = counter.PerSecond is { } rate ? GraphLegend.FormatPerSecond(rate) : "–";

        var totalSpoken = counter.Total is { } t ? t.ToString("N0", CultureInfo.CurrentCulture) + " in total" : "total not reported";
        var changeSpoken = counter.WasReset ? "the counter was reset since the last poll"
            : counter.Change is { } c ? (c == 0 ? "none since the last poll" : $"{c.ToString("N0", CultureInfo.CurrentCulture)} more since the last poll")
            : "no change known yet";
        var rateSpoken = counter.PerSecond is { } r ? GraphLegend.FormatPerSecond(r).Replace("/s", " a second", System.StringComparison.Ordinal) : "rate not reported";
        AccessibleName = $"{direction} discards: {totalSpoken}, {changeSpoken}, {rateSpoken}";
        ToolTip = counter.WasReset
            ? $"{direction} discards: the counter went back since the last poll (a restart or a cleared counter), so the change and rate aren't known."
            : $"{direction} discards: total, change since the last poll, and LibreNMS's rate, which it keeps as a whole number.";
    }

    /// <summary>"In" or "Out".</summary>
    public string Label { get; }

    /// <summary>Discards rose since the poll before.</summary>
    public bool IsRising { get; }

    public string TotalText { get; }

    /// <summary>"+300", "+0", "reset", or "–" before a second poll.</summary>
    public string ChangeText { get; }

    public string RateText { get; }

    public string AccessibleName { get; }

    public string ToolTip { get; }
}
