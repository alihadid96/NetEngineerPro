using System.Globalization;
using System.Net;
using System.Text;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Diagnostics;

namespace NetEngineerPro.Reporting;

public sealed class ReportTable
{
    public List<string> Columns { get; } = new();
    public List<List<string>> Rows { get; } = new();
    /// <summary>Optional per-row severity used for colouring (critical/major/minor/warning/ok/info).</summary>
    public List<string> RowTones { get; } = new();
    public ReportTable(params string[] cols) { Columns.AddRange(cols); }
    public void Add(string tone, params object?[] cells) { Rows.Add(cells.Select(c => c switch { null => "—", double d => d.ToString("0.##", CultureInfo.InvariantCulture), DateTime dt => dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), _ => c.ToString() ?? "" }).ToList()); RowTones.Add(tone); }
}

public sealed class ReportChart
{
    public string Title { get; init; } = "";
    public string Kind { get; init; } = "bar"; // bar | line
    public List<string> Labels { get; } = new();
    public List<(string Name, List<double> Values)> Series { get; } = new();
    public string Unit { get; init; } = "";
}

public sealed class ReportSection
{
    public string Heading { get; init; } = "";
    public List<string> Paragraphs { get; } = new();
    public List<string> Bullets { get; } = new();
    public ReportTable? Table { get; set; }
    public ReportChart? Chart { get; set; }
}

public sealed class ReportDocument
{
    public string Title { get; init; } = "";
    public string Subtitle { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string LogoPath { get; set; } = "";
    public string Site { get; set; } = "All sites";
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public string GeneratedBy { get; set; } = "";
    public bool Simulated { get; set; }
    public List<string> ExecutiveSummary { get; } = new();
    public List<(string Label, string Value, string Tone)> Kpis { get; } = new();
    public List<ReportSection> Sections { get; } = new();
    public List<string> Recommendations { get; } = new();
}

public enum ReportKind
{
    NetworkHealthDaily, NetworkHealthWeekly, NetworkHealthMonthly, SwitchInventory, SwitchAvailability, ConnectedPorts, DisconnectedPorts, AvailablePorts, UnusedPorts,
    CableAndPortFaults, InterfaceErrors, VlanAssignments, PoeUtilization, FiberHealth, BandwidthUtilization, NetworkCapacity, ConfigBackupStatus, ConfigurationChanges,
    FirmwareInventory, Alarms, AuditLog,
}

/// <summary>Builds report documents from collected data only. Values that were never collected appear as "—" (not available).</summary>
public sealed class ReportBuilder
{
    readonly INetworkStore _store;
    readonly DiagnosticEngine _engine;
    public ReportBuilder(INetworkStore store, DiagnosticEngine engine) { _store = store; _engine = engine; }

    public static string Title(ReportKind k) => k switch
    {
        ReportKind.NetworkHealthDaily => "Daily network health report",
        ReportKind.NetworkHealthWeekly => "Weekly network health report",
        ReportKind.NetworkHealthMonthly => "Monthly network health report",
        ReportKind.SwitchInventory => "Switch inventory",
        ReportKind.SwitchAvailability => "Switch availability",
        ReportKind.ConnectedPorts => "Connected ports",
        ReportKind.DisconnectedPorts => "Disconnected ports",
        ReportKind.AvailablePorts => "Available ports",
        ReportKind.UnusedPorts => "Unused ports (30+ days)",
        ReportKind.CableAndPortFaults => "Cable faults and suspected switch-port faults",
        ReportKind.InterfaceErrors => "Interface error statistics",
        ReportKind.VlanAssignments => "VLAN assignments",
        ReportKind.PoeUtilization => "PoE utilization",
        ReportKind.FiberHealth => "Fiber and transceiver health",
        ReportKind.BandwidthUtilization => "Bandwidth utilization",
        ReportKind.NetworkCapacity => "Network capacity",
        ReportKind.ConfigBackupStatus => "Configuration backup status",
        ReportKind.ConfigurationChanges => "Configuration changes",
        ReportKind.FirmwareInventory => "Firmware inventory",
        ReportKind.Alarms => "Alarms and incidents",
        ReportKind.AuditLog => "Audit log",
        _ => k.ToString(),
    };

