using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Diagnostics;

public enum StepStatus { Pending, Running, Ok, Warning, Failed, Skipped }

public sealed class DiagnosticStep
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public string Detail { get; set; } = "";
}

public sealed class DiagnoseOptions
{
    public bool KnownGoodCableTried { get; init; }
    public bool KnownGoodEndpointTried { get; init; }
    public bool KnownGoodEndpointWorksElsewhere { get; init; }
    /// <summary>When false the workflow never offers an active cable test (e.g. read-only operator).</summary>
    public bool AllowActiveCableTest { get; init; } = true;
    public bool ReadCliEvidence { get; init; } = true;
}

/// <summary>The output of Diagnose Port: steps, evidence, conclusions and a transcript of every command sent.</summary>
public sealed class DiagnosticReport
{
    public Device Device { get; init; } = new();
    public Port Port { get; set; } = new();
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public List<DiagnosticStep> Steps { get; } = new();
    public PortAssessment Assessment { get; set; } = new();
    public CableTestResult? CableTest { get; set; }
    public CableTestSupport? CableSupport { get; set; }
    public PortCliDetail? Cli { get; set; }
    public List<string> Limitations { get; } = new();
    public List<string> HistoryNotes { get; } = new();
    public DataOrigin Origin { get; init; }
    public string User { get; init; } = "";
}

/// <summary>The 14-step "Diagnose Port" workflow of spec §12. Passive steps never change the switch; the active cable test runs only after confirmation.</summary>
public sealed class DiagnosePortWorkflow
{
    readonly INetworkStore _store;
    readonly IDeviceConnector _connector;
    readonly DiagnosticEngine _engine;

    public static readonly string[] StepTitles =
    {
        "Verify switch connectivity", "Check administrative status", "Check operational status", "Review recent interface events",
        "Analyze physical layer errors", "Check speed and duplex", "Check endpoint and neighbor information", "Check VLAN and logical configuration",
        "Check PoE or optical information", "Determine cable diagnostic availability", "Request authorization for active cable test",
        "Analyze diagnostic results", "Compare with historical data", "Generate troubleshooting report",
    };

    public DiagnosePortWorkflow(INetworkStore store, IDeviceConnector connector, DiagnosticEngine engine)
    {
        _store = store; _connector = connector; _engine = engine;
    }

