using System.Globalization;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The footer under one port graph (#756): what the graph shows, as of the
/// last poll, in and out - traffic, unicast packets, broadcast and multicast,
/// errors and discards. Every tile gets a heading line and two rows, so the
/// tiles stay level. All of them come from the one statistics read made when
/// the port is picked (<see cref="Core.Api.IPortsApi.GetStatisticsAsync"/>).
/// A value LibreNMS doesn't report reads "–", never 0, and discards that rose
/// since the poll before are flagged.
/// </summary>
public sealed class PortGraphFactsViewModel : ObservableObject
{
    private const string Loading = "…";

    private readonly string _graphType;
    private readonly string _title;
    private string? _firstHeading;
    private string? _secondHeading;
    private PortFactRowViewModel? _in;
    private PortFactRowViewModel? _out;
    private string? _message;

    public PortGraphFactsViewModel(string graphType, string title)
    {
        _graphType = graphType;
        _title = title;
        Clear();
    }

    public string? FirstHeading
    {
        get => _firstHeading;
        private set => SetProperty(ref _firstHeading, value);
    }

    /// <summary>The second column's heading - Multicast, Discards - or null for a single column.</summary>
    public string? SecondHeading
    {
        get => _secondHeading;
        private set
        {
            if (SetProperty(ref _secondHeading, value))
            {
                OnPropertyChanged(nameof(HasSecond));
            }
        }
    }

    public bool HasSecond => _secondHeading is not null;

    public PortFactRowViewModel? In
    {
        get => _in;
        private set => SetProperty(ref _in, value);
    }

    public PortFactRowViewModel? Out
    {
        get => _out;
        private set => SetProperty(ref _out, value);
    }

    /// <summary>In place of the rows: why there are none.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
                OnPropertyChanged(nameof(HasRows));
            }
        }
    }

    public bool HasMessage => _message is not null;

    public bool HasRows => _message is null;

    /// <summary>Either direction's discards rose since the poll before.</summary>
    public bool IsRising => _in?.IsRising == true || _out?.IsRising == true;

    /// <summary>Headings, with "…" in each cell until the port's statistics arrive.</summary>
    public void BeginLoad()
    {
        if (IsPoe)
        {
            return;
        }

        ApplyHeadings();
        Message = null;
        In = Placeholder("In");
        Out = Placeholder("Out");
        OnPropertyChanged(nameof(IsRising));
    }

    public void Show(PortStatistics statistics)
    {
        if (IsPoe)
        {
            return;
        }

        ApplyHeadings();
        Message = null;
        In = Row("In", "inbound", statistics, inbound: true);
        Out = Row("Out", "outbound", statistics, inbound: false);
        OnPropertyChanged(nameof(IsRising));
    }

    public void ShowMessage(string message)
    {
        if (IsPoe)
        {
            return;
        }

        ApplyHeadings();
        In = null;
        Out = null;
        Message = message;
        OnPropertyChanged(nameof(IsRising));
    }

    /// <summary>No port: headings and blank cells - and, for PoE, what the graph can't tell.</summary>
    public void Clear()
    {
        ApplyHeadings();
        In = null;
        Out = null;

        // LibreNMS's API has no current per-port watts - only the graph's history.
        Message = IsPoe ? "LibreNMS keeps per-port watts as history only. The switch's budget is under Resources." : null;
        OnPropertyChanged(nameof(IsRising));
    }

    private bool IsPoe => _graphType == GraphSeriesNames.PortPoeGraph;

    private void ApplyHeadings()
    {
        (FirstHeading, SecondHeading) = _graphType switch
        {
            "port_nupkts" => ("Broadcast", "Multicast"),
            "port_errors" => ("Errors", "Discards"),
            GraphSeriesNames.PortPoeGraph => ("Watts", (string?)null),
            _ => ("Now", (string?)null),
        };
    }

    private PortFactRowViewModel Placeholder(string label)
        => new(label, new PortFactCell(Loading), HasSecond ? new PortFactCell(Loading) : null, $"{_title} {label}: loading", null);

    private PortFactRowViewModel Row(string label, string direction, PortStatistics statistics, bool inbound)
    {
        var port = statistics.Port;
        PortCounter Pick(PortCounters counters) => inbound ? counters.In : counters.Out;

        switch (_graphType)
        {
            case "port_bits":
            {
                var text = Rate(inbound ? port.IfInOctetsRate : port.IfOutOctetsRate, bytes => GraphLegend.FormatRate(bytes * 8));
                return new(label, new PortFactCell(text), null, $"{_title} {direction}: {Spoken(text)}", null);
            }

            case "port_upkts":
            {
                var text = Rate(inbound ? port.IfInUcastPktsRate : port.IfOutUcastPktsRate, GraphLegend.FormatPerSecond);
                return new(label, new PortFactCell(text), null, $"{_title} {direction}: {Spoken(text)}", null);
            }

            case "port_nupkts":
            {
                var broadcast = CounterRate(Pick(statistics.Broadcast));
                var multicast = CounterRate(Pick(statistics.Multicast));
                return new(label, new PortFactCell(broadcast), new PortFactCell(multicast),
                    $"{_title} {direction}: broadcast {Spoken(broadcast)}, multicast {Spoken(multicast)}", null);
            }

            case "port_errors":
            {
                var errors = Rate(inbound ? port.IfInErrorsRate : port.IfOutErrorsRate, GraphLegend.FormatPerSecond);
                var discards = Pick(statistics.Discards);
                var cell = DiscardCell(discards);
                return new(label, new PortFactCell(errors), cell,
                    $"{_title} {direction}: errors {Spoken(errors)}, discards {DiscardsSpoken(discards)}",
                    discards.WasReset
                        ? "The discard counter went back since the last poll (a restart or a cleared counter), so its change and rate aren't known."
                        : "Discards: total, change since the last poll, and LibreNMS's rate, which it keeps as a whole number.");
            }

            default:
                return new(label, new PortFactCell("–"), null, $"{_title} {direction}: not reported", null);
        }
    }

    private static PortFactCell DiscardCell(PortCounter counter)
    {
        if (!counter.IsReported)
        {
            return new PortFactCell("–");
        }

        var total = counter.Total!.Value.ToString("N0", CultureInfo.CurrentCulture);
        var change = counter.WasReset ? "reset"
            : counter.Change is { } c ? "+" + c.ToString("N0", CultureInfo.CurrentCulture)
            : "–";
        return new PortFactCell(total, change, counter.Increased, CounterRate(counter));
    }

    private static string DiscardsSpoken(PortCounter counter)
    {
        if (!counter.IsReported)
        {
            return "not reported";
        }

        var total = counter.Total!.Value.ToString("N0", CultureInfo.CurrentCulture) + " in total";
        var change = counter.WasReset ? "the counter was reset since the last poll"
            : counter.Change is { } c ? (c == 0 ? "none since the last poll" : $"{c.ToString("N0", CultureInfo.CurrentCulture)} more since the last poll")
            : "no change known yet";
        return $"{total}, {change}, {Spoken(CounterRate(counter))}";
    }

    private static string CounterRate(PortCounter counter) => counter.PerSecond is { } rate ? GraphLegend.FormatPerSecond(rate) : "–";

    private static string Rate(double? value, System.Func<double, string> format) => value is { } v && double.IsFinite(v) && v >= 0 ? format(v) : "–";

    private static string Spoken(string text) => text == "–" ? "not reported" : text.Replace("/s", " a second", System.StringComparison.Ordinal);
}

/// <summary>One direction's line in a graph footer: "In  840/s", or "In  0.02/s  48,213 +300 1/s".</summary>
public sealed record PortFactRowViewModel(string Label, PortFactCell First, PortFactCell? Second, string AccessibleName, string? ToolTip)
{
    public bool HasSecond => Second is not null;

    /// <summary>A counter in this row rose since the poll before.</summary>
    public bool IsRising => First.IsRising || Second?.IsRising == true;
}

/// <summary>
/// One value in a footer: a rate or a total - and, for discards, the change
/// since the poll before (flagged when it rose) and the rate.
/// </summary>
public sealed record PortFactCell(string Text, string? Change = null, bool IsRising = false, string? Rate = null)
{
    public bool HasChange => Change is not null;

    public bool HasRate => Rate is not null;
}
