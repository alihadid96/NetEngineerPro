using System.Text.Json;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Diagnostics;

namespace NetEngineerPro.Topology;

public enum NodeKind { CoreSwitch, DistributionSwitch, AccessSwitch, Switch, Router, Firewall, AccessPoint, Server, Camera, Phone, Printer, Computer, Endpoint }
public enum LinkState { Healthy, Failed, Congested, Warning, Redundant, Unverified }

public sealed class TopoNode
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public NodeKind Kind { get; set; }
    public Guid? DeviceId { get; init; }
    public string Address { get; set; } = "";
    public Vendor Vendor { get; set; }
    public DeviceStatus? Status { get; set; }
    public bool Managed => DeviceId != null;
    public int Layer { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class TopoEdge
{
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public string FromPort { get; set; } = "";
    public string ToPort { get; set; } = "";
    public long? SpeedMbps { get; set; }
    public double? Utilization { get; set; }
    public LinkState State { get; set; }
    /// <summary>True when learned from LLDP/CDP (confirmed); false when inferred (MAC table / documentation).</summary>
    public bool Confirmed { get; set; }
    public string Source { get; set; } = "";
    public string Vlans { get; set; } = "";
    public string Lag { get; set; } = "";
}

public sealed class TopologyGraph
{
    public List<TopoNode> Nodes { get; } = new();
    public List<TopoEdge> Edges { get; } = new();
    public DateTime BuiltUtc { get; init; } = DateTime.UtcNow;
    public TopoNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);
}

/// <summary>
/// Builds the Layer-2 topology from LLDP/CDP neighbor tables (confirmed links) and edge-port MAC tables (endpoints, marked inferred).
/// Only the four supported manufacturers are managed; other neighbors (routers, firewalls, APs, phones) are shown as discovered neighbors.
/// </summary>
public sealed class TopologyBuilder
{
    readonly INetworkStore _store;
    public TopologyBuilder(INetworkStore store) { _store = store; }

    public async Task<TopologyGraph> BuildAsync(Guid projectId, bool includeEndpoints = false, string? site = null)
    {
        var g = new TopologyGraph();
        var devices = (await _store.GetDevicesAsync(projectId).ConfigureAwait(false)).Where(d => site == null || d.Site == site).ToList();
        var ports = (await _store.GetProjectPortsAsync(projectId).ConfigureAwait(false)).GroupBy(p => p.DeviceId).ToDictionary(x => x.Key, x => x.ToList());
        var links = await _store.GetNeighborsAsync(projectId).ConfigureAwait(false);
        foreach (var d in devices)
            g.Nodes.Add(new TopoNode
            {
                Id = d.Id.ToString(), DeviceId = d.Id, Name = d.ToString(), Address = d.ManagementIp, Vendor = d.Vendor, Status = d.Status,
                Kind = d.Role switch { DeviceRole.Core => NodeKind.CoreSwitch, DeviceRole.Distribution => NodeKind.DistributionSwitch, DeviceRole.Access => NodeKind.AccessSwitch, _ => NodeKind.Switch },
                Layer = d.Role switch { DeviceRole.Core => 0, DeviceRole.Distribution => 1, DeviceRole.Access => 2, _ => 2 },
                Detail = $"{d.Vendor} {d.Model} {d.ManagementIp}",
            });

        TopoNode? Managed(string name, string addr) => g.Nodes.FirstOrDefault(n => n.Managed && (
            string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase) || (name.Length > 0 && name.StartsWith(n.Name + ".", StringComparison.OrdinalIgnoreCase)) || (addr.Length > 0 && n.Address == addr)));

        foreach (var l in links.Where(l => devices.Any(d => d.Id == l.DeviceId)))
        {
            var local = g.Node(l.DeviceId.ToString())!;
            var remote = Managed(l.RemoteName, l.RemoteAddress);
            if (remote == null)
            {
                var id = "nb:" + (l.RemoteName.Length > 0 ? l.RemoteName : l.RemoteChassisId);
                remote = g.Node(id);
                if (remote == null)
                {
                    remote = new TopoNode { Id = id, Name = l.RemoteName.Length > 0 ? l.RemoteName : l.RemoteChassisId, Address = l.RemoteAddress, Kind = KindOf(l), Layer = 3, Detail = l.RemotePlatform };
                    if (remote.Kind is NodeKind.Router or NodeKind.Firewall) remote.Layer = -1;
                    g.Nodes.Add(remote);
                }
            }
            AddOrMerge(g, local, l.LocalPort, remote, l.RemotePort, true, l.Protocol.ToString(), ports.GetValueOrDefault(l.DeviceId));
        }

