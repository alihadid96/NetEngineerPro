using System.Net;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;

namespace NetEngineerPro.Diagnostics;

/// <summary>
/// Network Health Scan (spec §13): passive analysis of all monitored switches from collected data.
/// It never runs cable tests or other active/disruptive operations.
/// </summary>
public sealed class HealthScanner
{
    readonly INetworkStore _store;
    readonly DiagnosticEngine _engine;
    public HealthScanner(INetworkStore store, DiagnosticEngine engine) { _store = store; _engine = engine; }

    public async Task<List<FaultRecord>> ScanAsync(Guid projectId, Func<Device, bool>? filter = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var t = _engine.Thresholds;
        var devices = (await _store.GetDevicesAsync(projectId).ConfigureAwait(false)).Where(d => filter?.Invoke(d) ?? true).ToList();
        var previous = (await _store.GetFaultsAsync(projectId).ConfigureAwait(false)).ToDictionary(f => Key(f), f => f);
        var macs = await _store.GetMacEntriesAsync(projectId, includeHistory: true).ConfigureAwait(false);
        var faults = new List<FaultRecord>();

        foreach (var d in devices)
        {
            ct.ThrowIfCancellationRequested();
            FaultRecord F(ProblemType p, Severity s, Confidence c, string iface, int? ifIndex, string evidence, string rec, int impact) => new()
            {
                ProjectId = projectId, DeviceId = d.Id, IfIndex = ifIndex, Site = d.Site, DeviceName = d.ToString(), Vendor = d.Vendor, IpAddress = d.ManagementIp,
                Interface = iface, Problem = p, Severity = s, Confidence = c, Evidence = evidence, Recommendation = rec, ImpactScore = impact, Origin = d.Origin,
                FirstDetectedUtc = now, LastDetectedUtc = now,
            };

            if (d.Status is DeviceStatus.Unreachable or DeviceStatus.Offline)
            {
                faults.Add(F(ProblemType.SwitchUnreachable, d.Role == DeviceRole.Core ? Severity.Critical : Severity.Major, Confidence.Confirmed, "", null,
                    $"Not responding since {d.LastSuccessUtc?.ToLocalTime().ToString("g") ?? "first poll"}: {d.StatusDetail}",
                    "Check power and the management path (uplink, routing, ACL). Downstream devices may also be affected.", d.Role == DeviceRole.Core ? 100 : 80));
                continue;
            }
            if (d.Status == DeviceStatus.AuthFailed)
            {
                faults.Add(F(ProblemType.MonitoringAuthFailure, Severity.Warning, Confidence.Confirmed, "", null, $"Monitoring credentials rejected: {d.StatusDetail}. The switch is reachable; this is not a switch outage.",
                    "Update the credential profile and use Test credentials.", 20));
                continue;
            }
            if (d.CpuPercent is { } cpu && cpu >= t.CpuWarning)
                faults.Add(F(ProblemType.HighCpu, cpu >= 95 ? Severity.Major : Severity.Warning, Confidence.Confirmed, "", null, $"High CPU {cpu:0}%", "Check for loops/broadcast storms, excessive SNMP polling or control-plane traffic.", 40));
            if (d.MemoryPercent is { } mem && mem >= t.MemoryWarning)
                faults.Add(F(ProblemType.HighMemory, Severity.Warning, Confidence.Confirmed, "", null, $"High memory {mem:0}%", "Check for memory leaks (vendor advisories) and plan a maintenance reload if it keeps rising.", 30));
            if (d.TemperatureC is { } tc && tc >= t.TemperatureWarningC)
                faults.Add(F(ProblemType.HighTemperature, tc >= t.TemperatureWarningC + 10 ? Severity.Major : Severity.Warning, Confidence.Confirmed, "", null, $"High temperature {tc:0} °C", "Check cabinet cooling, fans and airflow.", 45));
            if (d.FanStatus is "Failed" or "Warning")
                faults.Add(F(ProblemType.FanFailure, Severity.Major, Confidence.Confirmed, "", null, $"Fan status: {d.FanStatus}", "Replace the failed fan module.", 50));
            if (d.PowerSupplyStatus is "Failed" or "Warning")
                faults.Add(F(ProblemType.PowerSupplyFailure, Severity.Major, Confidence.Confirmed, "", null, $"Power supply status: {d.PowerSupplyStatus}", "Check the PSU input power and replace the failed unit.", 60));
            if (d.PoeBudgetW is > 0 && d.PoeConsumedW is { } used && used / d.PoeBudgetW.Value * 100 >= t.PoeBudgetWarningPercent)
                faults.Add(F(ProblemType.InsufficientPoePower, Severity.Warning, Confidence.Confirmed, "", null, $"PoE budget {used:0}/{d.PoeBudgetW:0} W used", "Add power supply capacity or move powered devices to another switch.", 35));
            if (d.LastSuccessUtc is { } ls && (now - ls).TotalMinutes > 15)
                faults.Add(F(ProblemType.StaleMonitoringData, Severity.Info, Confidence.Confirmed, "", null, $"Monitoring data is stale (last success {ls.ToLocalTime():g})", "Check the monitoring service.", 10));

            var ports = await _store.GetPortsAsync(d.Id).ConfigureAwait(false);
            var events = await _store.GetPortEventsAsync(d.Id, null, now.AddHours(-24)).ConfigureAwait(false);
            var tests = await _store.GetCableTestsAsync(d.Id, null, 500).ConfigureAwait(false);
            var vlans = (await _store.GetVlansAsync(d.Id).ConfigureAwait(false)).Select(v => v.VlanId).ToList();
            foreach (var p in ports.Where(p => p.IsPhysical && p.MediaType != PortMediaType.Management))
            {
                var pe = events.Where(e => e.IfIndex == p.IfIndex && e.Event is "LinkUp" or "LinkDown" or "Flap").ToList();
                var test = tests.FirstOrDefault(x => x.IfIndex == p.IfIndex && x.Completed && (p.LastLinkDownUtc == null || x.TimestampUtc >= p.LastLinkDownUtc) && (now - x.TimestampUtc).TotalDays < 7);
                var hist = macs.Where(m => m.DeviceId == d.Id && m.IfIndex == p.IfIndex).Select(m => m.Mac).Distinct().Count();
                var a = _engine.Analyze(new PortEvidence
                {
                    Device = d, Port = p, NowUtc = now, CableTest = test, DeviceVlans = vlans, FlapsLastHour = pe.Count(e => e.TimestampUtc >= now.AddHours(-1)), Flaps24h = pe.Count, HistoricalEndpoints = hist,
                });
                foreach (var diag in a.Diagnoses.Where(x => x.Problem != ProblemType.Healthy && !(x.Severity == Severity.Info && x.Problem is ProblemType.CableDisconnected or ProblemType.AdministrativelyDisabled or ProblemType.RemoteDevicePoweredOff or ProblemType.UnknownCause)))
                {
                    if (p.IsUplink && p.OperStatus != OperStatus.Up && diag.Confidence >= Confidence.InsufficientInformation) continue; // covered by the uplink failure row
                    // Without a cable test a previously used port that went down is reported as an unexpected disconnection, not a cause.
                    var problem = diag.Problem == ProblemType.RemoteDevicePoweredOff && diag.Confidence == Confidence.InsufficientInformation ? ProblemType.UnexpectedDisconnection : diag.Problem;
                    var impact = (4 - (int)diag.Severity) * 15 + (p.IsUplink ? 30 : 0) + (diag.Confidence <= Confidence.HighlyProbable ? 10 : 0);
                    faults.Add(F(problem, p.IsUplink && diag.Severity is Severity.Minor or Severity.Warning ? Severity.Major : diag.Severity, diag.Confidence, p.Name, p.IfIndex,
                        string.Join(" | ", diag.Evidence.Take(3)), diag.Recommendations.FirstOrDefault() ?? "", impact));
                }
                // Uplinks that are down affect everything behind them.
                if (p.IsUplink && p.OperStatus != OperStatus.Up && p.AdminStatus == AdminStatus.Up)
                    faults.Add(F(ProblemType.UplinkFailure, Severity.Critical, Confidence.Confirmed, p.Name, p.IfIndex,
                        $"Uplink down ({p.UplinkReason}){(p.NeighborName.Length > 0 ? $"; neighbor {p.NeighborName}" : "")}", "Restore the uplink: check optics/cable and the far-end switch.", 95));
            }
        }

        // Keep first-detected times and resolution status across scans.
        foreach (var f in faults)
            if (previous.TryGetValue(Key(f), out var old)) { f.FirstDetectedUtc = old.FirstDetectedUtc; f.ResolutionStatus = old.ResolutionStatus; f.Id = old.Id; }
        var ordered = faults.OrderBy(f => f.Severity).ThenByDescending(f => f.ImpactScore).ToList();
        await _store.SaveFaultsAsync(projectId, ordered).ConfigureAwait(false);
        return ordered;
    }

