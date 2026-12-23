using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>A choice in the node editor's Device picker - null id for "no device".</summary>
public sealed record MapDeviceOption(int? DeviceId, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// A choice in the link editor's Port picker - null id for "no port" (a plain
/// line). <paramref name="End"/> is the node, 1 or 2, whose device the port is
/// on, or 0 when it's on neither (#786).
/// </summary>
public sealed record MapPortOption(int? PortId, string Label, int End = 0)
{
    public override string ToString() => Label;
}

/// <summary>A choice in the node editor's "Links to map" picker.</summary>
public sealed record MapLinkOption(string? MapId, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A choice in the link editor's From and To pickers (#786).</summary>
public sealed record MapEndOption(string NodeId, string Name)
{
    public override string ToString() => Name;
}

public sealed record MapChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The status-colouring choice shared by the node and map editors (#783).</summary>
public static class MapColouringChoices
{
    public static IReadOnlyList<MapChoice> All { get; } = new[]
    {
        new MapChoice(nameof(CustomMapNodeColouring.Status), "Live status"),
        new MapChoice(nameof(CustomMapNodeColouring.Custom), "Own colours"),
    };

    public static MapChoice For(CustomMapNodeColouring colouring) => All.First(c => c.Value == colouring.ToString());

    public static CustomMapNodeColouring? Parse(MapChoice? choice) =>
        choice is not null && Enum.TryParse<CustomMapNodeColouring>(choice.Value, out var colouring) ? colouring : null;
}

/// <summary>What a node or link editor is editing, which decides the settings it shows.</summary>
public enum MapEditorScope
{
    /// <summary>One node or link: everything about it.</summary>
    One,

    /// <summary>Several nodes at once (#786): only what they can share.</summary>
    Several,

    /// <summary>How new nodes or links on this map start out (#786): only their look.</summary>
    Defaults,
}

/// <summary>
/// Edits a node of the map being edited, several at once, or the look new
/// ones start with (#786). Every setter writes straight into the working
/// copy's nodes and calls back so the canvas redraws and the map is marked
/// unsaved. Where several nodes differ, a setting reads as null or empty (the
/// view says "Mixed") and is left alone until it's changed.
/// </summary>
public sealed class CustomMapNodeEditor : ObservableObject
{
    public static IReadOnlyList<MapChoice> Icons => CustomMapIcons.All;

    public static IReadOnlyList<MapChoice> Styles { get; } =
        CustomMapNodeStyles.All.Select(s => new MapChoice(s.Value, s.Label)).ToList();

    private readonly CustomMapNode _defaults;
    private readonly Action _changed;

    /// <param name="defaults">What the colour reset buttons go back to.</param>
    public CustomMapNodeEditor(
        IReadOnlyList<CustomMapNode> nodes,
        MapEditorScope scope,
        CustomMapNode defaults,
        IReadOnlyList<MapDeviceOption> devices,
        IReadOnlyList<MapLinkOption> maps,
        Action changed)
    {
        Nodes = nodes;
        Scope = scope;
        _defaults = defaults;
        Devices = devices;
        Maps = maps;
        _changed = changed;
    }

    public IReadOnlyList<CustomMapNode> Nodes { get; }

    /// <summary>The node being edited, or the first of several.</summary>
    public CustomMapNode Node => Nodes[0];

    public MapEditorScope Scope { get; }

    public bool IsOne => Scope == MapEditorScope.One;

    public bool IsSeveral => Scope == MapEditorScope.Several;

    public bool IsDefaults => Scope == MapEditorScope.Defaults;

    public string Heading => Scope switch
    {
        MapEditorScope.Several => $"{Nodes.Count} nodes selected",
        MapEditorScope.Defaults => "Node defaults",
        _ => "Node",
    };

    public string? Note => Scope switch
    {
        MapEditorScope.Several => "Changes apply to all of them.",
        MapEditorScope.Defaults => "How new nodes on this map start out. Nodes already on it don't change.",
        _ => null,
    };

    /// <summary>What an empty box means: the selected nodes don't agree.</summary>
    public string? MixedText => IsSeveral ? "Mixed" : null;

    public string DeleteText => $"Delete {Nodes.Count} nodes";

    public IReadOnlyList<MapDeviceOption> Devices { get; }

    public IReadOnlyList<MapLinkOption> Maps { get; }

    public string Label
    {
        get => Node.Label;
        set => Set(value ?? string.Empty, n => n.Label, (n, v) => n.Label = v);
    }

    public MapDeviceOption? Device
    {
        get => Devices.FirstOrDefault(d => d.DeviceId == Node.DeviceId) ?? Devices.FirstOrDefault();
        set
        {
            if (value is null || value.DeviceId == Node.DeviceId)
            {
                return;
            }

            // Picking a device for an unlabelled node names it after the device.
            if (string.IsNullOrWhiteSpace(Node.Label) && value.DeviceId is not null)
            {
                Node.Label = value.Name;
                OnPropertyChanged(nameof(Label));
            }

            Node.DeviceId = value.DeviceId;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStatus));
            _changed();
        }
    }

    public MapLinkOption? LinkedMap
    {
        get => Maps.FirstOrDefault(m => m.MapId == Node.LinkedMapId) ?? Maps.FirstOrDefault();
        set
        {
            if (value is null || value.MapId == Node.LinkedMapId)
            {
                return;
            }

            Node.LinkedMapId = value.MapId;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStatus));
            _changed();
        }
    }

    public MapChoice? Style
    {
        get => Shared(n => n.Style) is { } style ? Styles.FirstOrDefault(s => s.Value == style) ?? Styles[0] : null;
        set
        {
            if (value is not null)
            {
                Set(value.Value, n => n.Style, (n, v) => n.Style = v);
                OnPropertyChanged(nameof(IsIconStyle));
                OnPropertyChanged(nameof(IsImageStyle));
            }
        }
    }

    public bool IsIconStyle => Nodes.All(n => n.Style == CustomMapNodeStyles.Icon);

    /// <summary>Linked to a device or a map, so it can show live status.</summary>
    public bool HasStatus => IsDefaults || Nodes.Any(n => n.DeviceId is not null || n.LinkedMapId is not null);

    public bool IsImageStyle => Nodes.All(n => CustomMapNodeStyles.UsesImage(n.Style));

    public static IReadOnlyList<MapChoice> Colourings => MapColouringChoices.All;

    /// <summary>
    /// Live status or the node's own colours (#783). Only a node linked to a
    /// device or another map has a status, so for others it's a note rather
    /// than a choice that does nothing.
    /// </summary>
    public MapChoice? Colouring
    {
        get => Nodes.All(n => n.Colouring == Node.Colouring) ? MapColouringChoices.For(Node.Colouring) : null;
        set
        {
            if (MapColouringChoices.Parse(value) is { } colouring)
            {
                Set(colouring, n => n.Colouring, (n, v) => n.Colouring = v);
            }
        }
    }

    public MapChoice? Icon
    {
        get => Shared(n => CustomMapIcons.Resolve(n.Icon)) is { } icon ? CustomMapIcons.Choice(icon) : null;
        set
        {
            // Compared as drawn, so opening an older map's node doesn't rewrite the code it holds.
            if (value is not null)
            {
                Set(value.Value, n => CustomMapIcons.Resolve(n.Icon), (n, v) => n.Icon = v);
            }
        }
    }

    public string Size
    {
        get => Number(n => n.Size);
        set => SetNumber(value, 5, 200, n => n.Size, (n, v) => n.Size = v);
    }

    public string BorderWidth
    {
        get => Number(n => n.BorderWidth);
        set => SetNumber(value, 0, 20, n => n.BorderWidth, (n, v) => n.BorderWidth = v);
    }

    public string TextFace
    {
        get => Shared(n => n.TextFace) ?? string.Empty;
        set
        {
            // Emptied where they differ says nothing, rather than resetting them all.
            if (!string.IsNullOrWhiteSpace(value) || Shared(n => n.TextFace) is not null)
            {
                Set(string.IsNullOrWhiteSpace(value) ? "arial" : value.Trim(), n => n.TextFace, (n, v) => n.TextFace = v);
            }
        }
    }

    public string TextSize
    {
        get => Number(n => n.TextSize);
        set => SetNumber(value, 4, 100, n => n.TextSize, (n, v) => n.TextSize = v);
    }

    public string TextColour
    {
        get => Shared(n => n.TextColour) ?? string.Empty;
        set => SetColour(value, n => n.TextColour, (n, v) => n.TextColour = v);
    }

    public string BackgroundColour
    {
        get => Shared(n => n.BackgroundColour) ?? string.Empty;
        set => SetColour(value, n => n.BackgroundColour, (n, v) => n.BackgroundColour = v);
    }

    public string BorderColour
    {
        get => Shared(n => n.BorderColour) ?? string.Empty;
        set => SetColour(value, n => n.BorderColour, (n, v) => n.BorderColour = v);
    }

    public string DefaultTextColour => _defaults.TextColour;

    public string DefaultBackgroundColour => _defaults.BackgroundColour;

    public string DefaultBorderColour => _defaults.BorderColour;

    /// <summary>The value every node has, or null where they differ.</summary>
    private string? Shared(Func<CustomMapNode, string> read)
    {
        var first = read(Node);
        return Nodes.All(n => read(n) == first) ? first : null;
    }

    private string Number(Func<CustomMapNode, int> read) =>
        Nodes.All(n => read(n) == read(Node)) ? read(Node).ToString(CultureInfo.CurrentCulture) : string.Empty;

    private void Set<T>(T value, Func<CustomMapNode, T> read, Action<CustomMapNode, T> write, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        var differ = Nodes.Where(n => !EqualityComparer<T>.Default.Equals(read(n), value)).ToList();
        if (differ.Count == 0)
        {
            return;
        }

        foreach (var node in differ)
        {
            write(node, value);
        }

        OnPropertyChanged(name);
        _changed();
    }

    private void SetNumber(string? value, int min, int max, Func<CustomMapNode, int> read, Action<CustomMapNode, int> write, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (MapNumbers.TryRead(value, min, max) is { } number)
        {
            Set(number, read, write, name);
        }
    }

    /// <summary>Colours are only taken once they're a complete "#RRGGBB" - half-typed values are ignored rather than applied.</summary>
    private void SetColour(string? value, Func<CustomMapNode, string> read, Action<CustomMapNode, string> write, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (CustomMapColours.TryNormalise(value) is { } colour)
        {
            Set(colour, read, write, name);
        }
    }
}