        // Uplinks that are down keep their last known neighbor: show them as failed links.
        foreach (var d in devices)
            foreach (var p in ports.GetValueOrDefault(d.Id, new()).Where(p => p.IsUplink && p.OperStatus != OperStatus.Up && p.NeighborName.Length > 0))
            {
                var remote = Managed(p.NeighborName, "");
                if (remote == null) continue;
                var local = g.Node(d.Id.ToString())!;
                if (!g.Edges.Any(e => (e.From == local.Id && e.FromPort == p.Name) || (e.To == local.Id && e.ToPort == p.Name)))
                    g.Edges.Add(new TopoEdge { From = local.Id, To = remote.Id, FromPort = p.Name, ToPort = p.NeighborPort, State = LinkState.Failed, Confirmed = false, Source = "last known neighbor" });
            }

        if (includeEndpoints)
        {
            var macs = (await _store.GetMacEntriesAsync(projectId).ConfigureAwait(false)).Where(m => !m.OnUplink).ToList();
            foreach (var grp in macs.GroupBy(m => (m.DeviceId, m.IfIndex)).Where(x => x.Count() == 1))
            {
                var m = grp.First();
                var sw = g.Node(m.DeviceId.ToString());
                if (sw == null) continue;
                var port = ports.GetValueOrDefault(m.DeviceId)?.FirstOrDefault(p => p.IfIndex == m.IfIndex);
                if (port?.NeighborName.Length > 0) continue; // already shown via LLDP
                var node = new TopoNode { Id = "ep:" + m.Mac, Name = m.Hostname.Length > 0 ? m.Hostname : m.IpAddress.Length > 0 ? m.IpAddress : m.Mac, Address = m.IpAddress, Kind = GuessEndpoint(port), Layer = 3, Detail = $"{m.Mac} {m.Manufacturer}" };
                g.Nodes.Add(node);
                g.Edges.Add(new TopoEdge { From = sw.Id, To = node.Id, FromPort = m.PortName, State = port?.OperStatus == OperStatus.Up ? LinkState.Healthy : LinkState.Unverified, Confirmed = false, Source = "MAC table", SpeedMbps = port?.SpeedMbps, Vlans = m.Vlan?.ToString() ?? "" });
            }
        }
        // Redundant paths blocked by STP.
        foreach (var e in g.Edges)
        {
            var a = FindPort(ports, e.From, e.FromPort); var b = FindPort(ports, e.To, e.ToPort);
            if (a?.StpState is "Blocking" or "Discarding" || b?.StpState is "Blocking" or "Discarding") e.State = LinkState.Redundant;
        }
        return g;
    }

    static Port? FindPort(Dictionary<Guid, List<Port>> ports, string nodeId, string portName) =>
        Guid.TryParse(nodeId, out var id) && ports.TryGetValue(id, out var list) ? list.FirstOrDefault(p => p.Name == portName) : null;

    static void AddOrMerge(TopologyGraph g, TopoNode a, string aPort, TopoNode b, string bPort, bool confirmed, string source, List<Port>? aPorts)
    {
        var existing = g.Edges.FirstOrDefault(e => (e.From == b.Id && e.To == a.Id && (e.FromPort == bPort || e.ToPort == aPort)) || (e.From == a.Id && e.To == b.Id && e.FromPort == aPort));
        var port = aPorts?.FirstOrDefault(p => p.Name == aPort);
        if (existing != null)
        {
            existing.Confirmed = true;
            if (!existing.Source.Contains(source)) existing.Source += "+" + source;
            return;
        }
        var state = port == null ? LinkState.Unverified : port.OperStatus != OperStatus.Up ? LinkState.Failed
            : (port.UtilizationPercent ?? 0) >= 80 ? LinkState.Congested
            : (port.CrcPerMinute ?? 0) >= 5 ? LinkState.Warning : LinkState.Healthy;
        g.Edges.Add(new TopoEdge
        {
            From = a.Id, To = b.Id, FromPort = aPort, ToPort = bPort, Confirmed = confirmed, Source = source, State = state, SpeedMbps = port?.SpeedMbps, Utilization = port?.UtilizationPercent,
            Vlans = port == null ? "" : port.Mode == SwitchportMode.Trunk ? $"trunk {port.AllowedVlans} (native {port.NativeVlan})" : $"access {port.AccessVlan}", Lag = port?.LagName ?? "",
        });
    }

    static NodeKind KindOf(NeighborLink l)
    {
        var c = l.RemoteCapabilities; var p = (l.RemotePlatform + " " + l.RemoteName).ToLowerInvariant();
        if (p.Contains("firewall") || p.Contains("fortigate") || p.Contains("asa") || p.Contains("palo alto")) return NodeKind.Firewall;
        if (c.Contains("WLAN AP") || p.Contains("access point") || p.StartsWith("ap-") || p.Contains(" ap ")) return NodeKind.AccessPoint;
        if (c.Contains("Telephone") || p.Contains("phone") || l.RemoteName.StartsWith("SEP")) return NodeKind.Phone;
        if (c.Contains("Router") && !c.Contains("Bridge")) return NodeKind.Router;
        if (c.Contains("Bridge")) return NodeKind.Switch;
        if (p.Contains("camera") || p.Contains("ipc")) return NodeKind.Camera;
        if (p.Contains("printer")) return NodeKind.Printer;
        if (p.Contains("server") || p.Contains("esxi") || p.Contains("vmware")) return NodeKind.Server;
        if (c.Contains("Station")) return NodeKind.Computer;
        return NodeKind.Endpoint;
    }

    static NodeKind GuessEndpoint(Port? p)
    {
        var a = (p?.Alias ?? "").ToLowerInvariant();
        if (a.Contains("camera") || a.Contains("cctv")) return NodeKind.Camera;
        if (a.Contains("phone")) return NodeKind.Phone;
        if (a.Contains("printer")) return NodeKind.Printer;
        if (a.Contains("ap") && a.Contains("wireless") || a.Contains("access point")) return NodeKind.AccessPoint;
        if (a.Contains("server")) return NodeKind.Server;
        if (a.Contains("pc") || a.Contains("laptop")) return NodeKind.Computer;
        return NodeKind.Endpoint;
    }

    /// <summary>Layered automatic layout; saved manual positions override it.</summary>
    public static void Layout(TopologyGraph g, double width, Dictionary<string, (double X, double Y)>? saved = null)
    {
        var layers = g.Nodes.GroupBy(n => n.Layer).OrderBy(x => x.Key).ToList();
        var row = 0;
        foreach (var layer in layers)
        {
            var list = layer.OrderBy(n => n.Name).ToList();
            var gap = width / (list.Count + 1);
            for (var i = 0; i < list.Count; i++) { list[i].X = gap * (i + 1); list[i].Y = 60 + row * 150; }
            row++;
        }
        if (saved != null) foreach (var n in g.Nodes) if (saved.TryGetValue(n.Id, out var p)) { n.X = p.X; n.Y = p.Y; }
    }

    public async Task<Dictionary<string, (double X, double Y)>> LoadLayoutAsync(Guid projectId)
    {
        var json = await _store.GetSettingAsync($"topology-layout:{projectId}").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return new();
        var d = JsonSerializer.Deserialize<Dictionary<string, double[]>>(json) ?? new();
        return d.ToDictionary(kv => kv.Key, kv => (kv.Value[0], kv.Value[1]));
    }

    public Task SaveLayoutAsync(Guid projectId, TopologyGraph g) =>
        _store.SetSettingAsync($"topology-layout:{projectId}", JsonSerializer.Serialize(g.Nodes.Where(n => n.Managed || n.Id.StartsWith("nb:")).ToDictionary(n => n.Id, n => new[] { n.X, n.Y })));
}

