using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Backs Device Details' Inventory section (#164): the device's ENTITY-MIB
/// physical inventory - chassis, slots, power supplies, fans, modules,
/// transceivers - as LibreNMS's own Inventory tab shows it, drawn as an
/// expandable tree in a grid (<see cref="Rows"/> is just the rows currently
/// visible). Ports and sensors are hidden by default (#696): the Ports and
/// Sensors sections already list them, and on a big switch they'd bury
/// everything else.
/// </summary>
public sealed class InventorySectionViewModel : ObservableObject
{
    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ILogger _logger;
    private readonly CancellationToken _windowToken;

    private IReadOnlyList<InventoryRowViewModel> _roots = Array.Empty<InventoryRowViewModel>();
    private int _entryCount;
    private int _portCount;
    private int _sensorCount;
    private bool _hasLoaded;
    private bool _isLoading;
    private string? _errorMessage;
    private string _searchText = string.Empty;
    private bool _hidePorts = true;
    private bool _hideSensors = true;
    private InventoryRowViewModel? _selectedRow;

    public InventorySectionViewModel(int deviceId, ILibreNmsClient client, ILogger logger, CancellationToken windowToken)
    {
        _deviceId = deviceId;
        _client = client;
        _logger = logger;
        _windowToken = windowToken;

        Rows = new BatchObservableCollection<InventoryRowViewModel>();
        ToggleCommand = new RelayCommand(p => Toggle(p as InventoryRowViewModel));
        ExpandAllCommand = new RelayCommand(() => SetAllExpanded(true), () => HasInventory);
        CollapseAllCommand = new RelayCommand(() => SetAllExpanded(false), () => HasInventory);
        CopySerialCommand = new RelayCommand(
            p => CopyText((p as InventoryRowViewModel ?? SelectedRow)?.Serial),
            p => !string.IsNullOrEmpty((p as InventoryRowViewModel ?? SelectedRow)?.Serial));
    }

    /// <summary>The rows currently showing - expanded branches only, or everything matching a search.</summary>
    public BatchObservableCollection<InventoryRowViewModel> Rows { get; }

    public RelayCommand ToggleCommand { get; }

    public RelayCommand ExpandAllCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    public RelayCommand CopySerialCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseStateChanged();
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
                RaiseStateChanged();
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool HasInventory => _entryCount > 0;

    /// <summary>
    /// The nav item shows while loading and once there's something to show -
    /// most devices without SNMP (and many small ones with it) have no
    /// inventory at all, and a tab that only ever says so isn't worth having.
    /// A failure keeps it, so the error can be seen.
    /// </summary>
    public bool ShowNav => !_hasLoaded || HasInventory || HasError;

    public bool ShowEmptyMessage => _hasLoaded && !IsLoading && !HasError && Rows.Count == 0;

    public string EmptyMessageText => HasInventory
        ? (string.IsNullOrWhiteSpace(SearchText) ? $"Everything here is hidden. Turn off {HidingText} to see it."
            : HidingText.Length > 0 ? $"Nothing shown matches your search. Turn off {HidingText} to search those too."
            : "Nothing in the inventory matches your search.")
        : "LibreNMS has no physical inventory for this device.";

    /// <summary>The switches that are holding entries back, as the page names them; empty when none are.</summary>
    private string HidingText => (HidePorts && HasPorts, HideSensors && HasSensors) switch
    {
        (true, true) => "Hide ports or Hide sensors",
        (true, false) => "Hide ports",
        (false, true) => "Hide sensors",
        _ => string.Empty,
    };

    /// <summary>"53 entries · 31 ports · 5 fans · 2 power supplies": every entry, hidden or not, so the kinds add up to the total.</summary>
    public string SummaryText { get; private set; } = string.Empty;

    /// <summary>Ports are listed by the Ports section already - hidden by default.</summary>
    public bool HidePorts
    {
        get => _hidePorts;
        set
        {
            if (SetProperty(ref _hidePorts, value))
            {
                RebuildRows();
            }
        }
    }

    public bool HasPorts => _portCount > 0;

    /// <summary>Sensors have a section too, with their readings, and are often most of the tree (#696) - hidden by default.</summary>
    public bool HideSensors
    {
        get => _hideSensors;
        set
        {
            if (SetProperty(ref _hideSensors, value))
            {
                RebuildRows();
            }
        }
    }

    public bool HasSensors => _sensorCount > 0;