/// <summary>
/// Whole numbers typed into the map editor. One out of range is ignored
/// rather than pulled into it, so typing "25" doesn't turn into the smallest
/// size at the "2".
/// </summary>
internal static class MapNumbers
{
    public static int? TryRead(string? value, int min, int max) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) && number >= min && number <= max ? number : null;
}

/// <summary>One bend of the link being edited (#757): its place, typed exactly, and its remove button.</summary>
public sealed class MapBendEditor : ObservableObject
{
    private readonly CustomMapEdgeEditor _owner;

    public MapBendEditor(CustomMapEdgeEditor owner, int index)
    {
        _owner = owner;
        Index = index;
        RemoveCommand = new RelayCommand(() => _owner.RemoveBend(Index));
    }

    public int Index { get; }

    public string Name => $"Bend {Index + 1}";

    public string XName => $"{Name} across";

    public string YName => $"{Name} down";

    public string RemoveName => $"Remove {Name.ToLowerInvariant()}";

    public string X
    {
        get => Read(_owner.Edge.Waypoints[Index].X);
        set => Move(value, _owner.Edge.Waypoints[Index].Y.ToString(CultureInfo.CurrentCulture));
    }

    public string Y
    {
        get => Read(_owner.Edge.Waypoints[Index].Y);
        set => Move(_owner.Edge.Waypoints[Index].X.ToString(CultureInfo.CurrentCulture), value);
    }

