using NetEngineerPro.Core.Services;

namespace NetEngineerPro.Simulation;

/// <summary>Answers ICMP for simulated addresses (offline simulated switches do not reply); real addresses use the live pinger.</summary>
public sealed class SimPinger : IPinger
{
    readonly SimulatedNetwork _net;
    readonly IPinger _live;
    public SimPinger(SimulatedNetwork net, IPinger live) { _net = net; _live = live; }

    public async Task<PingReply> PingAsync(string host, int timeoutMs = 1000, CancellationToken ct = default)
    {
        if (!SimulatedNetwork.IsSimulatedAddress(host)) return await _live.PingAsync(host, timeoutMs, ct).ConfigureAwait(false);
        var d = _net.Find(host);
        if (d == null || d.Offline) { await Task.Delay(Math.Min(timeoutMs, 300), ct).ConfigureAwait(false); return new PingReply(false, null, "TimedOut"); }
        return new PingReply(true, 1 + Math.Abs(host.GetHashCode()) % 4, "Success");
    }
}