    public async Task<DiagnosticReport> RunAsync(Device device, Port port, DiagnoseOptions options, Func<CableTestSupport, Port, Task<bool>> confirmCableTest,
                                                 IProgress<DiagnosticStep>? progress, string user, CancellationToken ct = default)
    {
        var report = new DiagnosticReport { Device = device, Port = port, Origin = device.Origin, User = user };
        for (var i = 0; i < StepTitles.Length; i++) report.Steps.Add(new DiagnosticStep { Number = i + 1, Title = StepTitles[i] });
        void Set(int n, StepStatus s, string detail) { var st = report.Steps[n - 1]; st.Status = s; st.Detail = detail; progress?.Report(st); }
        void Run(int n) { report.Steps[n - 1].Status = StepStatus.Running; progress?.Report(report.Steps[n - 1]); }

        var now = DateTime.UtcNow;
        var adapter = _connector.AdapterFor(device);
        var stored = (await _store.GetPortsAsync(device.Id).ConfigureAwait(false)).FirstOrDefault(p => p.IfIndex == port.IfIndex) ?? port;

        // Step 1 — connectivity + fresh interface data.
        Run(1);
        AdapterContext? ctx = null;
        Port fresh = stored;
        var reachable = true; var unreachableReason = "";
        try
        {
            if (adapter == null) throw new InvalidOperationException("No adapter for this manufacturer.");
            ctx = await _connector.CreateContextAsync(device, ct).ConfigureAwait(false);
            var snap = await adapter.CollectAsync(ctx, CollectionScope.Identity | CollectionScope.Interfaces, ct).ConfigureAwait(false);
            var p = snap.Ports.FirstOrDefault(x => x.IfIndex == port.IfIndex) ?? snap.Ports.FirstOrDefault(x => x.Name == port.Name);
            if (p == null) throw new InvalidOperationException($"Interface {port.Name} no longer exists on the switch.");
            fresh = PortStateMerger.Merge(stored, p, device.Id, now, device.UptimeSeconds, snap.UptimeSeconds, false).Port;
            Set(1, StepStatus.Ok, $"Switch answered over SNMP (uptime {CounterMath.FormatUptime(snap.UptimeSeconds)}).");
        }
        catch (SnmpException e)
        {
            reachable = false;
            unreachableReason = e.Kind switch
            {
                SnmpErrorKind.AuthenticationFailed or SnmpErrorKind.UnknownUser or SnmpErrorKind.PrivacyFailed => $"SNMP authentication failed ({e.Message}) — a credential problem, not a switch outage",
                SnmpErrorKind.Timeout => "SNMP timeout (switch unreachable, SNMP disabled, ACL, or wrong community)",
                _ => e.Message,
            };
            Set(1, StepStatus.Failed, unreachableReason);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            reachable = false; unreachableReason = e.Message;
            Set(1, StepStatus.Failed, e.Message);
        }
        report.Port = fresh;

        if (!reachable)
        {
            for (var n = 2; n <= 13; n++) Set(n, StepStatus.Skipped, "Switch not reachable.");
            report.Assessment = _engine.Analyze(new PortEvidence { Device = device, Port = fresh, DeviceReachable = false, DeviceUnreachableReason = unreachableReason, NowUtc = now });
            Set(14, StepStatus.Ok, "Report generated with the information available.");
            return report;
        }

        // Steps 2–3.
        Set(2, fresh.AdminStatus == AdminStatus.Up ? StepStatus.Ok : StepStatus.Warning, $"Administrative status: {fresh.AdminStatus}");
        Set(3, fresh.OperStatus == OperStatus.Up ? StepStatus.Ok : StepStatus.Warning, $"Operational status: {fresh.OperStatus}" + (fresh.LastLinkDownUtc is { } ld && fresh.OperStatus != OperStatus.Up ? $" (down since {ld.ToLocalTime():g})" : ""));

        // Step 4 — events (store) + CLI evidence (err-disable, logs, optics).
        Run(4);
        var events = await _store.GetPortEventsAsync(device.Id, port.IfIndex, now.AddHours(-24)).ConfigureAwait(false);
        var flaps1h = events.Count(e => e.TimestampUtc >= now.AddHours(-1) && e.Event is "LinkUp" or "LinkDown" or "Flap");
        var flaps24 = events.Count(e => e.Event is "LinkUp" or "LinkDown" or "Flap");
        PortCliDetail? cli = null;
        if (options.ReadCliEvidence && adapter != null && ctx?.OpenCli != null)
        {
            try { cli = await adapter.ReadPortDetailAsync(ctx, fresh, ct).ConfigureAwait(false); }
            catch (SshException e) { report.Limitations.Add($"CLI evidence not collected: {e.Message}"); }
            catch (Exception e) when (e is not OperationCanceledException) { report.Limitations.Add($"CLI evidence not collected: {e.Message}"); }
        }
        else if (ctx?.OpenCli == null) report.Limitations.Add("No SSH credentials: err-disable state, switch logs and transceiver DOM values were not read.");
        report.Cli = cli;
        if (cli != null) ApplyCli(fresh, cli);
        Set(4, flaps1h > 0 || cli?.ErrDisabled == true ? StepStatus.Warning : StepStatus.Ok,
            $"{flaps24} link change(s) in 24 h ({flaps1h} in the last hour)" + (cli != null ? $"; {cli.RecentLogLines.Count} related log line(s)" + (cli.ErrDisabled == true ? "; port is err-disabled" : "") : ""));

        // Step 5 — physical layer errors.
        var crcText = fresh.CrcPerMinute is { } c ? $"CRC/FCS {c:0.#}/min" : fresh.CrcErrors != null ? $"CRC/FCS total {fresh.CrcErrors} (rate needs a second sample)" : "CRC/FCS counters: Not Available";
        var errText = fresh.ErrorsPerMinute is { } er ? $"input errors {er:0.#}/min" : $"input errors total {fresh.InErrors?.ToString() ?? "n/a"}";
        Set(5, (fresh.CrcPerMinute ?? 0) >= _engine.Thresholds.CrcPerMinuteWarning ? StepStatus.Warning : StepStatus.Ok, $"{crcText}; {errText}");

        // Step 6 — speed/duplex.
        Set(6, fresh.Duplex == DuplexMode.Half ? StepStatus.Warning : StepStatus.Ok,
            fresh.OperStatus == OperStatus.Up ? $"{CounterMath.FormatSpeed(fresh.SpeedMbps)} {fresh.Duplex} duplex (port maximum {CounterMath.FormatSpeed(fresh.MaxSpeedMbps)})" : "Link down — no negotiated speed");

        // Step 7 — endpoints/neighbors.
        Run(7);
        var macs = (await _store.GetMacEntriesAsync(device.ProjectId, includeHistory: true).ConfigureAwait(false)).Where(m => m.DeviceId == device.Id && m.IfIndex == port.IfIndex).ToList();
        var lastMac = macs.OrderByDescending(m => m.LastSeenUtc).FirstOrDefault();
        (Device? rd, Port? rp) = await FindRemoteAsync(device, fresh).ConfigureAwait(false);
        Set(7, StepStatus.Ok,
            (fresh.NeighborName.Length > 0 ? $"{fresh.NeighborProtocol} neighbor {fresh.NeighborName} port {fresh.NeighborPort}. " : "No LLDP/CDP neighbor. ") +
            $"{macs.Count(m => m.Current)} current / {macs.Select(m => m.Mac).Distinct().Count()} historical MAC address(es)" +
            (lastMac != null ? $"; last {lastMac.Mac}{(lastMac.IpAddress.Length > 0 ? $" ({lastMac.IpAddress})" : "")} at {lastMac.LastSeenUtc.ToLocalTime():g}" : "") +
            (rp != null ? $". Far end is managed: {rd} {rp.Name} is {rp.OperStatus}" : ""));

        // Step 8 — VLAN / STP / LAG.
        var vlans = (await _store.GetVlansAsync(device.Id).ConfigureAwait(false)).Select(v => v.VlanId).ToList();
        var vlanText = fresh.Mode switch
        {
            SwitchportMode.Access => $"Access VLAN {fresh.AccessVlan}",
            SwitchportMode.Trunk => $"Trunk, native {fresh.NativeVlan}, allowed {fresh.AllowedVlans}",
            _ => "Switchport mode unknown",
        };
        var vlanMissing = fresh.Mode == SwitchportMode.Access && fresh.AccessVlan is { } av && vlans.Count > 0 && !vlans.Contains(av);
        Set(8, vlanMissing || fresh.StpState is "Blocking" ? StepStatus.Warning : StepStatus.Ok,
            vlanText + (fresh.StpState.Length > 0 ? $"; STP {fresh.StpState}" : "") + (fresh.LagName.Length > 0 && fresh.IsPhysical ? $"; member of {fresh.LagName}" : "") + (vlanMissing ? " — VLAN not present on switch" : ""));

        // Step 9 — PoE/optics.
        var isOptical = fresh.MediaType is not (PortMediaType.Rj45 or PortMediaType.Management);
        var poeText = fresh.PoeCapable == true ? $"PoE {fresh.PoeStatus}{(fresh.PoeWatts != null ? $" {fresh.PoeWatts:0.0} W" : "")}" : "No PoE";
        var optText = isOptical ? (fresh.RxPowerDbm != null ? $"RX {fresh.RxPowerDbm:0.00} dBm, TX {fresh.TxPowerDbm:0.00} dBm" : "Optical DOM values: Not Available") : "";
        Set(9, StepStatus.Ok, isOptical ? optText : poeText);

        // Step 10 — cable diagnostic availability.
        var support = adapter?.GetCableTestSupport(device, fresh);
        report.CableSupport = support;
        var level = support?.Level ?? CapabilityLevel.NotSupported;
        Set(10, support?.CanRun == true ? StepStatus.Ok : StepStatus.Skipped,
            support == null ? "No adapter." : $"{level}: {support.Method} {support.Explanation}".Trim());

        // Step 11 — authorization for an active (possibly disruptive) cable test.
        CableTestResult? test = null;
        var shouldOffer = support?.CanRun == true && options.AllowActiveCableTest && ctx?.OpenCli != null
                          && (fresh.OperStatus != OperStatus.Up || (fresh.CrcPerMinute ?? 0) >= _engine.Thresholds.CrcPerMinuteWarning || flaps1h >= _engine.Thresholds.FlapsPerHourWarning);
        if (!shouldOffer)
            Set(11, StepStatus.Skipped, support?.CanRun != true ? "Remote cable test not available for this port/model." :
                ctx?.OpenCli == null ? "SSH credentials required." : !options.AllowActiveCableTest ? "Your role does not allow active tests." :
                "Port is up and healthy — an active test would interrupt a working link, so it is not offered.");
        else
        {
            Run(11);
            var ok = await confirmCableTest(support!, fresh).ConfigureAwait(false);
            if (!ok) Set(11, StepStatus.Skipped, "Engineer declined the active cable test.");
            else
            {
                try
                {
                    test = await adapter!.RunCableTestAsync(ctx!, fresh, ct).ConfigureAwait(false);
                    test.Origin = device.Origin;
                    await _store.AddCableTestAsync(test).ConfigureAwait(false);
                    Set(11, test.Completed ? StepStatus.Ok : StepStatus.Warning, test.Completed ? $"Cable test completed ({test.Method})." : $"Cable test did not complete: {test.Error}");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Set(11, StepStatus.Failed, $"Cable test failed: {e.Message}");
                }
            }
        }
        var history = await _store.GetCableTestsAsync(device.Id, port.IfIndex, 10).ConfigureAwait(false);
        // A previous result is only used if it was taken after the last link change (otherwise it describes a different situation).
        test ??= history.FirstOrDefault(h => h.Completed && (fresh.LastLinkDownUtc == null || h.TimestampUtc >= fresh.LastLinkDownUtc) && (now - h.TimestampUtc).TotalDays < 7);
        var previous = history.FirstOrDefault(h => h.Completed && h != test && h.Id != test?.Id);
        report.CableTest = test;

        // Step 12 — analysis.
        var evidence = new PortEvidence
        {
            Device = device, Port = fresh, NowUtc = now, CableTest = test, CableSupport = support, Cli = cli, FlapsLastHour = flaps1h, Flaps24h = flaps24,
            HistoricalEndpoints = macs.Select(m => m.Mac).Distinct().Count(), CurrentEndpoints = macs.Count(m => m.Current),
            LastEndpointDescription = lastMac == null ? "" : $"{lastMac.Mac}{(lastMac.IpAddress.Length > 0 ? " " + lastMac.IpAddress : "")}{(lastMac.Hostname.Length > 0 ? " " + lastMac.Hostname : "")}, last seen {lastMac.LastSeenUtc.ToLocalTime():g}",
            RemoteDevice = rd, RemotePort = rp, DeviceVlans = vlans, PreviousCableTest = previous,
            KnownGoodCableTried = options.KnownGoodCableTried, KnownGoodEndpointTried = options.KnownGoodEndpointTried, KnownGoodEndpointWorksElsewhere = options.KnownGoodEndpointWorksElsewhere,
        };
        report.Assessment = _engine.Analyze(evidence);
        var primary = report.Assessment.Primary;
        Set(12, primary.Problem == ProblemType.Healthy ? StepStatus.Ok : StepStatus.Warning, $"{primary.Problem} — {primary.Confidence}");

        // Step 13 — history comparison.
        var weekEvents = await _store.GetPortEventsAsync(device.Id, port.IfIndex, now.AddDays(-7)).ConfigureAwait(false);
        var weekFlaps = weekEvents.Count(e => e.Event is "LinkUp" or "LinkDown" or "Flap");
        if (fresh.EverConnected && fresh.OperStatus != OperStatus.Up && fresh.LastConnectedUtc is { } lc) report.HistoryNotes.Add($"Last seen connected {lc.ToLocalTime():g}.");
        if (!fresh.EverConnected) report.HistoryNotes.Add($"Never observed connected since monitoring started{(fresh.FirstObservedUtc is { } fo ? $" ({fo.ToLocalTime():d})" : "")}.");
        report.HistoryNotes.Add($"{weekFlaps} link change(s) in the last 7 days.");
        if (previous != null) report.HistoryNotes.Add($"Previous cable test {previous.TimestampUtc.ToLocalTime():g}: {string.Join(", ", previous.Pairs.Select(p => $"{p.Pair}={p.Status}"))}.");
        var changes = weekEvents.Where(e => e.Event is "DescriptionChanged" or "AdminDisabled" or "AdminEnabled").ToList();
        if (changes.Count > 0) report.HistoryNotes.Add($"Configuration-related events this week: {string.Join("; ", changes.Select(c => $"{c.Event} {c.TimestampUtc.ToLocalTime():g}"))}.");
        Set(13, StepStatus.Ok, string.Join(" ", report.HistoryNotes));

        // Step 14 — persist and report.
        await _store.UpdatePortAsync(fresh).ConfigureAwait(false);
        Set(14, StepStatus.Ok, "Troubleshooting report ready.");
        return report;
    }