    static string Key(FaultRecord f) => $"{f.DeviceId}|{f.IfIndex}|{f.Problem}|{(f.IfIndex == null ? f.Evidence.Split(' ').FirstOrDefault() : "")}";
}

public enum AvailabilityClass { InUse, Available, RecentlyActive, AdminDisabled, Reserved, Faulty }

public sealed class PortAvailability
{
    public required Device Device { get; init; }
    public required Port Port { get; init; }
    public AvailabilityClass Class { get; init; }
    public int? DaysUnused { get; init; }
    public bool NeverConnected { get; init; }
    public string Note { get; init; } = "";
    public bool PoeAvailable => Port.PoeCapable == true;
    public bool Fiber => Port.MediaType is not (PortMediaType.Rj45 or PortMediaType.Management);
}

public sealed class AvailablePortQuery
{
    public string? Site { get; init; }
    public string? Building { get; init; }
    public string? Floor { get; init; }
    public string? Cabinet { get; init; }
    public Vendor? Vendor { get; init; }
    public int? Vlan { get; init; }
    public long? MinSpeedMbps { get; init; }
    public bool RequirePoe { get; init; }
    public PortMediaType? MediaType { get; init; }
    public int? UnusedForDays { get; init; }
    public bool IncludeAdminDisabled { get; init; } = true;
    public bool IncludeRecentlyActive { get; init; }
}

