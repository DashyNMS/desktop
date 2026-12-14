using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services.Intelligence;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One builder session: a whole-dashboard request, or a single widget created,
/// replaced or edited inline (#771). Nothing reaches the dashboard until Apply;
/// <see cref="Slots"/> previews where each pending change would go (#770).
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
    private readonly IReadOnlyList<WidgetCatalogEntry> _catalog;
    private readonly Action<List<DashboardWidget>> _apply;
    private readonly Func<bool> _confirmSharing;
    private readonly Func<(int Columns, int Rows)> _capacity;
    private readonly DashboardWidget? _target;
    private bool _sharingAllowed;
    private bool _placementFits = true;
    private readonly string _original;
    private WidgetDraft? _selected;
    private DashboardWidgetViewModel? _sample;
    private bool _busy;
    private string? _error;
    private string _request = "";
    private string? _goal;
    private string? _seed;
    private string? _previewState;
    private string? _stale;
    public bool PreviewChanged { get; private set; }

    internal DashboardBuilderViewModel(string mode, DashboardWidget? target, IDashboardLayoutService layout,
        WidgetLibrary library, IDashboardIntelligence? intelligence, IReadOnlyList<WidgetCatalogEntry> catalog, IReadOnlyList<Sensor> sensors,
        Func<DashboardWidget, DashboardWidgetViewModel> preview, Action close, Action<List<DashboardWidget>> apply,
        IReadOnlyDictionary<int, SensorObservations> observations, Func<bool> confirmSharing, Func<(int Columns, int Rows)> capacity)
    {
        _target = target;
        _capacity = capacity;
        _layout = layout;
        _original = JsonSerializer.Serialize(layout.Current);
        _library = library;
        _intelligence = intelligence;
        _catalog = catalog;
        _kinds = catalog.Select(entry => entry.WidgetType).Append(CustomWidgetDefinition.Kind).ToArray();
        _sensors = sensors;
        _observations = observations;
        _preview = preview;
        _apply = apply;
        _confirmSharing = confirmSharing;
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
            else close();
        });
        DescribeCommand = new RelayCommand(() => SwitchMode(true));
        BuildCommand = new RelayCommand(() => SwitchMode(false));
        AskCommand = new AsyncRelayCommand(AskAsync);
        RefreshPreviewCommand = new RelayCommand(RefreshPreview);
        ApplyCommand = new RelayCommand(Apply, () => Drafts.Any(draft => draft.Included) && _stale == null);
        if (!CanAsk)
        {
            var model = target ?? new DashboardWidget { WidgetType = CustomWidgetDefinition.Kind, Title = "Devices" };
            SetDrafts([new WidgetDraft(model, target)], null);
        }
    }

    public string Heading { get; }
    public bool CanSwitch { get; }
    public bool CanAsk { get; private set; }
    public RelayCommand DescribeCommand { get; }
    public RelayCommand BuildCommand { get; }
    public bool FirstLayout { get; }
    public bool IsDashboard => !_single;
    public string AskText => HasDrafts ? _single ? "Refine widget" : "Refine proposal" : FirstLayout ? "Generate dashboard" : "Ask Intelligence";
    public string WorkingText => HasDrafts ? _single ? "Refining your widget…" : "Refining your proposal…" :
        _single ? _target != null ? "Redesigning this widget…" : "Designing your widget…" : FirstLayout ? "Building your dashboard…" : "Preparing changes…";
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
            UpdateSlots();
        }
    }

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

    private void SwitchMode(bool describe)
    {
        if (!CanSwitch || Busy || CanAsk == describe) return;
        CanAsk = describe;
        OnPropertyChanged(nameof(CanAsk));
        Error = null;
        if (!describe && !HasDrafts)
        {
            SetDrafts([new WidgetDraft(new DashboardWidget { WidgetType = CustomWidgetDefinition.Kind, Title = "Devices" })], null);
            _seed = _previewState;
        }
        else if (describe && _seed != null && _seed == PreviewState())
            SetDrafts([], null);
    }

    private void SetDrafts(WidgetDraft[] drafts, string? explanation)
    {
        _seed = null;
        Explanation = explanation;
        Drafts = drafts;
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
        foreach (var property in new[] { nameof(Explanation), nameof(Drafts), nameof(HasDrafts), nameof(ShowList), nameof(AskText), nameof(WorkingText), nameof(Hint), nameof(CloseText) })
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
        if (!_sharingAllowed && !_confirmSharing()) return;
        _sharingAllowed = true;
        using var operation = new CancellationTokenSource();
        _activeRequest = operation;
        Busy = true;
        try
        {
            if (_intelligence == null) throw new InvalidOperationException("Intelligence is unavailable.");
            var saved = _library.Load();
            var current = _layout.Snapshot();
            if (UpdateStaleState()) return;
            var sent = DraftsState();
            var request = Request.Trim();
            var context = DashboardProposal.Context(current, saved, _sensors, _catalog, _observations,
                _single ? Selected : null, ShowList ? Drafts : null);
            var prompt = _goal == null ? request : $"Original goal: {_goal}\nRequested revision: {request}";
            var reply = await _intelligence.AskAsync(DashboardProposal.Instructions(_single), prompt, context, operation.Token)
                .WaitAsync(operation.Token);
            if (operation.IsCancellationRequested || _disposed) return;
            // The dashboard stays usable while a single widget is built, so its target may have gone meanwhile.
            if (UpdateStaleState()) return;
            if (sent != DraftsState())
            {
                Error = "You changed the draft while Intelligence was working, so its reply was set aside. Refine again to include your changes.";
                return;
            }
            var proposal = DashboardProposal.Parse(reply, _single);
            var replacing = _target == null ? null : _layout.Widgets.FirstOrDefault(widget => widget.Id == _target.Id)
                ?? throw new FormatException(TargetRemoved);
            var targets = proposal.Changes.Select(change => change.Target).ToHashSet();
            var existing = current.Where((_, index) => !targets.Contains(index)).Select(CustomWidgetDefinition.Read).OfType<CustomWidgetDefinition>().ToHashSet();
            var changes = proposal.Changes.Select(change => change.Draft(current, saved, _sensors, _kinds, replacing))
                .Where(change => _single || change.Target != null || CustomWidgetDefinition.Read(change.Model) is not { } definition || existing.Add(definition)).ToArray();
            if (changes.Length == 0)
            {
                _goal = null;
                SetDrafts([], proposal.Changes.Length > 0 ? "These widgets are already on this dashboard." : proposal.Explanation ?? "No changes suggested.");
                return;
            }
            if (FirstLayout)
            {
                ApplyChanges(changes);
                if (!_disposed && Error is { } failure)
                {
                    SetDrafts(changes, proposal.Explanation);
                    Error = failure;
                }
                return;
            }
            _goal ??= request;
            // The box stays editable while waiting; keep a follow-up typed meanwhile.
            if (Request.Trim() == request) Request = "";
            SetDrafts(changes, proposal.Explanation);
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
        try { Sample = _preview(draft.Build(_sensors)); }
        catch (FormatException error) { Error = error.Message; }
    }

    private void Apply()
    {
        if (Busy || _disposed) return;
        ApplyChanges(Drafts);
    }

    private void ApplyChanges(IReadOnlyList<WidgetDraft> drafts)
    {
        try
        {
            if (UpdateStaleState()) return;
            var selected = drafts.Where(draft => draft.Included).ToList();
            if (selected.Count == 0) throw new FormatException("Select at least one change.");
            var current = _layout.Snapshot();
            var widgets = current.Where(widget => selected.All(draft => draft.Target?.Id != widget.Id)).ToList();
            var additions = new List<DashboardWidget>();
            foreach (var (draft, bounds) in Arrange(current, selected))
            {
                var widget = draft.Build(_sensors);
                (widget.Column, widget.Row) = (bounds.Column, bounds.Row);
                widgets.Add(widget);
                if (draft.IsCustom) additions.Add(widget);
            }
            if (additions.Count != 0) _library.Save(additions);
            _apply(widgets);
        }
        catch (FormatException error) { Error = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Error = "Couldn't save the dashboard or widget library. Check access to the data folder."; }
    }

    /// <summary>
    /// Where each included, non-removed draft lands: a replacement keeps its
    /// target's current cell unless its new size overlaps, and anything else
    /// takes the next free spot. Apply and the canvas preview both use this,
    /// so the outline shown is where the widget is saved.
    /// </summary>
    private static List<(WidgetDraft Draft, GridItem Bounds)> Arrange(IReadOnlyList<DashboardWidget> current, IReadOnlyList<WidgetDraft> selected)
    {
        var placed = current.Where(widget => selected.All(draft => draft.Target?.Id != widget.Id)).Select(GridItem.From).ToList();
        var result = new List<(WidgetDraft, GridItem)>();
        foreach (var draft in selected.Where(draft => !draft.Remove))
        {
            var columns = Math.Clamp(draft.Model.ColumnSpan, DashboardWidget.MinColumnSpan, DashboardWidget.MaxSpan);
            var rows = Math.Clamp(draft.Model.RowSpan, DashboardWidget.MinRowSpan, DashboardWidget.MaxSpan);
            var target = draft.Target == null ? null : current.FirstOrDefault(widget => widget.Id == draft.Target.Id) ?? draft.Target;
            var bounds = new GridItem(draft.Model.Id, target?.Column ?? 0, target?.Row ?? 0, columns, rows);
            if (target == null || placed.Any(other => DashboardGrid.Overlaps(other, bounds)))
            {
                var (column, row) = DashboardGrid.FindFreeSpot(placed, columns, rows);
                bounds = new GridItem(draft.Model.Id, column, row, columns, rows);
            }
            placed.Add(bounds);
            result.Add((draft, bounds));
        }
        return result;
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
    /// replacements while refining, and labels removals in words (#770).
    /// </summary>
    private void UpdateSlots()
    {
        var wanted = new List<(string Key, ProposalSlotKind Kind, string Label, string Title, GridItem Bounds, bool Animate, bool Sample)>();
        IReadOnlyList<DashboardWidget> current = _layout.Widgets.ToList();
        // A closed builder shows nothing, even if its request finishes afterwards.
        if (_single && !_disposed)
        {
            var target = _target == null ? null : current.FirstOrDefault(widget => widget.Id == _target.Id);
            GridItem? bounds = Selected is { } draft ? Arrange(current, [draft]).Single().Bounds
                : !Busy ? null
                : target != null ? GridItem.From(target)
                : Pending(current);
            if (_target != null && target == null) bounds = null;
            var (columns, rows) = _capacity();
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
            var arranged = Arrange(current, included);
            foreach (var (draft, bounds) in arranged)
                if (draft.Target != null && current.FirstOrDefault(widget => widget.Id == draft.Target.Id) is { } moving
                    && (moving.Column, moving.Row) != (bounds.Column, bounds.Row))
                    wanted.Add(("from:" + draft.Model.Id, ProposalSlotKind.Move, $"{moving.Title} moves", moving.Title, GridItem.From(moving), false, false));
            foreach (var (draft, bounds) in arranged)
            {
                var target = draft.Target == null ? null : current.FirstOrDefault(widget => widget.Id == draft.Target.Id);
                var label = target == null ? "New widget" : $"Replaces {target.Title}"
                    + (target.Column != bounds.Column || target.Row != bounds.Row ? ", moved" : "")
                    + (target.ColumnSpan != bounds.ColumnSpan || target.RowSpan != bounds.RowSpan ? ", resized" : "");
                wanted.Add((draft.Model.Id, target == null ? ProposalSlotKind.Add : ProposalSlotKind.Replace, label, draft.Title, bounds, Busy && target != null, false));
            }
        }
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

    /// <summary>A new widget's temporary placement while Intelligence works, at the default size in the next free spot.</summary>
    private static GridItem Pending(IReadOnlyList<DashboardWidget> current)
    {
        var (column, row) = DashboardGrid.FindFreeSpot(current.Select(GridItem.From), DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan);
        return new GridItem("pending", column, row, DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan);
    }

    public void Dispose()
    {
        _disposed = true;
        _activeRequest?.Cancel();
        Sample = null;
        Slots.Clear();
    }
}
