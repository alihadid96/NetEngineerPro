using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Discovery;
using NetEngineerPro.Monitoring;
using Xunit;

namespace NetEngineerPro.Tests;

/// <summary>End-to-end scenarios (spec §45/§51) against the simulated multi-vendor network using production adapters and engine.</summary>
public class ScenarioTests
{
    static async Task<TestEnv> ReadyAsync(int polls = 2)
    {
        var env = new TestEnv();
        await env.DiscoverAndPollAsync(polls);
        return env;
    }

    static Task<bool> Yes(CableTestSupport s, Port p) => Task.FromResult(true);
    static Task<bool> No(CableTestSupport s, Port p) => Task.FromResult(false);

    [Fact]
    public async Task Discovery_identifies_each_manufacturer_and_classifies_failures()
    {
        var env = new TestEnv();
        var items = await env.Discovery.DiscoverAsync(env.Project, "198.18.10.1-2, 198.18.20.1-3, 198.18.30.1-4, 198.18.99.9", new[] { env.Profile }, new DiscoveryOptions { StartIntervalMs = 0, PingTimeoutMs = 50 }, null, CancellationToken.None);
        DiscoveryItem I(string ip) => items.Single(i => i.Address == ip);
        Assert.Equal(DiscoveryOutcome.Supported, I("198.18.20.1").Outcome); Assert.Equal(Vendor.Huawei, I("198.18.20.1").Vendor); Assert.Equal("S5735-L24P4S-A1", I("198.18.20.1").Model);
        Assert.Equal(Vendor.Cisco, I("198.18.20.2").Vendor); Assert.Equal("WS-C2960X-48FPD-L", I("198.18.20.2").Model); Assert.Equal("15.2(7)E8", I("198.18.20.2").Firmware);
        Assert.Equal(Vendor.Aruba, I("198.18.20.3").Vendor); Assert.Equal("FL.10.11.1010", I("198.18.20.3").Firmware);
        Assert.Equal(Vendor.Netgear, I("198.18.30.2").Vendor); Assert.Equal("4KD1855P00123", I("198.18.30.2").Serial);
        Assert.Equal(DiscoveryOutcome.AuthenticationFailed, I("198.18.30.4").Outcome);   // invalid credentials
        Assert.Equal(DiscoveryOutcome.NoResponse, I("198.18.30.3").Outcome);             // unreachable switch
        Assert.Equal(DiscoveryOutcome.NoResponse, I("198.18.99.9").Outcome);
        Assert.Equal(52, I("198.18.30.2").PhysicalPorts);

        var added = await env.Discovery.RegisterAsync(env.Project, items);
        Assert.Equal(7, added.Count);
        var again = await env.Discovery.DiscoverAsync(env.Project, "198.18.20.1", new[] { env.Profile }, new DiscoveryOptions { StartIntervalMs = 0, PingTimeoutMs = 50 }, null, CancellationToken.None);
        Assert.Equal(DiscoveryOutcome.AlreadyRegistered, again[0].Outcome); // duplicate prevention
    }

    [Fact]
    public async Task Authorized_ranges_restrict_discovery()
    {
        var env = new TestEnv();
        env.Project.AuthorizedRanges = "198.18.20.0/24";
        var items = await env.Discovery.DiscoverAsync(env.Project, "198.18.10.1, 198.18.20.1", new[] { env.Profile }, new DiscoveryOptions { StartIntervalMs = 0 }, null, CancellationToken.None);
        Assert.Equal(DiscoveryOutcome.Skipped, items.Single(i => i.Address == "198.18.10.1").Outcome);
        Assert.Equal(DiscoveryOutcome.Supported, items.Single(i => i.Address == "198.18.20.1").Outcome);
    }

    [Fact]
    public async Task Unsupported_device_is_not_managed()
    {
        var env = new TestEnv();
        var r = env.Vendors.Detect("1.3.6.1.4.1.2636.1.1.1.2.31", "Juniper Networks EX2200");
        Assert.Null(r);
        var d = await env.AddManualAsync("198.18.20.1", Vendor.Unknown, "X");
        var res = await env.Poller.PollAsync(d, CollectionScope.Fast);
        Assert.Equal(DeviceStatus.Unsupported, res.Status);
    }

