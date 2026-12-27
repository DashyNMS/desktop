using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services.Intelligence;

namespace DesktopNMS.ViewModels;

/// <summary>What the builder needs to check a proposal against LibreNMS (#768): Spotlights resolved as the widgets will, and whether a device exists.</summary>
/// <param name="Maps">
/// The saved custom maps a Custom map widget can show (#787) - sent as
/// evidence and checked against. Read on each request, so a map saved or
/// deleted while the builder is open counts.
/// </param>
internal sealed record ProposalChecks(Func<IReadOnlyList<SpotlightTarget>, Task<SpotlightScope>> ResolveSpotlight, Func<int, bool?> DeviceExists,
    Func<IReadOnlyList<Core.CustomMaps.CustomMapSummary>>? Maps = null);

/// <summary>
/// One builder session: a whole-dashboard request, or a single widget created,
/// replaced or edited inline (#771). Nothing reaches the dashboard until Apply;
/// <see cref="Slots"/> previews where each pending change would go (#770).
/// A proposal is reviewed as a whole before it's shown (#768): built-ins
/// preferred, duplicates and unmet requests listed as gaps, Spotlights and
/// IDs checked, and sizes and positions corrected locally to fit the canvas.
/// </summary>
public sealed class DashboardBuilderViewModel : ObservableObject, IDisposable
{
    private CancellationTokenSource? _activeRequest;
    private bool _disposed;
    private readonly IReadOnlyList<Sensor> _sensors;
    private readonly IReadOnlyDictionary<int, SensorObservations> _observations;
    private readonly Func<DashboardWidget, DashboardWidgetViewModel> _preview;
    private readonly bool _single;
    private readonly IDashboardLayoutService _layout;
    private readonly WidgetLibrary _library;
    private readonly IDashboardIntelligence? _intelligence;
    private readonly IReadOnlyList<string> _kinds;
    private readonly IReadOnlyList<WidgetCapability> _capabilities;
    private readonly Action<List<DashboardWidget>> _apply;
    private readonly Action _rememberSharingAllowed;
    private readonly Func<(int Columns, int Rows)> _capacity;
    private readonly ProposalChecks? _checks;
    private readonly DashboardWidget? _target;
    private bool _sharingAllowed;
    private bool _confirmingSharing;
    private bool _placementFits = true;
    private bool _arrange;
    private readonly string _original;
    private WidgetDraft? _selected;
    private DashboardWidgetViewModel? _sample;
    private bool _busy;
    private string? _requestFallback;
    private string? _error;
    private string _request = "";
    private string? _goal;
    private string? _seed;
    private string? _previewState;
    private string? _stale;
    private string? _layoutNote;
    private DashboardEvidence? _evidence;
    private ScopeDirectory? _directory;
    private readonly Dictionary<WidgetDraft, string> _spotlightIssues = [];
    private bool _showGaps;
    public bool PreviewChanged { get; private set; }

    internal DashboardBuilderViewModel(string mode, DashboardWidget? target, IDashboardLayoutService layout,
        WidgetLibrary library, IDashboardIntelligence? intelligence, IReadOnlyList<WidgetCapability> capabilities, IReadOnlyList<Sensor> sensors,
        Func<DashboardWidget, DashboardWidgetViewModel> preview, Action close, Action<List<DashboardWidget>> apply,
        IReadOnlyDictionary<int, SensorObservations> observations, bool sharingAllowed, Action rememberSharingAllowed, Func<(int Columns, int Rows)> capacity,
        ProposalChecks? checks = null)
    {
        _target = target;
        _capacity = capacity;
        _checks = checks;
        _layout = layout;
        _original = JsonSerializer.Serialize(layout.Current);
        _library = library;
        _intelligence = intelligence;
        if (_intelligence is not null) _intelligence.FallbackChanged += OnFallbackChanged;
        _capabilities = capabilities;
        _kinds = capabilities.Select(capability => capability.Kind).Append(CustomWidgetDefinition.Kind).ToArray();
        _sensors = sensors;
        _observations = observations;
        _preview = preview;
        _apply = apply;
        _sharingAllowed = sharingAllowed;
        _rememberSharingAllowed = rememberSharingAllowed;
        _single = mode != "dashboard";
        FirstLayout = !_single && layout.Widgets.Count == 0;
        CanSwitch = (mode == "widget" || target != null) && intelligence != null;
        // Editing an existing widget opens on its settings; Describe then refines that draft as a replacement.
        CanAsk = !_single || (CanSwitch && target == null);
        Heading = mode switch
        {
            "dashboard" => layout.Widgets.Count == 0 ? "Describe this dashboard" : "Ask about this dashboard",
            "widget" => "Create widget",
            _ => target == null ? "Build a custom widget" : "Edit custom widget",
        };
        CloseCommand = new RelayCommand(() =>
        {
            if (_activeRequest != null) _activeRequest.Cancel();
            else if (ConfirmingSharing) ConfirmingSharing = false;
            else close();
        });
        DescribeCommand = new RelayCommand(() => SwitchMode(true));
        BuildCommand = new RelayCommand(() => SwitchMode(false));
        AskCommand = new AsyncRelayCommand(AskAsync);
        ConfirmSharingCommand = new AsyncRelayCommand(ConfirmSharingAsync);
        CancelSharingCommand = new RelayCommand(() => ConfirmingSharing = false);
        RefreshPreviewCommand = new RelayCommand(RefreshPreview);
        ApplyCommand = new RelayCommand(Apply, () => Drafts.Any(draft => draft.Included) && _stale == null);
        ToggleGapsCommand = new RelayCommand(() => ShowGaps = !ShowGaps);
        if (!CanAsk)
        {
            var model = target ?? new DashboardWidget { WidgetType = CustomWidgetDefinition.Kind, Title = "Devices" };
            SetDrafts([new WidgetDraft(model, target)], null, []);
        }
    }