    public RelayCommand RemoveCommand { get; }

    /// <summary>The bend was dragged or nudged on the map.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(X));
        OnPropertyChanged(nameof(Y));
    }

    private static string Read(double value) => Math.Round(value).ToString(CultureInfo.CurrentCulture);

    private void Move(string? x, string? y)
    {
        // Generous: a bend may sit a little off the map, but not lost far beyond it.
        const double Furthest = 40000;
        if (double.TryParse(x, NumberStyles.Float, CultureInfo.CurrentCulture, out var newX) && Math.Abs(newX) <= Furthest
            && double.TryParse(y, NumberStyles.Float, CultureInfo.CurrentCulture, out var newY) && Math.Abs(newY) <= Furthest)
        {
            _owner.MoveBend(Index, newX, newY);
        }
    }
}

/// <summary>Edits one link of the map being edited, or the look new ones start with (#786).</summary>
public sealed class CustomMapEdgeEditor : ObservableObject
{
    public static IReadOnlyList<MapChoice> LineStyles { get; } = new[]
    {
        new MapChoice(nameof(CustomMapLineStyle.Solid), "Solid"),
        new MapChoice(nameof(CustomMapLineStyle.Dashed), "Dashed"),
        new MapChoice(nameof(CustomMapLineStyle.Dotted), "Dotted"),
    };

    /// <summary>Where the label sits on the link (#166) - LibreNMS's text alignment.</summary>
    public static IReadOnlyList<MapChoice> TextAligns { get; } = new[]
    {
        new MapChoice(nameof(CustomMapTextAlign.Horizontal), "Level"),
        new MapChoice(nameof(CustomMapTextAlign.Top), "Along the line, above"),
        new MapChoice(nameof(CustomMapTextAlign.Middle), "Along the line, on it"),
        new MapChoice(nameof(CustomMapTextAlign.Bottom), "Along the line, below"),
    };

    private readonly CustomMapDocument _map;
    private readonly CustomMapEdge _defaults;
    private readonly Action _changed;
    private IReadOnlyList<MapPortOption> _ports = [];
    private MapDeviceOption? _portDevice;

    /// <param name="defaults">What the colour reset button goes back to.</param>
    /// <param name="portDevices">"Either end of the link" (null id), then every device.</param>
    public CustomMapEdgeEditor(
        CustomMapDocument map,
        CustomMapEdge edge,
        MapEditorScope scope,
        CustomMapEdge defaults,
        IReadOnlyList<MapDeviceOption> portDevices,
        Action changed)
    {
        _map = map;
        Edge = edge;
        Scope = scope;
        _defaults = defaults;
        PortDevices = portDevices;
        _portDevice = portDevices.FirstOrDefault();
        _changed = changed;

        Ends = map.Nodes.Select(n => new MapEndOption(n.Id, NameOf(n))).ToList();
        Arrows =
        [
            new MapChoice(nameof(CustomMapArrows.MapDefault), map.ReverseArrows ? "Same as the map (out)" : "Same as the map (in)"),
            new MapChoice(nameof(CustomMapArrows.Inwards), "In to the middle"),
            new MapChoice(nameof(CustomMapArrows.Outwards), "Out to the ends"),
            new MapChoice(nameof(CustomMapArrows.None), "No arrows"),
        ];
        AddBendCommand = new RelayCommand(AddBend);
        ResetRouteCommand = new RelayCommand(ResetRoute);
        RecentreCommand = new RelayCommand(Recentre, () => Edge.Waypoints.Count == 0);
        SwapEndsCommand = new RelayCommand(SwapEnds);
        RebuildBends();
    }

    public CustomMapEdge Edge { get; }

    public MapEditorScope Scope { get; }

