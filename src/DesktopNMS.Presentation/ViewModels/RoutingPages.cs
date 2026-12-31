using System.Globalization;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Routing → BGP: every BGP session on the network (#132).</summary>
public sealed class BgpPageViewModel : RoutingPageViewModel
{
    public BgpPageViewModel(RoutingPageServices services, ILogger<BgpPageViewModel> logger)
        : base(MainTab.RoutingBgp, services, logger,
            ("All", "Show every BGP session", []),
            ("Down", "Show sessions that aren't established, and those on a device that's down", [RoutingCondition.Down, RoutingCondition.DeviceDown]),
            ("Reset recently", "Show sessions that came up within the last hour", [RoutingCondition.Attention]),
            ("Established", "Show sessions that are up", [RoutingCondition.Healthy]),
            ("Shut down", "Show sessions shut down on purpose", [RoutingCondition.ShutDown]))
    {
    }

    public override string Title => "BGP";

    public override string SearchPlaceholder => "Search peer, AS or device";

    public override string GroupByLabel => "Group by AS";

    public override string LoadingText => "Loading BGP sessions…";

    public override string SelectHint => "Select a session to see its details.";

    public override string NotAllowedTitle => "Your API token can't read BGP sessions";

    public override string FailedTitle => "Couldn't load BGP sessions";

    public override string EmptyTitle => "No BGP sessions found";

    public override string EmptyHint => "Sessions appear here once LibreNMS finds them on a device.";

    public override string NoMatchesTitle => "No sessions match";

    protected override string EmptySummary => "Every BGP session on the network";

    protected override string Noun => "session";

    protected override string Nouns => "sessions";

    protected override string? HealthyWord => "established";

    protected override RoutingGroupKey GroupOf(RoutingItemViewModel row) => new(row.RemoteAs.ToString(CultureInfo.InvariantCulture), row.RemoteAsText.Length > 0 ? row.RemoteAsText : "AS not reported");

    protected override RoutingGroupedText GroupedText(RoutingItemViewModel row) => new(row.Name, row.Description, row.UpForText);

    protected override string[] CsvHeaders => ["State", "Device", "Peer", "Description", "Remote AS", "AS name", "Up for (s)", "Local address", "VRF", "Last error", "Location"];

    protected override IEnumerable<string?> CsvCells(RoutingItemViewModel row) =>
    [
        row.StateText, row.DeviceName, row.Name, row.Description, row.RemoteAs.ToString(CultureInfo.InvariantCulture), row.AsName,
        row.UpFor > 0 ? row.UpFor.ToString(CultureInfo.InvariantCulture) : null, row.LocalAddress, row.VrfName, row.LastError, row.Location,
    ];

    protected override IEnumerable<string> SummaryParts(IReadOnlyCollection<RoutingItemViewModel> rows)
    {
        if (CountOf(rows, RoutingCondition.Down, RoutingCondition.DeviceDown) is > 0 and var down)
        {
            yield return $"{down:N0} down";
        }

        if (CountOf(rows, RoutingCondition.Attention) is > 0 and var reset)
        {
            yield return $"{reset:N0} reset recently";
        }
    }

    protected override async Task<(IReadOnlyList<RoutingItemViewModel> Rows, string? Problem)> ReadAsync(Func<int, Device?> device)
    {
        var sessions = await Client.Routing.ListAllBgpSessionsAsync().ConfigureAwait(true);

        // Only sessions in a VRF need its name, and most networks have none.
        var vrfs = sessions.Any(s => s.VrfId is > 0) ? await OptionalAsync(() => Client.Routing.ListAllVrfsAsync()).ConfigureAwait(true) : null;
        var vrfNames = (vrfs ?? []).DistinctBy(v => v.Id).ToDictionary(v => v.Id, v => v.Name);
        return (WorstFirst(sessions.Select(s => Row(s, device(s.DeviceId), vrfNames.GetValueOrDefault(s.VrfId ?? 0)))), null);
    }

    private RoutingItemViewModel Row(BgpSession session, Device? device, string? vrf)
    {
        var known = new BgpSessionItemViewModel(session, vrf);
        var condition = RoutingFleet.Evaluate(session, device);
        var isCurrent = condition is not (RoutingCondition.DeviceDown or RoutingCondition.NotMonitored);
        var upFor = isCurrent && session.IsEstablished ? session.EstablishedSeconds : 0;
        return new RoutingItemViewModel
        {
            Id = session.Id,
            DeviceId = session.DeviceId,
            DeviceName = NameOf(session.DeviceId, device),
            Hostname = device?.Hostname,
            Location = device?.Location,
            Name = known.Peer.Length > 0 ? known.Peer : "Peer not reported",
            Description = known.Description,
            Condition = condition,
            StateText = DeviceStateOf(condition) ?? (condition == RoutingCondition.Attention ? "Reset recently" : known.StateText),
            RemoteAs = session.RemoteAs,
            RemoteAsText = known.RemoteAsText,
            AsName = session.AsText?.Trim() ?? string.Empty,
            UpFor = upFor,
            UpForText = RoutingSectionViewModel.FormatDuration(upFor),
            LocalAddress = known.LocalAddress,
            VrfName = vrf?.Trim() ?? string.Empty,
            LastError = known.LastError ?? string.Empty,
            Facts = RoutingItemViewModel.FactsOf(
                ("Remote AS", known.RemoteAsText),
                ("Up for", RoutingSectionViewModel.FormatDuration(upFor)),
                ("Local address", known.LocalAddress),
                ("Updates", known.UpdatesText),
                ("VRF", vrf),
                ("Last error", known.LastError)),
        };
    }
}

/// <summary>Routing → OSPF: every OSPF and OSPFv3 neighbour on the network (#132).</summary>
public sealed class OspfPageViewModel : RoutingPageViewModel
{
    public OspfPageViewModel(RoutingPageServices services, ILogger<OspfPageViewModel> logger)
        : base(MainTab.RoutingOspf, services, logger,
            ("All", "Show every OSPF and OSPFv3 neighbour", []),
            ("Not full", "Show neighbours that haven't finished forming, and those on a device that's down", [RoutingCondition.Down, RoutingCondition.Attention, RoutingCondition.DeviceDown]),
            ("Healthy", "Show neighbours that are full, or two-way as is normal on a shared segment", [RoutingCondition.Healthy]))
    {
    }

    public override string Title => "OSPF";

    public override string SearchPlaceholder => "Search neighbour, router or device";

    public override string GroupByLabel => "Group by neighbour";

    public override string LoadingText => "Loading OSPF neighbours…";

    public override string SelectHint => "Select a neighbour to see its details.";

    public override string NotAllowedTitle => "Your API token can't read OSPF neighbours";

    public override string FailedTitle => "Couldn't load OSPF neighbours";

    public override string EmptyTitle => "No OSPF neighbours found";

    public override string EmptyHint => "Neighbours appear here once LibreNMS finds them on a device.";

    public override string NoMatchesTitle => "No neighbours match";

    protected override string EmptySummary => "Every OSPF and OSPFv3 neighbour on the network";

    protected override string Noun => "neighbour";

    protected override string Nouns => "neighbours";

    protected override string? HealthyWord => "healthy";

    /// <summary>The router rather than its address: it has one on each segment, and it's the same one over OSPFv3.</summary>
    protected override RoutingGroupKey GroupOf(RoutingItemViewModel row) => new(row.RouterId, row.RouterId.Length > 0 ? row.RouterId : "Router not reported");

    /// <summary>Many routers use an address of their own as their ID, which the group's heading has already said.</summary>
    protected override RoutingGroupedText GroupedText(RoutingItemViewModel row) => new(row.InterfaceName, row.Name == row.RouterId ? string.Empty : row.Name, row.Version);

    /// <summary>A group is one neighbour, so its rows are the adjacencies with it.</summary>
    protected override string GroupSummary(IReadOnlyCollection<RoutingItemViewModel> rows) => $"{Count(rows.Count, "adjacency", "adjacencies")} on {DeviceCount(rows)}";

    protected override string[] CsvHeaders => ["State", "Device", "Neighbour", "Router ID", "Interface", "Version", "Location"];

    protected override IEnumerable<string?> CsvCells(RoutingItemViewModel row) =>
        [row.StateText, row.DeviceName, row.Name, row.RouterId, row.InterfaceName, row.Version, row.Location];

    protected override IEnumerable<string> SummaryParts(IReadOnlyCollection<RoutingItemViewModel> rows)
    {
        if (CountOf(rows, RoutingCondition.Down, RoutingCondition.Attention, RoutingCondition.DeviceDown) is > 0 and var notFull)
        {
            yield return $"{notFull:N0} not full";
        }
    }

    protected override async Task<(IReadOnlyList<RoutingItemViewModel> Rows, string? Problem)> ReadAsync(Func<int, Device?> device)
    {
        var v2 = Client.Routing.ListAllOspfNeighboursAsync();
        var readV2 = OptionalAsync(() => v2);
        var v3 = Client.Routing.ListAllOspfv3NeighboursAsync();
        var readV3 = OptionalAsync(() => v3);
        var ports = OptionalAsync(() => Client.Ports.ListAllNamesAsync());
        await Task.WhenAll(readV2, readV3, ports).ConfigureAwait(true);
        var (found2, found3) = (readV2.Result, readV3.Result);

        // One can be read without the other, but nothing from the one that could isn't "no neighbours".
        if (found2 is null && found3 is not { Count: > 0 })
        {
            await v2.ConfigureAwait(true);
        }
        else if (found3 is null && found2 is not { Count: > 0 })
        {
            await v3.ConfigureAwait(true);
        }

        // Named only: most of a network's ports have no OSPF on them.
        var used = (found2 ?? []).Select(n => n.PortId).Concat((found3 ?? []).Select(n => n.PortId)).OfType<int>().ToHashSet();
        var names = (ports.Result ?? []).Where(p => used.Contains(p.PortId)).DistinctBy(p => p.PortId).ToDictionary(p => p.PortId, p => p.DisplayName);

        // The two are numbered separately, so OSPFv3's ids are made negative to keep a row's own.
        var rows = (found2 ?? []).Select(n => Row(n.Id, n.DeviceId, OspfNeighbourItemViewModel.From(n, names), RoutingFleet.Evaluate(n, device(n.DeviceId)), device(n.DeviceId)))
            .Concat((found3 ?? []).Select(n => Row(~n.Id, n.DeviceId, OspfNeighbourItemViewModel.From(n, names), RoutingFleet.Evaluate(n, device(n.DeviceId)), device(n.DeviceId))));
        string?[] problems =
        [
            found2 is null ? "OSPF neighbours couldn't be read, so only OSPFv3 is listed." : found3 is null ? "OSPFv3 neighbours couldn't be read, so only OSPF is listed." : null,
            ports.Result is null && used.Count > 0 ? "Interface names couldn't be read." : null,
        ];
        return (WorstFirst(rows), string.Join(' ', problems.OfType<string>()) is { Length: > 0 } problem ? problem : null);
    }

    private RoutingItemViewModel Row(int id, int deviceId, OspfNeighbourItemViewModel known, RoutingCondition condition, Device? device) => new()
    {
        Id = id,
        DeviceId = deviceId,
        DeviceName = NameOf(deviceId, device),
        Hostname = device?.Hostname,
        Location = device?.Location,
        Name = known.Neighbour.Length > 0 ? known.Neighbour : known.RouterId.Length > 0 ? known.RouterId : "Neighbour not reported",
        Condition = condition,
        StateText = DeviceStateOf(condition) ?? known.StateText,
        RouterId = known.RouterId,
        InterfaceName = known.InterfaceName,
        Version = known.Version,
        Facts = RoutingItemViewModel.FactsOf(
            ("Router ID", known.RouterId),
            ("Interface", known.InterfaceName),
            ("Version", known.Version),
            ("Priority", known.Priority.ToString(CultureInfo.CurrentCulture)),
            ("State changes", known.Events.ToString("N0", CultureInfo.CurrentCulture)),
            ("Context", known.Context)),
    };
}

/// <summary>Routing → VRFs: every VRF on the network and the interfaces in it (#132).</summary>
public sealed class VrfsPageViewModel : RoutingPageViewModel
{
    public VrfsPageViewModel(RoutingPageServices services, ILogger<VrfsPageViewModel> logger)
        : base(MainTab.RoutingVrfs, services, logger, ("All", "Show every VRF", []))
    {
    }

    public override string Title => "VRFs";

    public override string SearchPlaceholder => "Search VRF, interface or device";

    public override string GroupByLabel => "Group by VRF";

    public override string LoadingText => "Loading VRFs…";

    public override string SelectHint => "Select a VRF to see its interfaces.";

    public override string NotAllowedTitle => "Your API token can't read VRFs";

    public override string FailedTitle => "Couldn't load VRFs";

    public override string EmptyTitle => "No VRFs found";

    public override string EmptyHint => "VRFs appear here once LibreNMS finds them on a device.";

    public override string NoMatchesTitle => "No VRFs match";

    protected override string EmptySummary => "Every VRF on the network";

    protected override string Noun => "VRF";

    protected override string Nouns => "VRFs";

    protected override string? HealthyWord => null;

    /// <summary>By its exact name: a router tells "Guest" and "GUEST" apart.</summary>
    protected override RoutingGroupKey GroupOf(RoutingItemViewModel row) => new(row.Name, row.Name.Length > 0 ? row.Name : "Name not reported");

    protected override RoutingGroupedText GroupedText(RoutingItemViewModel row) =>
        new(row.RouteDistinguisher, row.LocalAsText, row.Interfaces is { Count: var count } ? InterfaceCount(count) : string.Empty);

    protected override string GroupSummary(IReadOnlyCollection<RoutingItemViewModel> rows) =>
        rows.All(r => r.ShowInterfaces) ? $"{DeviceCount(rows)} · {InterfaceCount(rows.Sum(r => r.InterfaceCount))}" : DeviceCount(rows);

    private static string InterfaceCount(int count) => Count(count, "interface", "interfaces");

    protected override string[] CsvHeaders => ["Name", "Device", "Route distinguisher", "Local AS", "Interfaces", "Description", "Location"];

    protected override IEnumerable<string?> CsvCells(RoutingItemViewModel row) =>
        [row.Name, row.DeviceName, row.RouteDistinguisher, row.LocalAsText, string.Join(", ", row.Interfaces ?? []), row.Description, row.Location];

    protected override IEnumerable<string> SummaryParts(IReadOnlyCollection<RoutingItemViewModel> rows) => [];

    protected override async Task<(IReadOnlyList<RoutingItemViewModel> Rows, string? Problem)> ReadAsync(Func<int, Device?> device)
    {
        var vrfs = Client.Routing.ListAllVrfsAsync();
        var ports = OptionalAsync(() => Client.Ports.ListAllNamesAsync());
        await Task.WhenAll(vrfs, ports).ConfigureAwait(true);

        var members = ports.Result?.Where(p => p.IfVrf is > 0).ToLookup(p => p.IfVrf!.Value, p => p.DisplayName);
        var rows = vrfs.Result.Select(v => Row(new VrfItemViewModel(v, members?[v.Id].Order(NaturalOrder).ToList() ?? []), device(v.DeviceId), members is not null))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return (rows, members is null ? "The interfaces in each VRF couldn't be read." : null);
    }

    private RoutingItemViewModel Row(VrfItemViewModel known, Device? device, bool hasInterfaces) => new()
    {
        Id = known.Vrf.Id,
        DeviceId = known.Vrf.DeviceId,
        DeviceName = NameOf(known.Vrf.DeviceId, device),
        Hostname = device?.Hostname,
        Location = device?.Location,
        Name = known.Name,
        Description = known.Description,
        RouteDistinguisher = known.RouteDistinguisher,
        LocalAs = known.Vrf.LocalAs ?? 0,
        LocalAsText = known.LocalAsText,
        Interfaces = hasInterfaces ? known.Interfaces : null,
        Facts = RoutingItemViewModel.FactsOf(("Route distinguisher", known.RouteDistinguisher), ("Local AS", known.LocalAsText)),
    };
}

/// <summary>The sidebar's Routing section (#132): its three pages, and which of them this network has.</summary>
public sealed class RoutingPages(BgpPageViewModel bgp, OspfPageViewModel ospf, VrfsPageViewModel vrfs, RoutingPresence presence)
{
    /// <summary>In the sidebar's order.</summary>
    public static IReadOnlyList<MainTab> Tabs { get; } = [MainTab.RoutingBgp, MainTab.RoutingOspf, MainTab.RoutingVrfs];

    public BgpPageViewModel Bgp { get; } = bgp;

    public OspfPageViewModel Ospf { get; } = ospf;

    public VrfsPageViewModel Vrfs { get; } = vrfs;

    public RoutingPresence Presence { get; } = presence;

    public RoutingPageViewModel? For(MainTab tab) => tab switch
    {
        MainTab.RoutingBgp => Bgp,
        MainTab.RoutingOspf => Ospf,
        MainTab.RoutingVrfs => Vrfs,
        _ => null,
    };
}
