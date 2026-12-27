using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Search;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The Network Search page (#57): one search box that finds an endpoint by
/// IP address, network, MAC address or name and shows where it is connected,
/// on Core's shared lookup (core#91) - LibreNMS 26.11's Network Search page
/// (librenms#21113, librenms#21159) in the desktop's own layout.
/// </summary>
/// <remarks>
/// <para>
/// Where LibreNMS lists every port that learned the MAC and leaves the reader
/// to work out which one matters, this leads with the answer - the port the
/// endpoint most likely plugs into, and how sure that is - and keeps uplinks
/// as context. It also says what it couldn't check: a source that was denied,
/// unavailable or failed is shown as such, never folded into "not found".
/// </para>
/// <para>
/// A search started while another is running cancels it; a result from a
/// search the user has moved on from, or from a connection that has since
/// gone, is dropped rather than shown.
/// </para>
/// </remarks>
public sealed class NetworkSearchViewModel : ObservableObject
{
    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly ISessionService _session;
    private readonly ILogger<NetworkSearchViewModel> _logger;
    private readonly DesktopNMS.Core.Services.IDeviceCache? _devices;

    /// <summary>
    /// A desktop page can afford to list a whole subnet: every interface one
    /// search reads is named, so "+N more" expands rather than stopping short.
    /// </summary>
    private static readonly NetworkSearchOptions Options = new() { MaxSubnetInterfaces = 100, MaxNamedPorts = 120 };
    private CancellationTokenSource? _searchCts;
    private int _generation;

    private string _query = string.Empty;
    private bool _isBusy;
    private string? _errorMessage;
    private NetworkSearchResult? _result;
    private EndpointViewModel? _endpoint;
    private string _rowFilter = string.Empty;
    private DateTimeOffset? _searchedAt;

    /// <summary>The connection the results on screen came from; another one's results are dropped.</summary>
    private object? _resultConnection;
    private MacAddressFormat _macFormat;

    public NetworkSearchViewModel(
        ILibreNmsClient client,
        ISettingsStore settings,
        IWindowService windows,
        ISessionService session,
        ILogger<NetworkSearchViewModel> logger,
        DesktopNMS.Core.Services.IDeviceCache? devices = null)
    {
        _devices = devices;
        _client = client;
        _settings = settings;
        _windows = windows;
        _session = session;
        _logger = logger;

        _macFormat = _settings.Current.NetworkSearchMacFormatValue;
        _settings.Changed += OnSettingsChanged;

        Recent = new ObservableCollection<string>(_settings.Current.NetworkSearchRecent);
        Rows = new BatchObservableCollection<EndpointRowViewModel>();
        SourceFilter = new FilterFacet(OnFiltersChanged);
        SeenByFilter = new FilterFacet(OnFiltersChanged);
        MonitoredFilter = new FilterFacet(OnFiltersChanged);
        RowsView = new FilteredView(Rows) { Filter = o => o is EndpointRowViewModel row && Shows(row) };
        ShowFiltersCommand = new RelayCommand(() => _windows.ShowNetworkSearchFiltersDialog(), () => IsList);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        Coverage = new BatchObservableCollection<CoverageItemViewModel>();

        // Plain commands, so a new search can start while one runs: SearchAsync cancels the old one.
        SearchCommand = new RelayCommand(() => _ = SearchAsync(Query, 0));
        UseRecentCommand = new RelayCommand(p => { if (p is string q) { _ = SearchAsync(q, 0); } });
        UseExampleCommand = new RelayCommand(p => { if (p is SearchExample example) { UseExample(example); } });
        ClearRecentCommand = new RelayCommand(ClearRecent, () => Recent.Count > 0);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        NextPageCommand = new AsyncRelayCommand(() => SearchAsync(_result!.Query.Text, _result.Offset + _result.Endpoints.Count, remember: false), () => _result?.Remaining > 0 && !IsBusy);
        PreviousPageCommand = new AsyncRelayCommand(() => SearchAsync(_result!.Query.Text, Math.Max(0, _result.Offset - PageSize), remember: false), () => _result?.Offset > 0 && !IsBusy);
        CopyCsvCommand = new RelayCommand(() => UiPlatform.Clipboard.SetText(Csv()), () => HasResults);
        SaveCsvCommand = new RelayCommand(SaveCsv, () => HasResults);

        _session.StateChanged += OnSessionStateChanged;
    }

    /// <summary>How many endpoints a list shows per page - Core's default.</summary>
    public int PageSize { get; } = new NetworkSearchOptions().PageSize;

    /// <summary>The search box. Several addresses, MACs or hostnames can be pasted at once.</summary>
    public string Query
    {
        get => _query;
        set => SetProperty(ref _query, value ?? string.Empty);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                CancelCommand.RaiseCanExecuteChanged();
                NextPageCommand.RaiseCanExecuteChanged();
                PreviousPageCommand.RaiseCanExecuteChanged();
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

    public bool HasError => ErrorMessage is not null;

    /// <summary>Newest first, as Settings remembers them.</summary>
    public ObservableCollection<string> Recent { get; }

    public bool HasRecent => Recent.Count > 0;

    /// <summary>
    /// Filters a list's rows the way LibreNMS's Source and network filters do:
    /// tick the values to show (any of them), untick one to hide it.
    /// </summary>
    public FilterFacet SourceFilter { get; }

    /// <summary>Filters by the router whose ARP table holds the endpoint.</summary>
    public FilterFacet SeenByFilter { get; }

    /// <summary>Monitored devices and interfaces, or everything else.</summary>
    public FilterFacet MonitoredFilter { get; }

    public bool IsFiltersActive => SourceFilter.HasActiveFilter || SeenByFilter.HasActiveFilter || MonitoredFilter.HasActiveFilter;

    public RelayCommand ShowFiltersCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    /// <summary>"12 of 25 shown" when filters hide rows.</summary>
    public string? FilteredText => IsList && (IsFiltersActive || RowFilter.Length > 0)
        ? $"{RowsView.Cast<object>().Count().ToString(CultureInfo.CurrentCulture)} of {Rows.Count.ToString(CultureInfo.CurrentCulture)} on this page shown"
        : null;

    /// <summary>
    /// Sources that couldn't be read, said where the results are - so a card
    /// saying "no switch has it" is never read as more than it is.
    /// </summary>
    public string? BlindSpotText
    {
        get
        {
            var gaps = Coverage.Where(c => c.IsBlindSpot).Select(c => $"{c.Label} ({c.StateText})").ToList();
            return gaps.Count == 0 || IsIdle ? null
                : $"Not everything could be checked: {string.Join(", ", gaps)}. Results may be incomplete.";
        }
    }

    public bool HasBlindSpots => BlindSpotText is not null;

    /// <summary>The Filter button's spoken name, which says when filters are hiding rows.</summary>
    public string FiltersButtonName => IsFiltersActive ? "Filters, some on" : "Filters";

    /// <summary>What Filters does, or why it's dimmed.</summary>
    public string FiltersTip => IsList ? "Filter results by source, router or whether they're monitored"
        : _result is null ? "Search first" : "Filters work on a list of results";

    /// <summary>What Export does, or why it's dimmed.</summary>
    public string ExportTip => HasResults ? "Export what's shown: this result, or this page's rows the filters leave"
        : _result is null ? "Search first" : "There are no results to export";

    /// <summary>The status bar's left side: when the results on screen were fetched.</summary>
    public string? SearchedText => _searchedAt is { } at ? "searched " + at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) : null;

    /// <summary>The single endpoint the query identified, when it identified one.</summary>
    public EndpointViewModel? Endpoint
    {
        get => _endpoint;
        private set => SetProperty(ref _endpoint, value);
    }

    /// <summary>A list's rows: several matches, or the overview.</summary>
    public BatchObservableCollection<EndpointRowViewModel> Rows { get; }

    public FilteredView RowsView { get; }

    /// <summary>Narrows the current page by any text in a row.</summary>
    public string RowFilter
    {
        get => _rowFilter;
        set
        {
            if (SetProperty(ref _rowFilter, value ?? string.Empty))
            {
                RowsView.Refresh();
                OnPropertyChanged(nameof(FilteredText));
            }
        }
    }

    /// <summary>What each source said, in plain words.</summary>
    public BatchObservableCollection<CoverageItemViewModel> Coverage { get; }

    public bool IsIdle => _result is null && !IsBusy;

    public bool IsSingle => _result?.Outcome == NetworkSearchOutcome.Single && Endpoint is not null;

    public bool IsList => _result?.Outcome is NetworkSearchOutcome.List or NetworkSearchOutcome.Overview;

    public bool IsNotFound => _result?.Outcome == NetworkSearchOutcome.NotFound;

    public bool HasResults => _result is { Endpoints.Count: > 0 };

    public bool HasCoverage => Coverage.Count > 0;

    /// <summary>"Showing 1–25 of 64 endpoints" - or the overview's equivalent.</summary>
    public string? ListHeading => _result is not { } r || !IsList ? null
        : r.Outcome == NetworkSearchOutcome.Overview
            ? $"Known endpoints: {Range(r)} of {r.Total.ToString("N0", CultureInfo.CurrentCulture)}, from routers' ARP tables"
            : $"{r.Total.ToString("N0", CultureInfo.CurrentCulture)} endpoints match — showing {Range(r)}. Open one to see where it is connected.";

    public bool HasMorePages => _result is { } r && (r.Remaining > 0 || r.Offset > 0);

    /// <summary>
    /// Nothing found, said as precisely as the coverage allows: a confirmed
    /// absence only when every relevant source answered.
    /// </summary>
    public string NotFoundTitle => _result?.IsConfirmedAbsent != true ? "Nothing found in the sources that could be checked"
        : IsNameOnlySearch ? "No monitored device matches"
        : "Not on the network";

    /// <summary>A name is only ever looked for among monitored devices, so its absence says nothing about the network.</summary>
    private bool IsNameOnlySearch => _result is { } r && r.Coverage.All(c => c.Source == SearchSource.Devices || c.State == SourceState.NotQueried);

    /// <summary>Names the sources the status bar lists, and no others, so the two can't disagree.</summary>
    public string NotFoundDetail => _result?.IsConfirmedAbsent == true
        ? IsNameOnlySearch
            ? $"No monitored device has {QueryShown} in its name. Names are only looked up among monitored devices; to find anything else, search for its IP or MAC address."
            : $"{QueryShown} isn't in any source checked: {string.Join(", ", Coverage.Where(c => c.WasAsked).Select(c => c.Label))}. It may be offline or outside what LibreNMS polls."
        : $"Some sources couldn't be read, so {QueryShown} may still be on the network. See what was checked below.";

    /// <summary>Pasted terms past the limit, which weren't searched.</summary>
    public string? IgnoredTermsText => _result?.Query.IgnoredTerms is > 0 and var n
        ? $"Only the first {NetworkSearchQuery.MaxTerms} pasted terms were searched; {n} more were left out."
        : null;

    public RelayCommand SearchCommand { get; }

    public RelayCommand UseRecentCommand { get; }

    /// <summary>
    /// What the box takes, shown before the first search. Documentation
    /// addresses, so choosing one fills the box ready to edit rather than
    /// running a search that can only find nothing.
    /// </summary>
    public IReadOnlyList<SearchExample> Examples =>
    [
        new("IP address", "192.0.2.117"),
        new("Subnet", "192.0.2.0/24"),
        new("MAC address", MacAddresses.Format("00005e005368", _macFormat)),
    ];

    public RelayCommand UseExampleCommand { get; }

    private void UseExample(SearchExample example)
    {
        Query = example.Value;
        RequestFocus();
    }

    public RelayCommand ClearRecentCommand { get; }

    public RelayCommand CancelCommand { get; }

    public AsyncRelayCommand NextPageCommand { get; }

    public AsyncRelayCommand PreviousPageCommand { get; }

    public RelayCommand CopyCsvCommand { get; }

    public RelayCommand SaveCsvCommand { get; }

    /// <summary>Raised when something outside the page (the keyboard shortcut) wants the search box focused.</summary>
    public event EventHandler? FocusSearchRequested;

    public void RequestFocus() => FocusSearchRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Searches for <paramref name="query"/> - from another page ("find this MAC") as well as the box.</summary>
    public Task SearchForAsync(string query)
    {
        Query = query;
        return SearchAsync(query, 0);
    }

    private string QueryShown => _result is { Query.Text: { Length: > 0 } text } ? $"“{text}”" : "it";

    private async Task SearchAsync(string query, int offset, bool remember = true)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = _searchCts = new CancellationTokenSource();
        var generation = ++_generation;
        var connection = _session.Connection;

        // A new query starts with no filters; paging keeps them.
        if (remember)
        {
            ResetFilters();
        }

        Query = query;
        ErrorMessage = null;
        IsBusy = true;
        OnPropertyChanged(nameof(IsIdle));

        try
        {
            var result = await new NetworkSearch(_client, Options).SearchAsync(query, offset, cts.Token).ConfigureAwait(true);
            if (generation != _generation || !_session.IsConnected || !ReferenceEquals(connection, _session.Connection))
            {
                return;
            }

            if (remember && !result.Query.IsEmpty)
            {
                Remember(result.Query.Text);
            }

            _searchedAt = DateTimeOffset.Now;
            _resultConnection = connection;
            Present(result);
            if (Endpoint is { MonitoredDeviceId: null, NeedsLinks: true })
            {
                await LoadLinksAsync(generation, connection, cts.Token).ConfigureAwait(true);
            }
            else if (Endpoint is { MonitoredDeviceId: { } deviceId } endpoint)
            {
                await LoadConnectionsAsync(endpoint, deviceId, generation, connection, cts.Token).ConfigureAwait(true);
                // Only this search's own endpoint: a newer search may already show another.
                if (cts.IsCancellationRequested && generation == _generation && Endpoint is { IsLoadingConnections: true } pending && pending.MonitoredDeviceId == deviceId)
                {
                    pending.ConnectionsCancelled = true;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Replaced by a newer search, cancelled, or the connection went.
        }
        catch (LibreNmsApiException ex) when (generation == _generation)
        {
            _logger.LogWarning("Network search failed: {Message}", ex.Message);
            ErrorMessage = ex.ToUserMessage();
            _searchedAt = null;
            Present(null);
        }
        catch (Exception ex) when (generation == _generation && ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Network search failed unexpectedly");
            ErrorMessage = "The search couldn't finish. Try again, or check the connection to LibreNMS.";
            _searchedAt = null;
            Present(null);
        }
        finally
        {
            if (generation == _generation)
            {
                IsBusy = false;
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    private void Present(NetworkSearchResult? result)
    {
        var previous = ReferenceEquals(result, _result) ? Endpoint : null;
        _result = result;
        var format = _macFormat;

        Endpoint = result is { Outcome: NetworkSearchOutcome.Single, Endpoints: [var only] }
            ? new EndpointViewModel(only, format, _windows, _settings.Current.ServerTimestampsAreUtc, SearchForAsync, result.Coverage)
            : null;

        // Re-presenting the same result (a new MAC format): keep its neighbours.
        if (Endpoint is { } replacement && previous is not null && previous.MonitoredDeviceId == replacement.MonitoredDeviceId)
        {
            replacement.AllConnections = previous.AllConnections;
            replacement.ConnectionsFailed = previous.ConnectionsFailed;
            replacement.ConnectionsCancelled = previous.ConnectionsCancelled;
            replacement.Links = previous.Links;
            replacement.LinksFailed = previous.LinksFailed;
        }

        using (Rows.BeginBatch())
        {
            Rows.Clear();
            if (result is { Outcome: NetworkSearchOutcome.List or NetworkSearchOutcome.Overview })
            {
                foreach (var endpoint in result.Endpoints)
                {
                    Rows.Add(new EndpointRowViewModel(endpoint, format, _windows, SearchForAsync));
                }
            }
        }

        RememberHidden();
        SourceFilter.Apply(Counts(Rows.SelectMany(r => r.SourceKeys)));
        SeenByFilter.Apply(Counts(Rows.SelectMany(r => r.SeenByKeys.Count > 0 ? r.SeenByKeys : [EndpointRowViewModel.NoRouter])));
        MonitoredFilter.Apply(Counts(Rows.Select(r => r.MonitoredKey)));
        RestoreHidden();
        RowsView.Refresh();

        using (Coverage.BeginBatch())
        {
            Coverage.Clear();
            foreach (var source in result?.Coverage ?? [])
            {
                Coverage.Add(new CoverageItemViewModel(source, SourceMatches.In(result!, source.Source)));
            }
        }

        foreach (var name in new[]
                 {
                     nameof(IsSingle), nameof(IsList), nameof(IsNotFound), nameof(IsIdle), nameof(HasResults), nameof(HasCoverage), nameof(FiltersButtonName),
                     nameof(ListHeading), nameof(HasMorePages), nameof(NotFoundTitle), nameof(NotFoundDetail), nameof(IgnoredTermsText),
                     nameof(IsFiltersActive), nameof(FilteredText), nameof(SearchedText), nameof(BlindSpotText), nameof(HasBlindSpots),
                     nameof(FiltersTip), nameof(ExportTip),
                 })
        {
            OnPropertyChanged(name);
        }

        NextPageCommand.RaiseCanExecuteChanged();
        PreviousPageCommand.RaiseCanExecuteChanged();
        CopyCsvCommand.RaiseCanExecuteChanged();
        SaveCsvCommand.RaiseCanExecuteChanged();
        ShowFiltersCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// A monitored device's neighbours, built as Device Details builds its
    /// Connected to list (DeviceNeighbours), so the two pages agree.
    /// </summary>
    private async Task LoadConnectionsAsync(EndpointViewModel endpoint, int deviceId, int generation, object? connection, CancellationToken token)
    {
        try
        {
            var own = _client.Links.ListForDeviceAsync(deviceId, token);
            var fleet = _client.Links.ListAllAsync(token);
            var ports = _client.Ports.ListForDeviceAsync(deviceId, token);
            await Task.WhenAll(own, fleet, ports).ConfigureAwait(true);
            if (generation != _generation || !ReferenceEquals(connection, _session.Connection) || Endpoint?.MonitoredDeviceId != deviceId)
            {
                return;
            }

            endpoint = Endpoint;
            endpoint.Links = fleet.Result;

            var portItems = ports.Result.ToDictionary(p => p.PortId, p => new PortItemViewModel(p, null, [], _ => { }));
            var built = DesktopNMS.Core.Topology.DeviceNeighbours.Build(
                deviceId, own.Result, fleet.Result, portItems.ToDictionary(p => p.Key, p => p.Value.DisplayName),
                new Dictionary<int, (int DeviceId, DesktopNMS.Core.Topology.NeighbourMatchKind Kind)>());
            var style = _settings.Current.DeviceNameStyle;
            endpoint.AllConnections = built
                .Select(n =>
                {
                    var device = n.RemoteDeviceId is { } id ? _devices?.Get(id) : null;
                    var name = device is null ? null : style.Resolve(device, device.Hostname);
                    var local = n.LocalPortId is { } portId && portItems.TryGetValue(portId, out var port) ? port : null;
                    return new DeviceNeighbourItemViewModel(n, device, name, local, endpoint.MonitoredDeviceName ?? string.Empty, _windows.ShowDeviceDetail);
                })
                .OrderBy(n => n.SortRank)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (LibreNmsApiException ex) when (generation == _generation)
        {
            _logger.LogWarning("Network search couldn't read a device's neighbours: {Message}", ex.Message);

            // The endpoint showing that device now - a MAC format change may have replaced it mid-load.
            if (ReferenceEquals(connection, _session.Connection) && Endpoint is { } current && current.MonitoredDeviceId == deviceId)
            {
                current.ConnectionsFailed = true;
                current.LinksFailed = true;
            }
        }
    }

    /// <summary>
    /// The links that place switches on the path. Only a refinement: without
    /// them the path still names the router and the port.
    /// </summary>
    private async Task LoadLinksAsync(int generation, object? connection, CancellationToken token)
    {
        try
        {
            var links = await _client.Links.ListAllAsync(token).ConfigureAwait(true);
            if (generation == _generation && ReferenceEquals(connection, _session.Connection) && Endpoint is { } endpoint)
            {
                endpoint.Links = links;
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning("Network search couldn't read links for the path: {Message}", ex.Message);
            if (generation == _generation && ReferenceEquals(connection, _session.Connection) && Endpoint is { } endpoint)
            {
                endpoint.LinksFailed = true;
            }
        }
    }

    private static IEnumerable<(string Key, string DisplayText, int Count)> Counts(IEnumerable<string> keys)
        => keys.GroupBy(k => k).Select(g => (g.Key, g.Key, g.Count()));

    /// <summary>A row passes the text filter and every facet - a ticked value in each facet it has values for.</summary>
    private bool Shows(EndpointRowViewModel row)
        => row.Matches(RowFilter)
           && SourceFilter.AllowsAny(row.SourceKeys)
           && SeenByFilter.AllowsAny(row.SeenByKeys.Count > 0 ? row.SeenByKeys : [EndpointRowViewModel.NoRouter])
           && MonitoredFilter.Allows(row.MonitoredKey);

    /// <summary>
    /// Values unticked in each facet, kept across pages: a page without
    /// router A drops A from the list, and coming back must not show it again.
    /// Cleared for a new query or Clear filters.
    /// </summary>
    private readonly Dictionary<FilterFacet, HashSet<string>> _hidden = new();

    private void RememberHidden()
    {
        foreach (var facet in new[] { SourceFilter, SeenByFilter, MonitoredFilter })
        {
            var hidden = _hidden.TryGetValue(facet, out var set) ? set : _hidden[facet] = new HashSet<string>();
            foreach (var option in facet.Options)
            {
                if (option.IsChecked)
                {
                    hidden.Remove(option.Key);
                }
                else
                {
                    hidden.Add(option.Key);
                }
            }
        }
    }

    private void RestoreHidden()
    {
        foreach (var (facet, hidden) in _hidden)
        {
            foreach (var option in facet.Options)
            {
                option.SetCheckedQuietly(!hidden.Contains(option.Key));
            }
        }

        OnPropertyChanged(nameof(IsFiltersActive));
        OnPropertyChanged(nameof(FiltersButtonName));
    }

    private void OnFiltersChanged()
    {
        RowsView.Refresh();
        OnPropertyChanged(nameof(IsFiltersActive));
        OnPropertyChanged(nameof(FilteredText));
        OnPropertyChanged(nameof(FiltersButtonName));
    }

    private void ClearFilters()
    {
        ResetFilters();
        OnFiltersChanged();
    }

    private void ResetFilters()
    {
        _hidden.Clear();
        foreach (var facet in new[] { SourceFilter, SeenByFilter, MonitoredFilter })
        {
            foreach (var option in facet.Options)
            {
                option.SetCheckedQuietly(true);
            }
        }

        _rowFilter = string.Empty;
        OnPropertyChanged(nameof(RowFilter));
        OnPropertyChanged(nameof(IsFiltersActive));
        OnPropertyChanged(nameof(FiltersButtonName));
    }

    /// <summary>Settings › Devices › MAC addresses: rewrite what's on screen in the new format.</summary>
    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        var format = settings.NetworkSearchMacFormatValue;
        if (format == _macFormat)
        {
            return;
        }

        UiThread.Dispatcher.Post(() =>
        {
            _macFormat = format;
            OnPropertyChanged(nameof(Examples));
            Present(_result);
        });
    }

    private void Remember(string query)
    {
        _settings.Current.RememberNetworkSearch(query);
        _settings.SaveQuietly();
        Recent.Clear();
        foreach (var q in _settings.Current.NetworkSearchRecent)
        {
            Recent.Add(q);
        }

        OnPropertyChanged(nameof(HasRecent));
        ClearRecentCommand.RaiseCanExecuteChanged();
    }

    private void ClearRecent()
    {
        _settings.Current.NetworkSearchRecent.Clear();
        _settings.SaveQuietly();
        Recent.Clear();
        OnPropertyChanged(nameof(HasRecent));
        ClearRecentCommand.RaiseCanExecuteChanged();
    }

    private void Cancel()
    {
        _generation++;
        _searchCts?.Cancel();
        if (Endpoint is { IsLoadingConnections: true } endpoint)
        {
            endpoint.ConnectionsCancelled = true;
        }

        IsBusy = false;
        OnPropertyChanged(nameof(IsIdle));
    }

    /// <summary>F5 on this page: the same search and page again.</summary>
    public void Refresh()
    {
        if (_result is { } result && !IsBusy)
        {
            _ = SearchAsync(result.Query.Text, result.Offset, remember: false);
        }
    }

    /// <summary>What's on screen: the one endpoint, or this page's rows the filters leave.</summary>
    private string Csv()
    {
        if (_result is not { } r)
        {
            return string.Empty;
        }

        var endpoints = IsList ? RowsView.Cast<EndpointRowViewModel>().Select(row => row.Record).ToList() : r.Endpoints;
        return NetworkSearchExport.ToCsv(endpoints, _macFormat);
    }

    private void SaveCsv()
    {
        var path = UiPlatform.FileDialogs.PickFileToSave(new FileDialogOptions(
            Filter: "CSV files (*.csv)|*.csv",
            FileName: $"network-search-{DateTime.Now:yyyy-MM-dd-HHmmss}.csv"));
        if (path is null)
        {
            return;
        }

        try
        {
            // With a byte-order mark, so spreadsheets read names and vendors as UTF-8.
            File.WriteAllText(path, Csv(), new System.Text.UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Saving Network Search results failed");
            _windows.ShowError("Couldn't save the results", ex.Message);
        }
    }

    /// <summary>
    /// A result from a connection that has gone or been replaced - another
    /// server or account - is that connection's data: drop it (#593). Signing
    /// in to the same connection again keeps nothing either.
    /// </summary>
    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        UiThread.Dispatcher.Post(() =>
        {
            if (_session.IsConnected && ReferenceEquals(_session.Connection, _resultConnection) && !IsBusy)
            {
                return;
            }

            Cancel();
            ErrorMessage = null;
            Query = string.Empty;
            _searchedAt = null;
            _resultConnection = null;
            ResetFilters();
            Present(null);

            // Signing out removes the settings file, and with it these.
            Recent.Clear();
            foreach (var q in _settings.Current.NetworkSearchRecent)
            {
                Recent.Add(q);
            }

            OnPropertyChanged(nameof(HasRecent));
            ClearRecentCommand.RaiseCanExecuteChanged();
        });
    }

    private static string Range(NetworkSearchResult r) => r.Endpoints.Count == 0
        ? "none"
        : $"{(r.Offset + 1).ToString("N0", CultureInfo.CurrentCulture)}–{(r.Offset + r.Endpoints.Count).ToString("N0", CultureInfo.CurrentCulture)}";
}

/// <summary>One choice in Settings › Devices › MAC addresses - shown as an example address, as LibreNMS does.</summary>
public sealed record MacFormatOption(MacAddressFormat Format, string Example)
{
    public static IReadOnlyList<MacFormatOption> All { get; } =
    [
        new(MacAddressFormat.Colon, "aa:bb:cc:dd:ee:ff"),
        new(MacAddressFormat.Hyphen, "aa-bb-cc-dd-ee-ff"),
        new(MacAddressFormat.Dotted, "aabb.ccdd.eeff"),
        new(MacAddressFormat.Bare, "aabbccddeeff"),
    ];

    public override string ToString() => Example;
}

/// <summary>An example of what the search box takes.</summary>
public sealed record SearchExample(string Label, string Value)
{
    public string AccessibleName => $"Put an example {Label} in the search box: {Value}";
}

/// <summary>
/// How much of a result one source gave (#694). Core's coverage says a source
/// answered with something, which for the device list or the networks is true of
/// every search; what a reader needs is whether it had what they looked for.
/// </summary>
/// <param name="Count">Matches; none is a real "no".</param>
/// <param name="Text">"1 match", "1 port, 2 uplinks", "no matches".</param>
public sealed record SourceMatches(int Count, string Text)
{
    public static SourceMatches In(NetworkSearchResult result, SearchSource source)
    {
        if (result is { Outcome: NetworkSearchOutcome.Single, Endpoints: [var only] })
        {
            return source switch
            {
                SearchSource.Arp => Of(only.Neighbours.DistinctBy(n => (n.DeviceId, n.PortId)).Count(), "match", "matches"),
                SearchSource.ForwardingTable => Ports(only.Locations),
                // The address needn't be an interface for its network to be known.
                SearchSource.Networks when only.MonitoredInterfacePortId is null && only.Subnet is not null => new SourceMatches(0, "its network only"),
                SearchSource.Networks => Of(only.MonitoredInterfacePortId is null ? 0 : 1, "match", "matches"),
                SearchSource.Devices => Of(only.MonitoredDevice is null ? 0 : 1, "match", "matches"),
                SearchSource.Links => Of(CountPorts(only.Locations, l => !l.IsStale && l.IsUplink), "uplink", "uplinks"),
                SearchSource.Vendors => Of(only.Macs.Count(m => m.Vendor is not null), "match", "matches"),
                _ => Of(0, "match", "matches"),
            };
        }

        var count = result.Endpoints.Count(e => source switch
        {
            SearchSource.Arp => e.Neighbours.Count > 0,
            // A list row carries no switch ports or, for a pasted address, no
            // interface: with no router or device either, only one source is left
            // that can have given it.
            SearchSource.ForwardingTable => e.Locations.Count > 0 || (e.Addresses.Count == 0 && e.Neighbours.Count == 0 && e.MonitoredDevice is null),
            SearchSource.Networks => e.MonitoredInterfacePortId is not null || (e.Addresses.Count > 0 && e.Neighbours.Count == 0 && e.MonitoredDevice is null),
            SearchSource.Devices => e.MonitoredDevice is not null,
            _ => false,
        });

        // Core reads a list's interfaces last and keeps only those ARP and the
        // device list hadn't given, so none here doesn't mean none exist.
        var matches = source == SearchSource.Networks && result.Endpoints.Count > 0
            ? new SourceMatches(count, count == 0 ? "nothing further" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} more")
            : Of(count, "match", "matches");

        // Only this page's rows say where they came from.
        return result.Total > result.Endpoints.Count ? matches with { Text = matches.Text + " on this page" } : matches;
    }

    /// <summary>"1 port, 2 uplinks": told apart, so it adds up with the ports the result says it was found on.</summary>
    private static SourceMatches Ports(IReadOnlyList<EndpointLocation> locations)
    {
        var parts = new[]
        {
            Of(CountPorts(locations, l => !l.IsStale && l.Kind != LocationKind.Uplink), "port", "ports"),
            Of(CountPorts(locations, l => !l.IsStale && l.Kind == LocationKind.Uplink), "uplink", "uplinks"),
            Of(CountPorts(locations, l => l.IsStale), "stale", "stale"),
        }.Where(p => p.Count > 0).ToList();
        return parts.Count == 0 ? Of(0, "port", "ports") : new SourceMatches(locations.Count, string.Join(", ", parts.Select(p => p.Text)));
    }

    /// <summary>A port that learned two of a host's MACs is still one port.</summary>
    private static int CountPorts(IReadOnlyList<EndpointLocation> locations, Func<EndpointLocation, bool> which)
        => locations.Where(which).DistinctBy(l => (l.DeviceId, l.PortId)).Count();

    private static SourceMatches Of(int count, string one, string many) => new(count, count switch
    {
        0 => "no matches",
        1 => "1 " + one,
        _ => $"{count.ToString("N0", CultureInfo.CurrentCulture)} {many}",
    });
}

/// <summary>One source's line in "What was checked".</summary>
public sealed class CoverageItemViewModel
{
    public CoverageItemViewModel(SourceCoverage coverage, SourceMatches? matches = null)
    {
        // A source that couldn't be read says so, whatever else it gave.
        var answered = coverage.State is SourceState.Found or SourceState.NoEntry;
        WasAsked = coverage.State != SourceState.NotQueried;
        Label = coverage.Source switch
        {
            SearchSource.Arp => "ARP tables",
            SearchSource.NeighbourDiscovery => "IPv6 neighbours",
            SearchSource.ForwardingTable => "Switch MAC tables",
            SearchSource.Networks => "Interface addresses",
            SearchSource.Devices => "Devices",
            SearchSource.Links => "Neighbour links",
            SearchSource.Vendors => "MAC vendors",
            _ => coverage.Source.ToString(),
        };

        StateText = coverage.State switch
        {
            _ when answered && matches is not null => matches.Text + (coverage.IsTruncated ? $", {coverage.Shown} of {coverage.Total} checked" : string.Empty),
            SourceState.Found when coverage.IsTruncated => $"found, {coverage.Shown} of {coverage.Total} checked",
            SourceState.Found => "found",
            SourceState.NoEntry => "nothing",
            SourceState.NotQueried => "not checked",
            SourceState.PermissionDenied => "no permission",
            SourceState.Unavailable => "unavailable",
            SourceState.Failed => "failed",
            _ => coverage.State.ToString(),
        };

        Tone = coverage.State switch
        {
            _ when coverage.IsTruncated => AlertSeverity.Warning,
            _ when answered && matches is { Count: 0 } => AlertSeverity.Unknown,
            SourceState.Found => AlertSeverity.Ok,
            SourceState.PermissionDenied or SourceState.Failed => AlertSeverity.Critical,
            SourceState.Unavailable => AlertSeverity.Warning,
            _ => AlertSeverity.Unknown,
        };

        Detail = coverage.Detail ?? Label + ": " + StateText;
        IsBlindSpot = coverage.State is SourceState.PermissionDenied or SourceState.Unavailable or SourceState.Failed || coverage.IsTruncated;
    }

    public string Label { get; }

    public string StateText { get; }

    public AlertSeverity Tone { get; }

    /// <summary>Has what was searched for.</summary>
    public bool IsMatch => Tone == AlertSeverity.Ok;

    /// <summary>Answered only in part, or not offered.</summary>
    public bool IsPartial => Tone == AlertSeverity.Warning;

    /// <summary>Refused or failed.</summary>
    public bool IsFailure => Tone == AlertSeverity.Critical;

    /// <summary>Nothing to colour: no match, or not asked.</summary>
    public bool IsPlain => !IsMatch && !IsPartial && !IsFailure;

    /// <summary>The search asked it, whether or not it answered.</summary>
    public bool WasAsked { get; }

    public string Detail { get; }

    /// <summary>Whether this source leaves a gap in what the result can claim.</summary>
    public bool IsBlindSpot { get; }

    /// <summary>Label, state and the reason, so screen readers get what the tooltip shows.</summary>
    public string AccessibleText => Detail == Label + ": " + StateText ? Detail : $"{Label}: {StateText}. {Detail}";
}