    [Fact]
    public async Task Polling_normalizes_ports_and_detects_uplinks()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "XGigabitEthernet0/0/1");
        Assert.Equal(DeviceStatus.Online, d.Status);
        Assert.True(p.IsUplink);
        Assert.Equal(PortMediaType.SfpPlus, p.MediaType);
        var ports = await env.Store.GetPortsAsync(d.Id);
        Assert.Equal(28, ports.Count(x => x.IsPhysical && x.MediaType != PortMediaType.Management));
        Assert.NotNull(d.CpuPercent);
        Assert.Equal("V200R021C10SPC600", d.FirmwareVersion);
        var (cx, cxUp) = await env.PortAsync("ACC-AR-01", "1/1/49");
        Assert.Equal(PortMediaType.Sfp28, cxUp.MediaType); // from model name "4SFP56"
        var (_, edge) = await env.PortAsync("ACC-AR-01", "1/1/1");
        Assert.False(edge.IsUplink);
        Assert.Equal(1, edge.EndpointCount);
        Assert.NotNull(edge.InBps); // second poll produced rates from counter deltas
    }

    [Fact]
    public async Task Cisco_ios_mac_table_falls_back_to_cli()
    {
        var env = await ReadyAsync(1);
        var macs = await env.Store.GetMacEntriesAsync(env.Project.Id);
        var cs = (await env.Store.GetDevicesAsync(env.Project.Id)).First(d => d.Hostname == "ACC-CS-02");
        Assert.True(macs.Count(m => m.DeviceId == cs.Id) > 10);
    }

    [Fact]
    public async Task Status_distinguishes_offline_from_authentication_failure()
    {
        var env = new TestEnv();
        var off = await env.AddManualAsync("198.18.30.3", Vendor.Netgear, "ACC-NG-02");
        var auth = await env.AddManualAsync("198.18.30.4", Vendor.Aruba, "ACC-AR-03");
        Assert.Equal(DeviceStatus.Unreachable, (await env.Poller.PollAsync(off, CollectionScope.Fast)).Status);
        Assert.Equal(DeviceStatus.AuthFailed, (await env.Poller.PollAsync(auth, CollectionScope.Fast)).Status);
        await env.Alarms.EvaluateAsync(off); await env.Alarms.EvaluateAsync(auth);
        var alarms = await env.Store.GetAlarmsAsync(env.Project.Id, true);
        Assert.Contains(alarms, a => a.Type == AlarmType.SwitchUnreachable && a.DeviceId == off.Id);
        Assert.Contains(alarms, a => a.Type == AlarmType.AuthenticationFailure && a.DeviceId == auth.Id);
        Assert.DoesNotContain(alarms, a => a.Type == AlarmType.SwitchUnreachable && a.DeviceId == auth.Id);
    }

    [Fact]
    public async Task Open_cable_path_at_23m_spec_example()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/17");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), Yes, null, "test");
        Assert.NotNull(report.CableTest);
        Assert.True(report.CableTest!.AllPairs(CablePairStatus.Open));
        var primary = report.Assessment.Primary;
        Assert.Equal(ProblemType.OpenCablePair, primary.Problem);
        Assert.Equal(Confidence.HighlyProbable, primary.Confidence);
        Assert.Equal(23, primary.FaultDistanceMeters);
        Assert.Contains(primary.Recommendations, r => r.Contains("known-good cable"));
        Assert.NotEqual(ProblemType.SuspectedFaultySwitchPort, primary.Problem);
        Assert.All(report.Steps, s => Assert.NotEqual(StepStatus.Pending, s.Status));
        Assert.Equal(14, report.Steps.Count);
    }

    [Fact]
    public async Task Patch_cord_unplugged_near_switch()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/5");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), Yes, null, "test");
        Assert.Equal(ProblemType.CableDisconnected, report.Assessment.Primary.Problem);
        Assert.True(report.Assessment.Primary.FaultDistanceMeters <= 3);
    }

    [Fact]
    public async Task Shorted_pair_on_cisco()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-CS-02", "GigabitEthernet1/0/9");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), Yes, null, "test");
        var primary = report.Assessment.Primary;
        Assert.Equal(ProblemType.ShortedCablePair, primary.Problem);
        Assert.Equal(41, primary.FaultDistanceMeters);
        Assert.True(primary.PhysicalInterventionRequired);
        Assert.Equal(PortVisualState.ConfirmedFault, report.Assessment.VisualState);
    }

    [Fact]
    public async Task Healthy_cable_with_inactive_endpoint_is_not_a_port_fault()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/8");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), Yes, null, "test");
        Assert.True(report.CableTest!.AllPairs(CablePairStatus.Normal));
        Assert.Equal(ProblemType.RemoteDevicePoweredOff, report.Assessment.Primary.Problem);
        Assert.DoesNotContain(report.Assessment.Diagnoses, x => x.Problem == ProblemType.SuspectedFaultySwitchPort);
    }

    [Fact]
    public async Task Suspected_defective_port_needs_positive_evidence_and_confirmation_needs_swap_test()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-CS-02", "GigabitEthernet1/0/14");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), Yes, null, "test");
        var s = report.Assessment.Diagnoses.First(x => x.Problem == ProblemType.SuspectedFaultySwitchPort);
        Assert.Equal(Confidence.Possible, s.Confidence); // far end up + cable normal = possible only
        var confirmed = await env.Workflow.RunAsync(d, p, new DiagnoseOptions { KnownGoodCableTried = true, KnownGoodEndpointTried = true, KnownGoodEndpointWorksElsewhere = true }, Yes, null, "test");
        Assert.Contains(confirmed.Assessment.Diagnoses, x => x.Problem == ProblemType.SuspectedFaultySwitchPort && x.Confidence == Confidence.Confirmed);
    }

    [Fact]
    public async Task Declined_cable_test_gives_insufficient_information_not_a_fault()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/17");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), No, null, "test");
        Assert.Null(report.CableTest);
        Assert.Equal(Confidence.InsufficientInformation, report.Assessment.Primary.Confidence);
        Assert.NotEqual(PortVisualState.ConfirmedFault, report.Assessment.VisualState);
    }

    [Fact]
    public async Task Never_connected_and_admin_disabled_ports_are_not_faults()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/22");
        var a = env.Engine.Passive(d, p);
        Assert.Equal(PortVisualState.Disconnected, a.VisualState);
        Assert.Equal(Severity.Info, a.Primary.Severity);
        var (cd, cp) = await env.PortAsync("ACC-CS-02", "GigabitEthernet1/0/40");
        var b = env.Engine.Passive(cd, cp);
        Assert.Equal(ProblemType.AdministrativelyDisabled, b.Primary.Problem);
        Assert.Equal(PortVisualState.AdminDisabled, b.VisualState);
    }

    [Fact]
    public async Task Health_scan_does_not_flag_normal_disconnected_ports()
    {
        var env = await ReadyAsync();
        var faults = await new HealthScanner(env.Store, env.Engine).ScanAsync(env.Project.Id);
        var ports = await env.Store.GetProjectPortsAsync(env.Project.Id);
        var neverConnected = ports.Where(p => p.IsPhysical && !p.EverConnected && p.AdminStatus == AdminStatus.Up).Select(p => (p.DeviceId, p.IfIndex)).ToHashSet();
        Assert.True(neverConnected.Count > 50);
        Assert.DoesNotContain(faults, f => f.IfIndex != null && neverConnected.Contains((f.DeviceId, f.IfIndex.Value)));
        Assert.DoesNotContain(faults, f => f.Problem == ProblemType.SuspectedFaultySwitchPort); // no swap/cable evidence collected passively
        Assert.Contains(faults, f => f.Problem == ProblemType.UplinkFailure);
        Assert.Contains(faults, f => f.Problem == ProblemType.VlanConfigurationProblem && f.Interface == "1/1/30");
        Assert.Contains(faults, f => f.Problem == ProblemType.PoeOverload && f.Interface == "7");
        Assert.Contains(faults, f => f.Problem == ProblemType.HighUtilization && f.Interface == "TenGigabitEthernet1/1/1");
        Assert.Equal(faults.OrderBy(f => f.Severity).Select(f => f.Severity), faults.Select(f => f.Severity));
    }

    [Fact]
    public async Task High_crc_errors_detected_from_counter_deltas()
    {
        var env = await ReadyAsync(2);
        var (d, p) = await env.PortAsync("ACC-NG-01", "1/0/10");
        Assert.True(p.CrcPerMinute > 100);
        var a = env.Engine.Passive(d, p);
        Assert.Equal(ProblemType.ExcessiveCrcErrors, a.Primary.Problem);
        Assert.Equal(PortVisualState.HighErrors, a.VisualState);
    }

    [Fact]
    public async Task Native_vlan_mismatch_between_managed_switches()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("DIST-CS-01", "TenGigabitEthernet1/1/3");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), No, null, "test");
        Assert.Contains(report.Assessment.Diagnoses, x => x.Problem == ProblemType.VlanConfigurationProblem && x.Confidence == Confidence.Confirmed);
    }

    [Fact]
    public async Task Low_optical_signal_uses_transceiver_thresholds()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-HW-01", "XGigabitEthernet0/0/1");
        var report = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), No, null, "test");
        var low = report.Assessment.Diagnoses.First(x => x.Problem == ProblemType.LowOpticalSignal);
        Assert.Equal(Severity.Warning, low.Severity); // below warning (-14.0) but above alarm (-18.0)
        Assert.Contains(low.Evidence, e => e.Contains("-14.90"));
    }

    [Fact]
    public async Task Fiber_without_light_and_err_disabled_port()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("DIST-CS-01", "TenGigabitEthernet1/1/2");
        var r = await env.Workflow.RunAsync(d, p, new DiagnoseOptions(), No, null, "test");
        Assert.Equal(ProblemType.FiberCableProblem, r.Assessment.Primary.Problem);
        var (cd, cp) = await env.PortAsync("ACC-CS-02", "GigabitEthernet1/0/24");
        var e = await env.Workflow.RunAsync(cd, cp, new DiagnoseOptions(), No, null, "test");
        Assert.Equal(ProblemType.PortSecurityViolation, e.Assessment.Primary.Problem);
        Assert.Equal(Confidence.Confirmed, e.Assessment.Primary.Confidence);
    }

    [Fact]
    public async Task Unreachable_switch_withholds_port_conclusions()
    {
        var env = new TestEnv();
        var d = await env.AddManualAsync("198.18.30.3", Vendor.Netgear, "ACC-NG-02");
        var report = await env.Workflow.RunAsync(d, new Port { IfIndex = 3, Name = "g3", MediaType = PortMediaType.Rj45 }, new DiagnoseOptions(), Yes, null, "test");
        Assert.Equal(StepStatus.Failed, report.Steps[0].Status);
        Assert.Equal(ProblemType.SwitchUnreachable, report.Assessment.Primary.Problem);
        Assert.Equal(Confidence.InsufficientInformation, report.Assessment.Primary.Confidence);
    }

    [Fact]
    public async Task Available_ports_finder_excludes_recently_active_and_reserved()
    {
        var env = await ReadyAsync();
        var devices = await env.Store.GetDevicesAsync(env.Project.Id);
        var ports = await env.Store.GetProjectPortsAsync(env.Project.Id);
        // Mark the recently-disconnected laptop port as having been connected 14 h ago and reserve one port.
        var (cx, laptop) = await env.PortAsync("ACC-AR-01", "1/1/35");
        laptop.EverConnected = true; laptop.LastConnectedUtc = DateTime.UtcNow.AddHours(-14); await env.Store.UpdatePortAsync(laptop);
        var (ng, spare) = await env.PortAsync("ACC-NG-01", "1/0/40");
        spare.Reserved = true; spare.ReservedFor = "CCTV"; await env.Store.UpdatePortAsync(spare);
        ports = await env.Store.GetProjectPortsAsync(env.Project.Id);
        var avail = AvailablePortsFinder.Find(devices, ports, new AvailablePortQuery(), DateTime.UtcNow).ToList();
        Assert.DoesNotContain(avail, a => a.Port.Name == "1/1/35" && a.Device.Id == cx.Id);
        Assert.DoesNotContain(avail, a => a.Port.Name == "1/0/40" && a.Device.Id == ng.Id);
        Assert.DoesNotContain(avail, a => a.Port.OperStatus == OperStatus.Up);
        Assert.DoesNotContain(avail, a => a.Port.IsUplink);
        var poe = AvailablePortsFinder.Find(devices, ports, new AvailablePortQuery { RequirePoe = true, Site = "Branch Office" }, DateTime.UtcNow).ToList();
        Assert.All(poe, a => Assert.True(a.Port.PoeCapable == true && a.Device.Site == "Branch Office"));
        var cap = AvailablePortsFinder.Capacity(devices, ports, DateTime.UtcNow);
        Assert.True(cap.Count >= 6);
    }

    [Fact]
    public async Task Locator_finds_edge_port_not_uplink()
    {
        var env = await ReadyAsync();
        var (d, p) = await env.PortAsync("ACC-AR-02", "13");
        var mac = (await env.Store.GetMacEntriesAsync(env.Project.Id)).First(m => m.DeviceId == d.Id && m.IfIndex == p.IfIndex).Mac;
        var hits = await new EndpointLocator(env.Store).LocateAsync(env.Project.Id, mac.ToUpperInvariant().Replace(":", "-"));
        Assert.Single(hits);
        Assert.Equal("ACC-AR-02", hits[0].Switch!.Hostname);
        Assert.Equal("13", hits[0].PortName);
        Assert.True(hits[0].IsEdgePort);
        // By IP (ARP from the core/distribution) as well.
        var ip = (await env.Store.GetArpEntriesAsync(env.Project.Id)).First(a => a.Mac == mac).IpAddress;
        var byIp = await new EndpointLocator(env.Store).LocateAsync(env.Project.Id, ip);
        Assert.Equal("13", byIp.Single().PortName);
    }

    [Fact]
    public async Task Configuration_backup_success_failure_and_change_detection()
    {
        var env = await ReadyAsync(1);
        var hw = (await env.Store.GetDevicesAsync(env.Project.Id)).First(d => d.Hostname == "ACC-HW-01");
        var b = await env.Backups.BackupAsync(hw, "Manual");
        Assert.True(b.Success, b.Error);
        Assert.Contains("sysname ACC-HW-01", env.Backups.Read(b));
        Assert.NotNull(b.ContentProtected);
        var off = await env.AddManualAsync("198.18.30.3", Vendor.Netgear, "ACC-NG-02");
        off.SysDescr = "M4300-28G"; off.SysObjectId = "1.3.6.1.4.1.4526.100.4.36";
        var f = await env.Backups.BackupAsync(off, "Scheduled");
        Assert.False(f.Success);
        Assert.Contains(await env.Store.GetAlarmsAsync(env.Project.Id, true), a => a.Type == AlarmType.BackupFailed);
    }

    [Fact]
    public async Task Changes_need_permission_approval_and_protect_uplinks()
    {
        var env = await ReadyAsync(1);
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/20");
        var adapter = env.Connector.AdapterFor(d)!;
        var svc = new ChangeService(env.Store, env.Connector, env.Backups);
        var plan = adapter.PlanPortAdminState(d, p, false)!;
        var viewer = await svc.ExecuteAsync(d, p, plan, new TestUser { Role = UserRole.ReadOnlyViewer }, "ok", false, true);
        Assert.False(viewer.Success);
        var readOnlyMode = await svc.ExecuteAsync(d, p, plan, new TestUser { ChangeMode = false }, "ok", false, true);
        Assert.False(readOnlyMode.Success);
        var noApproval = await svc.ExecuteAsync(d, p, plan, new TestUser(), "", false, true);
        Assert.False(noApproval.Success);
        var ok = await svc.ExecuteAsync(d, p, plan, new TestUser(), "Approved by test", false, true);
        Assert.True(ok.Success, ok.Error);
        Assert.NotNull(ok.BackupId); // backup before change
        var (_, up) = await env.PortAsync("ACC-HW-01", "XGigabitEthernet0/0/1");
        var protectedResult = await svc.ExecuteAsync(d, up, adapter.PlanPortAdminState(d, up, false)!, new TestUser(), "ok", false, true);
        Assert.False(protectedResult.Success);
        Assert.Contains("protected", protectedResult.Error);
        // Rejected command → failure recorded, rollback attempted.
        var bad = new ChangePlan { Title = "Edit port description", Interface = p.Name, Steps = new[] { new NetEngineerPro.Core.Protocols.CliStep("system-view"), new NetEngineerPro.Core.Protocols.CliStep("interface NoSuchPort9/9/9") }, RollbackSteps = new[] { new NetEngineerPro.Core.Protocols.CliStep("return") } };
        var failed = await svc.ExecuteAsync(d, p, bad, new TestUser(), "ok", false, true);
        Assert.False(failed.Success);
        Assert.True(failed.RolledBack);
        var audit = await env.Store.GetAuditAsync();
        Assert.True(audit.Count >= 6);
        Assert.Null(NetEngineerPro.Core.Services.AuditChain.Verify(audit));
        audit[2].Result = "tampered";
        Assert.Equal(audit[2].Id, NetEngineerPro.Core.Services.AuditChain.Verify(audit));
    }

    [Fact]
    public async Task Alarms_correlate_downstream_switch_under_failed_uplink()
    {
        var env = await ReadyAsync(1);
        var off = await env.AddManualAsync("198.18.30.3", Vendor.Netgear, "ACC-NG-02");
        await env.Poller.PollAsync(off, CollectionScope.Fast);
        foreach (var d in await env.Store.GetDevicesAsync(env.Project.Id)) await env.Alarms.EvaluateAsync(d);
        await env.Alarms.CorrelateAsync(env.Project.Id);
        var alarms = await env.Store.GetAlarmsAsync(env.Project.Id, true);
        var down = alarms.Single(a => a.Type == AlarmType.SwitchUnreachable && a.DeviceId == off.Id);
        var uplink = alarms.Single(a => a.Type == AlarmType.UplinkFailure && a.PortName == "TenGigabitEthernet1/1/2");
        Assert.Equal(uplink.Id, down.ParentAlarmId);
        // Re-evaluating does not duplicate alarms.
        foreach (var d in await env.Store.GetDevicesAsync(env.Project.Id)) await env.Alarms.EvaluateAsync(d);
        Assert.Equal(alarms.Count, (await env.Store.GetAlarmsAsync(env.Project.Id, true)).Count);
    }

    [Fact]
    public async Task Monitoring_scheduler_runs_stops_and_restarts()
    {
        var env = await ReadyAsync(1);
        var sched = new MonitoringScheduler(env.Store, env.Poller, env.Alarms, env.Backups, new HealthScanner(env.Store, env.Engine), env.Vendors) { Mode = "test" };
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3))) await sched.RunAsync(cts.Token);
        var hb1 = await env.Store.GetSettingAsync("heartbeat:test");
        Assert.NotNull(hb1);
        var sched2 = new MonitoringScheduler(env.Store, env.Poller, env.Alarms, env.Backups, new HealthScanner(env.Store, env.Engine), env.Vendors) { Mode = "test" };
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3))) await sched2.RunAsync(cts.Token);
        Assert.True(sched2.Status.PollsCompleted > 0);
        Assert.NotNull(await env.Store.GetFaultsAsync(env.Project.Id));
    }
}
