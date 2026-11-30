using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Diagnostics;

namespace NetEngineerPro.AI;

public sealed class AssistantAnswer
{
    public string Question { get; init; } = "";
    public string Summary { get; set; } = "";
    /// <summary>Statements read directly from collected data.</summary>
    public List<string> Facts { get; } = new();
    /// <summary>Interpretations (always labelled as such).</summary>
    public List<string> Hypotheses { get; } = new();
    public List<string> NextSteps { get; } = new();
    public List<string> MissingInformation { get; } = new();
    public string Source { get; set; } = "Local analysis engine (no data left this computer)";
    public bool Simulated { get; set; }
}

public sealed class ExternalAiSettings
{
    public bool Enabled { get; set; }
    /// <summary>OpenAI-compatible chat completions endpoint, e.g. a local Ollama/LM Studio server (http://localhost:11434/v1/chat/completions).</summary>
    public string Endpoint { get; set; } = "http://localhost:11434/v1/chat/completions";
    public string Model { get; set; } = "llama3.1";
    public string ApiKeyProtected { get; set; } = "";
}

/// <summary>
/// NetEngineer AI (spec §35). The local engine answers from collected evidence with deterministic queries and the diagnostic engine,
/// separating facts from hypotheses and naming missing data. An optional external/local LLM can rephrase or answer free-form questions,
/// but only receives a redacted summary (no credentials, no configurations) and never executes anything.
/// </summary>
public sealed class NetEngineerAssistant
{
    readonly INetworkStore _store;
    readonly DiagnosticEngine _engine;
    readonly ICredentialProtector? _protector;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    public NetEngineerAssistant(INetworkStore store, DiagnosticEngine engine, ICredentialProtector? protector = null) { _store = store; _engine = engine; _protector = protector; }

    public static readonly string[] ExampleQuestions =
    {
        "Which switches are offline?", "Which ports are disconnected?", "Which ports have cable problems?", "Why is GigabitEthernet0/0/17 down?",
        "Is this problem caused by the cable or the switch port? GigabitEthernet1/0/14", "Find available ports in VLAN 20", "Where is 10.20.20.112 connected?",
        "Which switches are running out of PoE capacity?", "Which ports have excessive CRC errors?", "Which switches have high temperatures?", "Which uplinks are congested?",
        "Which fiber links have weak optical signals?", "Which switches have not been backed up?", "What changed before the network outage?",
        "Which ports have been unused for 90 days?", "Generate a network health report", "Recommend the next troubleshooting step",
    };

    static bool Has(string q, params string[] words) => words.Any(w => q.Contains(w, StringComparison.OrdinalIgnoreCase));

    static readonly Regex IfaceRx = new(@"\b((?:GigabitEthernet|TenGigabitEthernet|XGigabitEthernet|FastEthernet|Ethernet|MultiGigabitEthernet|10GE|25GE|40GE|100GE|Gi|Te|Fa|Eth)\s?\d+(?:/\d+){1,2}|\d+/\d+/\d+|\d+/\d+)\b", RegexOptions.IgnoreCase);
    static readonly Regex IpRx = new(@"\b\d{1,3}(?:\.\d{1,3}){3}\b");
    static readonly Regex MacRx = new(@"\b[0-9a-f]{2}([:\-])(?:[0-9a-f]{2}\1){4}[0-9a-f]{2}\b|\b[0-9a-f]{4}\.[0-9a-f]{4}\.[0-9a-f]{4}\b", RegexOptions.IgnoreCase);

