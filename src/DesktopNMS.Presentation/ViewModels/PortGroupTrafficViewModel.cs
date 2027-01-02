using DesktopNMS.Core.Api;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The chosen port group's traffic on one graph (#837), which LibreNMS draws.
/// It adds the ports up on some versions and stacks them on others, so the
/// totals in words come from the ports' own readings, never from the picture.
/// </summary>
public sealed class PortGroupTrafficViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly GraphImageCache _images = new(capacity: 24);

    private PortGroupItemViewModel? _group;
    private IReadOnlyList<int> _shownPorts = [];
    private string? _svg;
    private bool _isLoading;
    private string? _errorMessage;
    private GraphPlotArea _plotArea = GraphPlotArea.Whole;
    private (int Width, int Height) _drawnFor;
    private IUiTimer? _canvasSettle;
    private int _version;

    public PortGroupTrafficViewModel(ILibreNmsClient client, ILogger logger)
    {
        _client = client;
        _logger = logger;
        TimeRange = new GraphTimeRangeViewModel(navigable: true);
        TimeRange.Changed += (_, _) => _ = LoadAsync();
        TimeRange.Moved += (_, _) => _version++;
    }

    public GraphTimeRangeViewModel TimeRange { get; }

    public string? Svg
    {
        get => _svg;
        private set => SetProperty(ref _svg, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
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

    /// <summary>Where the time axis runs across the graph, for a drag or wheel over it.</summary>
    public GraphPlotArea PlotArea
    {
        get => _plotArea;
        private set => SetProperty(ref _plotArea, value);
    }

    /// <summary>"In 4.21 Gbps · out 1.1 Gbps", as of the last poll.</summary>
    public string TotalsText => _group is { } group ? $"In {group.InText} · out {group.OutText} now" : string.Empty;

    public string? TotalsToolTip => _group?.TrafficToolTip;

    /// <summary>What a screen reader says for the picture.</summary>
    public string AccessibleName => _group is { } group ? $"Combined traffic of {group.Name}. {TotalsText}" : "Combined traffic";

    /// <summary>The size the graph is asked for at.</summary>
    public (int Width, int Height) Canvas { get; private set; } = (400, 200);

    /// <summary>Shows this group's traffic, or the same group's again after a refresh.</summary>
    public void Show(PortGroupItemViewModel? group)
    {
        _group = group;
        OnPropertyChanged(nameof(TotalsText));
        OnPropertyChanged(nameof(TotalsToolTip));
        OnPropertyChanged(nameof(AccessibleName));
        _ = LoadAsync();
    }

    /// <summary>
    /// The room the graph has: LibreNMS draws it to fit. Loaded once a resize
    /// pauses, so dragging a window's edge doesn't ask for a picture of every size on the way.
    /// </summary>
    public void SetCanvas(double width, double height)
    {
        const int step = 40;
        if (width < step || height < 1)
        {
            return;
        }

        var canvas = ((int)Math.Round(width / step) * step, (int)Math.Round(height));
        if (canvas == Canvas)
        {
            return;
        }

        Canvas = canvas;
        if (_canvasSettle is null)
        {
            _canvasSettle = UiThread.CreateTimer(GraphTimeRangeViewModel.SettleDelay);
            _canvasSettle.Tick += (_, _) =>
            {
                _canvasSettle.Stop();
                if (_drawnFor != Canvas)
                {
                    _ = LoadAsync();
                }
            };
        }

        _canvasSettle.Stop();
        _canvasSettle.Start();
    }

    /// <summary>A newer group or time range wins over one still loading.</summary>
    private async Task LoadAsync()
    {
        var version = ++_version;
        var ports = _group?.Ports.Select(p => p.PortId).Order().ToList() ?? [];

        // Another window of the same ports: the last picture stays until the new one comes.
        if (!ports.SequenceEqual(_shownPorts))
        {
            Svg = null;
        }

        _shownPorts = ports;
        ErrorMessage = null;
        IsLoading = ports.Count > 0;
        if (ports.Count == 0)
        {
            return;
        }

        _drawnFor = Canvas;
        var range = TimeRange.ToFixedRange();
        try
        {
            var image = await _images.GetAsync(_client, new GraphImageRequest(GraphTarget.Ports(ports), range, Canvas.Width, Canvas.Height, Legend: false)).ConfigureAwait(true);
            if (version == _version)
            {
                Svg = GraphSvgTheming.ApplyCurrentTheme(image.Svg);
                PlotArea = GraphPlotArea.Find(image.Svg) ?? GraphPlotArea.Whole;
                IsLoading = false;
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load the combined traffic of {Count} ports", ports.Count);
            if (version == _version)
            {
                Svg = null;
                ErrorMessage = GraphErrors.Describe(ex);
                IsLoading = false;
            }
        }
    }
}
