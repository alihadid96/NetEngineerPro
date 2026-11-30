using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Diagnostics;

/// <summary>Configurable thresholds (Settings → Diagnostics). Defaults are conservative engineering values, not vendor limits.</summary>
public sealed class DiagnosticThresholds
{
    public double CrcPerMinuteWarning { get; set; } = 5;
    public double CrcPerMinuteMajor { get; set; } = 60;
    public double ErrorsPerMinuteWarning { get; set; } = 10;
    public double DiscardsPerMinuteWarning { get; set; } = 500;
    public int FlapsPerHourWarning { get; set; } = 3;
    public int FlapsPerHourMajor { get; set; } = 10;
    public double UtilizationWarning { get; set; } = 80;
    public double UtilizationCritical { get; set; } = 95;
    public double MaxCopperLengthMeters { get; set; } = 100;
    /// <summary>Readings at or below this level mean "no light received" on practically every optic; used only when transceiver thresholds are unknown.</summary>
    public double OpticalNoLightDbm { get; set; } = -30;
    public double CpuWarning { get; set; } = 80;
    public double MemoryWarning { get; set; } = 85;
    public double TemperatureWarningC { get; set; } = 60;
    public double PoeBudgetWarningPercent { get; set; } = 90;
    /// <summary>Ports within this distance of the switch for an "all pairs open" result point at the patch cord/patch panel rather than the run.</summary>
    public double NearEndMeters { get; set; } = 3;
}

/// <summary>Everything known about one port at analysis time. Missing data stays null — the engine reports it as missing.</summary>
public sealed class PortEvidence
{
    public required Device Device { get; init; }
    public required Port Port { get; init; }
    public DateTime NowUtc { get; init; } = DateTime.UtcNow;
    /// <summary>False when the switch itself could not be polled; port conclusions are then withheld.</summary>
    public bool DeviceReachable { get; init; } = true;
    public string DeviceUnreachableReason { get; init; } = "";
    public CableTestResult? CableTest { get; init; }
    public CableTestSupport? CableSupport { get; init; }
    public PortCliDetail? Cli { get; init; }
    public int FlapsLastHour { get; init; }
    public int Flaps24h { get; init; }
    /// <summary>Distinct MAC addresses ever learned on this port (history), and those learned now.</summary>
    public int HistoricalEndpoints { get; init; }
    public int CurrentEndpoints { get; init; }
    public string LastEndpointDescription { get; init; } = "";
    /// <summary>The far-end port when the neighbor is another managed switch in this project.</summary>
    public Port? RemotePort { get; init; }
    public Device? RemoteDevice { get; init; }
    public IReadOnlyCollection<int>? DeviceVlans { get; init; }
    public int RecentConfigChanges { get; init; }
    public bool LastConfigChangeTouchedPort { get; init; }
    /// <summary>Engineer-recorded checks (Diagnose Port dialog): a known-good cable / known-good endpoint was tried on this port and it still failed.</summary>
    public bool KnownGoodCableTried { get; init; }
    public bool KnownGoodEndpointTried { get; init; }
    public bool KnownGoodEndpointWorksElsewhere { get; init; }
    public CableTestResult? PreviousCableTest { get; init; }
}

public sealed class PortAssessment
{
    public List<Diagnosis> Diagnoses { get; } = new();
    public PortVisualState VisualState { get; set; }
    public PortIndicators Indicators { get; set; }
    public string StatusLabel { get; set; } = "";
    public Diagnosis Primary => Diagnoses.OrderBy(d => d.Severity).ThenBy(d => d.Confidence).FirstOrDefault() ?? new Diagnosis { Problem = ProblemType.UnknownCause, Confidence = Confidence.Unknown, Severity = Severity.Info };
    public bool IsHealthy => Diagnoses.All(d => d.Problem == ProblemType.Healthy);
}

/// <summary>
/// Evidence-based port diagnosis (spec §11). Rules:
/// a disconnected port is never called defective by itself; an all-pairs-open result can also be an unplugged far end;
/// a passing cable test does not prove the switch port is bad; confidence uses categories only, never invented percentages;
/// "Confirmed" hardware port failure requires engineer-recorded swap tests.
/// </summary>
public sealed class DiagnosticEngine
{
    public DiagnosticThresholds Thresholds { get; }
    public DiagnosticEngine(DiagnosticThresholds? thresholds = null) { Thresholds = thresholds ?? new DiagnosticThresholds(); }