    public bool IsOne => Scope == MapEditorScope.One;

    public string Heading => IsOne ? "Link" : "Link defaults";

    public string? Note => IsOne ? null : "How new links on this map start out. Links already on it don't change.";

    // ------------------------------------------------------------------- ends (#786)

    public IReadOnlyList<MapEndOption> Ends { get; }

    public MapEndOption? From
    {
        get => Ends.FirstOrDefault(e => e.NodeId == Edge.Node1Id);
        set => SetEnd(value, first: true);
    }

    public MapEndOption? To
    {
        get => Ends.FirstOrDefault(e => e.NodeId == Edge.Node2Id);
        set => SetEnd(value, first: false);
    }

    public RelayCommand SwapEndsCommand { get; }

    /// <summary>An end changed, so the ports on offer may have too.</summary>
    public event EventHandler? PortsNeeded;

    private void SetEnd(MapEndOption? end, bool first)
    {
        if (end is null || end.NodeId == (first ? Edge.Node1Id : Edge.Node2Id))
        {
            return;
        }

        // A link can't join a node to itself: picking the other end's node turns the link round.
        if (end.NodeId == (first ? Edge.Node2Id : Edge.Node1Id))
        {
            SwapEnds();
            return;
        }

        if (first)
        {
            Edge.Node1Id = end.NodeId;
        }
        else
        {
            Edge.Node2Id = end.NodeId;
        }

        CustomMapRoutes.Place(_map, Edge);

        // The port stays, but if its device is now on the other end its traffic reads the other way.
        var before = PortEnd;
        EndsChanged();
        if (PortEnd is > 0 and var after && after != before)
        {
            Edge.Reverse = after == 2;
            OnPropertyChanged(nameof(Reverse));
        }

        // Which device it's on may not be known until the new end's ports have loaded.
        if (Edge.PortId is not null && PortEnd == 0)
        {
            _movedTo.Add(end.NodeId);
        }
        else
        {
            _movedTo.Clear();
        }

        _changed();
    }

    /// <summary>The nodes ends moved to before the port's device was known; its direction is settled once the ports arrive.</summary>
    private readonly HashSet<string> _movedTo = [];

    private int PortEnd => _ports.FirstOrDefault(p => p.PortId is not null && p.PortId == Edge.PortId)?.End ?? 0;

    /// <summary>Turns the link round without changing what it shows: its bends and its traffic direction turn with it.</summary>
    private void SwapEnds()
    {
        (Edge.Node1Id, Edge.Node2Id) = (Edge.Node2Id, Edge.Node1Id);
        Edge.Waypoints.Reverse();
        if (Edge.PortId is not null)
        {
            Edge.Reverse = !Edge.Reverse;
        }

        RebuildBends();
        BendPicked?.Invoke(this, -1);
        EndsChanged();
        OnPropertyChanged(nameof(Reverse));
        _changed();
    }

    private void EndsChanged()
    {
        OnPropertyChanged(nameof(From));
        OnPropertyChanged(nameof(To));
        PortsNeeded?.Invoke(this, EventArgs.Empty);
    }

    private static string NameOf(CustomMapNode node) => string.IsNullOrWhiteSpace(node.Label) ? "(unnamed)" : node.Label;

    // ------------------------------------------------------------------- port

    /// <summary>Where <see cref="Ports"/> come from: either end of the link, or any one device (#786).</summary>
    public IReadOnlyList<MapDeviceOption> PortDevices { get; }