    public async Task<AssistantAnswer> AskAsync(NetworkProject project, string question, CancellationToken ct = default)
    {
        var q = question.Trim();
        var a = new AssistantAnswer { Question = q, Simulated = project.IsSimulation };
        var devices = await _store.GetDevicesAsync(project.Id).ConfigureAwait(false);
        var byId = devices.ToDictionary(d => d.Id);
        var ports = await _store.GetProjectPortsAsync(project.Id).ConfigureAwait(false);
        var phys = ports.Where(p => p.IsPhysical && p.MediaType is not PortMediaType.Management).ToList();
        string Dev(Guid id) => byId.TryGetValue(id, out var d) ? d.ToString() : "?";
        var now = DateTime.UtcNow;

        var mac = MacRx.Match(q); var ip = IpRx.Match(q); var iface = IfaceRx.Match(q);
        if ((mac.Success || ip.Success) && Has(q, "where", "connected", "locate", "find", "أين", "موقع"))
        {
            var target = mac.Success ? mac.Value : ip.Value;
            var hits = await new EndpointLocator(_store).LocateAsync(project.Id, target, ct).ConfigureAwait(false);
            if (hits.Count == 0) { a.Summary = $"{target} was not found in any collected MAC address table or ARP table."; a.MissingInformation.Add("The endpoint may be silent, behind an unmonitored device, or the MAC/ARP tables were not collected recently."); a.NextSteps.Add("Ping the address to refresh ARP, wait for the next MAC table poll (5 min) and search again."); return a; }
            var best = hits[0];
            a.Summary = $"{target} is {(best.Current ? "connected to" : "last seen on")} {best.Switch} port {best.PortName}{(best.Vlan != null ? $" (VLAN {best.Vlan})" : "")}.";
            foreach (var h in hits.Take(5)) a.Facts.Add($"{h.Mac} {(h.IpAddress.Length > 0 ? h.IpAddress + " " : "")}on {h.Switch} {h.PortName}, VLAN {h.Vlan}, {h.Status}, first seen {h.FirstSeenUtc.ToLocalTime():g}, last seen {h.LastSeenUtc.ToLocalTime():g} — {h.Confidence}");
            foreach (var prev in best.PreviousLocations) a.Facts.Add($"Previously: {prev}");
            if (hits.Count > 1) a.Hypotheses.Add("Several candidate locations: the endpoint may be behind an unmanaged switch, a hub or be a virtual machine host.");
            return a;
        }

        if (iface.Success && Has(q, "why", "down", "cable or", "port or", "caused", "problem", "لماذا", "سبب"))
        {
            var name = iface.Value.Replace(" ", "");
            var cand = phys.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || p.Name.EndsWith(name.TrimStart('G', 'i', 'T', 'e', 'F', 'a'), StringComparison.OrdinalIgnoreCase) && name.Length >= 5).ToList();
            var named = devices.FirstOrDefault(d => q.Contains(d.Hostname, StringComparison.OrdinalIgnoreCase));
            if (named != null) cand = cand.Where(p => p.DeviceId == named.Id).ToList();
            var vendorNamed = Enum.GetValues<Vendor>().FirstOrDefault(v => v != Vendor.Unknown && q.Contains(v.ToString(), StringComparison.OrdinalIgnoreCase));
            if (vendorNamed != Vendor.Unknown) cand = cand.Where(p => byId[p.DeviceId].Vendor == vendorNamed).ToList();
            if (cand.Count == 0) { a.Summary = $"No monitored interface matches '{name}'."; a.MissingInformation.Add("Include the switch hostname, e.g. 'Why is ACC-HW-01 GigabitEthernet0/0/17 down?'"); return a; }
            if (cand.Count > 1) { a.Summary = $"'{name}' exists on {cand.Count} switches: {string.Join(", ", cand.Select(p => Dev(p.DeviceId)))}. Add the switch name to the question."; return a; }
            var port = cand[0]; var dev = byId[port.DeviceId];
            var tests = await _store.GetCableTestsAsync(dev.Id, port.IfIndex, 5).ConfigureAwait(false);
            var test = tests.FirstOrDefault(t => t.Completed && (port.LastLinkDownUtc == null || t.TimestampUtc >= port.LastLinkDownUtc));
            var macs = (await _store.GetMacEntriesAsync(project.Id, true).ConfigureAwait(false)).Count(m => m.DeviceId == dev.Id && m.IfIndex == port.IfIndex);
            var ev = await _store.GetPortEventsAsync(dev.Id, port.IfIndex, now.AddHours(-24)).ConfigureAwait(false);
            var assess = _engine.Analyze(new PortEvidence { Device = dev, Port = port, CableTest = test, HistoricalEndpoints = macs, FlapsLastHour = ev.Count(e => e.TimestampUtc > now.AddHours(-1)), Flaps24h = ev.Count });
            var p0 = assess.Primary;
            a.Summary = $"{dev} {port.Name}: {Reporting.Labels.Problem(p0.Problem)} ({Reporting.Labels.Confidence(p0.Confidence)}).";
            a.Facts.Add($"Administrative status {port.AdminStatus}, operational status {port.OperStatus}{(port.LastLinkDownUtc is { } ld ? $", down since {ld.ToLocalTime():g}" : "")}.");
            foreach (var e in p0.Evidence) a.Facts.Add(e);
            a.Hypotheses.Add(p0.ProbableCause);
            if (Has(q, "cable or", "port or", "caused by"))
                a.Hypotheses.Add(p0.Problem switch
                {
                    ProblemType.SuspectedFaultySwitchPort => p0.Confidence == Confidence.Confirmed ? "The evidence points to the switch port." : "The cable tested normal and the far end is up, so the switch port is suspect — a swap test is still needed.",
                    ProblemType.OpenCablePair or ProblemType.ShortedCablePair or ProblemType.CableDisconnected or ProblemType.PoorCableTermination => "The evidence points to the cable path, not the switch port.",
                    ProblemType.RemoteDevicePoweredOff when test != null => "The cable tested normal; the far-end device (not the switch port) is the most likely cause.",
                    _ => "The available evidence cannot yet distinguish cable from port.",
                });
            a.NextSteps.AddRange(p0.Recommendations.Take(5));
            if (test == null) a.MissingInformation.Add("No cable test after the link went down. Run Diagnose Port to perform a supported cable test (requires confirmation).");
            return a;
        }