    public PortAssessment Analyze(PortEvidence e)
    {
        var a = new PortAssessment();
        var p = e.Port;
        a.Indicators = Indicators(p);

        if (!e.DeviceReachable)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SwitchUnreachable, Severity = Severity.Major, Confidence = Confidence.InsufficientInformation,
                ProbableCause = "The switch could not be polled, so the current port state is unknown. This is a monitoring/reachability problem, not evidence of a port fault.",
                Evidence = { $"Switch {e.Device} not reachable: {e.DeviceUnreachableReason}", p.LastPolledUtc is { } lp ? $"Last successful port data: {lp:u}" : "No port data has been collected yet" },
                Recommendations = { "Check management connectivity (ping, routing, ACLs) to the switch.", "Verify SNMP/SSH credentials with the credential test tool.", "Re-run the diagnosis once the switch is reachable." },
            });
            a.VisualState = PortVisualState.Unknown; a.StatusLabel = "Unknown (switch not reachable)";
            return a;
        }

        var cli = e.Cli;
        var errDisabled = cli?.ErrDisabled == true || p.ErrDisabled;
        var portSec = cli?.PortSecurityViolation == true || p.PortSecurityViolation;

        // 1. Administrative state.
        if (p.AdminStatus == AdminStatus.Down)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.AdministrativelyDisabled, Severity = Severity.Info, Confidence = Confidence.Confirmed,
                ProbableCause = "The port is shut down in the switch configuration.",
                Evidence = { "ifAdminStatus = down" },
                Recommendations = { "If the port should be in service, enable it (requires Network Engineer role and confirmation).", "Check the port description/change history for why it was disabled." },
            });
            Finish(a, e);
            return a;
        }

        // 2. Err-disabled / security shutdowns (admin up, oper down, cause known).
        if (errDisabled)
        {
            var reason = cli?.ErrDisabledReason is { Length: > 0 } r ? r : p.ErrDisabledReason;
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = portSec ? ProblemType.PortSecurityViolation : ProblemType.ErrDisabled, Severity = Severity.Major, Confidence = Confidence.Confirmed,
                ProbableCause = portSec ? "Port security shut the port down after a violation (unknown or too many MAC addresses)."
                                        : $"The switch placed the port in an error-disabled state{(reason.Length > 0 ? $" ({reason})" : "")}.",
                Evidence = { $"Switch reports: {cli?.StatusText ?? "err-disabled"}" },
                Recommendations =
                {
                    "Identify and remove the cause first (unexpected device, loop, BPDU received on an edge port, link flapping).",
                    "Then recover the port (shutdown / no shutdown or the platform's recovery command) — this is a configuration change requiring approval.",
                },
            });
            foreach (var l in cli?.RecentLogLines.TakeLast(3) ?? Enumerable.Empty<string>()) a.Diagnoses[^1].Evidence.Add($"Log: {l}");
        }
        if (cli?.Dot1xFailed == true)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.Dot1xAuthenticationFailure, Severity = Severity.Minor, Confidence = Confidence.HighlyProbable,
                ProbableCause = "802.1X/MAB authentication failed for the endpoint on this port.",
                Evidence = { "Authentication failure messages in the switch log for this interface" },
                Recommendations = { "Check the endpoint's supplicant/certificate and the RADIUS server logs.", "Verify the port's authentication and fallback VLAN configuration." },
            });

        var isUp = p.OperStatus == OperStatus.Up;
        var isOptical = p.MediaType is PortMediaType.Sfp or PortMediaType.SfpPlus or PortMediaType.Sfp28 or PortMediaType.Qsfp or PortMediaType.Qsfp28 || p.SfpPresent == true;

        if (!isUp && !errDisabled)
        {
            if (p.OperStatus == OperStatus.NotPresent)
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = isOptical ? ProblemType.SfpFailure : ProblemType.UnknownCause, Severity = Severity.Minor, Confidence = Confidence.Possible,
                    ProbableCause = isOptical ? "No transceiver is detected in the port (empty slot, unseated or failed module)." : "The interface hardware is reported as not present.",
                    Evidence = { "ifOperStatus = notPresent" },
                    Recommendations = { "Confirm whether a transceiver/module should be installed; re-seat it.", "Check the switch log for transceiver insertion/removal or unsupported-module messages." },
                });
            else if (isOptical) AnalyzeOpticalDown(e, a);
            else AnalyzeCopperDown(e, a);
        }

        if (isUp) AnalyzeUp(e, a);
        AnalyzeCommon(e, a);
        Finish(a, e);
        return a;
    }

    // ------------------------------------------------------------------ copper port down

    void AnalyzeCopperDown(PortEvidence e, PortAssessment a)
    {
        var p = e.Port;
        var ct = e.CableTest;
        var t = Thresholds;

        if (ct is { Completed: true } && ct.Pairs.Count > 0)
        {
            var raw = $"Cable test {ct.TimestampUtc:u}: " + string.Join(", ", ct.Pairs.Select(x => $"{x.Pair}={x.Status}{(x.FaultDistanceMeters is { } f ? $"@{f:0}m" : x.LengthMeters is { } l ? $" {l:0}m" : "")}"));
            var opens = ct.Pairs.Where(x => x.Status == CablePairStatus.Open).ToList();
            var shorts = ct.Pairs.Where(x => x.Status is CablePairStatus.Short).ToList();

            if (shorts.Count > 0)
            {
                var dist = shorts.Where(x => x.FaultDistanceMeters != null).Select(x => x.FaultDistanceMeters!.Value).DefaultIfEmpty().Min();
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = ProblemType.ShortedCablePair, Severity = Severity.Major, Confidence = Confidence.HighlyProbable, PhysicalInterventionRequired = true,
                    FaultDistanceMeters = shorts.Any(x => x.FaultDistanceMeters != null) ? dist : null,
                    ProbableCause = $"Short circuit on pair(s) {string.Join("/", shorts.Select(x => x.Pair))}: damaged cable, crushed run or bad termination{(dist > 0 ? $" about {dist:0} m from the switch" : "")}.",
                    Evidence = { raw, "ifOperStatus = down while ifAdminStatus = up" },
                    Recommendations = { "Inspect the cable and termination at the indicated distance (patch panel, wall outlet, floor box).", "Re-terminate or replace the affected cable section.", "Certify the run with a cable tester after repair." },
                    AdditionalTests = { "Handheld cable tester / certifier on the horizontal run" },
                });
            }
            else if (opens.Count == ct.Pairs.Count && ct.Pairs.Count >= 2)
            {
                var dists = opens.Where(x => x.FaultDistanceMeters != null).Select(x => x.FaultDistanceMeters!.Value).ToList();
                var d = dists.Count > 0 ? dists.Min() : (double?)null;
                var spread = dists.Count > 1 ? dists.Max() - dists.Min() : 0;
                var nearEnd = d != null && d <= t.NearEndMeters;
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = nearEnd ? ProblemType.CableDisconnected : ProblemType.OpenCablePair, Severity = Severity.Minor, PhysicalInterventionRequired = true,
                    Confidence = spread <= 3 ? Confidence.HighlyProbable : Confidence.Possible, FaultDistanceMeters = d,
                    ProbableCause = nearEnd
                        ? "All pairs are open within a few metres of the switch: the patch cord is unplugged or broken at the switch/patch panel."
                        : $"All pairs are open at about {d:0} m. This matches an open cable path: a disconnected or powered-down far end, a missing patch at the outlet, or a cut cable at that distance. An open result alone cannot tell an unplugged far end from a damaged cable.",
                    Evidence = { raw, spread <= 3 ? "All pairs end at the same distance (consistent with a single break or unplugged end)" : $"Pair distances differ by {spread:0} m" },
                    Recommendations =
                    {
                        nearEnd ? "Check the patch cord between switch and patch panel." : "Check whether the endpoint at the outlet is connected and powered.",
                        "Verify the patch panel and wall-outlet connections for this run.",
                        "Test the cable with a cable tester.",
                        "Verify the interface using a known-good cable and endpoint.",
                    },
                    AdditionalTests = { "Re-run the cable test after reconnecting the endpoint", "Handheld cable tester" },
                });
                if (e.HistoricalEndpoints > 0)
                    a.Diagnoses[^1].Evidence.Add($"An endpoint was previously learned on this port{(e.LastEndpointDescription.Length > 0 ? $" ({e.LastEndpointDescription})" : "")}.");
            }
            else if (opens.Count > 0)
            {
                var d = opens.Where(x => x.FaultDistanceMeters != null).Select(x => x.FaultDistanceMeters!.Value).DefaultIfEmpty().Min();
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = ProblemType.OpenCablePair, Severity = Severity.Major, Confidence = Confidence.HighlyProbable, PhysicalInterventionRequired = true,
                    FaultDistanceMeters = opens.Any(x => x.FaultDistanceMeters != null) ? d : null,
                    ProbableCause = $"Pair(s) {string.Join("/", opens.Select(x => x.Pair))} open while other pairs are normal: damaged cable, broken conductor or poor termination{(d > 0 ? $" about {d:0} m from the switch" : "")}.",
                    Evidence = { raw },
                    Recommendations = { "Re-terminate the connectors (RJ45/keystone) on this run.", "Replace the patch cords at both ends.", "Certify the horizontal cable; replace the run if the fault persists." },
                    AdditionalTests = { "Handheld cable tester (wire map)" },
                });
            }
            else if (ct.AnyPair(CablePairStatus.ImpedanceMismatch) || ct.AnyPair(CablePairStatus.Crosstalk))
            {
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = ProblemType.PoorCableTermination, Severity = Severity.Minor, Confidence = Confidence.Possible, PhysicalInterventionRequired = true,
                    FaultDistanceMeters = ct.Pairs.Where(x => x.FaultDistanceMeters != null).Select(x => x.FaultDistanceMeters).Min(),
                    ProbableCause = "Impedance mismatch / crosstalk reported: mixed cable categories, untwisted pairs at the termination or a damaged connector.",
                    Evidence = { raw },
                    Recommendations = { "Re-terminate the connectors following T568A/B with minimal untwisting.", "Avoid mixing cable categories or using couplers in the run." },
                });
            }
            else if (ct.AllPairs(CablePairStatus.Normal))
            {
                var len = ct.CableLengthMeters;
                if (len > t.MaxCopperLengthMeters)
                    a.Diagnoses.Add(new Diagnosis
                    {
                        Problem = ProblemType.ExcessiveCableLength, Severity = Severity.Minor, Confidence = Confidence.HighlyProbable, PhysicalInterventionRequired = true,
                        ProbableCause = $"Measured cable length {len:0} m exceeds the {t.MaxCopperLengthMeters:0} m twisted-pair channel limit.",
                        Evidence = { raw },
                        Recommendations = { "Shorten the run or add an intermediate switch/media converter." },
                    });
                AnalyzeHealthyCableButDown(e, a, raw);
            }
            if (e.PreviousCableTest is { Completed: true } prev && prev.AllPairs(CablePairStatus.Normal) && !ct.AllPairs(CablePairStatus.Normal) && a.Diagnoses.Count > 0)
                a.Diagnoses[^1].Evidence.Add($"Previous cable test on {prev.TimestampUtc:u} was normal ({prev.CableLengthMeters:0} m): the condition is new.");
            return;
        }

        // No usable cable test.
        var limitation = e.CableSupport == null ? "No cable test was run." :
            e.CableSupport.CanRun ? "Remote cable test is available but was not run (it interrupts the link and needs your confirmation)." :
            $"Remote cable test is not available: {e.CableSupport.Explanation}";

        if (!p.EverConnected && e.HistoricalEndpoints == 0)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.CableDisconnected, Severity = Severity.Info, Confidence = Confidence.Possible,
                ProbableCause = "The port has never been observed connected. Most likely nothing is plugged in; this is not evidence of a fault.",
                Evidence = { "ifOperStatus = down, ifAdminStatus = up", p.FirstObservedUtc is { } fo ? $"Monitored since {fo:u} without a link" : "No link observed since monitoring started", limitation },
                Recommendations = { "Treat as an available port unless an endpoint is expected here.", "If an endpoint is expected: check the patch cord, patch panel and the endpoint power." },
            });
            return;
        }

        var recentlyUp = p.LastLinkDownUtc is { } down && (e.NowUtc - down).TotalHours < 24;
        var d2 = new Diagnosis
        {
            Problem = ProblemType.RemoteDevicePoweredOff, Severity = recentlyUp ? Severity.Minor : Severity.Info, Confidence = Confidence.InsufficientInformation,
            ProbableCause = "Link is down on a port that previously had a connection. Without a cable test the cause cannot be narrowed: the endpoint may be powered off or unplugged, the cable may be disconnected or damaged.",
            Evidence =
            {
                "ifOperStatus = down, ifAdminStatus = up",
                p.LastLinkDownUtc is { } ld ? $"Link went down at {ld:u}" : "Link-down time unknown",
                e.HistoricalEndpoints > 0 ? $"{e.HistoricalEndpoints} endpoint MAC address(es) were learned on this port before{(e.LastEndpointDescription.Length > 0 ? $" (last: {e.LastEndpointDescription})" : "")}" : "No endpoint history",
                limitation,
            },
            Recommendations = { "Confirm the endpoint is powered on and connected.", "Run the remote cable test if supported (requires confirmation).", "Otherwise follow the manual troubleshooting steps below." },
            AdditionalTests = { e.CableSupport?.CanRun == true ? "Remote cable test (TDR/VCT)" : "Handheld cable tester" },
        };
        foreach (var m in e.CableSupport?.ManualInstructions ?? Array.Empty<string>()) d2.Recommendations.Add(m);
        a.Diagnoses.Add(d2);

        if (e.RemotePort != null && e.RemoteDevice != null)
            AddRemoteSideEvidence(e, a);
    }

    void AnalyzeHealthyCableButDown(PortEvidence e, PortAssessment a, string raw)
    {
        // A passing test with link down: endpoint off/disabled is the usual cause. A port fault is only considered with positive evidence.
        var remoteUp = e.RemotePort?.OperStatus == OperStatus.Up && e.RemotePort.AdminStatus == AdminStatus.Up;
        var swapEvidence = e.KnownGoodCableTried && e.KnownGoodEndpointTried && e.KnownGoodEndpointWorksElsewhere;
        if (swapEvidence)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SuspectedFaultySwitchPort, Severity = Severity.Major, Confidence = Confidence.Confirmed, PhysicalInterventionRequired = true,
                ProbableCause = "The cable tests normal, a known-good cable and a known-good endpoint were tried on this port without a link, and the same endpoint works on another port. The switch port is defective.",
                Evidence = { raw, "Engineer recorded: known-good cable tried, known-good endpoint tried, endpoint works on another port" },
                Recommendations = { "Move the connection to a spare port and document the change.", "Mark the port as faulty/reserved; raise an RMA if several ports on the same ASIC group fail." },
            });
        }
        else if (remoteUp)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SuspectedFaultySwitchPort, Severity = Severity.Major, Confidence = Confidence.Possible, PhysicalInterventionRequired = true,
                ProbableCause = "The cable tests normal and the far-end switch port reports link up, but this port is down. A local port/PHY problem is possible; a swap test is required before concluding.",
                Evidence = { raw, $"Far end {e.RemoteDevice} {e.RemotePort!.Name} is up" },
                Recommendations = { "Move the cable to a spare port on this switch: if the link comes up, the original port is suspect.", "Record the swap result in Diagnose Port to raise the confidence." },
                AdditionalTests = { "Port swap test", "Known-good cable and endpoint test" },
            });
        }
        else
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.RemoteDevicePoweredOff, Severity = Severity.Minor, Confidence = Confidence.Possible,
                ProbableCause = "The cable tests normal but there is no link: the endpoint is most likely powered off, asleep, or its network interface is disabled/faulty. A passing cable test does not mean the switch port is defective.",
                Evidence = { raw, "ifOperStatus = down" },
                Recommendations = { "Check that the endpoint is powered on and its NIC is enabled.", "Try a known-good endpoint (laptop) on the same outlet.", "If a known-good endpoint also fails, perform a port swap test." },
                AdditionalTests = { "Known-good endpoint test", "Port swap test" },
            });
            if (e.RemotePort != null) AddRemoteSideEvidence(e, a);
        }
    }

    void AddRemoteSideEvidence(PortEvidence e, PortAssessment a)
    {
        var rp = e.RemotePort!;
        if (rp.AdminStatus == AdminStatus.Down)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.RemoteInterfaceDisabled, Severity = Severity.Minor, Confidence = Confidence.Confirmed,
                ProbableCause = $"The far-end port {e.RemoteDevice} {rp.Name} is administratively disabled.",
                Evidence = { $"{e.RemoteDevice} {rp.Name}: ifAdminStatus = down" },
                Recommendations = { "Enable the far-end port if the link should be active." },
            });
    }

    // ------------------------------------------------------------------ optical port down

    void AnalyzeOpticalDown(PortEvidence e, PortAssessment a)
    {
        var p = e.Port;
        var rx = e.Cli?.RxPowerDbm ?? p.RxPowerDbm;
        var lowAlarm = e.Cli?.RxLowAlarmDbm ?? p.RxLowAlarmDbm;
        if (p.UnsupportedTransceiver)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.UnsupportedTransceiver, Severity = Severity.Major, Confidence = Confidence.HighlyProbable,
                ProbableCause = "The switch reports the transceiver as unsupported and does not bring the link up.",
                Evidence = { "Unsupported transceiver indication from the switch" },
                Recommendations = { "Use a transceiver supported for this switch model/firmware.", "Check the vendor compatibility matrix for this optic." },
            });
            return;
        }
        if (rx == null && !p.EverConnected && e.HistoricalEndpoints == 0)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.CableDisconnected, Severity = Severity.Info, Confidence = Confidence.Possible,
                ProbableCause = "Unused fiber/transceiver port: no link has been observed since monitoring started. This is not evidence of a fault.",
                Evidence = { "ifOperStatus = down, ifAdminStatus = up", "Never observed connected" },
                Recommendations = { "Treat as an available port unless a link is expected here." },
            });
            return;
        }
        if (rx == null)
        {
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = p.SfpPresent == false ? ProblemType.CableDisconnected : ProblemType.UnknownCause, Severity = Severity.Minor, Confidence = Confidence.InsufficientInformation,
                ProbableCause = p.SfpPresent == false ? "No transceiver is installed." : "Fiber port is down and no optical (DOM) readings are available to narrow the cause.",
                Evidence = { "ifOperStatus = down", "Transceiver RX power: Not Available" },
                Recommendations = { "Read the transceiver DOM values with Diagnose Port (SSH required).", "Check the fiber patch cords and that both ends use matching optics." },
            });
            return;
        }
        var noLight = rx <= Thresholds.OpticalNoLightDbm || (lowAlarm != null && rx < lowAlarm - 10);
        a.Diagnoses.Add(new Diagnosis
        {
            Problem = noLight ? ProblemType.FiberCableProblem : ProblemType.LowOpticalSignal, Severity = Severity.Major,
            Confidence = noLight ? Confidence.HighlyProbable : lowAlarm != null && rx < lowAlarm ? Confidence.HighlyProbable : Confidence.Possible,
            PhysicalInterventionRequired = true,
            ProbableCause = noLight
                ? "No light is received: the fiber is disconnected/broken, TX/RX are swapped, or the far-end transceiver/port is off."
                : "Received optical power is too low for the link to come up: dirty connectors, excessive loss or a degraded transceiver.",
            Evidence = { $"RX power {rx:0.00} dBm", lowAlarm != null ? $"Transceiver RX low-alarm threshold {lowAlarm:0.00} dBm" : "Transceiver thresholds not available" },
            Recommendations = { "Check the far-end port and transceiver are enabled.", "Clean and re-seat both fiber connectors; verify TX/RX polarity.", "Measure the link loss with a light source and power meter.", "Swap the transceiver with a known-good one of the same type." },
            AdditionalTests = { "Optical power meter / OTDR" },
        });
    }

    // ------------------------------------------------------------------ port up

    void AnalyzeUp(PortEvidence e, PortAssessment a)
    {
        var p = e.Port;
        var t = Thresholds;

        if (p.CrcPerMinute is { } crc && crc >= t.CrcPerMinuteWarning)
        {
            var halfDuplex = p.Duplex == DuplexMode.Half;
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = halfDuplex ? ProblemType.DuplexMismatch : ProblemType.ExcessiveCrcErrors,
                Severity = crc >= t.CrcPerMinuteMajor ? Severity.Major : Severity.Minor,
                Confidence = halfDuplex ? Confidence.Possible : Confidence.HighlyProbable,
                PhysicalInterventionRequired = !halfDuplex,
                ProbableCause = halfDuplex
                    ? "CRC/FCS errors on a half-duplex link: a duplex mismatch (one side forced, the other auto) is a common cause."
                    : "Frames arrive corrupted: damaged or low-quality cable, bad connector, electrical interference, or a failing transceiver/NIC on either end.",
                Evidence = { $"CRC/FCS errors increasing at {crc:0.#}/min", $"Negotiated {CounterMath.FormatSpeed(p.SpeedMbps)} {p.Duplex}" },
                Recommendations = halfDuplex
                    ? new List<string> { "Set both ends to auto-negotiation (or force both to the same speed/duplex).", "Verify the endpoint NIC settings." }
                    : new List<string> { "Replace the patch cords at both ends.", "Check the run for interference sources (power cables, motors, fluorescent ballasts).", "Run a cable test during a maintenance window.", "If errors persist with a new cable, test with a different endpoint NIC." },
            });
            if (!halfDuplex && crc >= t.CrcPerMinuteMajor)
                a.Diagnoses.Add(new Diagnosis
                {
                    Problem = ProblemType.ElectricalInterferenceSuspected, Severity = Severity.Minor, Confidence = Confidence.Possible,
                    ProbableCause = "A very high CRC rate can be caused by electrical interference along the cable route.", Evidence = { $"{crc:0.#} CRC/min" },
                    Recommendations = { "Inspect the cable route for proximity to power lines or heavy electrical equipment; consider shielded cable." },
                });
        }
        else if (p.ErrorsPerMinute is { } err && err >= t.ErrorsPerMinuteWarning)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.ExcessiveCrcErrors, Severity = Severity.Minor, Confidence = Confidence.Possible,
                ProbableCause = "Input errors are increasing; CRC counters are not available on this platform to confirm a physical-layer cause.",
                Evidence = { $"ifInErrors increasing at {err:0.#}/min", "dot3StatsFCSErrors: Not Available" },
                Recommendations = { "Replace the patch cords; run a cable test during a maintenance window." },
            });

        if (e.FlapsLastHour >= t.FlapsPerHourWarning || e.Flaps24h >= t.FlapsPerHourMajor * 2)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.UnstablePhysicalConnection, Severity = e.FlapsLastHour >= t.FlapsPerHourMajor ? Severity.Major : Severity.Minor,
                Confidence = e.FlapsLastHour >= t.FlapsPerHourMajor ? Confidence.HighlyProbable : Confidence.Possible, PhysicalInterventionRequired = true,
                ProbableCause = "The link goes up and down repeatedly: loose/damaged connector, marginal cable, endpoint power-saving or rebooting, or a negotiation problem.",
                Evidence = { $"{e.FlapsLastHour} link changes in the last hour, {e.Flaps24h} in 24 hours" },
                Recommendations = { "Re-seat or replace the patch cords at both ends.", "Check the endpoint for power-saving (EEE) or repeated reboots.", "Run a cable test during a maintenance window." },
            });

        // Speed downgrade: a gigabit-capable copper port negotiating 10/100 often means a damaged pair (1000BASE-T needs all four pairs).
        if (p.MediaType == PortMediaType.Rj45 && p.SpeedMbps is { } sp and < 1000 && p.MaxSpeedMbps is >= 1000 && !string.IsNullOrEmpty(p.NeighborPlatform) && LooksGigabitCapable(p.NeighborPlatform))
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SpeedDowngrade, Severity = Severity.Minor, Confidence = Confidence.Possible, PhysicalInterventionRequired = true,
                ProbableCause = $"The link negotiated {sp} Mb/s although both ends appear gigabit-capable. A broken pair (1000BASE-T uses all four pairs) or a Cat5/non-compliant cable is a common cause.",
                Evidence = { $"Negotiated {sp} Mb/s; port capable of {CounterMath.FormatSpeed(p.MaxSpeedMbps)}", $"Neighbor: {p.NeighborPlatform}" },
                Recommendations = { "Run a cable test to check all four pairs.", "Replace patch cords with Cat5e/Cat6 cords." },
            });
        else if (p.Duplex == DuplexMode.Half && p.CrcPerMinute is null or < 5)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.AutoNegotiationProblem, Severity = Severity.Warning, Confidence = Confidence.Possible,
                ProbableCause = "The link runs half-duplex, which is unusual on modern switched networks and suggests a forced setting or failed auto-negotiation on one side.",
                Evidence = { $"Duplex: half at {CounterMath.FormatSpeed(p.SpeedMbps)}" },
                Recommendations = { "Ensure both ends use auto-negotiation." },
            });

        if (p.UtilizationPercent is { } u && u >= t.UtilizationWarning)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.HighUtilization, Severity = u >= t.UtilizationCritical ? Severity.Major : Severity.Warning, Confidence = Confidence.Confirmed,
                ProbableCause = p.IsUplink ? "Uplink is congested." : "Interface bandwidth is close to its capacity.",
                Evidence = { $"Utilization {u:0}% of {CounterMath.FormatSpeed(p.SpeedMbps)} (in {CounterMath.FormatBps(p.InBps)}, out {CounterMath.FormatBps(p.OutBps)})" },
                Recommendations = { p.IsUplink ? "Add uplink capacity (link aggregation or higher speed) or rebalance traffic." : "Identify the traffic source (flow telemetry) and consider a higher-speed port." },
            });
        if (p.DiscardsPerMinute is { } dsc && dsc >= t.DiscardsPerMinuteWarning)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.PacketDiscards, Severity = Severity.Warning, Confidence = Confidence.HighlyProbable,
                ProbableCause = "Packets are being dropped, typically due to congestion/microbursts or queue limits — not a physical fault.",
                Evidence = { $"{dsc:0}/min discards" }, Recommendations = { "Review QoS/buffering and uplink capacity." },
            });

        if (p.StpState is "Blocking" or "Discarding")
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SpanningTreeBlocking, Severity = p.IsUplink ? Severity.Info : Severity.Warning, Confidence = Confidence.Confirmed,
                ProbableCause = p.IsUplink ? "Spanning tree is blocking this redundant uplink (expected in a redundant topology)." : "Spanning tree is blocking this port; traffic is not forwarded.",
                Evidence = { $"dot1dStpPortState = {p.StpState}" },
                Recommendations = { "Verify the topology is intended to be redundant; if this is an access port, investigate a possible loop or misconnected switch." },
            });

        // Optical health while up.
        var rx = e.Cli?.RxPowerDbm ?? p.RxPowerDbm;
        var warn = e.Cli?.RxLowWarnDbm ?? p.RxLowWarnDbm;
        var alarm = e.Cli?.RxLowAlarmDbm ?? p.RxLowAlarmDbm;
        if (rx != null && (warn != null || alarm != null) && rx < (warn ?? alarm))
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.LowOpticalSignal, Severity = alarm != null && rx < alarm ? Severity.Major : Severity.Warning, Confidence = Confidence.Confirmed, PhysicalInterventionRequired = true,
                ProbableCause = "Received optical power is below the transceiver's warning threshold: dirty connectors, excessive bends/splices or a degrading optic. The link may fail.",
                Evidence = { $"RX {rx:0.00} dBm", warn != null ? $"RX low warning {warn:0.00} dBm" : $"RX low alarm {alarm:0.00} dBm" },
                Recommendations = { "Clean connectors at both ends; check patch cords for tight bends.", "Compare with the far-end transceiver's TX power to compute link loss." },
            });

        // VLAN consistency against the device's VLAN table.
        if (p.Mode == SwitchportMode.Access && p.AccessVlan is { } av && e.DeviceVlans is { Count: > 0 } vl && !vl.Contains(av))
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.VlanConfigurationProblem, Severity = Severity.Major, Confidence = Confidence.HighlyProbable,
                ProbableCause = $"The port is assigned to VLAN {av}, which does not exist on the switch; traffic is dropped.",
                Evidence = { $"Access VLAN {av}", $"VLANs on switch: {VlanList.Compress(vl)}" },
                Recommendations = { $"Create VLAN {av} on the switch or assign the correct access VLAN (configuration change requiring approval)." },
            });
        if (e.RemotePort is { Mode: SwitchportMode.Trunk } rp && p.Mode == SwitchportMode.Trunk && rp.NativeVlan != null && p.NativeVlan != null && rp.NativeVlan != p.NativeVlan)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.VlanConfigurationProblem, Severity = Severity.Major, Confidence = Confidence.Confirmed,
                ProbableCause = $"Native VLAN mismatch on the trunk: {p.NativeVlan} here, {rp.NativeVlan} on {e.RemoteDevice} {rp.Name}.",
                Evidence = { $"Local native VLAN {p.NativeVlan}", $"Remote native VLAN {rp.NativeVlan}" },
                Recommendations = { "Configure the same native VLAN on both ends of the trunk." },
            });

        // Speed mismatch vs. a known far end.
        if (e.RemotePort is { OperStatus: OperStatus.Up } rp2 && rp2.SpeedMbps != null && p.SpeedMbps != null && rp2.SpeedMbps != p.SpeedMbps)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.SpeedMismatch, Severity = Severity.Minor, Confidence = Confidence.HighlyProbable,
                ProbableCause = "The two ends of the link report different speeds.", Evidence = { $"Local {CounterMath.FormatSpeed(p.SpeedMbps)}, remote {CounterMath.FormatSpeed(rp2.SpeedMbps)}" },
                Recommendations = { "Set both ends to auto-negotiation or the same fixed speed." },
            });
        if (e.RemotePort is { OperStatus: OperStatus.Up } rp3 && rp3.Duplex != DuplexMode.Unknown && p.Duplex != DuplexMode.Unknown && rp3.Duplex != p.Duplex)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.DuplexMismatch, Severity = Severity.Major, Confidence = Confidence.Confirmed,
                ProbableCause = "Duplex mismatch between the two ends of the link (late collisions and CRC errors will follow).",
                Evidence = { $"Local {p.Duplex}, remote {rp3.Duplex}" }, Recommendations = { "Use auto-negotiation on both ends." },
            });
    }

    static bool LooksGigabitCapable(string platform)
    {
        var l = platform.ToLowerInvariant();
        return l.Contains("gigabit") || l.Contains("1000") || l.Contains("catalyst") || l.Contains("aruba") || l.Contains("huawei") || l.Contains("netgear") || l.Contains("switch");
    }

    // ------------------------------------------------------------------ PoE / LAG (up or down)

    void AnalyzeCommon(PortEvidence e, PortAssessment a)
    {
        var p = e.Port;
        var status = (p.PoeStatus ?? "").ToLowerInvariant();
        if (status.Contains("fault") || status.Contains("overload"))
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = status.Contains("overload") ? ProblemType.PoeOverload : ProblemType.PoeOverload, Severity = Severity.Major, Confidence = Confidence.HighlyProbable,
                ProbableCause = "The switch reports a PoE fault on this port: the powered device draws more than allowed, a short on the powered pairs, or a non-compliant device.",
                Evidence = { $"PoE status: {p.PoeStatus}", p.PoeWatts != null ? $"Consumption {p.PoeWatts:0.0} W" : "Per-port consumption not available" },
                Recommendations = { "Check the powered device's PoE class against the port's allocation.", "Replace the patch cord (shorted pair).", "Restart PoE on the port after fixing the cause (requires confirmation)." },
            });
        if (p.PoeAdminEnabled == true && p.OperStatus != OperStatus.Up && status.Contains("searching") && e.Device.PoeBudgetW is > 0 && e.Device.PoeConsumedW is { } used &&
            used / e.Device.PoeBudgetW.Value * 100 >= Thresholds.PoeBudgetWarningPercent && e.HistoricalEndpoints > 0)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.InsufficientPoePower, Severity = Severity.Major, Confidence = Confidence.Possible,
                ProbableCause = "The switch PoE budget is nearly exhausted, so a previously connected powered device may not receive power.",
                Evidence = { $"PoE budget used {used:0}/{e.Device.PoeBudgetW:0} W", $"Port PoE status: {p.PoeStatus}" },
                Recommendations = { "Free PoE budget or set PoE priorities; check the switch power supplies." },
            });
        if (!string.IsNullOrEmpty(p.LagName) && p.IsPhysical && p.OperStatus != OperStatus.Up)
            a.Diagnoses.Add(new Diagnosis
            {
                Problem = ProblemType.LinkAggregationProblem, Severity = Severity.Major, Confidence = Confidence.Confirmed,
                ProbableCause = $"Member of {p.LagName} is down: the aggregate runs with reduced capacity and no redundancy for this member.",
                Evidence = { $"{p.Name} member of {p.LagName}: down" }, Recommendations = { "Restore the member link (cable/optic) and verify LACP on both ends." },
            });
    }

    // ------------------------------------------------------------------ visual state

    void Finish(PortAssessment a, PortEvidence e)
    {
        var p = e.Port;
        if (a.Diagnoses.Count == 0)
        {
            if (p.OperStatus == OperStatus.Up)
                a.Diagnoses.Add(new Diagnosis { Problem = ProblemType.Healthy, Severity = Severity.Info, Confidence = Confidence.Confirmed, ProbableCause = "Link up with no abnormal indicators.", Evidence = { $"Up at {CounterMath.FormatSpeed(p.SpeedMbps)} {p.Duplex}" } });
            else
                a.Diagnoses.Add(new Diagnosis { Problem = ProblemType.UnknownCause, Severity = Severity.Info, Confidence = Confidence.Unknown, ProbableCause = "No conclusion could be drawn from the available evidence.", Recommendations = { "Collect more evidence: run Diagnose Port with SSH credentials." } });
        }
        a.Diagnoses.Sort((x, y) => x.Severity != y.Severity ? x.Severity.CompareTo(y.Severity) : x.Confidence.CompareTo(y.Confidence));
        var problems = a.Diagnoses.Select(d => d.Problem).ToHashSet();
        a.VisualState = p.AdminStatus == AdminStatus.Down ? PortVisualState.AdminDisabled :
            a.Diagnoses.Any(d => d.Confidence == Confidence.Confirmed && IsHardFault(d.Problem)) || a.Diagnoses.Any(d => d.Confidence == Confidence.HighlyProbable && d.Severity <= Severity.Major && IsCableFault(d.Problem)) ? PortVisualState.ConfirmedFault :
            a.Diagnoses.Any(d => d.Problem == ProblemType.SuspectedFaultySwitchPort || (d.Severity <= Severity.Major && d.Problem is ProblemType.ErrDisabled or ProblemType.PortSecurityViolation or ProblemType.FiberCableProblem or ProblemType.LowOpticalSignal or ProblemType.PoeOverload or ProblemType.VlanConfigurationProblem or ProblemType.DuplexMismatch or ProblemType.LinkAggregationProblem or ProblemType.UnsupportedTransceiver)) ? PortVisualState.SuspectedFault :
            problems.Overlaps(new[] { ProblemType.ExcessiveCrcErrors, ProblemType.UnstablePhysicalConnection, ProblemType.ElectricalInterferenceSuspected, ProblemType.SpeedDowngrade }) ? PortVisualState.HighErrors :
            p.OperStatus == OperStatus.Up ? PortVisualState.Connected :
            p.OperStatus == OperStatus.Unknown ? PortVisualState.Unknown : PortVisualState.Disconnected;
        a.StatusLabel = a.VisualState switch
        {
            PortVisualState.Connected => problems.Contains(ProblemType.Healthy) ? "Connected" : "Connected (warning)",
            PortVisualState.Disconnected => "Disconnected",
            PortVisualState.AdminDisabled => "Disabled",
            PortVisualState.ConfirmedFault => "Fault",
            PortVisualState.SuspectedFault => "Suspected fault",
            PortVisualState.HighErrors => "Errors / unstable",
            _ => "Unknown",
        };
    }

    static bool IsHardFault(ProblemType p) => p is ProblemType.SuspectedFaultySwitchPort or ProblemType.ShortedCablePair or ProblemType.OpenCablePair or ProblemType.EthernetCableDamaged;
    static bool IsCableFault(ProblemType p) => p is ProblemType.ShortedCablePair or ProblemType.EthernetCableDamaged || p == ProblemType.OpenCablePair;

    public static PortIndicators Indicators(Port p)
    {
        var i = PortIndicators.None;
        if (p.IsUplink || p.Mode == SwitchportMode.Trunk) i |= PortIndicators.Uplink;
        if (p.PoeStatus.Contains("Delivering", StringComparison.OrdinalIgnoreCase)) i |= PortIndicators.Poe;
        if (p.PortSecurityEnabled == true || p.PortSecurityViolation || p.AuthenticationStatus.Length > 0) i |= PortIndicators.Locked;
        if (p.Reserved) i |= PortIndicators.Reserved;
        if (!string.IsNullOrEmpty(p.LagName) && p.IsPhysical) i |= PortIndicators.Lag;
        return i;
    }

    /// <summary>Quick passive state for the front panel without CLI evidence (used for every port on every refresh).</summary>
    public PortAssessment Passive(Device d, Port p, bool reachable = true, int flapsLastHour = 0, int flaps24h = 0, CableTestResult? lastTest = null, int historicalEndpoints = 0) =>
        Analyze(new PortEvidence { Device = d, Port = p, DeviceReachable = reachable, FlapsLastHour = flapsLastHour, Flaps24h = flaps24h, CableTest = lastTest, HistoricalEndpoints = historicalEndpoints });
}