    static void ApplyCli(Port p, PortCliDetail cli)
    {
        if (cli.ErrDisabled is { } ed) { p.ErrDisabled = ed; p.ErrDisabledReason = cli.ErrDisabledReason; }
        if (cli.PortSecurityViolation is { } psv) p.PortSecurityViolation = psv;
        if (cli.RxPowerDbm != null) { p.RxPowerDbm = cli.RxPowerDbm; p.SfpPresent = true; }
        if (cli.TxPowerDbm != null) p.TxPowerDbm = cli.TxPowerDbm;
        if (cli.SfpTemperatureC != null) p.SfpTemperatureC = cli.SfpTemperatureC;
        if (cli.SfpVoltage != null) p.SfpVoltage = cli.SfpVoltage;
        if (cli.SfpBiasMa != null) p.SfpBiasMa = cli.SfpBiasMa;
        if (cli.RxLowWarnDbm != null) p.RxLowWarnDbm = cli.RxLowWarnDbm;
        if (cli.RxLowAlarmDbm != null) p.RxLowAlarmDbm = cli.RxLowAlarmDbm;
        if (cli.TxLowWarnDbm != null) p.TxLowWarnDbm = cli.TxLowWarnDbm;
        if (cli.TxHighWarnDbm != null) p.TxHighWarnDbm = cli.TxHighWarnDbm;
        if (cli.SfpType.Length > 0) p.SfpType = cli.SfpType;
        if (cli.SfpVendor.Length > 0) p.SfpVendor = cli.SfpVendor;
        if (cli.SfpPartNumber.Length > 0) p.SfpPartNumber = cli.SfpPartNumber;
        if (cli.SfpSerial.Length > 0) p.SfpSerial = cli.SfpSerial;
        if (cli.WavelengthNm != null) p.SfpWavelengthNm = cli.WavelengthNm;
        if (cli.PoeWatts != null) p.PoeWatts = cli.PoeWatts;
    }

