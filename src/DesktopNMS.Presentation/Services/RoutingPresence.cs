using System.Net;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.Services;

/// <summary>
/// Which of Routing's pages the network has a use for (#132): most have no
/// BGP, and a page that could only ever be empty would be clutter. With none
/// of them the sidebar has no Routing section at all. Used on the UI thread.
/// </summary>
public sealed class RoutingPresence
{
    /// <summary>Routing protocols come and go with a network's design, not from one minute to the next.</summary>
    internal static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);

    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly ILogger<RoutingPresence> _logger;
    private readonly TimeProvider _time;
    private readonly HashSet<MainTab> _pages = [];

    private (Uri? Server, string? Token) _source;

    /// <summary>What each read last answered and when, so one that keeps failing doesn't have the others read at every poll.</summary>
    private readonly Dictionary<string, (bool Any, DateTimeOffset At)> _answers = [];

    private bool _isChecking;

    public RoutingPresence(ILibreNmsClient client, ISessionService session, ILogger<RoutingPresence> logger, TimeProvider? time = null)
    {
        _client = client;
        _session = session;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>A page came or went.</summary>
    public event EventHandler? Changed;

    private (Uri? Server, string? Token) Source => (_session.Connection?.WebRoot, _session.Connection?.ApiToken);

    public bool Has(MainTab page) => _pages.Contains(page);

    /// <summary>A page's own read found something.</summary>
    internal void Found(MainTab page)
    {
        if (_pages.Add(page))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Asks LibreNMS what routing there is, unless it was asked lately. A
    /// failure changes nothing: a page that was there stays, to say what's wrong.
    /// </summary>
    public async Task RefreshAsync()
    {
        var source = Source;
        if (source != _source)
        {
            // Another server, or another account on it: what the last one had says nothing about this one.
            _source = source;
            _answers.Clear();
            if (_pages.Count > 0)
            {
                _pages.Clear();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        var now = _time.GetUtcNow();
        if (!_session.IsConnected || _isChecking)
        {
            return;
        }

        _isChecking = true;
        try
        {
            (string What, Func<Task<bool?>> Ask)[] due = new (string What, Func<Task<bool?>> Ask)[]
            {
                ("bgp", () => AnyAsync(() => _client.Routing.ListAllBgpSessionsAsync())),
                ("ospf", () => AnyAsync(() => _client.Routing.ListAllOspfNeighboursAsync())),
                ("ospfv3", () => AnyAsync(() => _client.Routing.ListAllOspfv3NeighboursAsync())),
                ("vrfs", () => AnyAsync(() => _client.Routing.ListAllVrfsAsync())),
            }.Where(read => !_answers.TryGetValue(read.What, out var last) || now - last.At >= CheckEvery).ToArray();
            if (due.Length == 0)
            {
                return;
            }

            var answers = await Task.WhenAll(due.Select(read => read.Ask())).ConfigureAwait(true);
            if (source != Source)
            {
                return;
            }

            // One that gave no answer is asked again at the next poll.
            foreach (var (read, answer) in due.Zip(answers))
            {
                if (answer is { } any)
                {
                    _answers[read.What] = (any, now);
                }
                else
                {
                    _answers.Remove(read.What);
                }
            }

            var (ospf, ospfv3) = (Answer("ospf"), Answer("ospfv3"));
            var changed = Set(MainTab.RoutingBgp, Answer("bgp"))
                | Set(MainTab.RoutingOspf, ospf == true || ospfv3 == true ? true : ospf is null || ospfv3 is null ? null : false)
                | Set(MainTab.RoutingVrfs, Answer("vrfs"));
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _isChecking = false;
        }
    }

    private bool? Answer(string what) => _answers.TryGetValue(what, out var last) ? last.Any : null;

    private bool Set(MainTab page, bool? has) => has switch
    {
        true => _pages.Add(page),
        false => _pages.Remove(page),
        null => false,
    };

    /// <summary>
    /// Whether there are any; null when that couldn't be found out. One the
    /// token's user may not read counts as there: its page says so, where
    /// leaving it out would say the network has none. A server without the
    /// route has none to show.
    /// </summary>
    private async Task<bool?> AnyAsync<T>(Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return (await read().ConfigureAwait(true)).Count > 0;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogInformation(ex, "Could not check for {What}", typeof(T).Name);
            return ex.StatusCode switch
            {
                HttpStatusCode.Forbidden => true,
                HttpStatusCode.NotFound => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogInformation(ex, "Could not check for {What}", typeof(T).Name);
            return null;
        }
    }
}
