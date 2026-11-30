using System.Net.NetworkInformation;
using NetEngineerPro.Core.Services;
using PingReply = NetEngineerPro.Core.Services.PingReply;

namespace NetEngineerPro.Monitoring;

/// <summary>ICMP echo using the operating system's ping implementation.</summary>
public sealed class SystemPinger : IPinger
{
    public async Task<PingReply> PingAsync(string host, int timeoutMs = 1000, CancellationToken ct = default)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(host, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken: ct).ConfigureAwait(false);
            return new PingReply(r.Status == IPStatus.Success, r.Status == IPStatus.Success ? r.RoundtripTime : null, r.Status.ToString());
        }
        catch (PingException e) { return new PingReply(false, null, e.InnerException?.Message ?? e.Message); }
        catch (Exception e) when (e is not OperationCanceledException) { return new PingReply(false, null, e.Message); }
    }
}