    public string Heading { get; }
    public string ActiveHeading => ConfirmingSharing ? "Share dashboard data with Intelligence?" : Heading;
    public bool CanSwitch { get; }
    public bool CanAsk { get; private set; }
    public bool ConfirmingSharing
    {
        get => _confirmingSharing;
        private set
        {
            if (!SetProperty(ref _confirmingSharing, value)) return;
            OnPropertyChanged(nameof(ActiveHeading));
            OnPropertyChanged(nameof(FallbackText));
            OnPropertyChanged(nameof(ShowModeSwitch));
            OnPropertyChanged(nameof(ShowFirstLayoutSubtitle));
            OnPropertyChanged(nameof(ShowPrimaryAsk));
            OnPropertyChanged(nameof(ShowRefineAction));
            OnPropertyChanged(nameof(HasReviewContent));
            OnPropertyChanged(nameof(CloseText));
        }
    }
    public bool ShowModeSwitch => CanSwitch && !ConfirmingSharing;
    public bool ShowFirstLayoutSubtitle => FirstLayout && !ConfirmingSharing;
    public bool ShowPrimaryAsk => CanAsk && !HasDrafts && !Busy && !ConfirmingSharing;
    public bool ShowRefineAction => CanAsk && HasDrafts && !ConfirmingSharing;
    public bool HasReviewContent => !ConfirmingSharing && (HasDrafts || Explanation != null || HasGaps || HasLayoutNote);
    public RelayCommand DescribeCommand { get; }
    public RelayCommand BuildCommand { get; }
    public AsyncRelayCommand ConfirmSharingCommand { get; }
    public RelayCommand CancelSharingCommand { get; }
    public bool FirstLayout { get; }
    public bool IsDashboard => !_single;
    public string AskText => HasDrafts ? _single ? "Refine widget" : "Refine proposal" : FirstLayout ? "Generate dashboard" : "Ask Intelligence";
    public string WorkingText => HasDrafts ? _single ? "Refining your widget…" : "Refining your proposal…" :
        _single ? _target != null ? "Redesigning this widget…" : "Designing your widget…" : FirstLayout ? "Building your dashboard…" : "Preparing changes…";
    /// <summary>
    /// Said before and while a request runs, when it goes to another provider
    /// than the default (#829). A running request keeps the provider it was
    /// sent to, so what's said about it stays too.
    /// </summary>
    public string? FallbackText => !CanAsk ? null : Busy ? _requestFallback : _intelligence?.FallbackText;

    private void OnFallbackChanged(object? sender, EventArgs args)
    {
        if (!Busy) OnPropertyChanged(nameof(FallbackText));
    }