        if (Has(q, "offline", "unreachable", "down switch", "غير متاح", "متوقف") && !Has(q, "port"))
        {
            var off = devices.Where(d => d.Status is DeviceStatus.Offline or DeviceStatus.Unreachable).ToList();
            var auth = devices.Where(d => d.Status is DeviceStatus.AuthFailed or DeviceStatus.MonitoringError).ToList();
            a.Summary = off.Count == 0 ? "All monitored switches are reachable." : $"{off.Count} switch(es) are offline/unreachable.";
            foreach (var d in off) a.Facts.Add($"{d} ({d.ManagementIp}, {d.Site}) — {d.Status}: {d.StatusDetail}");
            foreach (var d in auth) a.Facts.Add($"{d} is reachable but cannot be monitored ({d.Status}): {d.StatusDetail}");
            if (off.Count > 0) a.NextSteps.Add("Check the uplink feeding these switches (alarm correlation groups downstream switches under a failed uplink).");
            return a;
        }

        if (Has(q, "cable problem", "cable fault", "cable issue", "كابل"))
        {
            var faults = (await _store.GetFaultsAsync(project.Id).ConfigureAwait(false)).Where(f => f.Problem is ProblemType.OpenCablePair or ProblemType.ShortedCablePair or ProblemType.EthernetCableDamaged or ProblemType.PoorCableTermination or ProblemType.ExcessiveCableLength or ProblemType.ExcessiveCrcErrors or ProblemType.UnstablePhysicalConnection or ProblemType.SpeedDowngrade).ToList();
            var tests = new List<CableTestResult>();
            foreach (var d in devices) tests.AddRange((await _store.GetCableTestsAsync(d.Id, null, 100).ConfigureAwait(false)).Where(t => t.Completed && (now - t.TimestampUtc).TotalDays < 7 && !t.AllPairs(CablePairStatus.Normal)));
            a.Summary = $"{faults.Count} port(s) show cable-related symptoms in the last health scan; {tests.Count} recent cable test(s) found pair faults.";
            foreach (var f in faults) a.Facts.Add($"{f.DeviceName} {f.Interface}: {Reporting.Labels.Problem(f.Problem)} ({Reporting.Labels.Confidence(f.Confidence)}) — {f.Evidence}");
            foreach (var t in tests) a.Facts.Add($"{Dev(t.DeviceId)} {t.PortName} cable test {t.TimestampUtc.ToLocalTime():g}: {string.Join(", ", t.Pairs.Select(p => $"{p.Pair}={p.Status}{(p.FaultDistanceMeters is { } fd ? $"@{fd:0}m" : "")}"))}");
            a.MissingInformation.Add("Disconnected ports without a cable test are not counted as cable faults.");
            return a;
        }