    /// <summary>Filters the tree to matching entries and the path down to them.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                RebuildRows();
            }
        }
    }

    public InventoryRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedRow));
                CopySerialCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedRow => _selectedRow is not null;

    public async Task LoadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var entries = await _client.Devices.GetInventoryAsync(_deviceId, _windowToken).ConfigureAwait(true);
            Show(entries);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load inventory for device {DeviceId}", _deviceId);
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            _hasLoaded = true;
            IsLoading = false;
        }

        RebuildRows();
    }

    internal void Show(IReadOnlyList<InventoryEntry> entries)
    {
        // Keep what was expanded across a refresh, by entity index.
        var collapsed = _roots.SelectMany(r => r.DescendantsAndSelf()).Where(r => !r.IsExpanded).Select(r => r.Index).ToHashSet();
        _roots = InventoryTree.Build(entries).Select(n => new InventoryRowViewModel(n, collapsed)).ToList();

        _entryCount = entries.Count;
        _portCount = entries.Count(e => e.IsPort);
        _sensorCount = _roots.SelectMany(r => r.DescendantsAndSelf()).Count(r => r.IsSensor);
        SummaryText = Summarise(entries);
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(HasPorts));
        OnPropertyChanged(nameof(HasSensors));
        RebuildRows();
    }

    /// <summary>
    /// Whether a switch hides this row. A sensor holding something else stays,
    /// so hiding sensors never takes other hardware with it.
    /// </summary>
    private bool IsHidden(InventoryRowViewModel row) =>
        (row.IsPort && HidePorts) || (row.IsSensor && HideSensors && row.Children.All(IsHidden));

    private void Toggle(InventoryRowViewModel? row)
    {
        if (row is null || !row.HasChildren)
        {
            return;
        }

        row.IsExpanded = !row.IsExpanded;
        RebuildRows();
    }

    private void SetAllExpanded(bool expanded)
    {
        foreach (var row in _roots.SelectMany(r => r.DescendantsAndSelf()))
        {
            row.IsExpanded = expanded;
        }

        RebuildRows();
    }

    /// <summary>
    /// Works out which rows show: without a search, every child of an
    /// expanded row; with one, every matching row plus the rows it sits
    /// inside, so a match is never shown without where it is.
    /// </summary>
    private void RebuildRows()
    {
        var term = SearchText.Trim();
        var searching = term.Length > 0;
        var visible = new List<InventoryRowViewModel>();

        foreach (var root in _roots)
        {
            Walk(root);
        }

        var selected = SelectedRow;
        using (Rows.BeginBatch())
        {
            Rows.Clear();
            foreach (var row in visible)
            {
                row.HasVisibleChildren = row.Children.Any(c => !IsHidden(c));
                Rows.Add(row);
            }
        }

        SelectedRow = selected is not null && Rows.Contains(selected) ? selected : null;
        RaiseStateChanged();

        // Returns whether this row (or anything under it) is shown.
        bool Walk(InventoryRowViewModel row)
        {
            if (IsHidden(row))
            {
                return false;
            }

            var index = visible.Count;
            visible.Add(row);

            var anyChildShown = false;
            foreach (var child in row.Children)
            {
                if (searching || row.IsExpanded)
                {
                    anyChildShown |= Walk(child);
                }
            }

            if (searching && !anyChildShown && !row.Matches(term))
            {
                visible.RemoveAt(index);
                return false;
            }

            return true;
        }
    }

    private static string Summarise(IReadOnlyList<InventoryEntry> entries)
    {
        if (entries.Count == 0)
        {
            return string.Empty;
        }

        var counts = entries
            .GroupBy(e => e.Class ?? "other", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Count()} {InventoryRowViewModel.CountLabel(g.Key, g.Count())}");

        var noun = entries.Count == 1 ? "entry" : "entries";
        return $"{entries.Count} {noun} · {string.Join(" · ", counts)}";
    }

    private static void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        UiPlatform.Clipboard.SetText(text);
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(HasInventory));
        OnPropertyChanged(nameof(ShowNav));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        OnPropertyChanged(nameof(EmptyMessageText));
        ExpandAllCommand.RaiseCanExecuteChanged();
        CollapseAllCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One row of the inventory tree - see <see cref="InventorySectionViewModel"/>.</summary>