public sealed class PathHop
{
    public TopoNode Node { get; init; } = new();
    public TopoEdge? Via { get; init; }
    public string InPort { get; init; } = "";
    public string OutPort { get; init; } = "";
}

public sealed class PathResult
{
    public List<PathHop> Hops { get; } = new();
    public List<string> Missing { get; } = new();
    public List<string> RiskPoints { get; } = new();
    public bool Complete => Missing.Count == 0 && Hops.Count > 0;
    public string Disclaimer => "Probable Layer-2 path inferred from topology and forwarding tables. It is not a guaranteed packet forwarding path.";
}

/// <summary>Network Path Finder (spec §17): locate both endpoints, then find the switch path over known links.</summary>
public sealed class PathFinder
{
    readonly INetworkStore _store;
    readonly TopologyBuilder _topology;
    readonly EndpointLocator _locator;
    public PathFinder(INetworkStore store) { _store = store; _topology = new TopologyBuilder(store); _locator = new EndpointLocator(store); }

    public async Task<PathResult> FindAsync(Guid projectId, string source, string destination)
    {
        var r = new PathResult();
        var g = await _topology.BuildAsync(projectId).ConfigureAwait(false);
        var a = (await _locator.LocateAsync(projectId, source).ConfigureAwait(false)).FirstOrDefault(x => x.Current && x.IsEdgePort);
        var b = (await _locator.LocateAsync(projectId, destination).ConfigureAwait(false)).FirstOrDefault(x => x.Current && x.IsEdgePort);
        if (a?.Switch == null) r.Missing.Add($"Source '{source}' was not found on an edge port of a monitored switch (no MAC/ARP entry).");
        if (b?.Switch == null) r.Missing.Add($"Destination '{destination}' was not found on an edge port of a monitored switch (no MAC/ARP entry).");
        if (a?.Switch == null || b?.Switch == null) return r;
        var start = a.Switch.Id.ToString(); var goal = b.Switch.Id.ToString();
        var prev = new Dictionary<string, (string Node, TopoEdge Edge)>();
        var q = new Queue<string>(); q.Enqueue(start); var seen = new HashSet<string> { start };
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            if (cur == goal) break;
            foreach (var e in g.Edges.Where(e => (e.From == cur || e.To == cur) && e.State is not (LinkState.Failed or LinkState.Redundant)))
            {
                var next = e.From == cur ? e.To : e.From;
                var n = g.Node(next);
                if (n == null || !n.Managed || !seen.Add(next)) continue;
                prev[next] = (cur, e); q.Enqueue(next);
            }
        }
        if (start != goal && !prev.ContainsKey(goal))
        {
            r.Missing.Add($"No known link path between {a.Switch} and {b.Switch} (missing LLDP/CDP data, an unmonitored switch in between, or a failed link).");
            r.Hops.Add(new PathHop { Node = g.Node(start)!, InPort = a.PortName });
            r.Hops.Add(new PathHop { Node = g.Node(goal)!, OutPort = b.PortName });
            return r;
        }
        var chain = new List<(string Node, TopoEdge? Edge)>();
        for (var cur = goal; ; cur = prev[cur].Node)
        {
            chain.Add((cur, prev.TryGetValue(cur, out var pv) ? pv.Edge : null));
            if (cur == start) break;
        }
        chain.Reverse();
        r.Hops.Add(new PathHop { Node = new TopoNode { Id = "src", Name = $"{source} ({a.Mac})", Kind = NodeKind.Endpoint, Detail = $"VLAN {a.Vlan}" }, OutPort = "" });
        for (var i = 0; i < chain.Count; i++)
        {
            var node = g.Node(chain[i].Node)!;
            var inEdge = chain[i].Edge; var outEdge = i + 1 < chain.Count ? chain[i + 1].Edge : null;
            string PortOn(TopoEdge? e) => e == null ? "" : e.From == node.Id ? e.FromPort : e.ToPort;
            r.Hops.Add(new PathHop { Node = node, Via = inEdge, InPort = i == 0 ? a.PortName : PortOn(inEdge), OutPort = i == chain.Count - 1 ? b.PortName : PortOn(outEdge) });
            if (inEdge is { State: LinkState.Congested or LinkState.Warning }) r.RiskPoints.Add($"{inEdge.State} link {inEdge.FromPort} ↔ {inEdge.ToPort} ({inEdge.Utilization:0}% utilization)");
            if (node.Status is not DeviceStatus.Online) r.RiskPoints.Add($"{node.Name} status {node.Status}");
            if (inEdge is { Confirmed: false }) r.RiskPoints.Add($"Link into {node.Name} is inferred, not confirmed by LLDP/CDP");
        }
        r.Hops.Add(new PathHop { Node = new TopoNode { Id = "dst", Name = $"{destination} ({b.Mac})", Kind = NodeKind.Endpoint, Detail = $"VLAN {b.Vlan}" } });
        if (a.Vlan != b.Vlan) r.RiskPoints.Add($"Endpoints are in different VLANs ({a.Vlan} → {b.Vlan}): traffic is routed; the Layer-3 hop is not modelled (routing tables are not collected in this release).");
        return r;
    }
}
