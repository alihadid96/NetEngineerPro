using System.Collections.Concurrent;
using System.Diagnostics;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Monitoring;

public sealed class PollResult
{
    public Device Device { get; init; } = new();
    public bool Success { get; init; }
    public string Error { get; init; } = "";
    public DeviceStatus Status { get; init; }
    public TimeSpan Duration { get; init; }
    public int PortEvents { get; init; }
    public DeviceSnapshot? Snapshot { get; init; }
}

/// <summary>Polls one switch, stores the normalized result, history and events, and returns the outcome.</summary>
public sealed class PollingEngine
{
    readonly INetworkStore _store;
    readonly IDeviceConnector _connector;
    readonly IPinger _pinger;
    readonly ConcurrentDictionary<Guid, int> _failures = new();
    readonly ConcurrentDictionary<Guid, SemaphoreSlim> _deviceLocks = new();
    public Func<string, string?>? OuiLookup { get; set; }
    /// <summary>Time source (tests and the simulation can advance it).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public PollingEngine(INetworkStore store, IDeviceConnector connector, IPinger pinger)
    {
        _store = store; _connector = connector; _pinger = pinger;
    }

    public async Task<PollResult> PollAsync(Device device, CollectionScope scope, CancellationToken ct = default)
    {
        var gate = _deviceLocks.GetOrAdd(device.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await PollCoreAsync(device, scope, ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    async Task<PollResult> PollCoreAsync(Device device, CollectionScope scope, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var now = Clock();
        var adapter = _connector.AdapterFor(device);
        device.LastPolledUtc = now;
        if (adapter == null)
        {
            device.Status = DeviceStatus.Unsupported; device.StatusDetail = "Manufacturer not supported (only Huawei, Cisco, Aruba and NETGEAR are managed).";
            await _store.SaveDeviceAsync(device).ConfigureAwait(false);
            return new PollResult { Device = device, Status = device.Status, Error = device.StatusDetail };
        }
        DeviceSnapshot snap;
        try
        {
            var ctx = await _connector.CreateContextAsync(device, ct).ConfigureAwait(false);
            using (ctx.Snmp) snap = await adapter.CollectAsync(ctx, scope, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SnmpException or SshException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return await HandleFailureAsync(device, e, sw.Elapsed, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            device.Status = DeviceStatus.MonitoringError; device.StatusDetail = $"Collection error: {e.Message}";
            await _store.SaveDeviceAsync(device).ConfigureAwait(false);
            return new PollResult { Device = device, Status = device.Status, Error = e.Message, Duration = sw.Elapsed };
        }

        _failures.TryRemove(device.Id, out _);
        var previousUptime = device.UptimeSeconds;
        ApplyIdentity(device, snap, adapter);
        device.Status = DeviceStatus.Online;
        device.StatusDetail = snap.Limitations.Count > 0 ? $"{snap.Limitations.Count} limitation(s): {snap.Limitations[0]}" : "";
        device.LastSuccessUtc = now;
        if (scope.HasFlag(CollectionScope.Health))
        {
            device.CpuPercent = snap.CpuPercent; device.MemoryPercent = snap.MemoryPercent; device.TemperatureC = snap.TemperatureC;
            device.FanStatus = snap.FanStatus; device.PowerSupplyStatus = snap.PowerSupplyStatus;
        }
        if (scope.HasFlag(CollectionScope.Poe)) { device.PoeBudgetW = snap.PoeBudgetW; device.PoeConsumedW = snap.PoeConsumedW; }
        if (previousUptime != null && snap.UptimeSeconds != null && snap.UptimeSeconds < previousUptime)
            await _store.AddPortEventsAsync(new[] { new PortEvent { DeviceId = device.Id, IfIndex = 0, TimestampUtc = now, Event = "DeviceRestarted", Detail = $"Uptime reset to {CounterMath.FormatUptime(snap.UptimeSeconds)}" } }).ConfigureAwait(false);

        var events = 0;
        if (scope.HasFlag(CollectionScope.Interfaces) && snap.Ports.Count > 0)
        {
            var stored = (await _store.GetPortsAsync(device.Id).ConfigureAwait(false)).ToDictionary(p => p.IfIndex);
            var merged = new List<Port>(); var evs = new List<PortEvent>(); var samples = new List<PortSample>();
            var full = scope.HasFlag(CollectionScope.MacTable) && scope.HasFlag(CollectionScope.Poe);
            foreach (var p in snap.Ports)
            {
                var r = PortStateMerger.Merge(stored.GetValueOrDefault(p.IfIndex), p, device.Id, now, previousUptime, snap.UptimeSeconds, full);
                merged.Add(r.Port); evs.AddRange(r.Events);
                if (r.Port.IsPhysical || r.Port.IfType == Oids.IfTypeLag) samples.Add(r.Sample);
            }
            var since = now.AddHours(-24);
            var recent = await _store.GetPortEventsAsync(device.Id, null, since).ConfigureAwait(false);
            foreach (var p in merged) p.FlapCount24h = recent.Count(e => e.IfIndex == p.IfIndex && e.Event is "LinkUp" or "LinkDown" or "Flap") + evs.Count(e => e.IfIndex == p.IfIndex && e.Event is "LinkUp" or "LinkDown" or "Flap");
            await _store.SavePortsAsync(device.Id, merged).ConfigureAwait(false);
            if (evs.Count > 0) await _store.AddPortEventsAsync(evs).ConfigureAwait(false);
            await _store.AddSamplesAsync(new DeviceSample
            {
                DeviceId = device.Id, TimestampUtc = now, Reachable = true, CpuPercent = device.CpuPercent, MemoryPercent = device.MemoryPercent,
                TemperatureC = device.TemperatureC, PoeConsumedW = device.PoeConsumedW, ResponseMs = sw.Elapsed.TotalMilliseconds,
            }, samples).ConfigureAwait(false);
            events = evs.Count;
        }
        else await _store.AddSamplesAsync(new DeviceSample { DeviceId = device.Id, TimestampUtc = now, Reachable = true, ResponseMs = sw.Elapsed.TotalMilliseconds }, Array.Empty<PortSample>()).ConfigureAwait(false);

        if (scope.HasFlag(CollectionScope.MacTable) || scope.HasFlag(CollectionScope.Neighbors) || scope.HasFlag(CollectionScope.Vlans) || scope.HasFlag(CollectionScope.Arp))
        {
            var arpMap = new Dictionary<string, string>();
            if (snap.Macs.Count > 0)
            {
                foreach (var a in await _store.GetArpEntriesAsync(device.ProjectId).ConfigureAwait(false)) arpMap[a.Mac] = a.IpAddress;
                foreach (var a in snap.Arp) arpMap[a.Mac] = a.IpAddress;
                foreach (var m in snap.Macs)
                {
                    if (arpMap.TryGetValue(m.Mac, out var ip)) m.IpAddress = ip;
                    m.Manufacturer = OuiLookup?.Invoke(m.Mac) ?? "";
                }
            }
            await _store.SaveDiscoveryTablesAsync(device.ProjectId, device.Id,
                scope.HasFlag(CollectionScope.MacTable) ? snap.Macs : null,
                scope.HasFlag(CollectionScope.Arp) ? snap.Arp : null,
                scope.HasFlag(CollectionScope.Neighbors) ? snap.Neighbors : null,
                scope.HasFlag(CollectionScope.Vlans) ? snap.Vlans : null, now).ConfigureAwait(false);
        }
        await _store.SaveDeviceAsync(device).ConfigureAwait(false);
        return new PollResult { Device = device, Success = true, Status = device.Status, Duration = sw.Elapsed, PortEvents = events, Snapshot = snap };
    }

    static void ApplyIdentity(Device d, DeviceSnapshot s, IVendorAdapter adapter)
    {
        d.Vendor = adapter.Vendor;
        if (s.SysDescr.Length > 0) d.SysDescr = s.SysDescr;
        if (s.SysObjectId.Length > 0) d.SysObjectId = s.SysObjectId;
        if (s.SysName.Length > 0) d.Hostname = s.SysName.Split('.')[0];
        if (s.SysLocation.Length > 0) d.SysLocation = s.SysLocation;
        if (s.SysContact.Length > 0) d.SysContact = s.SysContact;
        d.UptimeSeconds = s.UptimeSeconds ?? d.UptimeSeconds;
        if (s.Model.Length > 0) d.Model = s.Model;
        if (s.SerialNumber.Length > 0) d.SerialNumber = s.SerialNumber;
        if (s.FirmwareVersion.Length > 0) d.FirmwareVersion = s.FirmwareVersion;
        if (s.OperatingSystem.Length > 0) d.OperatingSystem = s.OperatingSystem;
        if (s.HardwareRevision.Length > 0) d.HardwareRevision = s.HardwareRevision;
        if (s.ManagementMac.Length > 0) d.ManagementMac = s.ManagementMac;
        if (s.Modules.Count > 0) d.Modules = string.Join("; ", s.Modules);
        if (s.Ports.Count > 0) d.StackMembers = Math.Max(s.StackMembers, s.Ports.Where(p => p.IsPhysical).Select(p => p.Unit).DefaultIfEmpty(1).Distinct().Count());
        var protocols = new List<string> { "SNMP" };
        if (s.ObservedCapabilities.Contains(Capability.Lldp)) protocols.Add("LLDP");
        if (s.ObservedCapabilities.Contains(Capability.Cdp)) protocols.Add("CDP");
        if (s.ObservedCapabilities.Contains(Capability.PoeMonitoring)) protocols.Add("PoE MIB");
        if (protocols.Count > 1 || d.SupportedProtocols.Length == 0) d.SupportedProtocols = string.Join(", ", protocols);
    }

    async Task<PollResult> HandleFailureAsync(Device device, Exception e, TimeSpan elapsed, CancellationToken ct)
    {
        var fails = _failures.AddOrUpdate(device.Id, 1, (_, v) => v + 1);
        var auth = e is SnmpException { Kind: SnmpErrorKind.AuthenticationFailed or SnmpErrorKind.UnknownUser or SnmpErrorKind.PrivacyFailed } or SshException { Kind: SshErrorKind.AuthenticationFailed };
        if (auth)
        {
            device.Status = DeviceStatus.AuthFailed;
            device.StatusDetail = $"Credentials rejected: {e.Message}. The switch is reachable — this is a monitoring problem, not an outage.";
        }
        else
        {
            var ping = await _pinger.PingAsync(device.ManagementIp, 1000, ct).ConfigureAwait(false);
            if (ping.Success)
            {
                device.Status = DeviceStatus.MonitoringError;
                device.StatusDetail = $"Responds to ping ({ping.RoundTripMs:0} ms) but not to SNMP: {e.Message}. Check SNMP configuration, ACLs and credentials.";
            }
            else
            {
                device.Status = fails >= 10 || device.LastSuccessUtc is { } ls && (Clock() - ls).TotalMinutes > 10 ? DeviceStatus.Offline : DeviceStatus.Unreachable;
                device.StatusDetail = $"No response to SNMP or ping ({fails} consecutive failure(s)): {e.Message}";
            }
        }
        await _store.AddSamplesAsync(new DeviceSample { DeviceId = device.Id, TimestampUtc = Clock(), Reachable = device.Status is DeviceStatus.AuthFailed or DeviceStatus.MonitoringError }, Array.Empty<PortSample>()).ConfigureAwait(false);
        await _store.SaveDeviceAsync(device).ConfigureAwait(false);
        return new PollResult { Device = device, Status = device.Status, Error = device.StatusDetail, Duration = elapsed };
    }
}

/// <summary>Polling intervals (spec §43 defaults) and limits; adapted to network size.</summary>
public sealed class PollingSettings
{
    public int AvailabilitySeconds { get; set; } = 30;
    public int InterfaceSeconds { get; set; } = 60;
    public int HealthSeconds { get; set; } = 300;
    public int MacTableSeconds { get; set; } = 300;
    public int VlanSeconds { get; set; } = 900;
    public int TopologySeconds { get; set; } = 900;
    public int BackupHours { get; set; } = 24;
    public int MaxConcurrency { get; set; } = 16;
    public int RetentionDays { get; set; } = 90;
    public bool AutomaticConfigBackup { get; set; } = true;

    /// <summary>Scales intervals up for large networks so management traffic and database growth stay bounded.</summary>
    public double ScaleFor(int deviceCount) => deviceCount switch { <= 100 => 1, <= 500 => 1.5, <= 1000 => 2, <= 5000 => 3, _ => 5 };
}