        if (Has(q, "disconnected port", "ports are disconnected", "down ports", "منافذ مفصولة"))
        {
            var down = phys.Where(p => p.OperStatus != OperStatus.Up && p.AdminStatus == AdminStatus.Up).ToList();
            var recent = down.Where(p => p.EverConnected && p.LastLinkDownUtc is { } d && (now - d).TotalHours < 24).ToList();
            a.Summary = $"{down.Count} admin-enabled ports are disconnected; {recent.Count} of them went down in the last 24 hours (previously in use).";
            foreach (var p in recent.Take(30)) a.Facts.Add($"{Dev(p.DeviceId)} {p.Name} ({p.Alias}) down since {p.LastLinkDownUtc!.Value.ToLocalTime():g}");
            a.Hypotheses.Add("A disconnected port is not evidence of a fault; most are unused or the endpoint is switched off.");
            return a;
        }

        if (Has(q, "available port", "free port", "spare port", "منافذ متاحة") || Has(q, "unused"))
        {
            var vlan = Regex.Match(q, @"vlan\s*(\d+)", RegexOptions.IgnoreCase);
            var days = Regex.Match(q, @"(\d+)\s*days?", RegexOptions.IgnoreCase);
            var query = new AvailablePortQuery { Vlan = vlan.Success ? int.Parse(vlan.Groups[1].Value) : null, UnusedForDays = days.Success ? int.Parse(days.Groups[1].Value) : Has(q, "unused") ? 30 : null, RequirePoe = Has(q, "poe") };
            var list = AvailablePortsFinder.Find(devices, ports, query, now).ToList();
            a.Summary = $"{list.Count} available port(s){(query.Vlan != null ? $" in VLAN {query.Vlan}" : "")}{(query.UnusedForDays != null ? $" unused for {query.UnusedForDays}+ days" : "")}.";
            foreach (var g in list.GroupBy(x => x.Device).Take(20)) a.Facts.Add($"{g.Key} ({g.Key.Site} {g.Key.Floor} {g.Key.Cabinet}): {string.Join(", ", g.Take(12).Select(x => x.Port.Name))}{(g.Count() > 12 ? $" (+{g.Count() - 12})" : "")}");
            if (query.UnusedForDays != null) a.MissingInformation.Add($"'Unused' is measured since monitoring started; ports monitored for less than {query.UnusedForDays} days are not included.");
            return a;
        }

        if (Has(q, "poe"))
        {
            var list = devices.Where(d => d.PoeBudgetW > 0).OrderByDescending(d => (d.PoeConsumedW ?? 0) / d.PoeBudgetW!.Value).ToList();
            a.Summary = list.Count == 0 ? "No PoE budget data has been collected." : $"Highest PoE use: {list[0]} at {(list[0].PoeConsumedW ?? 0) / list[0].PoeBudgetW!.Value * 100:0}% of {list[0].PoeBudgetW:0} W.";
            foreach (var d in list) a.Facts.Add($"{d}: {d.PoeConsumedW:0}/{d.PoeBudgetW:0} W ({(d.PoeConsumedW ?? 0) / d.PoeBudgetW!.Value * 100:0}%)");
            foreach (var p in phys.Where(p => p.PoeStatus.Contains("ault"))) a.Facts.Add($"PoE fault on {Dev(p.DeviceId)} {p.Name}");
            return a;
        }