/// <summary>
/// Available Ports Finder (spec §14). "Available" means admin-up (or disabled), not connected, not reserved, not an uplink and
/// not seen connected recently. A port that went down within the last 7 days is "recently active" (probably a temporarily
/// disconnected endpoint) and is not offered as available.
/// </summary>
public static class AvailablePortsFinder
{
    public const int RecentlyActiveDays = 7;

    public static PortAvailability Classify(Device d, Port p, DateTime nowUtc)
    {
        int? days = p.LastConnectedUtc is { } lc ? (int)(nowUtc - lc).TotalDays : p.FirstObservedUtc is { } fo ? (int)(nowUtc - fo).TotalDays : null;
        if (p.Reserved) return new() { Device = d, Port = p, Class = AvailabilityClass.Reserved, DaysUnused = days, Note = $"Reserved for {p.ReservedFor}" };
        if (p.OperStatus == OperStatus.Up) return new() { Device = d, Port = p, Class = AvailabilityClass.InUse };
        if (p.ErrDisabled) return new() { Device = d, Port = p, Class = AvailabilityClass.Faulty, Note = "err-disabled" };
        if (p.AdminStatus == AdminStatus.Down) return new() { Device = d, Port = p, Class = AvailabilityClass.AdminDisabled, DaysUnused = days, NeverConnected = !p.EverConnected, Note = "Administratively disabled" };
        if (p.IsUplink) return new() { Device = d, Port = p, Class = AvailabilityClass.RecentlyActive, Note = "Uplink port (down)" };
        if (p.EverConnected && p.LastConnectedUtc is { } last && (nowUtc - last).TotalDays < RecentlyActiveDays)
            return new() { Device = d, Port = p, Class = AvailabilityClass.RecentlyActive, DaysUnused = days, Note = $"Endpoint last connected {last.ToLocalTime():g} — probably temporarily disconnected" };
        return new()
        {
            Device = d, Port = p, Class = AvailabilityClass.Available, DaysUnused = days, NeverConnected = !p.EverConnected,
            Note = !p.EverConnected ? $"Never observed connected (monitored {days ?? 0} days)" : $"Unused for {days} days",
        };
    }