    public MapDeviceOption? PortDevice
    {
        get => _portDevice;
        set
        {
            // A half-typed name isn't a choice; the ports stay as they were until one's picked.
            if (value is not null && SetProperty(ref _portDevice, value))
            {
                PortsNeeded?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Ports on either end's device, or on <see cref="PortDevice"/> - filled in once they've loaded.</summary>
    public IReadOnlyList<MapPortOption> Ports
    {
        get => _ports;
        set
        {
            _ports = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Port));

            if (_movedTo.Count > 0 && PortEnd is > 0 and var end)
            {
                // Still on the end that didn't move: its direction was right already.
                if (_movedTo.Contains(end == 1 ? Edge.Node1Id : Edge.Node2Id))
                {
                    Reverse = end == 2;
                }

                _movedTo.Clear();
            }
        }
    }

    // ------------------------------------------------------------------ route (#757)

    public ObservableCollection<MapBendEditor> Bends { get; } = new();

    public bool HasBends => Bends.Count > 0;

    /// <summary>
    /// Raised with the bend to pick on the map after changing them here: a new
    /// one, or -1 once the picked one may have gone or be numbered differently.
    /// </summary>
    public event EventHandler<int>? BendPicked;

    public RelayCommand AddBendCommand { get; }

    public RelayCommand ResetRouteCommand { get; }

    /// <summary>Puts the midpoint back halfway (#786). A link with bends always meets halfway, so there's nothing to do.</summary>
    public RelayCommand RecentreCommand { get; }

    public bool IsDirect
    {
        get => Edge.Routing == CustomMapRouting.Direct;
        set => SetRouting(value ? CustomMapRouting.Direct : CustomMapRouting.RightAngles);
    }

    public bool IsRightAngles
    {
        get => Edge.Routing == CustomMapRouting.RightAngles;
        set => SetRouting(value ? CustomMapRouting.RightAngles : CustomMapRouting.Direct);
    }

    private void SetRouting(CustomMapRouting routing)
    {
        Set(routing, Edge.Routing, v => Edge.Routing = v, nameof(IsRightAngles));
        OnPropertyChanged(nameof(IsDirect));
    }

    public IReadOnlyList<MapChoice> Arrows { get; }

    public MapChoice? Arrow
    {
        get => Arrows.FirstOrDefault(a => a.Value == Edge.Arrows.ToString());
        set
        {
            if (value is not null && Enum.TryParse<CustomMapArrows>(value.Value, out var arrows))
            {
                Set(arrows, Edge.Arrows, v => Edge.Arrows = v);
            }
        }
    }

    private void AddBend()
    {
        var index = CustomMapRoutes.AddBend(_map, Edge);
        RebuildBends();
        _changed();
        BendPicked?.Invoke(this, index);
    }

    internal void MoveBend(int index, double x, double y)
    {
        var moved = new CustomMapPoint(x, y);
        if (Edge.Waypoints[index] != moved)
        {
            Edge.Waypoints[index] = moved;
            Bends[index].Refresh();
            _changed();
        }
    }

    /// <summary>Takes one bend out. The last to go leaves a straight link, its midpoint back halfway.</summary>
    public void RemoveBend(int index)
    {
        if (index < 0 || index >= Edge.Waypoints.Count)
        {
            return;
        }

        Edge.Waypoints.RemoveAt(index);
        if (Edge.Waypoints.Count == 0)
        {
            CustomMapRoutes.Recentre(_map, Edge);
        }

        RebuildBends();
        BendPicked?.Invoke(this, -1);
        _changed();
    }

    private void ResetRoute()
    {
        if (_map.Nodes.FirstOrDefault(n => n.Id == Edge.Node1Id) is { } a && _map.Nodes.FirstOrDefault(n => n.Id == Edge.Node2Id) is { } b)
        {
            Edge.ResetRoute(a, b);
            CustomMapRoutes.Recentre(_map, Edge);
            RebuildBends();
            BendPicked?.Invoke(this, -1);
            OnPropertyChanged(nameof(IsDirect));
            OnPropertyChanged(nameof(IsRightAngles));
            _changed();
        }
    }

    private void Recentre()
    {
        CustomMapRoutes.Recentre(_map, Edge);
        _changed();
    }

    /// <summary>The route changed on the map itself: a bend dragged, added or removed there.</summary>
    public void RefreshRoute()
    {
        if (Bends.Count != Edge.Waypoints.Count)
        {
            RebuildBends();
            return;
        }

        foreach (var bend in Bends)
        {
            bend.Refresh();
        }
    }

    private void RebuildBends()
    {
        Bends.Clear();
        for (var i = 0; i < Edge.Waypoints.Count; i++)
        {
            Bends.Add(new MapBendEditor(this, i));
        }

        OnPropertyChanged(nameof(HasBends));
        RecentreCommand.RaiseCanExecuteChanged();
    }

    public MapPortOption? Port
    {
        get => _ports.FirstOrDefault(p => p.PortId == Edge.PortId) ?? _ports.FirstOrDefault();
        set
        {
            if (value is null || value.PortId == Edge.PortId)
            {
                return;
            }

            Edge.PortId = value.PortId;
            _movedTo.Clear();

            // Traffic is seen from the port's own end, so a port on the second
            // node's device reads the other way round (#786).
            if (value.End > 0)
            {
                Edge.Reverse = value.End == 2;
                OnPropertyChanged(nameof(Reverse));
            }

            OnPropertyChanged();
            _changed();
        }
    }

    public bool Reverse
    {
        get => Edge.Reverse;
        set
        {
            _movedTo.Clear(); // chosen by hand, which stands
            Set(value, Edge.Reverse, v => Edge.Reverse = v);
        }
    }

    public MapChoice? LineStyle
    {
        get => LineStyles.FirstOrDefault(s => s.Value == Edge.LineStyle.ToString());
        set
        {
            if (value is not null && Enum.TryParse<CustomMapLineStyle>(value.Value, out var style))
            {
                Set(style, Edge.LineStyle, v => Edge.LineStyle = v);
            }
        }
    }

    public MapChoice? TextAlign
    {
        get => TextAligns.FirstOrDefault(a => a.Value == Edge.TextAlign.ToString());
        set
        {
            if (value is not null && Enum.TryParse<CustomMapTextAlign>(value.Value, out var align))
            {
                Set(align, Edge.TextAlign, v => Edge.TextAlign = v);
            }
        }
    }

    public bool ShowPercent
    {
        get => Edge.ShowPercent;
        set => Set(value, Edge.ShowPercent, v => Edge.ShowPercent = v);
    }

    public bool ShowBps
    {
        get => Edge.ShowBps;
        set => Set(value, Edge.ShowBps, v => Edge.ShowBps = v);
    }

    public string Label
    {
        get => Edge.Label;
        set => Set(value ?? string.Empty, Edge.Label, v => Edge.Label = v);
    }

    /// <summary>Blank sizes the line by link speed, as LibreNMS does.</summary>
    public string FixedWidth
    {
        get => Edge.FixedWidth?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        set
        {
            double? width = string.IsNullOrWhiteSpace(value) ? null
                : double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) ? Math.Clamp(parsed, 0.5, 30) : Edge.FixedWidth;
            Set(width, Edge.FixedWidth, v => Edge.FixedWidth = v);
        }
    }