        if (Has(q, "crc", "errors"))
        {
            var list = phys.Where(p => (p.CrcPerMinute ?? 0) > 0).OrderByDescending(p => p.CrcPerMinute).ToList();
            a.Summary = list.Count == 0 ? "No port has increasing CRC/FCS errors in the latest polls." : $"{list.Count(p => p.CrcPerMinute >= _engine.Thresholds.CrcPerMinuteWarning)} port(s) exceed the CRC threshold ({_engine.Thresholds.CrcPerMinuteWarning}/min).";
            foreach (var p in list.Take(20)) a.Facts.Add($"{Dev(p.DeviceId)} {p.Name}: {p.CrcPerMinute:0.#} CRC/min at {CounterMath.FormatSpeed(p.SpeedMbps)} {p.Duplex}");
            if (list.Count > 0) a.Hypotheses.Add("Rising CRC errors usually mean a physical-layer problem (cable, connector, interference) or a duplex mismatch.");
            return a;
        }

        if (Has(q, "temperature", "hot", "حرارة"))
        {
            var list = devices.Where(d => d.TemperatureC != null).OrderByDescending(d => d.TemperatureC).ToList();
            a.Summary = list.Count == 0 ? "No temperature data is available." : $"Hottest switch: {list[0]} at {list[0].TemperatureC:0} °C (warning threshold {_engine.Thresholds.TemperatureWarningC} °C).";
            foreach (var d in list) a.Facts.Add($"{d}: {d.TemperatureC:0} °C");
            var none = devices.Where(d => d.TemperatureC == null && d.Status == DeviceStatus.Online).ToList();
            if (none.Count > 0) a.MissingInformation.Add($"No temperature sensor data from: {string.Join(", ", none)}");
            return a;
        }

        if (Has(q, "congest", "uplink", "bandwidth", "busy", "ازدحام"))
        {
            var ups = phys.Where(p => p.IsUplink && p.UtilizationPercent != null).OrderByDescending(p => p.UtilizationPercent).ToList();
            a.Summary = ups.Count(p => p.UtilizationPercent >= _engine.Thresholds.UtilizationWarning) is var c && c > 0 ? $"{c} uplink(s) above {_engine.Thresholds.UtilizationWarning}% utilization." : "No uplink is above the congestion threshold.";
            foreach (var p in ups.Take(15)) a.Facts.Add($"{Dev(p.DeviceId)} {p.Name}: {p.UtilizationPercent:0}% of {CounterMath.FormatSpeed(p.SpeedMbps)} (in {CounterMath.FormatBps(p.InBps)}, out {CounterMath.FormatBps(p.OutBps)})");
            a.MissingInformation.Add("Per-endpoint traffic (top talkers) needs sFlow/NetFlow/IPFIX, which is not inferred from SNMP counters.");
            return a;
        }

        if (Has(q, "optical", "fiber", "fibre", "sfp", "ألياف"))
        {
            var list = phys.Where(p => p.RxPowerDbm != null).OrderBy(p => p.RxPowerDbm).ToList();
            a.Summary = list.Count == 0 ? "No transceiver (DOM) readings have been collected yet." : $"Weakest RX power: {Dev(list[0].DeviceId)} {list[0].Name} at {list[0].RxPowerDbm:0.00} dBm.";
            foreach (var p in list.Take(15))
                a.Facts.Add($"{Dev(p.DeviceId)} {p.Name}: RX {p.RxPowerDbm:0.00} dBm{(p.RxLowWarnDbm != null ? $" (low warning {p.RxLowWarnDbm:0.00})" : " (thresholds unknown)")}, {p.OperStatus}");
            a.MissingInformation.Add("DOM values are read over SSH (Diagnose Port / Fiber Diagnostics); ports never read show no values.");
            return a;
        }