    public static IEnumerable<PortAvailability> Find(IEnumerable<Device> devices, IEnumerable<Port> ports, AvailablePortQuery q, DateTime nowUtc)
    {
        var byId = devices.ToDictionary(d => d.Id);
        foreach (var p in ports.Where(p => p.IsPhysical && p.MediaType is not (PortMediaType.Management or PortMediaType.Stack)))
        {
            if (!byId.TryGetValue(p.DeviceId, out var d)) continue;
            if (q.Site is { Length: > 0 } && !d.Site.Equals(q.Site, StringComparison.OrdinalIgnoreCase)) continue;
            if (q.Building is { Length: > 0 } && !d.Building.Equals(q.Building, StringComparison.OrdinalIgnoreCase)) continue;
            if (q.Floor is { Length: > 0 } && !d.Floor.Equals(q.Floor, StringComparison.OrdinalIgnoreCase)) continue;
            if (q.Cabinet is { Length: > 0 } && !d.Cabinet.Equals(q.Cabinet, StringComparison.OrdinalIgnoreCase)) continue;
            if (q.Vendor != null && d.Vendor != q.Vendor) continue;
            if (q.Vlan != null && p.AccessVlan != q.Vlan) continue;
            if (q.MinSpeedMbps != null && (p.MaxSpeedMbps ?? 0) < q.MinSpeedMbps) continue;
            if (q.RequirePoe && p.PoeCapable != true) continue;
            if (q.MediaType != null && p.MediaType != q.MediaType) continue;
            var c = Classify(d, p, nowUtc);
            var ok = c.Class == AvailabilityClass.Available || (q.IncludeAdminDisabled && c.Class == AvailabilityClass.AdminDisabled) || (q.IncludeRecentlyActive && c.Class == AvailabilityClass.RecentlyActive);
            if (!ok) continue;
            if (q.UnusedForDays is { } n && (c.DaysUnused ?? 0) < n) continue;
            yield return c;
        }
    }

    public sealed record SwitchCapacity(Device Device, int Total, int InUse, int Available, int Reserved, int Disabled, double UsedPercent, string Recommendation);

    /// <summary>Capacity report: which switches are full and which have spare ports, with expansion recommendations.</summary>
    public static List<SwitchCapacity> Capacity(IEnumerable<Device> devices, IEnumerable<Port> ports, DateTime nowUtc)
    {
        var list = new List<SwitchCapacity>();
        foreach (var g in ports.Where(p => p.IsPhysical && p.MediaType is not (PortMediaType.Management or PortMediaType.Stack)).GroupBy(p => p.DeviceId))
        {
            var d = devices.FirstOrDefault(x => x.Id == g.Key);
            if (d == null) continue;
            var cls = g.Select(p => Classify(d, p, nowUtc)).ToList();
            var total = cls.Count;
            var inUse = cls.Count(c => c.Class is AvailabilityClass.InUse or AvailabilityClass.RecentlyActive);
            var avail = cls.Count(c => c.Class == AvailabilityClass.Available);
            var res = cls.Count(c => c.Class == AvailabilityClass.Reserved);
            var dis = cls.Count(c => c.Class == AvailabilityClass.AdminDisabled);
            var pct = total == 0 ? 0 : 100.0 * (inUse + res) / total;
            var rec = pct >= 95 ? "Full — plan an additional switch or reclaim unused ports"
                : pct >= 80 ? "Nearly full — plan expansion"
                : avail + dis > total / 2 ? "Plenty of spare capacity"
                : "Capacity adequate";
            list.Add(new SwitchCapacity(d, total, inUse, avail, res, dis, Math.Round(pct, 1), rec));
        }
        return list.OrderByDescending(c => c.UsedPercent).ToList();
    }
}