    public string TextFace
    {
        get => Edge.TextFace;
        set => Set(string.IsNullOrWhiteSpace(value) ? "arial" : value.Trim(), Edge.TextFace, v => Edge.TextFace = v);
    }

    public string TextSize
    {
        get => Edge.TextSize.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (MapNumbers.TryRead(value, 4, 100) is { } size)
            {
                Set(size, Edge.TextSize, v => Edge.TextSize = v);
            }
        }
    }

    public string DefaultTextColour => _defaults.TextColour;

    public string TextColour
    {
        get => Edge.TextColour;
        set
        {
            if (CustomMapColours.TryNormalise(value) is { } colour)
            {
                Set(colour, Edge.TextColour, v => Edge.TextColour = v);
            }
        }
    }

    private void Set<T>(T value, T current, Action<T> apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(value, current))
        {
            return;
        }

        apply(value);
        OnPropertyChanged(name);
        _changed();
    }
}

/// <summary>
/// One of the legend's own colours (#785): Unknown, Down, or from a
/// percentage of link speed upwards. The 0% step can't be moved or removed,
/// as links below the first step would have no colour.
/// </summary>
public sealed class MapLegendStep : ObservableObject
{
    public const string UnknownKey = "-1";
    public const string DownKey = "-2";

    private readonly CustomMapSettingsEditor _owner;
    private string _key;

    public MapLegendStep(CustomMapSettingsEditor owner, string key)
    {
        _owner = owner;
        _key = key;
        RemoveCommand = new RelayCommand(() => _owner.RemoveLegendStep(_key), () => CanMove);
    }