        if (Has(q, "backup", "backed up", "نسخ"))
        {
            var missing = new List<string>();
            foreach (var d in devices)
            {
                var b = (await _store.GetConfigBackupsAsync(d.Id).ConfigureAwait(false)).FirstOrDefault(x => x.Success);
                if (b == null || (now - b.TimestampUtc).TotalDays > 7) missing.Add($"{d}: {(b == null ? "never backed up" : $"last backup {b.TimestampUtc.ToLocalTime():g}")}");
            }
            a.Summary = missing.Count == 0 ? "Every switch has a configuration backup from the last 7 days." : $"{missing.Count} switch(es) have no recent configuration backup.";
            a.Facts.AddRange(missing);
            return a;
        }

        if (Has(q, "what changed", "before the outage", "before the network outage", "ماذا تغير"))
        {
            var since = now.AddHours(-24);
            var lines = new List<(DateTime T, string S)>();
            foreach (var d in devices)
            {
                foreach (var e in await _store.GetPortEventsAsync(d.Id, null, since).ConfigureAwait(false))
                    lines.Add((e.TimestampUtc, $"{d} {(e.IfIndex == 0 ? "" : ports.FirstOrDefault(p => p.DeviceId == d.Id && p.IfIndex == e.IfIndex)?.Name)} {e.Event} {e.Detail}"));
                foreach (var b in (await _store.GetConfigBackupsAsync(d.Id).ConfigureAwait(false)).Where(b => b.TimestampUtc >= since)) lines.Add((b.TimestampUtc, $"{d} configuration backup ({b.Trigger}) {(b.Success ? "" : "failed")}"));
            }
            foreach (var al in await _store.GetAlarmsAsync(project.Id, false, since).ConfigureAwait(false)) lines.Add((al.FirstSeenUtc, $"ALARM {al.Severity} {al.Message}"));
            foreach (var au in await _store.GetAuditAsync(since).ConfigureAwait(false)) lines.Add((au.TimestampUtc, $"CHANGE by {au.User}: {au.Operation} on {au.DeviceName} {au.Interface} — {au.Result}"));
            a.Summary = $"{lines.Count} recorded event(s) in the last 24 hours (most recent first).";
            foreach (var l in lines.OrderByDescending(l => l.T).Take(40)) a.Facts.Add($"{l.T.ToLocalTime():MM-dd HH:mm} {l.S}");
            a.Hypotheses.Add("Events close in time are shown together; this does not prove causation.");
            return a;
        }

        if (Has(q, "health report", "network health", "summary", "تقرير"))
        {
            var faults = await new HealthScanner(_store, _engine).ScanAsync(project.Id, ct: ct).ConfigureAwait(false);
            var score = Reporting.HealthScore.Compute(devices, phys, faults);
            a.Summary = $"Network health score {score}/100. {devices.Count(d => d.Status == DeviceStatus.Online)}/{devices.Count} switches online, {phys.Count(p => p.OperStatus == OperStatus.Up)}/{phys.Count} ports connected, {faults.Count(f => f.Severity <= Severity.Major)} critical/major findings.";
            foreach (var f in faults.Where(f => f.Severity <= Severity.Major).Take(15)) a.Facts.Add($"{f.Severity}: {f.DeviceName} {f.Interface} — {Reporting.Labels.Problem(f.Problem)} ({Reporting.Labels.Confidence(f.Confidence)})");
            a.NextSteps.Add("Open Reports → Daily network health to export the full report (PDF/Excel/HTML).");
            return a;
        }

