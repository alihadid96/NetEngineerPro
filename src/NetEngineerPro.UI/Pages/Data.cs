using NetEngineerPro.Core.Models;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.UI.Controls;

namespace NetEngineerPro.UI.Pages;

/// <summary>Loads the current project's devices/ports and computes passive port assessments for views.</summary>
public static class Data
{
    public sealed class Snapshot
    {
        public List<Device> Devices { get; init; } = new();
        public List<Port> Ports { get; init; } = new();
        public Dictionary<Guid, Device> ById { get; init; } = new();
        public Dictionary<(Guid, int), PortAssessment> Assess { get; init; } = new();
        public IEnumerable<Port> Physical => Ports.Where(p => p.IsPhysical && p.MediaType is not (PortMediaType.Management or PortMediaType.Stack));
        public PortAssessment Of(Port p) => Assess.TryGetValue((p.DeviceId, p.IfIndex), out var a) ? a : new PortAssessment();
    }

    public static async Task<Snapshot> LoadAsync(bool assess = true)
    {
        var store = AppHost.Store;
        var pid = AppHost.Project!.Id;
        var devices = await store.GetDevicesAsync(pid);
        var ports = await store.GetProjectPortsAsync(pid);
        var snap = new Snapshot { Devices = devices, Ports = ports, ById = devices.ToDictionary(d => d.Id) };
        if (!assess) return snap;
        var engine = AppHost.Get<DiagnosticEngine>();
        var now = DateTime.UtcNow;
        var macs = await store.GetMacEntriesAsync(pid, includeHistory: true);
        var hist = macs.GroupBy(m => (m.DeviceId, m.IfIndex)).ToDictionary(g => g.Key, g => g.Select(m => m.Mac).Distinct().Count());
        foreach (var d in devices)
        {
            var events = await store.GetPortEventsAsync(d.Id, null, now.AddHours(-24));
            var tests = await store.GetCableTestsAsync(d.Id, null, 200);
            var vlans = (await store.GetVlansAsync(d.Id)).Select(v => v.VlanId).ToList();
            var reachable = d.Status is not (DeviceStatus.Unreachable or DeviceStatus.Offline);
            foreach (var p in ports.Where(p => p.DeviceId == d.Id))
            {
                var pe = events.Where(e => e.IfIndex == p.IfIndex && e.Event is "LinkUp" or "LinkDown" or "Flap").ToList();
                var test = tests.FirstOrDefault(t => t.IfIndex == p.IfIndex && t.Completed && (p.LastLinkDownUtc == null || t.TimestampUtc >= p.LastLinkDownUtc) && (now - t.TimestampUtc).TotalDays < 7);
                snap.Assess[(d.Id, p.IfIndex)] = engine.Analyze(new PortEvidence
                {
                    Device = d, Port = p, NowUtc = now, DeviceReachable = reachable, DeviceUnreachableReason = d.StatusDetail, CableTest = test, DeviceVlans = vlans,
                    FlapsLastHour = pe.Count(e => e.TimestampUtc >= now.AddHours(-1)), Flaps24h = pe.Count, HistoricalEndpoints = hist.GetValueOrDefault((d.Id, p.IfIndex)),
                });
            }
        }
        return snap;
    }

    public static string VendorBrush(Vendor v) => v switch { Vendor.Huawei => "PortFault", Vendor.Cisco => "Uplink", Vendor.Aruba => "PortSuspected", Vendor.Netgear => "Poe", _ => "PortUnknown" };
}
