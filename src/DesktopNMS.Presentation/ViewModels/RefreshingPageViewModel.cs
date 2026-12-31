using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Why a page has nothing to show, where that isn't simply "there's nothing".</summary>
public enum PageProblem
{
    None,

    /// <summary>The token's user may not read this in LibreNMS (403).</summary>
    NotAllowed,

    /// <summary>The server has no such route (404): it's older than the page needs.</summary>
    ServerTooOld,

    /// <summary>Anything else, such as no answer.</summary>
    Failed,
}

/// <summary>
/// What pages with a refresh of their own share: Server's two (#49), and
/// Health's Ports (#129) and Wireless (#130), and Backups (#870). Each shows how things are now,
/// so it loads whenever it's opened and keeps itself current at the Settings
/// refresh interval, but only while on screen: these ask LibreNMS for a lot,
/// and asking for a page nobody is looking at would slow it down for nothing.
/// </summary>
public abstract class RefreshingPageViewModel : ObservableObject, IDisposable
{
    private readonly ISessionService _session;
    private readonly ILogger _logger;
    private readonly IUiTimer _timer;

    private bool _isShown;
    private bool _isBusy;
    private DateTimeOffset? _lastUpdated;
    private DateTimeOffset? _nextRefresh;
    private DateTimeOffset? _askedRefresh;
    private PageProblem _problem;
    private string? _errorMessage;
    private (Uri? Server, string? Token) _source;
    private int _invalidations;
    private int _sourceChanges;