        if (Has(q, "next step", "recommend", "what should i", "troubleshoot", "الخطوة"))
        {
            var faults = (await _store.GetFaultsAsync(project.Id).ConfigureAwait(false)).OrderBy(f => f.Severity).ThenByDescending(f => f.ImpactScore).ToList();
            if (faults.Count == 0) { a.Summary = "No open findings. Run a Network Health Scan to refresh."; return a; }
            var top = faults[0];
            a.Summary = $"Start with {top.DeviceName} {top.Interface}: {Reporting.Labels.Problem(top.Problem)} ({top.Severity}, impact score {top.ImpactScore}).";
            a.Facts.Add(top.Evidence);
            a.NextSteps.Add(top.Recommendation);
            if (top.IfIndex != null) a.NextSteps.Add("Run Diagnose Port on this interface to collect CLI evidence and, if supported, a cable test.");
            foreach (var f in faults.Skip(1).Take(4)) a.NextSteps.Add($"Then: {f.DeviceName} {f.Interface} — {Reporting.Labels.Problem(f.Problem)}");
            return a;
        }

        // Free-form: optional external/local model with a redacted context.
        var ext = await LoadExternalAsync().ConfigureAwait(false);
        if (ext.Enabled)
        {
            try
            {
                var context = await ContextSummaryAsync(project, devices, phys).ConfigureAwait(false);
                a.Summary = await AskExternalAsync(ext, q, context, ct).ConfigureAwait(false);
                a.Source = $"External model {ext.Model} ({new Uri(ext.Endpoint).Host}) using a redacted summary; verify against the data.";
                a.Hypotheses.Add("Answers from the language model are interpretations and may be wrong; they are not used to change anything.");
                return a;
            }
            catch (Exception e) { a.MissingInformation.Add($"The external AI model could not be reached: {e.Message}"); }
        }
        a.Summary = "I can answer these questions from the collected data:";
        a.NextSteps.AddRange(ExampleQuestions);
        return a;
    }

    async Task<ExternalAiSettings> LoadExternalAsync()
    {
        var json = await _store.GetSettingAsync("ai").ConfigureAwait(false);
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<ExternalAiSettings>(json) ?? new();
    }

    /// <summary>A compact, redacted description of the network: names, statuses and findings only — never credentials or configurations.</summary>
    async Task<string> ContextSummaryAsync(NetworkProject project, List<Device> devices, List<Port> phys)
    {
        var faults = await _store.GetFaultsAsync(project.Id).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine($"Project {project.Name}{(project.IsSimulation ? " (SIMULATED DEMO DATA)" : "")}. Switches:");
        foreach (var d in devices) sb.AppendLine($"- {d.Hostname} {d.Vendor} {d.Model} site={d.Site} status={d.Status} cpu={d.CpuPercent:0} temp={d.TemperatureC:0} ports up {phys.Count(p => p.DeviceId == d.Id && p.OperStatus == OperStatus.Up)}/{phys.Count(p => p.DeviceId == d.Id)}");
        sb.AppendLine("Open findings:");
        foreach (var f in faults.Take(40)) sb.AppendLine($"- {f.Severity} {f.DeviceName} {f.Interface} {f.Problem} confidence={f.Confidence}: {f.Evidence}");
        return sb.ToString();
    }

    async Task<string> AskExternalAsync(ExternalAiSettings s, string question, string context, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, s.Endpoint);
        if (s.ApiKeyProtected.Length > 0 && _protector != null) req.Headers.Authorization = new("Bearer", _protector.Unprotect(Convert.FromBase64String(s.ApiKeyProtected)));
        req.Content = JsonContent.Create(new
        {
            model = s.Model, temperature = 0.1,
            messages = new object[]
            {
                new { role = "system", content = "You are NetEngineer AI, assisting a network engineer. Use ONLY the data provided. Separate confirmed facts from hypotheses, state missing information, never invent device data or command output, and never instruct automatic configuration changes." },
                new { role = "user", content = $"Network data:\n{context}\n\nQuestion: {question}" },
            },
        });
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}