public sealed class EndpointLocation
{
    public string Mac { get; init; } = "";
    public string IpAddress { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public Device? Switch { get; init; }
    public Port? Port { get; init; }
    public string PortName { get; init; } = "";
    public int? Vlan { get; init; }
    public DateTime FirstSeenUtc { get; init; }
    public DateTime LastSeenUtc { get; init; }
    public bool Current { get; init; }
    public bool IsEdgePort { get; init; }
    public string Confidence { get; init; } = "";
    public List<string> PreviousLocations { get; } = new();
    public string Status => Current ? Port?.OperStatus == OperStatus.Up ? "Connected" : "Learned (port state unknown)" : "Not currently seen";
}

/// <summary>
/// MAC/IP Locator (spec §15). Combines MAC tables, ARP and history; ports identified as uplinks are excluded as a final location.
/// If the address is only seen on uplinks, or on several edge ports, all candidates are returned and labelled.
/// </summary>
public sealed class EndpointLocator
{
    readonly INetworkStore _store;
    readonly IOuiLookup? _oui;
    public EndpointLocator(INetworkStore store, IOuiLookup? oui = null) { _store = store; _oui = oui; }

    public async Task<List<EndpointLocation>> LocateAsync(Guid projectId, string query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new();
        var devices = (await _store.GetDevicesAsync(projectId).ConfigureAwait(false)).ToDictionary(d => d.Id);
        var macs = await _store.GetMacEntriesAsync(projectId, includeHistory: true).ConfigureAwait(false);
        var arp = await _store.GetArpEntriesAsync(projectId).ConfigureAwait(false);
        var ports = (await _store.GetProjectPortsAsync(projectId).ConfigureAwait(false)).ToDictionary(p => (p.DeviceId, p.IfIndex));
        var ipToMac = arp.GroupBy(a => a.IpAddress).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.LastSeenUtc).First().Mac);
        var macToIp = arp.GroupBy(a => a.Mac).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.LastSeenUtc).First().IpAddress);

        HashSet<string> targetMacs = new();
        if (MacAddress.IsValid(query) || query.Count(Uri.IsHexDigit) >= 4 && query.Any(c => c is ':' or '-' or '.') && !IPAddress.TryParse(query, out _))
        {
            var norm = MacAddress.Normalize(query);
            if (MacAddress.IsValid(norm)) targetMacs.Add(norm);
            else foreach (var m in macs.Where(m => m.Mac.Replace(":", "").Contains(new string(query.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant()))) targetMacs.Add(m.Mac);
        }
        else if (IPAddress.TryParse(query, out var ip))
        {
            if (ipToMac.TryGetValue(ip.ToString(), out var mac)) targetMacs.Add(mac);
            foreach (var m in macs.Where(m => m.IpAddress == ip.ToString())) targetMacs.Add(m.Mac);
        }
        else if (int.TryParse(query, out var vlan) && vlan is > 0 and < 4095 && query.Length <= 4)
        {
            foreach (var m in macs.Where(m => m.Current && m.Vlan == vlan && !m.OnUplink)) targetMacs.Add(m.Mac);
        }
        else
        {
            foreach (var m in macs.Where(m => m.Hostname.Contains(query, StringComparison.OrdinalIgnoreCase))) targetMacs.Add(m.Mac);
            foreach (var p in ports.Values.Where(p => p.Alias.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Description.Equals(query, StringComparison.OrdinalIgnoreCase)))
                foreach (var m in macs.Where(m => m.Current && m.DeviceId == p.DeviceId && m.IfIndex == p.IfIndex)) targetMacs.Add(m.Mac);
        }

        var results = new List<EndpointLocation>();
        foreach (var mac in targetMacs.Take(200))
        {
            var entries = macs.Where(m => m.Mac == mac).OrderByDescending(m => m.LastSeenUtc).ToList();
            var current = entries.Where(e => e.Current).ToList();
            var edge = current.Where(e => !e.OnUplink && !(ports.TryGetValue((e.DeviceId, e.IfIndex), out var pp) && pp.IsUplink)).ToList();
            var chosen = edge.Count > 0 ? edge : current.Count > 0 ? current : entries.Take(1).ToList();
            var confidence = edge.Count == 1 ? "Edge port (single location)" : edge.Count > 1 ? "Multiple edge ports — ambiguous (hub, unmanaged switch or VM host?)"
                : current.Count > 0 ? "Seen only on uplinks — the endpoint is behind a switch that is not monitored" : "Historical location only";
            foreach (var e in chosen)
            {
                devices.TryGetValue(e.DeviceId, out var sw);
                ports.TryGetValue((e.DeviceId, e.IfIndex), out var port);
                var loc = new EndpointLocation
                {
                    Mac = mac, IpAddress = e.IpAddress.Length > 0 ? e.IpAddress : macToIp.GetValueOrDefault(mac, ""), Hostname = e.Hostname,
                    Manufacturer = e.Manufacturer.Length > 0 ? e.Manufacturer : _oui?.Lookup(mac) ?? "", Switch = sw, Port = port, PortName = e.PortName, Vlan = e.Vlan,
                    FirstSeenUtc = e.FirstSeenUtc, LastSeenUtc = e.LastSeenUtc, Current = e.Current, IsEdgePort = !e.OnUplink && port?.IsUplink != true, Confidence = confidence,
                };
                foreach (var h in entries.Where(h => !h.Current && (h.DeviceId != e.DeviceId || h.IfIndex != e.IfIndex)).Take(10))
                    loc.PreviousLocations.Add($"{(devices.TryGetValue(h.DeviceId, out var hd) ? hd.ToString() : "?")} {h.PortName} (until {h.LastSeenUtc.ToLocalTime():g})");
                results.Add(loc);
            }
        }
        return results.OrderByDescending(r => r.Current).ThenByDescending(r => r.IsEdgePort).ThenByDescending(r => r.LastSeenUtc).ToList();
    }
}

