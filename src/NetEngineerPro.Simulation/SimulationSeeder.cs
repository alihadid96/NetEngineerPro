using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;

namespace NetEngineerPro.Simulation;

/// <summary>
/// Writes the demonstration network's history (spec §45 "historical monitoring data"): link history, endpoint history, earlier cable
/// tests, 7 days of device/port samples and past alarms. Everything is tagged <see cref="DataOrigin.Simulated"/> and lives only in the
/// simulation project.
/// </summary>
public static class SimulationSeeder
{
    public static async Task SeedHistoryAsync(INetworkStore store, SimulatedNetwork net, Guid projectId)
    {
        var now = net.Clock();
        var rnd = new Random(7);
        var devices = await store.GetDevicesAsync(projectId).ConfigureAwait(false);
        foreach (var d in devices)
        {
            var sim = net.Find(d.ManagementIp);
            if (sim == null || sim.Offline || sim.RejectCredentials) continue;
            d.Site = sim.Site; d.Building = sim.Building; d.Floor = sim.Floor; d.Cabinet = sim.Cabinet;
            d.Country = "Syria"; d.City = sim.Site == "Head Office" ? "Damascus" : "Aleppo";
            d.Department = "IT"; d.Customer = "Demo"; d.AssetTag = $"NET-{Math.Abs(d.SerialNumber.GetHashCode()) % 100000:00000}";
            d.Role = sim.Hostname.StartsWith("CORE") ? DeviceRole.Core : sim.Hostname.StartsWith("DIST") ? DeviceRole.Distribution : DeviceRole.Access;
            d.Origin = DataOrigin.Simulated;
            await store.SaveDeviceAsync(d).ConfigureAwait(false);

            var ports = await store.GetPortsAsync(d.Id).ConfigureAwait(false);
            var events = new List<PortEvent>();
            var macHistory = new List<MacEntry>();
            foreach (var p in ports)
            {
                var sp = sim.Ports.FirstOrDefault(x => x.Name == p.Name);
                if (sp == null) continue;
                p.FirstObservedUtc = now.AddDays(-30);
                if (sp.EverUp)
                {
                    p.EverConnected = true;
                    if (sp.OperUp(net)) { p.LastConnectedUtc = now; p.LastLinkUpUtc ??= now.AddDays(-12); }
                    else
                    {
                        p.LastConnectedUtc = now - sp.DownFor; p.LastLinkDownUtc = now - sp.DownFor; p.LastLinkUpUtc = now - sp.DownFor - TimeSpan.FromDays(3);
                        events.Add(new PortEvent { DeviceId = d.Id, IfIndex = p.IfIndex, TimestampUtc = now - sp.DownFor, Event = "LinkDown", Detail = "Up → Down" });
                    }
                }
                if (sp.Flapping)
                    for (var i = 1; i <= 12; i++)
                        events.Add(new PortEvent { DeviceId = d.Id, IfIndex = p.IfIndex, TimestampUtc = now.AddMinutes(-5 * i), Event = i % 2 == 0 ? "LinkUp" : "LinkDown", Detail = "simulated flapping" });
                if (sp.Uplink && !sp.OperUp(net))
                {
                    p.IsUplink = true; p.UplinkReason = "was uplink before going down (LLDP neighbor)";
                    var target = sp.Desc.Split(' ').FirstOrDefault(w => w.StartsWith("ACC-") || w.StartsWith("DIST-") || w.StartsWith("CORE-"));
                    if (target != null) { p.NeighborName = target; p.NeighborProtocol = "LLDP"; }
                }
                if (sp.ReservedFor.Length > 0) { p.Reserved = true; p.ReservedFor = sp.ReservedFor; p.ReservedBy = "demo"; p.ReservedUtc = now.AddDays(-2); }
                if (sp.HistMac is { } hm)
                    macHistory.Add(new MacEntry
                    {
                        ProjectId = projectId, DeviceId = d.Id, IfIndex = p.IfIndex, PortName = p.Name, Mac = hm.Mac, Vlan = hm.Vlan, Hostname = $"{hm.Kind}-{p.PortNumber:00}".ToUpperInvariant(),
                        IpAddress = $"10.{hm.Vlan}.{sim.Ip.Split('.')[2]}.{200 + p.PortNumber % 50}", FirstSeenUtc = now.AddDays(-40), LastSeenUtc = now - sp.DownFor, Current = false,
                    });
                await store.UpdatePortAsync(p).ConfigureAwait(false);

                if (sp.Tdr != null && sp.Tdr.Any(t => t.Status != CablePairStatus.Normal))
                    await store.AddCableTestAsync(new CableTestResult
                    {
                        DeviceId = d.Id, IfIndex = p.IfIndex, PortName = p.Name, TimestampUtc = now.AddDays(-16), Completed = true, Method = "Earlier test (simulated history)", Origin = DataOrigin.Simulated,
                        Pairs = Enumerable.Range(0, 4).Select(i => new CablePair { Pair = ((char)('A' + i)).ToString(), Status = CablePairStatus.Normal, LengthMeters = sp.Tdr[i].Meters }).ToList(),
                        CableLengthMeters = sp.Tdr[0].Meters, RawOutput = "(simulated history)",
                    }).ConfigureAwait(false);
            }
            if (events.Count > 0) await store.AddPortEventsAsync(events).ConfigureAwait(false);
            if (macHistory.Count > 0) await store.AddMacEntriesAsync(macHistory).ConfigureAwait(false);

            // 7 days of samples every 30 minutes for charts and the Network Timeline.
            var devSamples = new List<DeviceSample>();
            var portSamples = new List<PortSample>();
            var chartPorts = ports.Where(p => p.IsUplink || sim.Ports.Any(sp => sp.Name == p.Name && (sp.CrcPerSecond > 0 || sp.Flapping || sp.Tdr != null))).Take(12).ToList();
            chartPorts.AddRange(ports.Where(p => p.IsPhysical && p.OperStatus == OperStatus.Up && !chartPorts.Contains(p)).Take(6));
            for (var t = now.AddDays(-7); t < now.AddMinutes(-30); t = t.AddMinutes(30))
            {
                var day = Math.Max(0, Math.Sin((t.Hour - 6) / 24.0 * 2 * Math.PI));
                devSamples.Add(new DeviceSample
                {
                    DeviceId = d.Id, TimestampUtc = t, Reachable = true, ResponseMs = 2 + rnd.NextDouble() * 4,
                    CpuPercent = sim.Cpu is { } c ? Math.Round(c * (0.7 + 0.6 * day) + rnd.NextDouble() * 3, 1) : null,
                    MemoryPercent = sim.Mem is { } m ? Math.Round(m + rnd.NextDouble(), 1) : null,
                    TemperatureC = sim.Temp is { } tc ? Math.Round(tc + 3 * day + rnd.NextDouble(), 1) : null,
                    PoeConsumedW = sim.PoeBudget > 0 ? Math.Round(sim.PoeUsed * (0.95 + 0.05 * day), 1) : null,
                });
                foreach (var p in chartPorts)
                {
                    var sp = sim.Ports.First(x => x.Name == p.Name);
                    var up = !(sp.EverUp && !sp.OperUp(net) && t > now - sp.DownFor) && sp.EverUp;
                    portSamples.Add(new PortSample
                    {
                        DeviceId = d.Id, IfIndex = p.IfIndex, TimestampUtc = t, OperUp = up,
                        InBps = up ? sp.InBps * (0.2 + 0.9 * day) * (0.9 + rnd.NextDouble() * 0.2) : 0,
                        OutBps = up ? sp.OutBps * (0.2 + 0.9 * day) * (0.9 + rnd.NextDouble() * 0.2) : 0,
                        CrcPerMinute = sp.CrcPerSecond > 0 && t > now.AddDays(-2) ? sp.CrcPerSecond * 60 * (0.8 + rnd.NextDouble() * 0.4) : 0,
                        RxPowerDbm = sp.Rx is { } rx && up ? Math.Round(rx + (t - now).TotalDays * 0.15 + rnd.NextDouble() * 0.1, 2) : null,
                    });
                }
            }
            await store.AddSamplesAsync(null, portSamples).ConfigureAwait(false);
            foreach (var ds in devSamples) await store.AddSamplesAsync(ds, Array.Empty<PortSample>()).ConfigureAwait(false);
        }

        // A few resolved incidents in the past week for the alarm history and timeline.
        var dist = devices.FirstOrDefault(x => x.Hostname == "DIST-CS-01");
        var hw = devices.FirstOrDefault(x => x.Hostname == "ACC-HW-01");
        if (dist != null && hw != null)
        {
            await store.SaveAlarmAsync(new Alarm { ProjectId = projectId, DeviceId = hw.Id, DeviceName = hw.Hostname, Type = AlarmType.SwitchUnreachable, Severity = Severity.Major, Message = "ACC-HW-01 not responding (power maintenance)", FirstSeenUtc = now.AddDays(-4).AddHours(-2), LastSeenUtc = now.AddDays(-4).AddHours(-1.5), Cleared = true, ClearedUtc = now.AddDays(-4).AddHours(-1.5), Acknowledged = true, AcknowledgedBy = "demo", Comment = "UPS replaced", Origin = DataOrigin.Simulated }).ConfigureAwait(false);
            await store.SaveAlarmAsync(new Alarm { ProjectId = projectId, DeviceId = dist.Id, DeviceName = dist.Hostname, Type = AlarmType.HighCpu, Severity = Severity.Minor, Message = "CPU 91% on DIST-CS-01", FirstSeenUtc = now.AddDays(-2).AddHours(-6), LastSeenUtc = now.AddDays(-2).AddHours(-5), Cleared = true, ClearedUtc = now.AddDays(-2).AddHours(-5), Origin = DataOrigin.Simulated }).ConfigureAwait(false);
            await store.AddPortEventsAsync(new[] { new PortEvent { DeviceId = hw.Id, IfIndex = 0, TimestampUtc = now.AddDays(-4).AddHours(-1.5), Event = "DeviceRestarted", Detail = "Power restored (simulated)" } }).ConfigureAwait(false);
        }
    }
}
