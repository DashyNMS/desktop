using System;
using System.Collections.Generic;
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
    private bool _sharingAllowed;
    private readonly string _original;
    private WidgetDraft? _selected;
    private DashboardWidgetViewModel? _sample;
    private bool _busy;
    private string? _error;
    private string _request = "";
    private string? _goal;
    private string? _seed;
    private string? _previewState;
    public bool PreviewChanged { get; private set; }

    internal DashboardBuilderViewModel(string mode, DashboardWidget? target, IDashboardLayoutService layout,
        WidgetLibrary library, IDashboardIntelligence? intelligence, IReadOnlyList<WidgetCatalogEntry> catalog, IReadOnlyList<Sensor> sensors,
        Func<DashboardWidget, DashboardWidgetViewModel> preview, Action close, Action<List<DashboardWidget>> apply,
        IReadOnlyDictionary<int, SensorObservations> observations, Func<bool> confirmSharing)
    {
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
        CanSwitch = mode == "widget" && intelligence != null;
        CanAsk = !_single || CanSwitch;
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
        ApplyCommand = new RelayCommand(Apply, () => Drafts.Any(draft => draft.Included));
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
        _single ? "Designing your widget…" : FirstLayout ? "Building your dashboard…" : "Preparing changes…";
    public string Hint => HasDrafts ? "What would you like to change?" : _single ? "What should the widget show?" : "What should this dashboard show? Ask for changes or check for gaps.";
    public string Request { get => _request; set => SetProperty(ref _request, value); }
    public string? Explanation { get; private set; }
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
    public bool Busy { get => _busy; private set => SetProperty(ref _busy, value); }
    public IReadOnlyList<WidgetDraft> Drafts { get; private set; } = [];
    public bool HasDrafts => Drafts.Count != 0;
    public bool ShowList => !_single && HasDrafts;
    public string ConfirmText => !_single ? "Apply selected changes" : Selected?.Target != null ? "Save changes" : "Add widget";
    public WidgetDraft? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) RefreshPreview(); }
    }
    public DashboardWidgetViewModel? Sample
    {
        get => _sample;
        private set { (_sample as IDisposable)?.Dispose(); SetProperty(ref _sample, value); }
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
            };
        }
        ApplyCommand.RaiseCanExecuteChanged();
        foreach (var property in new[] { nameof(Explanation), nameof(Drafts), nameof(HasDrafts), nameof(ShowList), nameof(AskText), nameof(WorkingText), nameof(Hint) })
            OnPropertyChanged(property);
        Selected = drafts.FirstOrDefault();
        OnPropertyChanged(nameof(ConfirmText));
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
            if (_original != JsonSerializer.Serialize(_layout.Current))
                throw new FormatException("This dashboard changed. Close the preview and start again.");
            var request = Request.Trim();
            var context = DashboardProposal.Context(current, saved, _sensors, _catalog, _observations,
                _single ? Selected : null, ShowList ? Drafts : null);
            var prompt = _goal == null ? request : $"Original goal: {_goal}\nRequested revision: {request}";
            var reply = await _intelligence.AskAsync(DashboardProposal.Instructions(_single), prompt, context, operation.Token)
                .WaitAsync(operation.Token);
            if (operation.IsCancellationRequested) return;
            var proposal = DashboardProposal.Parse(reply, _single);
            var targets = proposal.Changes.Select(change => change.Target).ToHashSet();
            var existing = current.Where((_, index) => !targets.Contains(index)).Select(CustomWidgetDefinition.Read).OfType<CustomWidgetDefinition>().ToHashSet();
            var changes = proposal.Changes.Select(change => change.Draft(current, saved, _sensors, _kinds))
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
            Request = "";
            SetDrafts(changes, proposal.Explanation);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (OperationCanceledException) { Error = "Request cancelled."; }
        catch (JsonException) { Error = "Intelligence returned an unreadable proposal. Try again."; }
        catch (Exception error) when (error is FormatException or InvalidOperationException) { Error = error.Message; }
        catch (Exception) { Error = "Couldn't get a proposal. Check your connection and Intelligence settings."; }
        finally { _activeRequest = null; Busy = false; }
    }

    private string? PreviewState() => Selected is not { } draft ? null : JsonSerializer.Serialize(new
    {
        draft.Model, draft.Title, draft.Source, draft.Visual, draft.Field, draft.Operator, draft.Value,
        draft.SensorClass, draft.Devices, draft.Group, draft.Location, draft.Limit, draft.SensorIds, draft.Range, draft.DeviceId
    });

    public void CheckPreview()
    {
        var changed = _previewState != PreviewState();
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
            if (_original != JsonSerializer.Serialize(_layout.Current))
                throw new FormatException("This dashboard changed. Close the preview and start again.");
            var selected = drafts.Where(draft => draft.Included).ToList();
            if (selected.Count == 0) throw new FormatException("Select at least one change.");
            var widgets = _layout.Snapshot().Where(widget => selected.All(draft => draft.Target?.Id != widget.Id)).ToList();
            var additions = new List<DashboardWidget>();
            foreach (var draft in selected.Where(draft => !draft.Remove))
            {
                var widget = draft.Build(_sensors);
                var placed = widgets.Select(GridItem.From).ToList();
                if (draft.Target is { } target) (widget.Column, widget.Row) = (target.Column, target.Row);
                if (draft.Target == null || placed.Any(other => DashboardGrid.Overlaps(other, GridItem.From(widget))))
                    (widget.Column, widget.Row) = DashboardGrid.FindFreeSpot(placed, widget.ColumnSpan, widget.RowSpan);
                widgets.Add(widget);
                if (draft.IsCustom) additions.Add(widget);
            }
            if (additions.Count != 0) _library.Save(additions);
            _apply(widgets);
        }
        catch (FormatException error) { Error = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Error = "Couldn't save the dashboard or widget library. Check access to the data folder."; }
    }

    public void Dispose()
    {
        _disposed = true;
        _activeRequest?.Cancel();
        Sample = null;
    }
}