    protected RefreshingPageViewModel(ISessionService session, ISettingsStore settings, ILogger logger)
    {
        _session = session;
        Settings = settings;
        _logger = logger;
        _timer = UiThread.CreateTimer(TimeSpan.FromSeconds(1));
        _timer.Tick += OnTick;
        _session.StateChanged += OnSessionStateChanged;
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => _session.IsConnected && !IsBusy);
    }

    protected ISettingsStore Settings { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Drives the loading/empty/no-matches split on the table.</summary>
    public ListLoadState LoadState { get; } = new();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The last refresh's problem; the rows from the one before stay on screen under it.</summary>
    public PageProblem Problem => _problem;

    public string? ErrorMessage => _errorMessage;

    /// <summary>A banner over rows from an earlier refresh, saying they're not current.</summary>
    public bool ShowStaleBanner => _problem != PageProblem.None && HasRows;

    public bool ShowNotAllowed => _problem == PageProblem.NotAllowed && !HasRows;

    public bool ShowServerTooOld => _problem == PageProblem.ServerTooOld && !HasRows;

    public bool ShowFailed => _problem == PageProblem.Failed && !HasRows;

    /// <summary>LibreNMS answered and had none - never shown for a failed load.</summary>
    public bool ShowEmpty => _problem == PageProblem.None && LoadState.IsEmpty;

    public string LastUpdatedText => _lastUpdated is { } at ? at.LocalDateTime.ToString("HH:mm:ss") : "never";

    public string NextRefreshText => _nextRefresh is { } next
        ? PollAlignment.FormatRemaining((int)Math.Ceiling((next - DateTimeOffset.UtcNow).TotalSeconds))
        : PollAlignment.FormatRemaining((int)Interval.TotalSeconds);

    /// <summary>How long what's on screen counts as current.</summary>
    protected virtual TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(15, Settings.Current.PollIntervalSeconds));

    private bool IsDue => _nextRefresh is not { } next || DateTimeOffset.UtcNow >= next;

    /// <summary>What's loaded is out of date, however recent: the page loads again as soon as it's on screen.</summary>
    protected void Invalidate()
    {
        _invalidations++;
        _nextRefresh = null;
    }

    /// <summary>Whether there are rows from this or an earlier refresh, whatever the filter hides.</summary>
    protected abstract bool HasRows { get; }

    /// <summary>
    /// Fetches the page's data and returns what puts it on screen, apart so an
    /// answer from a server since left can be dropped. Runs on the UI thread,
    /// and throws what the API throws.
    /// </summary>
    protected abstract Task<Action> FetchAsync();

    /// <summary>What a 404 means here: a plain failure, unless the page needs a newer LibreNMS.</summary>
    protected virtual PageProblem NotFoundProblem => PageProblem.Failed;

    /// <summary>What an error from somewhere other than LibreNMS means to the page, or null to let it through.</summary>
    protected virtual (PageProblem Problem, string Message)? Explain(Exception error) => null;

    /// <summary>Loads again after <paramref name="delay"/>, when something asked for should have happened by then.</summary>
    protected void RefreshIn(TimeSpan delay)
    {
        // Kept apart too: a refresh under way, or before then, sets the next one when it ends.
        _askedRefresh = _nextRefresh = DateTimeOffset.UtcNow + delay;
        OnPropertyChanged(nameof(NextRefreshText));
    }

    /// <summary>Forgets the rows and anything chosen among them: they were another server's.</summary>
    protected abstract void Clear();

    /// <summary>Raises whatever is counted from the rows, after they or a problem change.</summary>
    protected abstract void RaiseCounts();

    /// <summary>The page came on screen, or its window did.</summary>
    public void OnShown()
    {
        if (_isShown || !_session.IsConnected)
        {
            return;
        }

        _isShown = true;
        _timer.Start();
        if (IsDue)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>The page went off screen: it stops refreshing.</summary>
    public void OnHidden()
    {
        _isShown = false;
        _timer.Stop();
    }

    public virtual void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _session.StateChanged -= OnSessionStateChanged;
    }

    /// <summary>
    /// Settings can move the app to another server or account, whose rows
    /// these aren't, so they go at once rather than linger under that server's
    /// error. Signing in again to the same one only refreshes them.
    /// </summary>
    private void OnSessionStateChanged(object? sender, EventArgs e) => UiThread.Dispatcher.Post(() =>
    {
        Invalidate();
        if (_source == CurrentSource)
        {
            return;
        }

        _source = CurrentSource;
        Forget();
    });

    /// <summary>What's on screen came from somewhere the app has since left: it goes, and so does any answer still on its way.</summary>
    protected void Forget()
    {
        Invalidate();
        _sourceChanges++;
        _askedRefresh = null;
        _lastUpdated = null;
        Clear();
        LoadState.BeginLoad();
        SetProblem(PageProblem.None, null);
        RaiseCounts();
        OnPropertyChanged(nameof(LastUpdatedText));
    }

    private (Uri? Server, string? Token) CurrentSource => (_session.Connection?.WebRoot, _session.Connection?.ApiToken);

    private void OnTick(object? sender, EventArgs e)
    {
        if (_isShown && !IsBusy && _session.IsConnected && IsDue)
        {
            _ = LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        // The timer, opening the page and Refresh can all ask at once.
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;

        // One asked for later still happens after a refresh in the meantime.
        if (_askedRefresh <= DateTimeOffset.UtcNow)
        {
            _askedRefresh = null;
        }

        _source = CurrentSource;
        var (invalidations, sourceChanges) = (_invalidations, _sourceChanges);
        if (!HasRows)
        {
            LoadState.BeginLoad();
            SetProblem(PageProblem.None, null);
        }

        try
        {
            var show = await FetchAsync().ConfigureAwait(true);
            if (sourceChanges != _sourceChanges)
            {
                return;
            }

            show();
            _lastUpdated = DateTimeOffset.Now;
            SetProblem(PageProblem.None, null);
        }
        catch (Exception ex) when (ProblemWith(ex) is not null)
        {
            _logger.LogWarning(ex, "Could not load {Page}", GetType().Name);
            if (sourceChanges != _sourceChanges)
            {
                return;
            }

            var (problem, message) = ProblemWith(ex)!.Value;
            SetProblem(problem, message);
        }
        finally
        {
            // Invalidated part-way, this answer may already be old: still due, so the next tick loads again.
            _nextRefresh = invalidations == _invalidations ? _askedRefresh ?? DateTimeOffset.UtcNow + Interval : null;
            if (sourceChanges == _sourceChanges)
            {
                CompleteLoadState();
            }

            IsBusy = false;
            RaiseProblem();
            RaiseCounts();
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(NextRefreshText));
        }
    }

    private (PageProblem Problem, string Message)? ProblemWith(Exception error) => error is LibreNmsApiException ex
        ? (ex.IsPermissionDenied ? PageProblem.NotAllowed
            : ex.StatusCode == System.Net.HttpStatusCode.NotFound ? NotFoundProblem
            : PageProblem.Failed, ex.ToUserMessage())
        : Explain(error);

    /// <summary>Tells <see cref="LoadState"/> how many rows there are, and how many pass the filter.</summary>
    protected abstract void CompleteLoadState();

    private void SetProblem(PageProblem problem, string? message)
    {
        _problem = problem;
        _errorMessage = message;
        RaiseProblem();
    }

    private void RaiseProblem()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(ShowStaleBanner));
        OnPropertyChanged(nameof(ShowNotAllowed));
        OnPropertyChanged(nameof(ShowServerTooOld));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(ShowEmpty));
    }
}