    public static double PercentOf(string key) => double.TryParse(key, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent : double.NaN;

    /// <summary>What a step goes back to: the colour a map with no steps of its own uses there.</summary>
    public static string StandardColour(string key) => key switch
    {
        UnknownKey => LinkUtilisation.UnknownColour,
        DownKey => LinkUtilisation.DownColour,
        _ => LinkUtilisation.GradientColour(PercentOf(key)).ToUpperInvariant(),
    };

    public bool CanMove => PercentOf(_key) > 0;

    /// <summary>The fixed rows' name; a movable one has a box instead.</summary>
    public string Title => _key switch
    {
        UnknownKey => "Unknown",
        DownKey => "Down",
        _ => "From " + PercentOf(_key).ToString("0.##", CultureInfo.CurrentCulture) + "%",
    };

    public string ColourName => Title;

    public string PercentName => $"{Title}, percent";

    public string RemoveName => $"Remove the {PercentOf(_key).ToString("0.##", CultureInfo.CurrentCulture)}% step";

    public string Percent
    {
        get => PercentOf(_key).ToString("0.##", CultureInfo.CurrentCulture);
        set
        {
            // Taken, out of range or not a number: the box goes back to what it was.
            if (MapNumbers.TryRead(value?.TrimEnd('%', ' '), 1, 1000) is not { } percent || percent == PercentOf(_key) || !_owner.MoveLegendStep(_key, percent))
            {
                OnPropertyChanged();
            }
        }
    }

    public string Colour
    {
        get => _owner.LegendColour(_key);
        set
        {
            if (CustomMapColours.TryNormalise(value) is { } colour)
            {
                _owner.SetLegendColour(_key, colour);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Now at another percentage, with the same colour.</summary>
    internal void MovedTo(string key)
    {
        _key = key;
        OnPropertyChanged(string.Empty);
    }

    internal double At => PercentOf(_key);

    public string? DefaultColour => CanMove ? null : StandardColour(_key);

    public RelayCommand RemoveCommand { get; }
}

/// <summary>
/// Which folded sections of the properties panel are open. The panel is built
/// afresh for each selection, so without this, restyling the labels of several
/// links would mean opening Label again for every one.
/// </summary>
public sealed class MapEditorSections : ObservableObject
{
    private bool _route = true;
    private bool _label;
    private bool _line;
    private bool _canvas;
    private bool _nodes;
    private bool _links;
    private bool _legend;

    public bool Route { get => _route; set => SetProperty(ref _route, value); }

    public bool Label { get => _label; set => SetProperty(ref _label, value); }

    public bool Line { get => _line; set => SetProperty(ref _line, value); }

    public bool Canvas { get => _canvas; set => SetProperty(ref _canvas, value); }

    public bool Nodes { get => _nodes; set => SetProperty(ref _nodes, value); }

    public bool Links { get => _links; set => SetProperty(ref _links, value); }

    public bool Legend { get => _legend; set => SetProperty(ref _legend, value); }
}

/// <summary>Edits the map-wide settings - shown in the properties panel when nothing's selected.</summary>
public sealed class CustomMapSettingsEditor : ObservableObject
{
    public static IReadOnlyList<MapChoice> BackgroundTypes { get; } = new[]
    {
        new MapChoice(nameof(CustomMapBackgroundType.None), "None"),
        new MapChoice(nameof(CustomMapBackgroundType.Colour), "Colour"),
        new MapChoice(nameof(CustomMapBackgroundType.Image), "Image"),
        new MapChoice(nameof(CustomMapBackgroundType.Map), "Geographic map"),
    };

    private readonly CustomMapDocument _map;
    private readonly Action _changed;

    public CustomMapSettingsEditor(CustomMapDocument map, Action changed)
    {
        _map = map;
        _changed = changed;
        AddLegendStepCommand = new RelayCommand(AddLegendStep);
        RebuildLegendSteps();
    }

    /// <summary>Whether this already edits <paramref name="map"/>, so a click on empty map needn't start the panel again.</summary>
    public bool IsFor(CustomMapDocument map) => ReferenceEquals(_map, map);

    public static string DefaultBackgroundColour { get; } = new CustomMapBackground().Colour;

    public string Name
    {
        get => _map.Name;
        set => Set(string.IsNullOrWhiteSpace(value) ? _map.Name : value.Trim(), _map.Name, v => _map.Name = v);
    }

    public string MenuGroup
    {
        get => _map.MenuGroup ?? string.Empty;
        set => Set(string.IsNullOrWhiteSpace(value) ? null : value.Trim(), _map.MenuGroup, v => _map.MenuGroup = v);
    }

    public int Width
    {
        get => _map.Width;
        set => Set(Math.Clamp(value, 100, 20000), _map.Width, v => _map.Width = v);
    }

    public int Height
    {
        get => _map.Height;
        set => Set(Math.Clamp(value, 100, 20000), _map.Height, v => _map.Height = v);
    }

    public int NodeAlign
    {
        get => _map.NodeAlign;
        set => Set(Math.Clamp(value, 0, 500), _map.NodeAlign, v => _map.NodeAlign = v);
    }

    public bool ReverseArrows
    {
        get => _map.ReverseArrows;
        set => Set(value, _map.ReverseArrows, v => _map.ReverseArrows = v);
    }

    public int EdgeSeparation
    {
        get => _map.EdgeSeparation;
        set => Set(Math.Clamp(value, 0, 200), _map.EdgeSeparation, v => _map.EdgeSeparation = v);
    }

    public static IReadOnlyList<MapChoice> Colourings => MapColouringChoices.All;

    /// <summary>Own colours keeps every node in the colours it was given, for a map whose colours mean something of their own (#783).</summary>
    public MapChoice? NodeColouring
    {
        get => MapColouringChoices.For(_map.NodeColouring);
        set
        {
            if (MapColouringChoices.Parse(value) is { } colouring)
            {
                Set(colouring, _map.NodeColouring, v => _map.NodeColouring = v);
            }
        }
    }

    public MapChoice? BackgroundType
    {
        get => BackgroundTypes.FirstOrDefault(t => t.Value == _map.Background.Type.ToString());
        set
        {
            if (value is not null && Enum.TryParse<CustomMapBackgroundType>(value.Value, out var type) && type != _map.Background.Type)
            {
                _map.Background.Type = type;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsColourBackground));
                OnPropertyChanged(nameof(IsImageBackground));
                OnPropertyChanged(nameof(IsMapBackground));
                _changed();
            }
        }
    }

    public bool IsColourBackground => _map.Background.Type == CustomMapBackgroundType.Colour;

    public bool IsImageBackground => _map.Background.Type == CustomMapBackgroundType.Image;

    public bool IsMapBackground => _map.Background.Type == CustomMapBackgroundType.Map;

    public string BackgroundColour
    {
        get => _map.Background.Colour;
        set
        {
            if (CustomMapColours.TryNormalise(value) is { } colour)
            {
                Set(colour, _map.Background.Colour, v => _map.Background.Colour = v);
            }
        }
    }

    public double Latitude
    {
        get => _map.Background.Latitude;
        set => Set(Math.Clamp(value, -85, 85), _map.Background.Latitude, v => _map.Background.Latitude = v);
    }

    public double Longitude
    {
        get => _map.Background.Longitude;
        set => Set(Math.Clamp(value, -180, 180), _map.Background.Longitude, v => _map.Background.Longitude = v);
    }

    public int Zoom
    {
        get => _map.Background.Zoom;
        set => Set(Math.Clamp(value, 0, 19), _map.Background.Zoom, v => _map.Background.Zoom = v);
    }

    public bool ShowLegend
    {
        get => _map.Legend.IsVisible;
        set
        {
            if (value == _map.Legend.IsVisible)
            {
                return;
            }

            // LibreNMS hides the legend with a negative X; showing it again
            // puts it in the top-left corner, where it can then be dragged.
            _map.Legend.X = value ? 10 : -1;
            _map.Legend.Y = value ? 10 : -1;
            OnPropertyChanged();
            _changed();
        }
    }

    // ---------------------------------------------------------- legend colours (#785)

    /// <summary>
    /// Fixed colours at set percentages instead of the smooth gradient.
    /// Turning it on starts from the gradient's own colours, so nothing on
    /// the map jumps; turning it off and on again brings the steps back.
    /// </summary>
    public bool LegendUsesSteps
    {
        get => _map.Legend.Colours is { Count: > 0 };
        set
        {
            if (value == LegendUsesSteps)
            {
                return;
            }

            if (value)
            {
                _map.Legend.Colours = _putAside ?? GradientSteps();
                _putAside = null;
            }
            else
            {
                _putAside = _map.Legend.Colours;
                _map.Legend.Colours = null;
            }

            RebuildLegendSteps();
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Unknown, Down, then the percentages from lowest to highest.</summary>
    public ObservableCollection<MapLegendStep> LegendSteps { get; } = new();

    public RelayCommand AddLegendStepCommand { get; }

    private Dictionary<string, string>? _putAside;

    private Dictionary<string, string> GradientSteps()
    {
        var steps = new Dictionary<string, string>
        {
            [MapLegendStep.UnknownKey] = LinkUtilisation.UnknownColour,
            [MapLegendStep.DownKey] = LinkUtilisation.DownColour,
        };
        foreach (var percent in _map.Legend.HideOverspeed ? new[] { 0, 50, 100 } : [0, 50, 100, 150])
        {
            steps[percent.ToString(CultureInfo.InvariantCulture)] = LinkUtilisation.GradientColour(percent).ToUpperInvariant();
        }

        return steps;
    }

    private void RebuildLegendSteps()
    {
        LegendSteps.Clear();
        if (_map.Legend.Colours is not { Count: > 0 } colours)
        {
            return;
        }

        LegendSteps.Add(new MapLegendStep(this, MapLegendStep.UnknownKey));
        LegendSteps.Add(new MapLegendStep(this, MapLegendStep.DownKey));
        foreach (var key in colours.Keys.Where(k => MapLegendStep.PercentOf(k) >= 0).OrderBy(MapLegendStep.PercentOf))
        {
            LegendSteps.Add(new MapLegendStep(this, key));
        }
    }

    /// <summary>A step halfway along the widest gap, or 10% past the last when there's no room between them.</summary>
    private void AddLegendStep()
    {
        if (_map.Legend.Colours is not { } colours)
        {
            return;
        }

        var used = colours.Keys.Select(MapLegendStep.PercentOf).Where(p => p >= 0).Order().ToList();
        var widest = used.Zip(used.Skip(1), (low, high) => (Low: low, Gap: high - low)).OrderByDescending(g => g.Gap).FirstOrDefault();
        var percent = used.Count == 0 ? 0 : widest.Gap >= 2 ? Math.Floor(widest.Low + (widest.Gap / 2)) : used[^1] + 10;
        colours[percent.ToString(CultureInfo.InvariantCulture)] = LinkUtilisation.GradientColour(percent).ToUpperInvariant();
        RebuildLegendSteps();
        _changed();
    }

    internal string LegendColour(string key) => _map.Legend.Colours?.GetValueOrDefault(key) ?? MapLegendStep.StandardColour(key);

    internal void SetLegendColour(string key, string colour)
    {
        if (_map.Legend.Colours is { } colours && LegendColour(key) != colour)
        {
            colours[key] = colour;
            _changed();
        }
    }

    /// <summary>Moves a step to another percentage, keeping its colour. False when there's one there already.</summary>
    internal bool MoveLegendStep(string key, int percent)
    {
        if (_map.Legend.Colours is not { } colours || colours.Keys.Any(k => k != key && MapLegendStep.PercentOf(k) == percent))
        {
            return false;
        }

        var colour = LegendColour(key);
        var step = LegendSteps.First(s => s.At == MapLegendStep.PercentOf(key));
        var movedKey = percent.ToString(CultureInfo.InvariantCulture);
        colours.Remove(key);
        colours[movedKey] = colour;
        step.MovedTo(movedKey);

        // Its neighbours move round it, so the row being tabbed through keeps the focus.
        var at = LegendSteps.IndexOf(step);
        while (at + 1 < LegendSteps.Count && LegendSteps[at + 1].At < percent)
        {
            LegendSteps.Move(at + 1, at++);
        }

        while (LegendSteps[at - 1].At > percent)
        {
            LegendSteps.Move(at - 1, at--);
        }

        _changed();
        return true;
    }

    internal void RemoveLegendStep(string key)
    {
        if (_map.Legend.Colours?.Remove(key) == true)
        {
            RebuildLegendSteps();
            _changed();
        }
    }

    public bool LegendHideInvalid
    {
        get => _map.Legend.HideInvalid;
        set => Set(value, _map.Legend.HideInvalid, v => _map.Legend.HideInvalid = v);
    }

    public bool LegendHideOverspeed
    {
        get => _map.Legend.HideOverspeed;
        set => Set(value, _map.Legend.HideOverspeed, v => _map.Legend.HideOverspeed = v);
    }

    private void Set<T>(T value, T current, Action<T> apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(value, current))
        {
            return;
        }

        apply(value);
        OnPropertyChanged(name);
        _changed();
    }
}

public static class CustomMapColours
{
    /// <summary>"#RRGGBB" (upper-case) from "#rrggbb", "rrggbb" or "#rgb"; null for anything else.</summary>
    public static string? TryNormalise(string? value)
    {
        var text = value?.Trim().TrimStart('#') ?? string.Empty;
        if (text.Length == 3)
        {
            text = string.Concat(text.Select(c => $"{c}{c}"));
        }

        return text.Length == 6 && text.All(Uri.IsHexDigit) ? "#" + text.ToUpperInvariant() : null;
    }
}
