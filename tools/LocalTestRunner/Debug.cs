using NetEngineerPro.Core.Models;
public static class DebugTools
{
    public static async Task Discovery()
    {
        var env = new NetEngineerPro.Tests.TestEnv();
        await env.DiscoverAndPollAsync(2);
        var (d, p) = await env.PortAsync("ACC-AR-01", "1/1/1");
        Console.WriteLine($"{p.Name} oper={p.OperStatus} in={p.InOctets} last={p.LastPolledUtc:O} bps={p.InBps} speed={p.SpeedMbps} upt={d.UptimeSeconds}");
        var faults = await new NetEngineerPro.Diagnostics.HealthScanner(env.Store, env.Engine).ScanAsync(env.Project.Id);
        var ports = await env.Store.GetProjectPortsAsync(env.Project.Id);
        var never = ports.Where(x => x.IsPhysical && !x.EverConnected && x.AdminStatus == AdminStatus.Up).Select(x => (x.DeviceId, x.IfIndex)).ToHashSet();
        foreach (var f in faults) Console.WriteLine($"{(f.IfIndex != null && never.Contains((f.DeviceId, f.IfIndex.Value)) ? "NEVER " : "")}{f.Severity} {f.DeviceName} {f.Interface} {f.Problem} {f.Confidence} | {f.Evidence}");
    }
}