    public string Hint => HasDrafts ? "What would you like to change?" : _single ? "What should the widget show?" : "What should this dashboard show? Ask for changes or check for gaps.";
    public string Request { get => _request; set => SetProperty(ref _request, value); }
    public string? Explanation { get; private set; }
    public string? Error { get => _stale ?? _error; private set => SetProperty(ref _error, value); }
    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            OnPropertyChanged(nameof(CloseText));
            OnPropertyChanged(nameof(ShowPrimaryAsk));
            OnPropertyChanged(nameof(FallbackText));
            UpdateSlots();
        }
    }

    /// <summary>Requests the proposal couldn't meet: what Intelligence reported, and changes that couldn't be used (#768). Shown on demand, never on the canvas.</summary>
    public IReadOnlyList<string> Gaps { get; private set; } = [];

    public bool HasGaps => Gaps.Count > 0;

    public string GapsText => Gaps.Count == 1 ? "1 request Intelligence couldn't cover" : $"{Gaps.Count} requests Intelligence couldn't cover";

    public RelayCommand ToggleGapsCommand { get; }

    public bool ShowGaps
    {
        get => _showGaps;
        set => SetProperty(ref _showGaps, value);
    }

    /// <summary>Why the selected changes don't fit one screen at a readable size, or null when they do (#766, #768).</summary>
    public string? LayoutNote
    {
        get => _layoutNote;
        private set
        {
            if (!SetProperty(ref _layoutNote, value)) return;
            OnPropertyChanged(nameof(HasLayoutNote));
            OnPropertyChanged(nameof(HasReviewContent));
        }
    }

    public bool HasLayoutNote => _layoutNote is not null;

    /// <summary>Pending changes on the canvas: additions, replacements and removals, or the single widget's placement.</summary>
    public ObservableCollection<ProposalSlot> Slots { get; } = [];

    /// <summary>False when a new single widget would land below the visible canvas, so its preview stays in the builder (#771).</summary>
    public bool PlacementFits
    {
        get => _placementFits;
        private set
        {
            if (!SetProperty(ref _placementFits, value)) return;
            OnPropertyChanged(nameof(ShowBuilderPreview));
        }
    }

    /// <summary>The preview is shown here unless the single widget's slot on the canvas already shows it.</summary>
    public bool ShowBuilderPreview => Sample != null && (!_single || !PlacementFits);
    public bool PreviewOnCanvas => _single && Slots.Any(slot => slot.ShowsSample);
    /// <summary>Scattered runs over the builder's own preview only when the canvas has no slot to show it in.</summary>
    public bool AnimatePreview => Busy && HasDrafts && (!_single || !PlacementFits);
    public string CloseText => Busy ? "Stop request" : _single && HasDrafts ? "Discard" : "Cancel";

    /// <summary>Static feedback for reduced motion and screen readers: what is happening and what to do next.</summary>
    public string? Status => Busy ? WorkingText
        : !HasDrafts ? null
        : _single ? PlacementFits
            ? $"Previewing {Selected?.Title} on the dashboard. Choose {ConfirmText} to keep it."
            : $"There isn't room on screen for this widget, so its preview stays here. {ConfirmText} places it below your widgets."
        : Drafts.Count(draft => draft.Included) is var count && count == 0 ? "No changes selected."
        : $"{count} proposed {(count == 1 ? "change is" : "changes are")} outlined on the dashboard. Nothing changes until you apply them.";
    public IReadOnlyList<WidgetDraft> Drafts { get; private set; } = [];
    public bool HasDrafts => Drafts.Count != 0;
    public bool ShowList => !_single && HasDrafts;
    public string ConfirmText => !_single ? "Apply selected changes" : Selected?.Target != null ? "Apply changes" : "Add widget";
    public WidgetDraft? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) RefreshPreview(); }
    }
    public DashboardWidgetViewModel? Sample
    {
        get => _sample;
        private set
        {
            (_sample as IDisposable)?.Dispose();
            SetProperty(ref _sample, value);
            OnPropertyChanged(nameof(ShowBuilderPreview));
            UpdateSlots();
        }
    }
    public RelayCommand CloseCommand { get; }
    public AsyncRelayCommand AskCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand RefreshPreviewCommand { get; }

    private DashboardCanvas Canvas
    {
        get
        {
            var (columns, rows) = _capacity();
            return new DashboardCanvas(Math.Max(DashboardWidget.MinColumnSpan, columns), Math.Max(DashboardWidget.MinRowSpan, rows));
        }
    }

    private void SwitchMode(bool describe)
    {
        if (!CanSwitch || Busy || CanAsk == describe) return;
        ConfirmingSharing = false;
        CanAsk = describe;
        OnPropertyChanged(nameof(CanAsk));
        OnPropertyChanged(nameof(FallbackText));
        OnPropertyChanged(nameof(ShowPrimaryAsk));
        OnPropertyChanged(nameof(ShowRefineAction));
        Error = null;
        if (!describe && !HasDrafts)
        {
            SetDrafts([new WidgetDraft(new DashboardWidget { WidgetType = CustomWidgetDefinition.Kind, Title = "Devices" })], null, []);
            _seed = _previewState;
        }
        else if (describe && _seed != null && _seed == PreviewState())
            SetDrafts([], null, []);
    }

    private void SetDrafts(IReadOnlyList<WidgetDraft> drafts, string? explanation, IReadOnlyList<string> gaps)
    {
        _seed = null;
        Explanation = explanation;
        Drafts = drafts;
        Gaps = gaps;
        ShowGaps = false;
        foreach (var draft in drafts)
        {
            draft.SensorClasses = SensorCategoryRegistry.KnownClasses.Prepend("").Append("state").Append(draft.SensorClass)
                .Concat(_sensors.Select(sensor => sensor.SensorClass).OfType<string>()).Distinct().ToArray();
            draft.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(WidgetDraft.Included)) ApplyCommand.RaiseCanExecuteChanged();
                if (change.PropertyName is nameof(WidgetDraft.Included) or nameof(WidgetDraft.Title)) UpdateSlots();
            };
        }
        ApplyCommand.RaiseCanExecuteChanged();
        foreach (var property in new[] { nameof(Explanation), nameof(Drafts), nameof(HasDrafts), nameof(ShowList), nameof(AskText), nameof(WorkingText), nameof(Hint), nameof(CloseText),
            nameof(Gaps), nameof(HasGaps), nameof(GapsText), nameof(ShowPrimaryAsk), nameof(ShowRefineAction), nameof(HasReviewContent) })
            OnPropertyChanged(property);
        Selected = drafts.FirstOrDefault();
        OnPropertyChanged(nameof(ConfirmText));
        UpdateSlots();
    }

    internal async Task AskAsync()
    {
        if (Busy || !CanAsk || _disposed) return;
        Error = null;
        if (string.IsNullOrWhiteSpace(Request)) { Error = "Enter a request first."; return; }
        if (!_sharingAllowed)
        {
            ConfirmingSharing = true;
            return;
        }
        await SendRequestAsync();
    }

    internal async Task ConfirmSharingAsync()
    {
        if (Busy || !ConfirmingSharing || _disposed) return;
        _sharingAllowed = true;
        _rememberSharingAllowed();
        ConfirmingSharing = false;
        await SendRequestAsync();
    }

    private async Task SendRequestAsync()
    {
        using var operation = new CancellationTokenSource();
        _activeRequest = operation;
        _requestFallback = _intelligence?.FallbackText;
        Busy = true;
        try
        {
            if (_intelligence == null) throw new InvalidOperationException("Intelligence is unavailable.");
            var saved = _library.Load();
            var current = _layout.Snapshot();
            if (UpdateStaleState()) return;
            var sent = DraftsState();
            var request = Request.Trim();
            var context = DashboardProposal.Context(current, saved, _sensors, _capabilities, _observations, Canvas,
                _single ? Selected : null, ShowList ? Drafts : null, _checks?.Maps?.Invoke());
            var prompt = _goal == null ? request : $"Original goal: {_goal}\nRequested revision: {request}";
            var reply = await _intelligence.AskWithEvidenceAsync(DashboardProposal.Instructions(_single), prompt, context, operation.Token)
                .WaitAsync(operation.Token);
            if (operation.IsCancellationRequested || _disposed) return;
            // The dashboard stays usable while a single widget is built, so its target may have gone meanwhile.
            if (UpdateStaleState()) return;
            if (sent != DraftsState())
            {
                Error = "You changed the draft while Intelligence was working, so its reply was set aside. Refine again to include your changes.";
                return;
            }
            var proposal = DashboardProposal.Parse(reply.Text, _single);
            var replacing = _target == null ? null : _layout.Widgets.FirstOrDefault(widget => widget.Id == _target.Id)
                ?? throw new FormatException(TargetRemoved);
            _evidence = reply.Evidence;
            _directory = ScopeDirectory.From(reply.Evidence);
            // A single new widget being refined is its own pending draft, so it keeps what the reply leaves out too.
            var pending = ShowList ? Drafts : _single && _target == null && Selected is { } single ? [single] : null;
            var review = ProposalReview.Review(proposal, current, saved, _sensors, _kinds, replacing, _directory, _single, pending);
            await CheckAsync(review.Drafts).WaitAsync(operation.Token);
            if (operation.IsCancellationRequested || _disposed || UpdateStaleState()) return;

            // The Spotlight checks wait on LibreNMS; anything the operator changed meanwhile wins, as above.
            if (sent != DraftsState())
            {
                Error = "You changed the draft while Intelligence was working, so its reply was set aside. Refine again to include your changes.";
                return;
            }
            if (_single && review.Drafts is [{ Issue: { } issue }]) throw new FormatException(issue);
            var changes = review.Drafts.ToArray();
            SizeDrafts(changes);
            _arrange = !_single && proposal.Arrange == true;
            if (changes.Length == 0)
            {
                _goal = null;
                var none = review.Duplicates > 0 && review.Complete ? "These widgets are already on this dashboard."
                    : review.Gaps.Count > 0 ? "Nothing in this proposal could be used." : "No changes suggested.";
                SetDrafts([], proposal.Explanation ?? none, review.Duplicates > 0 && review.Complete ? [] : review.Gaps);
                return;
            }
            // A complete, valid first layout goes straight onto the empty dashboard, with Undo (#770, #767);
            // anything incomplete, unchecked or too big for one screen is reviewed first.
            if (FirstLayout && review.Complete && changes.All(draft => draft.Included && !draft.HasIssue) && Place(current, changes).Fits)
            {
                ApplyChanges(changes);
                if (!_disposed && Error is { } failure)
                {
                    SetDrafts(changes, proposal.Explanation, review.Gaps);
                    Error = failure;
                }
                return;
            }
            _goal ??= request;
            // The box stays editable while waiting; keep a follow-up typed meanwhile.
            if (Request.Trim() == request) Request = "";
            SetDrafts(changes, proposal.Explanation, review.Gaps);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (OperationCanceledException) { Error = "Request cancelled."; }
        catch (JsonException) { Error = "Intelligence returned an unreadable proposal. Try again."; }
        catch (Exception error) when (error is FormatException or InvalidOperationException) { Error = error.Message; }
        catch (Exception) { Error = "Couldn't get a proposal. Check your connection and Intelligence settings."; }
        finally
        {
            _activeRequest = null;
            Busy = false;
        }
    }

    /// <summary>
    /// Checks each draft against LibreNMS (#768). A Spotlight is resolved as
    /// the widget would: an entry LibreNMS doesn't have is missing data, one
    /// that couldn't be looked up is unresolved, and one with no devices is
    /// legitimately empty - the first two hold the change back, the last is
    /// only noted. The rest of its configuration is checked by <see cref="Revalidate"/>.
    /// </summary>
    private async Task CheckAsync(IReadOnlyList<WidgetDraft> drafts)
    {
        foreach (var draft in drafts.Where(draft => !draft.Remove))
        {
            if (draft.Model.Spotlight.Count > 0 && _checks is { } checks)
            {
                try
                {
                    var scope = await checks.ResolveSpotlight(draft.Model.Spotlight).ConfigureAwait(true);
                    if (scope.Missing.Count > 0)
                    {
                        _spotlightIssues[draft] = $"{string.Join(", ", scope.Missing.Select(Describe))} {(scope.Missing.Count == 1 ? "isn't" : "aren't")} in LibreNMS, so it can't be kept to {(scope.Missing.Count == 1 ? "it" : "them")}.";
                    }
                    else
                    {
                        draft.Model.Spotlight = scope.Targets.Select(target => target.Clone()).ToList();
                        draft.SpotlightChanged();
                        if (scope.DeviceIds.Count == 0) draft.Note = $"{scope.Summary} has no devices yet, so this widget will be empty until it does.";
                    }
                }
                catch (Exception error) when (error is LibreNmsApiException or HttpRequestException or TimeoutException)
                {
                    _spotlightIssues[draft] = "Couldn't check its Spotlight with LibreNMS, so it isn't selected in case it would show the wrong devices.";
                }
            }

            if (Revalidate(draft)) draft.Included = false;
        }

        static string Describe(SpotlightTarget target) => $"{target.KindName} {target.Id}";
    }

    /// <summary>
    /// Works out the draft's issue from what it would save now - so an edit
    /// in the review can clear a problem or introduce one (#768): its
    /// Spotlight's check, a graph's device, port and graph type against the
    /// evidence, and a custom widget's group and location names. True when
    /// it has an issue.
    /// </summary>
    private bool Revalidate(WidgetDraft draft)
    {
        if (draft.Remove) return false;
        draft.Issue = _spotlightIssues.GetValueOrDefault(draft) ?? draft.ScopeQuestion ?? ConfigurationIssue(draft);
        return draft.HasIssue;
    }

    private string? ConfigurationIssue(WidgetDraft draft)
    {
        DashboardWidget built;
        try { built = draft.Build(_sensors); }
        catch (FormatException) { return null; }
        if (CustomWidgetDefinition.Read(built) is { } custom) return _directory?.Problem(custom);
        if (built.WidgetType == DashboardWidgetTypes.CustomMap)
        {
            return built.CustomMapId is null ? "Choose a map for this widget."
                : _checks?.Maps?.Invoke() is { } maps && maps.All(map => map.Id != built.CustomMapId) ? "That custom map isn't saved on this computer."
                : null;
        }

        if (built.WidgetType != DashboardWidgetTypes.Graph || built.GraphDeviceId is not int device) return null;
        var offered = _evidence?.Graphs.GetValueOrDefault(device);
        if (_checks?.DeviceExists(device) == false) return $"Device {device} isn't in LibreNMS.";
        if (built.GraphPortIfName is { } port)
        {
            if (offered?.PortIfNames is { } ports && !ports.Contains(port, StringComparer.OrdinalIgnoreCase))
                return $"Device {device} has no port called {port} in the sample Intelligence was given.";
            if (PortGraphsPanelViewModel.Types.All(type => !string.Equals(type.Name, built.GraphName, StringComparison.OrdinalIgnoreCase)))
                return $"{built.GraphName} isn't a port graph.";
            return null;
        }
        return built.GraphName is { } graph && offered?.Graphs is { } graphs && !graphs.Contains(graph, StringComparer.OrdinalIgnoreCase)
            ? $"Device {device} doesn't offer the {graph} graph." : null;
    }

    /// <summary>
    /// Gives each new or resized change its size before it's shown (#766,
    /// #768), so the editor's width and height match the outline: by content
    /// and the layout hints, or - for a size Intelligence gave in cells -
    /// narrowed to the screen and raised to the kind's readable minimum, with
    /// a note. These corrections happen here, before anything is asked again.
    /// Sizes the operator types afterwards are theirs and are kept.
    /// </summary>
    private void SizeDrafts(IReadOnlyList<WidgetDraft> drafts)
    {
        var canvas = Canvas;
        foreach (var draft in drafts.Where(draft => !draft.Remove && !draft.HasExplicitSize && (draft.Target == null || draft.HasLayoutHint)))
        {
            (draft.Model.ColumnSpan, draft.Model.RowSpan) = DashboardLayoutEngine.SizeFor(
                new LayoutRequest(draft.Model.Id, WidgetCapability.SizingOf(draft.Model), draft.Priority, draft.LayoutGroup, draft.Shape, draft.Size), canvas.Columns);
        }

        foreach (var draft in drafts.Where(draft => !draft.Remove && draft.HasExplicitSize))
        {
            var sizing = WidgetCapability.SizingOf(draft.Model);
            var columns = Math.Clamp(draft.Model.ColumnSpan, Math.Min(sizing.MinColumns, canvas.Columns), Math.Max(canvas.Columns, sizing.MinColumns));
            var rows = Math.Max(draft.Model.RowSpan, sizing.MinRows);
            if ((columns, rows) == (draft.Model.ColumnSpan, draft.Model.RowSpan)) continue;
            draft.Note = columns < draft.Model.ColumnSpan ? $"Narrowed to {columns} columns to fit the screen."
                : $"Enlarged to {columns} × {rows} cells to stay readable.";
            (draft.Model.ColumnSpan, draft.Model.RowSpan) = (columns, rows);
        }
    }

    /// <summary>
    /// A whole-dashboard proposal is indexed against the layout it was asked
    /// about, so any change voids it. A single widget only needs its target,
    /// which keeps the rest of the dashboard usable while it's built (#771).
    /// </summary>
    private const string TargetRemoved = "This widget was removed from the dashboard, so these changes can't be applied. Discard to close the builder.";

    /// <summary>Why the drafts no longer match the dashboard they were made for, or null while they still do.</summary>
    private string? Stale() =>
        !_single && _original != JsonSerializer.Serialize(_layout.Current) ? "This dashboard changed. Close the preview and start again."
        : _target != null && _layout.Widgets.All(widget => widget.Id != _target.Id) ? TargetRemoved
        : null;

    /// <summary>Everything a refinement was asked about, so a reply to an older draft is never applied over newer edits.</summary>
    private string DraftsState() => JsonSerializer.Serialize(Drafts.Select(draft => new { draft.Included, State = PreviewState(draft) }));

    private string? PreviewState() => Selected is not { } draft ? null : PreviewState(draft);

    private static string PreviewState(WidgetDraft draft) => JsonSerializer.Serialize(new
    {
        draft.Model, draft.Title, draft.Source, draft.Visual, draft.Field, draft.Operator, draft.Value,
        draft.SensorClass, draft.Devices, draft.Group, draft.Location, draft.Limit, draft.SensorIds, draft.Range, draft.DeviceId
    });

    public void CheckPreview()
    {
        var changed = _previewState != PreviewState();
        UpdateSlots();
        if (changed == PreviewChanged) return;
        PreviewChanged = changed;
        OnPropertyChanged(nameof(PreviewChanged));
    }

    private void RefreshPreview()
    {
        _previewState = PreviewState();
        CheckPreview();
        Error = null;
        Sample = null;
        if (Selected is not { Remove: false } draft) return;
        Revalidate(draft);
        try { Sample = _preview(draft.Build(_sensors)); }
        catch (FormatException error) { Error = error.Message; }
    }

    private void Apply()
    {
        if (Busy || _disposed) return;
        ApplyChanges(Drafts);
    }

    /// <summary>Everything in one save, so the whole proposal - additions, replacements, removals and the widgets they moved - is one Undo step.</summary>
    private void ApplyChanges(IReadOnlyList<WidgetDraft> drafts)
    {
        try
        {
            if (UpdateStaleState()) return;
            var selected = drafts.Where(draft => draft.Included).ToList();
            if (selected.Count == 0) throw new FormatException("Select at least one change.");
            // Checked again as it would be saved, so an edit in the review counts.
            if (selected.Where(Revalidate).FirstOrDefault() is { } blocked) throw new FormatException($"{blocked.Title}: {blocked.Issue}");
            var current = _layout.Snapshot();
            var placement = Place(current, selected);
            var moved = placement.Moved.ToDictionary(item => item.Widget.Id, item => item.Bounds);
            var built = placement.Drafts.ToDictionary(item => item.Draft, item =>
            {
                var widget = item.Draft.Build(_sensors);
                (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) = (item.Bounds.Column, item.Bounds.Row, item.Bounds.ColumnSpan, item.Bounds.RowSpan);
                return widget;
            });

            // A replacement keeps its widget's place in the list, so reading and Tab order stay as they were; additions go last.
            var widgets = new List<DashboardWidget>();
            foreach (var widget in current)
            {
                if (selected.FirstOrDefault(draft => draft.Target?.Id == widget.Id) is { } change)
                {
                    if (!change.Remove) widgets.Add(built[change]);
                    continue;
                }
                if (moved.TryGetValue(widget.Id, out var bounds))
                    (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) = (bounds.Column, bounds.Row, bounds.ColumnSpan, bounds.RowSpan);
                widgets.Add(widget);
            }
            widgets.AddRange(placement.Drafts.Where(item => item.Draft.Target == null).Select(item => built[item.Draft]));
            var additions = placement.Drafts.Where(item => item.Draft.IsCustom).Select(item => built[item.Draft]).ToList();
            if (additions.Count != 0) _library.Save(additions);
            _apply(widgets);
        }
        catch (FormatException error) { Error = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Error = "Couldn't save the dashboard or widget library. Check access to the data folder."; }
    }

    /// <summary>Where the included changes go, which existing widgets they move, and whether it all fits one screen.</summary>
    private sealed record Placement(IReadOnlyList<(WidgetDraft Draft, GridItem Bounds)> Drafts, IReadOnlyList<(DashboardWidget Widget, GridItem Bounds)> Moved, bool Fits, string? Explanation);

    /// <summary>
    /// Where each included, non-removed draft lands - Apply and the canvas
    /// preview both use this, so the outline shown is where the widget is
    /// saved. A new dashboard, or one Intelligence was asked to rearrange, is
    /// laid out whole by content (#766). Otherwise everything stays put (#768):
    /// a change keeps its widget's cell unless it asks to move or grow, and
    /// what it asks for wins - a widget moved or grown on request is never
    /// pushed aside by another change. Untouched widgets in the way move
    /// straight down, only as far as they must, and new widgets take the next
    /// free space on screen. Sizes are corrected to stay readable.
    /// </summary>
    private Placement Place(IReadOnlyList<DashboardWidget> current, IReadOnlyList<WidgetDraft> selected)
    {
        var canvas = Canvas;
        var adding = selected.Where(draft => !draft.Remove).ToList();
        var kept = current.Where(widget => selected.All(draft => draft.Target?.Id != widget.Id)).ToList();
        var bottom = current.Count == 0 ? 0 : current.Max(widget => widget.Row + widget.RowSpan);
        if (FirstLayout || _arrange)
        {
            // Current widgets in reading order, each replaced by its change, then the additions as proposed.
            var order = current.OrderBy(widget => widget.Row).ThenBy(widget => widget.Column)
                .Select(widget => (Widget: kept.Contains(widget) ? widget : null, Draft: adding.FirstOrDefault(draft => draft.Target?.Id == widget.Id)))
                .Where(item => item.Widget != null || item.Draft != null)
                .Concat(adding.Where(draft => draft.Target == null).Select(draft => (Widget: (DashboardWidget?)null, Draft: (WidgetDraft?)draft)))
                .ToList();
            var requests = order.Select(item => item.Draft is { } draft
                ? new LayoutRequest(draft.Model.Id, Sizing(draft), draft.Priority, draft.LayoutGroup, draft.Shape, draft.Size)
                : new LayoutRequest(item.Widget!.Id, WidgetCapability.SizingOf(item.Widget))).ToList();
            var result = DashboardLayoutEngine.Arrange(requests, canvas.Columns, canvas.Rows);
            var byId = result.Items.ToDictionary(item => item.Id);
            return new Placement(
                adding.Select(draft => (draft, byId[draft.Model.Id])).ToList(),
                kept.Where(widget => Differs(widget, byId[widget.Id])).Select(widget => (widget, byId[widget.Id])).ToList(),
                result.Fits, result.Explanation);
        }

        GridItem Bounds(WidgetDraft draft)
        {
            var sizing = Sizing(draft);
            var target = draft.Target == null ? null : current.FirstOrDefault(widget => widget.Id == draft.Target.Id) ?? draft.Target;
            var (columns, rows) = (draft.Model.ColumnSpan, draft.Model.RowSpan);

            // New or resized widgets never go below the readable minimum (#766); a change that keeps
            // a widget's size keeps it exactly, so restricting alerts to a group doesn't reshape them.
            if (target == null || draft.HasExplicitSize || draft.HasLayoutHint)
            {
                columns = Math.Max(columns, Math.Min(sizing.MinColumns, canvas.Columns));
                rows = Math.Max(rows, sizing.MinRows);
            }
            var column = draft.Column ?? target?.Column ?? 0;
            return new GridItem(draft.Model.Id, Math.Clamp(column, 0, Math.Max(0, canvas.Columns - columns)), draft.Row ?? target?.Row ?? 0, columns, rows);
        }

        static bool Asked(WidgetDraft draft) => draft.Column != null || draft.Row != null;

        // Changes first, those placed on request before the rest; a later one that collides goes below.
        var drafts = new List<(WidgetDraft Draft, GridItem Bounds)>();
        foreach (var draft in adding.Where(draft => draft.Target != null || Asked(draft)).OrderBy(draft => Asked(draft) ? 0 : 1))
        {
            var bounds = Bounds(draft);
            SettleBelow(bounds, drafts.Select(item => item.Bounds).ToList());
            drafts.Add((draft, bounds));
        }

        // Then the widgets nobody asked to change, in reading order, each only as far down as it must go.
        var placed = drafts.Select(item => item.Bounds).ToList();
        var moved = new List<(DashboardWidget, GridItem)>();
        foreach (var widget in kept.OrderBy(widget => widget.Row).ThenBy(widget => widget.Column))
        {
            var bounds = GridItem.From(widget);
            SettleBelow(bounds, placed);
            placed.Add(bounds);
            if (Differs(widget, bounds)) moved.Add((widget, bounds));
        }

        // New widgets with no place asked for take the next free space on screen.
        foreach (var draft in adding.Where(draft => draft.Target == null && !Asked(draft)))
        {
            var bounds = Bounds(draft);
            (bounds.Column, bounds.Row) = DashboardLayoutEngine.FreeSpot(placed, bounds.ColumnSpan, bounds.RowSpan, canvas.Columns);
            placed.Add(bounds);
            drafts.Add((draft, bounds));
        }

        // Keep the proposal's order for the slots and the review list.
        drafts = adding.Select(draft => drafts.First(item => item.Draft == draft)).ToList();
        var used = placed.Count == 0 ? 0 : placed.Max(item => item.Row + item.RowSpan);
        var overflows = used > canvas.Rows && used > bottom;
        return new Placement(drafts, moved, !overflows, overflows ? DashboardLayoutEngine.Overflow(placed.Count) : null);

        static bool Differs(DashboardWidget widget, GridItem bounds)
            => (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan) != (bounds.Column, bounds.Row, bounds.ColumnSpan, bounds.RowSpan);

        // Moves straight down past whatever it overlaps, no further.
        static void SettleBelow(GridItem bounds, IReadOnlyList<GridItem> fixedItems)
        {
            while (fixedItems.Where(other => DashboardGrid.Overlaps(other, bounds)).Select(other => other.Row + other.RowSpan).DefaultIfEmpty(-1).Max() is var below && below >= 0)
                bounds.Row = below;
        }
    }

    /// <summary>How big a draft should be: its kind's readable sizing, or the size it was given in cells.</summary>
    private static WidgetSizing Sizing(WidgetDraft draft)
    {
        var sizing = WidgetCapability.SizingOf(draft.Model);
        return draft.HasExplicitSize
            ? WidgetSizing.Of(sizing.MinColumns, sizing.MinRows, draft.Model.ColumnSpan, draft.Model.RowSpan)
            : sizing;
    }

    /// <summary>Called when the dashboard's widgets or the visible canvas change, so the preview follows them.</summary>
    internal void LayoutChanged()
    {
        UpdateStaleState();
        UpdateSlots();
    }

    private bool UpdateStaleState()
    {
        // A target removed while the builder is open voids Apply at once and says why, rather than failing on click.
        var stale = _disposed ? null : Stale();
        if (stale != _stale)
        {
            _stale = stale;
            OnPropertyChanged(nameof(Error));
            ApplyCommand.RaiseCanExecuteChanged();
        }
        return stale != null;
    }

    /// <summary>
    /// Rebuilds <see cref="Slots"/> from the drafts, updating existing slots by
    /// key so the canvas can grow a temporary placement into its proposed size
    /// (#771). A whole-dashboard proposal outlines additions, animates only
    /// replacements while refining, labels removals in words (#770), and marks
    /// the widgets a change moves out of its way (#768).
    /// </summary>
    private void UpdateSlots()
    {
        var wanted = new List<(string Key, ProposalSlotKind Kind, string Label, string Title, GridItem Bounds, bool Animate, bool Sample)>();
        IReadOnlyList<DashboardWidget> current = _layout.Widgets.ToList();
        string? note = null;
        // A closed builder shows nothing, even if its request finishes afterwards.
        if (_single && !_disposed)
        {
            var target = _target == null ? null : current.FirstOrDefault(widget => widget.Id == _target.Id);
            GridItem? bounds = Selected is { } draft ? Place(current, [draft]).Drafts.Single().Bounds
                : !Busy ? null
                : target != null ? GridItem.From(target)
                : Pending(current, Canvas.Columns);
            if (_target != null && target == null) bounds = null;
            var (columns, rows) = (Canvas.Columns, Canvas.Rows);
            PlacementFits = bounds is not { } fit || target != null || (fit.Row + fit.RowSpan <= rows && fit.Column + fit.ColumnSpan <= columns);
            if (bounds is { } slot && PlacementFits)
                wanted.Add(("single", target != null ? ProposalSlotKind.Replace : ProposalSlotKind.Add,
                    target != null ? $"Replaces {target.Title}" : "New widget", Selected?.Title ?? target?.Title ?? "New widget", slot, Busy, !Busy && Sample != null));
        }
        else if (HasDrafts && !_disposed)
        {
            var included = Drafts.Where(draft => draft.Included).ToList();
            foreach (var draft in included.Where(draft => draft.Remove))
                if (current.FirstOrDefault(widget => widget.Id == draft.Target!.Id) is { } removed)
                    wanted.Add((draft.Model.Id, ProposalSlotKind.Remove, "Will be removed", removed.Title, GridItem.From(removed), false, false));
            var placement = Place(current, included.Where(draft => !draft.HasIssue).ToList());
            note = placement.Explanation;
            foreach (var (draft, bounds) in placement.Drafts)
                if (draft.Target != null && current.FirstOrDefault(widget => widget.Id == draft.Target.Id) is { } moving
                    && (moving.Column, moving.Row) != (bounds.Column, bounds.Row))
                    wanted.Add(("from:" + draft.Model.Id, ProposalSlotKind.Move, $"{moving.Title} moves", moving.Title, GridItem.From(moving), false, false));
            foreach (var (widget, bounds) in placement.Moved)
                wanted.Add(("moved:" + widget.Id, ProposalSlotKind.Move, $"{widget.Title} moves here", widget.Title, bounds, false, false));
            foreach (var (draft, bounds) in placement.Drafts)
            {
                var target = draft.Target == null ? null : current.FirstOrDefault(widget => widget.Id == draft.Target.Id);
                var label = target == null ? "New widget" : $"Replaces {target.Title}"
                    + (target.Column != bounds.Column || target.Row != bounds.Row ? ", moved" : "")
                    + (target.ColumnSpan != bounds.ColumnSpan || target.RowSpan != bounds.RowSpan ? ", resized" : "");
                wanted.Add((draft.Model.Id, target == null ? ProposalSlotKind.Add : ProposalSlotKind.Replace, label, draft.Title, bounds, Busy && target != null, false));
            }
        }
        LayoutNote = note;
        for (var index = Slots.Count - 1; index >= 0; index--)
            if (wanted.All(item => item.Key != Slots[index].Key)) Slots.RemoveAt(index);
        for (var index = 0; index < wanted.Count; index++)
        {
            // Order is drawing order: markers on current widgets first, new outlines on top.
            var item = wanted[index];
            var slot = Slots.FirstOrDefault(existing => existing.Key == item.Key);
            if (slot == null) Slots.Insert(index, slot = new ProposalSlot(item.Key));
            else if (Slots.IndexOf(slot) != index) Slots.Move(Slots.IndexOf(slot), index);
            (slot.Kind, slot.Label, slot.Title, slot.Animate, slot.ShowsSample) = (item.Kind, item.Label, item.Title, item.Animate, item.Sample);
            (slot.Column, slot.Row, slot.ColumnSpan, slot.RowSpan) = (item.Bounds.Column, item.Bounds.Row, item.Bounds.ColumnSpan, item.Bounds.RowSpan);
        }
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(AnimatePreview));
        OnPropertyChanged(nameof(PreviewOnCanvas));
    }

    /// <summary>A new widget's temporary placement while Intelligence works, at the default size in the next free spot on screen.</summary>
    private static GridItem Pending(IReadOnlyList<DashboardWidget> current, int columns)
    {
        var (column, row) = DashboardLayoutEngine.FreeSpot(current.Select(GridItem.From).ToList(), DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan, columns);
        return new GridItem("pending", column, row, DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan);
    }

    public void Dispose()
    {
        _disposed = true;
        if (_intelligence is not null) _intelligence.FallbackChanged -= OnFallbackChanged;
        _activeRequest?.Cancel();
        Sample = null;
        Slots.Clear();
    }
}