    /// <summary>When the LLDP/CDP neighbor is another switch in this project, find its port so both ends can be compared.</summary>
    async Task<(Device?, Port?)> FindRemoteAsync(Device device, Port port)
    {
        var devices = await _store.GetDevicesAsync(device.ProjectId).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(port.NeighborName))
        {
            var rd = devices.FirstOrDefault(d => d.Id != device.Id && (string.Equals(d.Hostname, port.NeighborName, StringComparison.OrdinalIgnoreCase)
                                                                     || port.NeighborName.StartsWith(d.Hostname + ".", StringComparison.OrdinalIgnoreCase)));
            if (rd != null)
            {
                var ports = await _store.GetPortsAsync(rd.Id).ConfigureAwait(false);
                var rp = ports.FirstOrDefault(p => string.Equals(p.Name, port.NeighborPort, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Description, port.NeighborPort, StringComparison.OrdinalIgnoreCase));
                if (rp != null) return (rd, rp);
            }
        }
        // Reverse lookup: another managed switch still hears this port's LLDP/CDP (e.g. a receive-side fault on this port).
        var links = await _store.GetNeighborsAsync(device.ProjectId).ConfigureAwait(false);
        var back = links.FirstOrDefault(l => l.DeviceId != device.Id && (string.Equals(l.RemoteName, device.Hostname, StringComparison.OrdinalIgnoreCase) || l.RemoteName.StartsWith(device.Hostname + ".", StringComparison.OrdinalIgnoreCase))
                                             && (string.Equals(l.RemotePort, port.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(l.RemotePort, port.Description, StringComparison.OrdinalIgnoreCase)));
        if (back == null) return (null, null);
        var dev = devices.FirstOrDefault(d => d.Id == back.DeviceId);
        var bp = dev == null ? null : (await _store.GetPortsAsync(dev.Id).ConfigureAwait(false)).FirstOrDefault(p => p.IfIndex == back.LocalIfIndex);
        return (dev, bp);
    }
}