public sealed class InventoryRowViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _hasVisibleChildren;

    public InventoryRowViewModel(InventoryNode node, IReadOnlySet<long> collapsed)
    {
        var e = node.Entry;
        Entry = e;
        Depth = node.Depth;
        Children = node.Children.Select(c => new InventoryRowViewModel(c, collapsed)).ToList();
        _isExpanded = !collapsed.Contains(e.Index);

        Fields = new (string Label, string? Value)[]
            {
                ("Name", e.Name),
                ("Description", e.Description),
                ("Type", ClassLabel(e.Class, plural: false)),
                ("Model", e.Model),
                ("Manufacturer", e.Manufacturer),
                ("Serial number", e.Serial),
                ("Hardware revision", e.HardwareRev),
                ("Firmware revision", e.FirmwareRev),
                ("Software revision", e.SoftwareRev),
                ("Asset ID", e.AssetId),
                ("Alias", e.Alias),
                ("Field replaceable", e.IsFieldReplaceable ? "Yes" : "No"),
                ("Manufactured", e.ManufactureDate),
                ("Vendor type", e.VendorType),
                ("Interface index", e.IfIndex?.ToString(CultureInfo.InvariantCulture)),
                ("Entity index", e.Index.ToString(CultureInfo.InvariantCulture)),
            }
            .Where(f => !string.IsNullOrWhiteSpace(f.Value))
            .Select(f => new InventoryFieldViewModel(f.Label, f.Value!.Trim()))
            .ToList();
    }

    public InventoryEntry Entry { get; }

    public long Index => Entry.Index;

    public int Depth { get; }

    public IReadOnlyList<InventoryRowViewModel> Children { get; }

    /// <summary>Indents the name by depth - the tree drawn in a grid.</summary>
    public string Indent => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Depth * 18},0,0,0");

    public bool IsPort => Entry.IsPort;

    public bool IsSensor => string.Equals(Entry.Class?.Trim(), "sensor", StringComparison.OrdinalIgnoreCase);

    public bool HasChildren => Children.Count > 0;

    /// <summary>Whether the expand arrow shows - hidden children don't count.</summary>
    public bool HasVisibleChildren
    {
        get => _hasVisibleChildren;
        set => SetProperty(ref _hasVisibleChildren, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ToggleName));
            }
        }
    }

    /// <summary>What the arrow does, for a screen reader.</summary>
    public string ToggleName => IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";

    public string Name => Entry.DisplayName;

    /// <summary>The description, when it adds something the name doesn't.</summary>
    public string? Description => string.IsNullOrWhiteSpace(Entry.Description)
        || string.Equals(Entry.Description.Trim(), Name, StringComparison.OrdinalIgnoreCase)
            ? null
            : Entry.Description.Trim();

    public string TypeText => ClassLabel(Entry.Class, plural: false);

    public string Model => Blank(Entry.Model);

    public string? Serial => string.IsNullOrWhiteSpace(Entry.Serial) ? null : Entry.Serial.Trim();

    public string SerialText => Blank(Entry.Serial);

    public string CopySerialName => $"Copy serial number of {Name}";

    public bool HasSerial => Serial is not null;

    /// <summary>Firmware revision, or software if there's no firmware one.</summary>
    public string FirmwareText => Blank(!string.IsNullOrWhiteSpace(Entry.FirmwareRev) ? Entry.FirmwareRev : Entry.SoftwareRev);

    public bool IsFieldReplaceable => Entry.IsFieldReplaceable;

    public IReadOnlyList<InventoryFieldViewModel> Fields { get; }

    public IEnumerable<InventoryRowViewModel> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children)
        {
            foreach (var row in child.DescendantsAndSelf())
            {
                yield return row;
            }
        }
    }

    public bool Matches(string term) =>
        Contains(Entry.Name, term) || Contains(Entry.Description, term) || Contains(Entry.Model, term)
        || Contains(Entry.Serial, term) || Contains(Entry.Class, term) || Contains(TypeText, term)
        || Contains(Entry.Manufacturer, term) || Contains(Entry.FirmwareRev, term)
        || Contains(Entry.SoftwareRev, term) || Contains(Entry.AssetId, term);

    /// <summary>A kind of entry after its count: "fans", but "CPU" keeps its capitals.</summary>
    public static string CountLabel(string? cls, int count)
    {
        var label = ClassLabel(cls, plural: count != 1);
        return label.StartsWith("CPU", StringComparison.Ordinal) ? label : label.ToLowerInvariant();
    }

    /// <summary>ENTITY-MIB's class names, as words: "powerSupply" is "Power supply".</summary>
    public static string ClassLabel(string? cls, bool plural)
    {
        var singular = cls?.Trim().ToLowerInvariant() switch
        {
            "chassis" => "Chassis",
            "backplane" => "Backplane",
            "container" => "Slot",
            "powersupply" => "Power supply",
            "fan" => "Fan",
            "sensor" => "Sensor",
            "module" => "Module",
            "port" => "Port",
            "stack" => "Stack",
            "cpu" => "CPU",
            "energyobject" => "Energy object",
            "battery" => "Battery",
            "storagedrive" => "Storage drive",
            null or "" => "Other",
            _ => char.ToUpperInvariant(cls.Trim()[0]) + cls.Trim()[1..],
        };

        if (!plural)
        {
            return singular;
        }

        return singular switch
        {
            "Chassis" => "Chassis",
            "Power supply" => "Power supplies",
            "Battery" => "Batteries",
            "Other" or "Unknown" => singular,
            _ => singular + "s",
        };
    }

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "–" : value.Trim();
}

public sealed record InventoryFieldViewModel(string Label, string Value);