    public async Task<ReportDocument> BuildAsync(NetworkProject project, ReportKind kind, string? site = null, string user = "")
    {
        var now = DateTime.UtcNow;
        var devices = (await _store.GetDevicesAsync(project.Id).ConfigureAwait(false)).Where(d => site == null || d.Site == site).ToList();
        var ids = devices.Select(d => d.Id).ToHashSet();
        var ports = (await _store.GetProjectPortsAsync(project.Id).ConfigureAwait(false)).Where(p => ids.Contains(p.DeviceId)).ToList();
        var byId = devices.ToDictionary(d => d.Id);
        var phys = ports.Where(p => p.IsPhysical && p.MediaType is not (PortMediaType.Management or PortMediaType.Stack)).ToList();
        var doc = new ReportDocument { Title = Title(kind), CompanyName = project.CompanyName, Site = site ?? "All sites", Simulated = project.IsSimulation, GeneratedBy = user, Subtitle = project.Name };
        string Dev(Port p) => byId.TryGetValue(p.DeviceId, out var d) ? d.ToString() : "?";
        string SiteOf(Port p) => byId.TryGetValue(p.DeviceId, out var d) ? d.Site : "";

        void AddPortKpis()
        {
            doc.Kpis.Add(("Switches", devices.Count.ToString(), ""));
            doc.Kpis.Add(("Online", devices.Count(d => d.Status == DeviceStatus.Online).ToString(), "ok"));
            doc.Kpis.Add(("Offline/unreachable", devices.Count(d => d.Status is DeviceStatus.Offline or DeviceStatus.Unreachable).ToString(), devices.Any(d => d.Status is DeviceStatus.Offline or DeviceStatus.Unreachable) ? "critical" : "ok"));
            doc.Kpis.Add(("Physical ports", phys.Count.ToString(), ""));
            doc.Kpis.Add(("Connected", phys.Count(p => p.OperStatus == OperStatus.Up).ToString(), "ok"));
            doc.Kpis.Add(("Disconnected", phys.Count(p => p.OperStatus != OperStatus.Up && p.AdminStatus == AdminStatus.Up).ToString(), ""));
            doc.Kpis.Add(("Disabled", phys.Count(p => p.AdminStatus == AdminStatus.Down).ToString(), ""));
        }

        switch (kind)
        {
            case ReportKind.NetworkHealthDaily or ReportKind.NetworkHealthWeekly or ReportKind.NetworkHealthMonthly:
            {
                var days = kind == ReportKind.NetworkHealthDaily ? 1 : kind == ReportKind.NetworkHealthWeekly ? 7 : 30;
                var faults = (await _store.GetFaultsAsync(project.Id).ConfigureAwait(false)).Where(f => ids.Contains(f.DeviceId)).ToList();
                var alarms = (await _store.GetAlarmsAsync(project.Id, false, now.AddDays(-days)).ConfigureAwait(false)).Where(a => a.DeviceId == null || ids.Contains(a.DeviceId.Value)).ToList();
                var score = HealthScore.Compute(devices, phys, faults);
                doc.Subtitle = $"{project.Name} — last {days} day(s)";
                AddPortKpis();
                doc.Kpis.Insert(0, ("Health score", $"{score}/100", score >= 85 ? "ok" : score >= 65 ? "warning" : "critical"));
                doc.ExecutiveSummary.Add($"{devices.Count(d => d.Status == DeviceStatus.Online)} of {devices.Count} switches are online; {faults.Count(f => f.Severity <= Severity.Major)} critical/major findings are open.");
                doc.ExecutiveSummary.Add($"{alarms.Count} alarm(s) were raised in the period, {alarms.Count(a => a.Cleared)} have cleared.");
                var avail = await AvailabilityAsync(devices, now.AddDays(-days), now).ConfigureAwait(false);
                if (avail.Count > 0) doc.ExecutiveSummary.Add($"Measured availability (polls answered) over the period: {avail.Values.Average():0.00}%.");
                var s1 = new ReportSection { Heading = "Open findings (Network Health Scan)" };
                s1.Table = new ReportTable("Severity", "Confidence", "Switch", "Interface", "Problem", "Evidence", "Recommended action");
                foreach (var f in faults.Take(200)) s1.Table.Add(Tone(f.Severity), f.Severity, f.Confidence, f.DeviceName, f.Interface, Labels.Problem(f.Problem), f.Evidence, f.Recommendation);
                if (faults.Count == 0) s1.Paragraphs.Add("No open findings.");
                doc.Sections.Add(s1);
                var s2 = new ReportSection { Heading = "Switch availability" };
                s2.Chart = new ReportChart { Title = "Availability %", Kind = "bar", Unit = "%" };
                s2.Chart.Series.Add(("Availability", new List<double>()));
                foreach (var d in devices) { s2.Chart.Labels.Add(d.ToString()); s2.Chart.Series[0].Values.Add(avail.TryGetValue(d.Id, out var v) ? v : 0); }
                doc.Sections.Add(s2);
                var s3 = new ReportSection { Heading = "Manufacturer summary" };
                s3.Table = new ReportTable("Manufacturer", "Switches", "Online", "Ports", "Connected", "Faults");
                foreach (var g in devices.GroupBy(d => d.Vendor))
                {
                    var vp = phys.Where(p => g.Any(d => d.Id == p.DeviceId)).ToList();
                    s3.Table.Add("", g.Key, g.Count(), g.Count(d => d.Status == DeviceStatus.Online), vp.Count, vp.Count(p => p.OperStatus == OperStatus.Up), faults.Count(f => f.Vendor == g.Key));
                }
                doc.Sections.Add(s3);
                foreach (var f in faults.Where(f => f.Severity <= Severity.Major).Take(10)) doc.Recommendations.Add($"{f.DeviceName} {f.Interface}: {f.Recommendation}");
                break;
            }
            case ReportKind.SwitchInventory or ReportKind.SwitchAvailability:
            {
                AddPortKpis();
                var avail = await AvailabilityAsync(devices, now.AddDays(-30), now).ConfigureAwait(false);
                var s = new ReportSection { Heading = "Switches" };
                s.Table = kind == ReportKind.SwitchInventory
                    ? new ReportTable("Hostname", "IP address", "Manufacturer", "Model", "Serial number", "Firmware", "Site", "Building", "Floor", "Cabinet", "Role", "Status")
                    : new ReportTable("Hostname", "IP address", "Site", "Status", "Uptime", "Availability 30 d", "Last successful poll");
                foreach (var d in devices.OrderBy(d => d.Site).ThenBy(d => d.Hostname))
                {
                    if (kind == ReportKind.SwitchInventory) s.Table.Add(StatusTone(d.Status), d.Hostname, d.ManagementIp, d.Vendor, d.Model, d.SerialNumber, d.FirmwareVersion, d.Site, d.Building, d.Floor, d.Cabinet, d.Role, d.Status);
                    else s.Table.Add(StatusTone(d.Status), d.Hostname, d.ManagementIp, d.Site, d.Status, CounterMath.FormatUptime(d.UptimeSeconds), avail.TryGetValue(d.Id, out var a) ? $"{a:0.00}%" : "—", d.LastSuccessUtc);
                }
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.ConnectedPorts or ReportKind.DisconnectedPorts:
            {
                AddPortKpis();
                var connected = kind == ReportKind.ConnectedPorts;
                var list = phys.Where(p => connected ? p.OperStatus == OperStatus.Up : p.OperStatus != OperStatus.Up).OrderBy(Dev).ThenBy(p => p.IfIndex).ToList();
                var s = new ReportSection { Heading = connected ? $"{list.Count} connected ports" : $"{list.Count} disconnected ports" };
                s.Table = connected ? new ReportTable("Site", "Switch", "Port", "Description", "Speed", "Duplex", "VLAN", "Neighbor / endpoints", "Utilization")
                                    : new ReportTable("Site", "Switch", "Port", "Description", "Admin", "Last connected", "Classification");
                foreach (var p in list)
                {
                    if (connected) s.Table.Add("ok", SiteOf(p), Dev(p), p.Name, p.Alias, CounterMath.FormatSpeed(p.SpeedMbps), p.Duplex, p.Mode == SwitchportMode.Trunk ? $"trunk {p.AllowedVlans}" : p.AccessVlan?.ToString(), p.NeighborName.Length > 0 ? p.NeighborName : $"{p.EndpointCount} MAC", p.UtilizationPercent is { } u ? $"{u:0}%" : "—");
                    else
                    {
                        var a = _engine.Passive(byId[p.DeviceId], p);
                        s.Table.Add(a.VisualState is PortVisualState.ConfirmedFault ? "critical" : a.VisualState == PortVisualState.SuspectedFault ? "major" : "", SiteOf(p), Dev(p), p.Name, p.Alias, p.AdminStatus, p.EverConnected ? p.LastConnectedUtc : "never", a.StatusLabel);
                    }
                }
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.AvailablePorts or ReportKind.UnusedPorts:
            {
                var q = new AvailablePortQuery { UnusedForDays = kind == ReportKind.UnusedPorts ? 30 : null, IncludeAdminDisabled = true };
                var list = AvailablePortsFinder.Find(devices, ports, q, now).ToList();
                doc.Kpis.Add(("Available", list.Count(x => x.Class == AvailabilityClass.Available).ToString(), "ok"));
                doc.Kpis.Add(("Admin-disabled", list.Count(x => x.Class == AvailabilityClass.AdminDisabled).ToString(), ""));
                doc.Kpis.Add(("PoE-capable", list.Count(x => x.PoeAvailable).ToString(), ""));
                doc.Kpis.Add(("Fiber", list.Count(x => x.Fiber).ToString(), ""));
                doc.ExecutiveSummary.Add("Ports that were connected within the last 7 days are excluded (temporarily disconnected endpoints). Reserved ports are excluded.");
                var s = new ReportSection { Heading = "Ports" };
                s.Table = new ReportTable("Site", "Building", "Floor", "Cabinet", "Switch", "Port", "Type", "Max speed", "PoE", "VLAN", "Days unused", "Note");
                foreach (var a in list.OrderBy(x => x.Device.Site).ThenBy(x => x.Device.Hostname).ThenBy(x => x.Port.IfIndex))
                    s.Table.Add("", a.Device.Site, a.Device.Building, a.Device.Floor, a.Device.Cabinet, a.Device, a.Port.Name, a.Port.MediaType, CounterMath.FormatSpeed(a.Port.MaxSpeedMbps), a.PoeAvailable ? "Yes" : "No", a.Port.AccessVlan, a.NeverConnected ? "never used" : a.DaysUnused?.ToString(), a.Note);
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.NetworkCapacity:
            {
                var cap = AvailablePortsFinder.Capacity(devices, ports, now);
                var s = new ReportSection { Heading = "Capacity by switch" };
                s.Table = new ReportTable("Switch", "Site", "Ports", "In use", "Available", "Reserved", "Disabled", "Used %", "Recommendation");
                foreach (var c in cap) s.Table.Add(c.UsedPercent >= 95 ? "critical" : c.UsedPercent >= 80 ? "warning" : "ok", c.Device, c.Device.Site, c.Total, c.InUse, c.Available, c.Reserved, c.Disabled, c.UsedPercent, c.Recommendation);
                s.Chart = new ReportChart { Title = "Port usage %", Unit = "%" }; s.Chart.Series.Add(("Used %", cap.Select(c => c.UsedPercent).ToList())); s.Chart.Labels.AddRange(cap.Select(c => c.Device.ToString()));
                doc.Sections.Add(s);
                foreach (var c in cap.Where(c => c.UsedPercent >= 80)) doc.Recommendations.Add($"{c.Device}: {c.Recommendation}");
                break;
            }
            case ReportKind.CableAndPortFaults or ReportKind.InterfaceErrors:
            {
                var tests = new List<CableTestResult>();
                foreach (var d in devices) tests.AddRange(await _store.GetCableTestsAsync(d.Id, null, 200).ConfigureAwait(false));
                var faults = (await _store.GetFaultsAsync(project.Id).ConfigureAwait(false)).Where(f => ids.Contains(f.DeviceId)).ToList();
                if (kind == ReportKind.CableAndPortFaults)
                {
                    var cable = faults.Where(f => f.Problem is ProblemType.OpenCablePair or ProblemType.ShortedCablePair or ProblemType.EthernetCableDamaged or ProblemType.PoorCableTermination or ProblemType.ExcessiveCableLength or ProblemType.SuspectedFaultySwitchPort or ProblemType.CableDisconnected or ProblemType.FiberCableProblem).ToList();
                    var s = new ReportSection { Heading = "Findings" };
                    s.Table = new ReportTable("Switch", "Interface", "Problem", "Confidence", "Severity", "Evidence", "Recommendation");
                    foreach (var f in cable) s.Table.Add(Tone(f.Severity), f.DeviceName, f.Interface, Labels.Problem(f.Problem), f.Confidence, f.Severity, f.Evidence, f.Recommendation);
                    if (cable.Count == 0) s.Paragraphs.Add("No cable or port faults in the current Network Health Scan.");
                    doc.Sections.Add(s);
                    var t = new ReportSection { Heading = "Cable test history" };
                    t.Table = new ReportTable("Time", "Switch", "Port", "Method", "Result", "Length / fault distance");
                    foreach (var r in tests.OrderByDescending(x => x.TimestampUtc).Take(200))
                        t.Table.Add(r.AllPairs(CablePairStatus.Normal) ? "ok" : "major", r.TimestampUtc, byId.TryGetValue(r.DeviceId, out var dd) ? dd.ToString() : "?", r.PortName, r.Method,
                            string.Join(", ", r.Pairs.Select(p => $"{p.Pair}:{p.Status}")), r.CableLengthMeters is { } l ? $"{l:0} m" : string.Join(", ", r.Pairs.Where(p => p.FaultDistanceMeters != null).Select(p => $"{p.Pair} @ {p.FaultDistanceMeters:0} m")));
                    doc.Sections.Add(t);
                    doc.ExecutiveSummary.Add("Hardware port faults are only reported as confirmed when swap tests were recorded; disconnected ports are not treated as defective.");
                }
                else
                {
                    var s = new ReportSection { Heading = "Ports with errors" };
                    s.Table = new ReportTable("Switch", "Port", "CRC/min", "Input errors/min", "Discards/min", "Total CRC", "Link changes 24 h");
                    foreach (var p in phys.Where(p => (p.CrcPerMinute ?? 0) > 0 || (p.ErrorsPerMinute ?? 0) > 0 || (p.DiscardsPerMinute ?? 0) > 0 || p.FlapCount24h > 0).OrderByDescending(p => p.CrcPerMinute ?? 0))
                        s.Table.Add((p.CrcPerMinute ?? 0) >= _engine.Thresholds.CrcPerMinuteWarning ? "major" : "", Dev(p), p.Name, p.CrcPerMinute, p.ErrorsPerMinute, p.DiscardsPerMinute, p.CrcErrors, p.FlapCount24h);
                    doc.Sections.Add(s);
                }
                break;
            }
            case ReportKind.VlanAssignments:
            {
                var s = new ReportSection { Heading = "Port VLAN assignments" };
                s.Table = new ReportTable("Switch", "Port", "Mode", "Access VLAN", "Native VLAN", "Allowed VLANs", "Description");
                foreach (var p in phys.Where(p => p.Mode != SwitchportMode.Unknown).OrderBy(Dev).ThenBy(p => p.IfIndex)) s.Table.Add("", Dev(p), p.Name, p.Mode, p.AccessVlan, p.NativeVlan, p.AllowedVlans, p.Alias);
                doc.Sections.Add(s);
                var v = new ReportSection { Heading = "VLANs per switch" };
                v.Table = new ReportTable("Switch", "VLAN", "Name", "Access ports");
                foreach (var d in devices)
                    foreach (var vl in (await _store.GetVlansAsync(d.Id).ConfigureAwait(false)).OrderBy(x => x.VlanId))
                        v.Table.Add("", d, vl.VlanId, vl.Name, phys.Count(p => p.DeviceId == d.Id && p.AccessVlan == vl.VlanId && p.Mode == SwitchportMode.Access));
                doc.Sections.Add(v);
                break;
            }
            case ReportKind.PoeUtilization:
            {
                var s = new ReportSection { Heading = "PoE budget by switch" };
                s.Table = new ReportTable("Switch", "Budget (W)", "Consumed (W)", "Used %", "Delivering ports", "Faulted ports");
                foreach (var d in devices.Where(d => d.PoeBudgetW > 0))
                {
                    var used = d.PoeConsumedW ?? 0; var pct = used / d.PoeBudgetW!.Value * 100;
                    s.Table.Add(pct >= 90 ? "warning" : "ok", d, d.PoeBudgetW, d.PoeConsumedW, Math.Round(pct, 1), phys.Count(p => p.DeviceId == d.Id && p.PoeStatus.Contains("Delivering")), phys.Count(p => p.DeviceId == d.Id && p.PoeStatus.Contains("ault")));
                }
                s.Chart = new ReportChart { Title = "PoE consumption (W)", Unit = "W" };
                s.Chart.Series.Add(("Consumed", devices.Where(d => d.PoeBudgetW > 0).Select(d => d.PoeConsumedW ?? 0).ToList()));
                s.Chart.Series.Add(("Budget", devices.Where(d => d.PoeBudgetW > 0).Select(d => d.PoeBudgetW ?? 0).ToList()));
                s.Chart.Labels.AddRange(devices.Where(d => d.PoeBudgetW > 0).Select(d => d.ToString()));
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.FiberHealth:
            {
                var s = new ReportSection { Heading = "Transceivers" };
                s.Table = new ReportTable("Switch", "Port", "Status", "Type", "RX dBm", "TX dBm", "RX low warn", "RX low alarm", "Temp °C", "Assessment");
                foreach (var p in phys.Where(p => p.MediaType is not PortMediaType.Rj45).OrderBy(Dev))
                {
                    var a = _engine.Passive(byId[p.DeviceId], p);
                    var tone = a.Diagnoses.Any(x => x.Problem is ProblemType.LowOpticalSignal or ProblemType.FiberCableProblem) ? "major" : p.OperStatus == OperStatus.Up ? "ok" : "";
                    s.Table.Add(tone, Dev(p), p.Name, p.OperStatus, p.SfpType, p.RxPowerDbm, p.TxPowerDbm, p.RxLowWarnDbm, p.RxLowAlarmDbm, p.SfpTemperatureC, a.StatusLabel);
                }
                s.Paragraphs.Add("DOM values are read over SSH during Diagnose Port / Fiber Diagnostics; '—' means not collected or not supported. Thresholds are the transceiver's own, never universal limits.");
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.BandwidthUtilization:
            {
                var s = new ReportSection { Heading = "Busiest interfaces (current rate)" };
                s.Table = new ReportTable("Switch", "Port", "Speed", "In", "Out", "Utilization", "Uplink");
                foreach (var p in phys.Where(p => p.UtilizationPercent != null).OrderByDescending(p => p.UtilizationPercent).Take(50))
                    s.Table.Add((p.UtilizationPercent ?? 0) >= _engine.Thresholds.UtilizationWarning ? "warning" : "", Dev(p), p.Name, CounterMath.FormatSpeed(p.SpeedMbps), CounterMath.FormatBps(p.InBps), CounterMath.FormatBps(p.OutBps), $"{p.UtilizationPercent:0}%", p.IsUplink ? "Yes" : "");
                s.Paragraphs.Add("Interface-level SNMP counter rates. Endpoint-level traffic (top talkers) requires flow telemetry and is not inferred.");
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.ConfigBackupStatus or ReportKind.ConfigurationChanges:
            {
                var s = new ReportSection { Heading = kind == ReportKind.ConfigBackupStatus ? "Last backup per switch" : "Configuration versions" };
                s.Table = kind == ReportKind.ConfigBackupStatus ? new ReportTable("Switch", "Last attempt", "Result", "Last successful", "Versions", "Error") : new ReportTable("Switch", "Time", "Trigger", "Lines", "SHA-256", "Changed");
                foreach (var d in devices)
                {
                    var b = await _store.GetConfigBackupsAsync(d.Id).ConfigureAwait(false);
                    if (kind == ReportKind.ConfigBackupStatus)
                    {
                        var last = b.FirstOrDefault(); var ok = b.FirstOrDefault(x => x.Success);
                        s.Table.Add(last == null ? "warning" : last.Success ? "ok" : "major", d, last?.TimestampUtc, last == null ? "never backed up" : last.Success ? "Success" : "Failed", ok?.TimestampUtc, b.Count(x => x.Success), last?.Error);
                    }
                    else
                    {
                        var ordered = b.Where(x => x.Success).OrderBy(x => x.TimestampUtc).ToList();
                        for (var i = 0; i < ordered.Count; i++)
                            s.Table.Add(i > 0 && ordered[i].Sha256 != ordered[i - 1].Sha256 ? "warning" : "", d, ordered[i].TimestampUtc, ordered[i].Trigger, ordered[i].Lines, ordered[i].Sha256[..Math.Min(12, ordered[i].Sha256.Length)], i > 0 && ordered[i].Sha256 != ordered[i - 1].Sha256 ? "Yes" : "");
                    }
                }
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.FirmwareInventory:
            {
                var s = new ReportSection { Heading = "Firmware by model" };
                s.Table = new ReportTable("Manufacturer", "Model", "Operating system", "Firmware", "Switches", "Hardware revision");
                foreach (var g in devices.GroupBy(d => (d.Vendor, d.Model, d.OperatingSystem, d.FirmwareVersion)).OrderBy(g => g.Key.Vendor))
                    s.Table.Add("", g.Key.Vendor, g.Key.Model, g.Key.OperatingSystem, g.Key.FirmwareVersion, string.Join(", ", g.Select(d => d.Hostname)), string.Join(", ", g.Select(d => d.HardwareRevision).Distinct()));
                s.Paragraphs.Add("Vendor support status, advisories and end-of-life dates are shown only when verified information has been imported (Firmware Management); nothing is assumed.");
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.Alarms:
            {
                var alarms = (await _store.GetAlarmsAsync(project.Id, false, now.AddDays(-30)).ConfigureAwait(false)).Where(a => a.DeviceId == null || ids.Contains(a.DeviceId.Value)).OrderByDescending(a => a.FirstSeenUtc).ToList();
                doc.Kpis.Add(("Alarms (30 d)", alarms.Count.ToString(), ""));
                doc.Kpis.Add(("Active", alarms.Count(a => !a.Cleared).ToString(), alarms.Any(a => !a.Cleared && a.Severity <= Severity.Major) ? "critical" : "ok"));
                var mttr = alarms.Where(a => a.Cleared && a.ClearedUtc != null).Select(a => (a.ClearedUtc!.Value - a.FirstSeenUtc).TotalMinutes).ToList();
                if (mttr.Count > 0) doc.Kpis.Add(("Mean time to clear", $"{mttr.Average():0} min", ""));
                var s = new ReportSection { Heading = "Alarm history" };
                s.Table = new ReportTable("First seen", "Severity", "Type", "Device", "Port", "Message", "Count", "Status");
                foreach (var a in alarms) s.Table.Add(Tone(a.Severity), a.FirstSeenUtc, a.Severity, a.Type, a.DeviceName, a.PortName, a.Message, a.Count, a.Cleared ? $"Cleared {a.ClearedUtc?.ToLocalTime():g}" : a.Acknowledged ? $"Acknowledged by {a.AcknowledgedBy}" : "Active");
                doc.Sections.Add(s);
                break;
            }
            case ReportKind.AuditLog:
            {
                var audit = await _store.GetAuditAsync(now.AddDays(-90)).ConfigureAwait(false);
                var broken = AuditChain.Verify(audit.OrderBy(a => a.Id));
                doc.ExecutiveSummary.Add(broken == null ? "Audit hash chain verified: no record has been modified or removed." : $"WARNING: audit hash chain broken at record {broken}.");
                var s = new ReportSection { Heading = "Administrative actions" };
                s.Table = new ReportTable("Time", "User", "Device", "Interface", "Operation", "Proposed", "Result", "Approval");
                foreach (var a in audit.OrderByDescending(a => a.TimestampUtc)) s.Table.Add(a.Result.StartsWith("Success") ? "ok" : "major", a.TimestampUtc, a.User, a.DeviceName, a.Interface, a.Operation, a.ProposedConfiguration, a.Result, a.Approval);
                doc.Sections.Add(s);
                break;
            }
        }
        return doc;
    }

    /// <summary>Troubleshooting report for one port (Diagnose Port).</summary>
    public static ReportDocument PortReport(DiagnosticReport r, NetworkProject project)
    {
        var doc = new ReportDocument { Title = $"Port troubleshooting — {r.Device} {r.Port.Name}", CompanyName = project.CompanyName, Subtitle = project.Name, Simulated = r.Origin == DataOrigin.Simulated, GeneratedBy = r.User, GeneratedUtc = r.GeneratedUtc };
        var p = r.Port; var a = r.Assessment;
        doc.Kpis.Add(("Device", r.Device.ToString(), ""));
        doc.Kpis.Add(("Manufacturer", r.Device.Vendor.ToString(), ""));
        doc.Kpis.Add(("Interface", p.Name, ""));
        doc.Kpis.Add(("Admin / oper", $"{p.AdminStatus} / {p.OperStatus}", p.OperStatus == OperStatus.Up ? "ok" : "warning"));
        doc.Kpis.Add(("Verdict", a.StatusLabel, a.VisualState is PortVisualState.ConfirmedFault ? "critical" : a.VisualState == PortVisualState.SuspectedFault ? "major" : a.VisualState == PortVisualState.Connected ? "ok" : ""));
        var prim = a.Primary;
        doc.ExecutiveSummary.Add($"{Labels.Problem(prim.Problem)} — {Labels.Confidence(prim.Confidence)}. {prim.ProbableCause}");
        if (prim.FaultDistanceMeters is { } fd) doc.ExecutiveSummary.Add($"Estimated fault distance: {fd:0} m from the switch.");
        foreach (var d in a.Diagnoses)
        {
            var s = new ReportSection { Heading = $"{Labels.Problem(d.Problem)} — {d.Severity}, {Labels.Confidence(d.Confidence)}" };
            s.Paragraphs.Add(d.ProbableCause);
            if (d.FaultDistanceMeters != null) s.Paragraphs.Add($"Estimated fault distance: {d.FaultDistanceMeters:0} m. Physical intervention required: {(d.PhysicalInterventionRequired ? "yes" : "no")}.");
            s.Bullets.AddRange(d.Evidence.Select(e => "Evidence: " + e));
            s.Bullets.AddRange(d.Recommendations.Select(e => "Action: " + e));
            s.Bullets.AddRange(d.AdditionalTests.Select(e => "Additional test: " + e));
            doc.Sections.Add(s);
        }
        var steps = new ReportSection { Heading = "Troubleshooting workflow" };
        steps.Table = new ReportTable("#", "Step", "Result", "Detail");
        foreach (var st in r.Steps) steps.Table.Add(st.Status switch { StepStatus.Failed => "critical", StepStatus.Warning => "warning", StepStatus.Ok => "ok", _ => "" }, st.Number, st.Title, st.Status, st.Detail);
        doc.Sections.Add(steps);
        if (r.CableTest != null)
        {
            var ct = new ReportSection { Heading = $"Cable test {r.CableTest.TimestampUtc.ToLocalTime():g} ({r.CableTest.Method})" };
            ct.Table = new ReportTable("Pair", "Status", "Length (m)", "Fault distance (m)", "Accuracy (±m)");
            foreach (var pr in r.CableTest.Pairs) ct.Table.Add(pr.Status == CablePairStatus.Normal ? "ok" : "major", pr.Pair, pr.Status, pr.LengthMeters, pr.FaultDistanceMeters, pr.AccuracyMeters);
            ct.Paragraphs.Add("Raw output:\n" + r.CableTest.RawOutput);
            doc.Sections.Add(ct);
        }
        if (r.HistoryNotes.Count > 0) { var h = new ReportSection { Heading = "History" }; h.Bullets.AddRange(r.HistoryNotes); doc.Sections.Add(h); }
        if (r.Limitations.Count > 0) { var l = new ReportSection { Heading = "Limitations" }; l.Bullets.AddRange(r.Limitations); doc.Sections.Add(l); }
        doc.Recommendations.AddRange(prim.Recommendations);
        return doc;
    }

    async Task<Dictionary<Guid, double>> AvailabilityAsync(List<Device> devices, DateTime from, DateTime to)
    {
        var r = new Dictionary<Guid, double>();
        foreach (var d in devices)
        {
            var s = await _store.GetDeviceSamplesAsync(d.Id, from, to).ConfigureAwait(false);
            if (s.Count > 0) r[d.Id] = Math.Round(100.0 * s.Count(x => x.Reachable) / s.Count, 2);
        }
        return r;
    }

    static string Tone(Severity s) => s switch { Severity.Critical => "critical", Severity.Major => "major", Severity.Minor => "minor", Severity.Warning => "warning", _ => "" };
    static string StatusTone(DeviceStatus s) => s switch { DeviceStatus.Online => "ok", DeviceStatus.Unreachable or DeviceStatus.Offline => "critical", DeviceStatus.AuthFailed or DeviceStatus.MonitoringError => "warning", _ => "" };
}

/// <summary>Network health score 0–100 from availability and open findings (documented formula, see docs/architecture.md).</summary>
public static class HealthScore
{
    public static int Compute(IReadOnlyCollection<Device> devices, IReadOnlyCollection<Port> physicalPorts, IReadOnlyCollection<FaultRecord> faults)
    {
        if (devices.Count == 0) return 100;
        double score = 100;
        score -= 40.0 * devices.Count(d => d.Status is DeviceStatus.Unreachable or DeviceStatus.Offline) / devices.Count;
        score -= Math.Min(25, faults.Count(f => f.Severity == Severity.Critical) * 8);
        score -= Math.Min(20, faults.Count(f => f.Severity == Severity.Major) * 3);
        score -= Math.Min(10, faults.Count(f => f.Severity == Severity.Minor) * 1);
        score -= Math.Min(5, devices.Count(d => d.Status is DeviceStatus.AuthFailed or DeviceStatus.MonitoringError) * 2);
        return (int)Math.Round(Math.Clamp(score, 0, 100));
    }
}

/// <summary>Human-readable labels (English); the UI localizes the same keys.</summary>
public static class Labels
{
    public static string Problem(ProblemType p) => p switch
    {
        ProblemType.Healthy => "Healthy", ProblemType.CableDisconnected => "Cable disconnected", ProblemType.EthernetCableDamaged => "Ethernet cable damaged",
        ProblemType.OpenCablePair => "Open cable pair", ProblemType.ShortedCablePair => "Shorted cable pair", ProblemType.DamagedConnector => "Damaged RJ45 connector",
        ProblemType.PatchPanelProblem => "Patch panel problem", ProblemType.ExcessiveCableLength => "Excessive cable length", ProblemType.PoorCableTermination => "Poor cable termination",
        ProblemType.SuspectedFaultySwitchPort => "Suspected faulty switch port", ProblemType.RemoteNicFailure => "Remote network card failure",
        ProblemType.RemoteDevicePoweredOff => "Remote device powered off / disconnected", ProblemType.RemoteInterfaceDisabled => "Remote interface disabled",
        ProblemType.SpeedMismatch => "Speed mismatch", ProblemType.DuplexMismatch => "Duplex mismatch", ProblemType.AutoNegotiationProblem => "Auto-negotiation problem",
        ProblemType.AdministrativelyDisabled => "Administratively disabled", ProblemType.ErrDisabled => "Err-disabled port", ProblemType.PortSecurityViolation => "Port security violation",
        ProblemType.Dot1xAuthenticationFailure => "802.1X authentication failure", ProblemType.VlanConfigurationProblem => "VLAN configuration problem",
        ProblemType.SpanningTreeBlocking => "Spanning Tree blocking", ProblemType.LinkAggregationProblem => "Link aggregation problem", ProblemType.ExcessiveCrcErrors => "Excessive CRC errors",
        ProblemType.ElectricalInterferenceSuspected => "Electrical interference suspected", ProblemType.UnstablePhysicalConnection => "Unstable physical connection (flapping)",
        ProblemType.PoeOverload => "PoE overload / fault", ProblemType.InsufficientPoePower => "Insufficient PoE power", ProblemType.SfpFailure => "SFP failure",
        ProblemType.FiberCableProblem => "Fiber cable problem / no light", ProblemType.LowOpticalSignal => "Low optical signal", ProblemType.UnsupportedTransceiver => "Unsupported transceiver",
        ProblemType.HighUtilization => "High utilization / congestion", ProblemType.PacketDiscards => "Packet discards", ProblemType.SpeedDowngrade => "Speed downgrade (possible bad pair)",
        ProblemType.SwitchUnreachable => "Switch unreachable", ProblemType.UplinkFailure => "Uplink failure", ProblemType.UnexpectedDisconnection => "Unexpected disconnection",
        ProblemType.HighCpu => "High CPU", ProblemType.HighMemory => "High memory", ProblemType.HighTemperature => "High temperature", ProblemType.FanFailure => "Fan failure",
        ProblemType.PowerSupplyFailure => "Power supply failure", ProblemType.MonitoringAuthFailure => "Monitoring credentials rejected", ProblemType.StaleMonitoringData => "Stale monitoring data",
        _ => "Unknown cause",
    };

    public static string Confidence(Confidence c) => c switch
    {
        Core.Models.Confidence.Confirmed => "Confirmed", Core.Models.Confidence.HighlyProbable => "Highly probable", Core.Models.Confidence.Possible => "Possible",
        Core.Models.Confidence.InsufficientInformation => "Insufficient information", _ => "Unknown",
    };
}

/// <summary>HTML and CSV renderers (no external dependencies). PDF and XLSX renderers live in Infrastructure.</summary>
public static class ReportRenderers
{
    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Html(ReportDocument d)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(E(d.Title)).Append("</title><style>")
          .Append("body{font-family:'Segoe UI',Arial,sans-serif;color:#1b2330;margin:32px;}h1{margin:0;font-size:24px}h2{font-size:17px;margin-top:28px;border-bottom:2px solid #0b5cad;padding-bottom:4px}")
          .Append(".meta{color:#5b6676;font-size:12px;margin:6px 0 18px}.sim{background:#fff3cd;border:1px solid #e0b100;padding:8px 12px;border-radius:6px;font-weight:600;margin-bottom:14px}")
          .Append(".kpis{display:flex;flex-wrap:wrap;gap:10px}.kpi{border:1px solid #d8dee8;border-radius:8px;padding:10px 14px;min-width:120px}.kpi b{display:block;font-size:20px}.kpi span{font-size:11px;color:#5b6676;text-transform:uppercase}")
          .Append(".ok b{color:#1d7a3a}.warning b{color:#a86400}.critical b,.major b{color:#b3261e}table{border-collapse:collapse;width:100%;font-size:12px;margin-top:8px}th{background:#eef2f7;text-align:left}th,td{border:1px solid #d8dee8;padding:5px 7px;vertical-align:top}")
          .Append("tr.critical td{background:#fde7e7}tr.major td{background:#fff0e6}tr.minor td,tr.warning td{background:#fff8e1}tr.ok td:first-child{border-left:3px solid #1d7a3a}pre{white-space:pre-wrap;font-size:11px;background:#f6f8fa;padding:8px}")
          .Append("@media print{body{margin:12mm}}</style></head><body>");
        if (!string.IsNullOrEmpty(d.LogoPath) && File.Exists(d.LogoPath))
            sb.Append($"<img src=\"data:image/png;base64,{Convert.ToBase64String(File.ReadAllBytes(d.LogoPath))}\" style=\"height:48px;float:right\">");
        sb.Append("<h1>").Append(E(d.Title)).Append("</h1>");
        sb.Append($"<div class=\"meta\">{E(d.CompanyName)} · {E(d.Subtitle)} · {E(d.Site)} · Generated {d.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}{(d.GeneratedBy.Length > 0 ? " by " + E(d.GeneratedBy) : "")} · NetEngineer Pro</div>");
        if (d.Simulated) sb.Append("<div class=\"sim\">SIMULATED DATA — this report was produced from the built-in demonstration network, not from production devices.</div>");
        if (d.Kpis.Count > 0) { sb.Append("<div class=\"kpis\">"); foreach (var (l, v, t) in d.Kpis) sb.Append($"<div class=\"kpi {t}\"><span>{E(l)}</span><b>{E(v)}</b></div>"); sb.Append("</div>"); }
        if (d.ExecutiveSummary.Count > 0) { sb.Append("<h2>Executive summary</h2><ul>"); foreach (var s in d.ExecutiveSummary) sb.Append("<li>").Append(E(s)).Append("</li>"); sb.Append("</ul>"); }
        foreach (var s in d.Sections)
        {
            sb.Append("<h2>").Append(E(s.Heading)).Append("</h2>");
            foreach (var p in s.Paragraphs) sb.Append(p.Contains('\n') ? $"<pre>{E(p)}</pre>" : $"<p>{E(p)}</p>");
            if (s.Bullets.Count > 0) { sb.Append("<ul>"); foreach (var b in s.Bullets) sb.Append("<li>").Append(E(b)).Append("</li>"); sb.Append("</ul>"); }
            if (s.Chart != null) sb.Append(SvgChart(s.Chart));
            if (s.Table != null)
            {
                sb.Append("<table><tr>"); foreach (var c in s.Table.Columns) sb.Append("<th>").Append(E(c)).Append("</th>"); sb.Append("</tr>");
                for (var i = 0; i < s.Table.Rows.Count; i++)
                {
                    sb.Append($"<tr class=\"{s.Table.RowTones[i]}\">"); foreach (var c in s.Table.Rows[i]) sb.Append("<td>").Append(E(c)).Append("</td>"); sb.Append("</tr>");
                }
                sb.Append("</table>");
            }
        }
        if (d.Recommendations.Count > 0) { sb.Append("<h2>Recommended actions</h2><ol>"); foreach (var r in d.Recommendations.Distinct()) sb.Append("<li>").Append(E(r)).Append("</li>"); sb.Append("</ol>"); }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>Simple inline SVG bar/line chart for HTML reports.</summary>
    public static string SvgChart(ReportChart c)
    {
        if (c.Labels.Count == 0 || c.Series.Count == 0) return "";
        const int w = 900, h = 260, left = 50, bottom = 70, top = 20;
        var max = Math.Max(1, c.Series.SelectMany(s => s.Values).DefaultIfEmpty(1).Max());
        var colors = new[] { "#0b5cad", "#9aa9bd", "#1d7a3a", "#a86400" };
        var sb = new StringBuilder($"<svg width=\"{w}\" height=\"{h}\" style=\"font:11px Segoe UI,Arial\"><text x=\"{left}\" y=\"12\" font-weight=\"600\">{E(c.Title)}</text>");
        var plotW = w - left - 10; var plotH = h - bottom - top;
        for (var g = 0; g <= 4; g++)
        {
            var y = top + plotH - plotH * g / 4.0;
            sb.Append($"<line x1=\"{left}\" x2=\"{w - 10}\" y1=\"{y:0}\" y2=\"{y:0}\" stroke=\"#e3e8ef\"/><text x=\"{left - 6}\" y=\"{y + 4:0}\" text-anchor=\"end\">{max * g / 4:0.#}</text>");
        }
        var n = c.Labels.Count; var slot = plotW / (double)n; var bw = Math.Max(2, slot * 0.7 / c.Series.Count);
        for (var si = 0; si < c.Series.Count; si++)
        {
            var vals = c.Series[si].Values;
            if (c.Kind == "line")
            {
                var pts = string.Join(" ", vals.Select((v, i) => $"{left + slot * (i + 0.5):0.#},{top + plotH - plotH * v / max:0.#}"));
                sb.Append($"<polyline fill=\"none\" stroke=\"{colors[si % colors.Length]}\" stroke-width=\"2\" points=\"{pts}\"/>");
            }
            else
                for (var i = 0; i < vals.Count && i < n; i++)
                {
                    var bh = plotH * vals[i] / max;
                    sb.Append($"<rect x=\"{left + slot * i + slot * 0.15 + bw * si:0.#}\" y=\"{top + plotH - bh:0.#}\" width=\"{bw:0.#}\" height=\"{bh:0.#}\" fill=\"{colors[si % colors.Length]}\"><title>{E(c.Labels[i])}: {vals[i]:0.##}{E(c.Unit)}</title></rect>");
                }
        }
        for (var i = 0; i < n; i++) sb.Append($"<text transform=\"translate({left + slot * (i + 0.5):0.#},{top + plotH + 10}) rotate(35)\">{E(c.Labels[i])}</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    public static string Csv(ReportDocument d)
    {
        var sb = new StringBuilder();
        static string Q(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        sb.AppendLine(Q(d.Title)); sb.AppendLine(Q($"{d.CompanyName} {d.Subtitle} {d.Site} {d.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}"));
        if (d.Simulated) sb.AppendLine("SIMULATED DATA");
        foreach (var s in d.Sections.Where(s => s.Table != null))
        {
            sb.AppendLine(); sb.AppendLine(Q(s.Heading));
            sb.AppendLine(string.Join(",", s.Table!.Columns.Select(Q)));
            foreach (var r in s.Table.Rows) sb.AppendLine(string.Join(",", r.Select(Q)));
        }
        return sb.ToString();
    }
}