/// <summary>Maps a MAC OUI to a manufacturer from an imported IEEE registry file (no list is bundled or invented).</summary>
public interface IOuiLookup
{
    string? Lookup(string mac);
}

public sealed class OuiRegistry : IOuiLookup
{
    readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    public int Count => _map.Count;

    /// <summary>Loads the IEEE "oui.csv" (Registry,Assignment,Organization Name,...) or "oui.txt" "(hex)" format.</summary>
    public int Load(string path)
    {
        _map.Clear();
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith("MA-L,", StringComparison.Ordinal))
            {
                var parts = SplitCsv(line);
                if (parts.Count >= 3 && parts[1].Length == 6) _map[parts[1]] = parts[2];
            }
            else if (line.Contains("(hex)"))
            {
                var hex = line[..line.IndexOf("(hex)", StringComparison.Ordinal)].Trim().Replace("-", "");
                if (hex.Length == 6) _map[hex] = line[(line.IndexOf("(hex)", StringComparison.Ordinal) + 5)..].Trim();
            }
        }
        return _map.Count;
    }

    public string? Lookup(string mac)
    {
        var hex = MacAddress.Normalize(mac).Replace(":", "");
        return hex.Length >= 6 && _map.TryGetValue(hex[..6], out var v) ? v : null;
    }

    static List<string> SplitCsv(string line)
    {
        var r = new List<string>(); var sb = new System.Text.StringBuilder(); var q = false;
        foreach (var c in line)
        {
            if (c == '"') q = !q;
            else if (c == ',' && !q) { r.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        r.Add(sb.ToString());
        return r;
    }
}
