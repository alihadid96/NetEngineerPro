namespace NetEngineerPro.Core.Util;

public enum CounterOutcome { Ok, FirstSample, CounterReset, DeviceRestarted, InvalidInterval, ImplausibleRate }

public readonly record struct RateResult(CounterOutcome Outcome, double? PerSecond)
{
    public bool HasValue => Outcome == CounterOutcome.Ok && PerSecond != null;
}

/// <summary>
/// Computes rates from SNMP counters using counter differences and timestamps, handling 32/64-bit wraparound,
/// counter resets and device restarts (sysUpTime going backwards) as required by spec §23.
/// </summary>
public static class CounterMath
{
    public static RateResult Rate(ulong? previous, DateTime? previousUtc, ulong? current, DateTime currentUtc, bool is64Bit,
                                  long? previousUptimeSec = null, long? currentUptimeSec = null, double? maxPlausiblePerSecond = null)
    {
        if (previous == null || previousUtc == null || current == null) return new(CounterOutcome.FirstSample, null);
        var seconds = (currentUtc - previousUtc.Value).TotalSeconds;
        if (seconds <= 0.5) return new(CounterOutcome.InvalidInterval, null);
        if (previousUptimeSec != null && currentUptimeSec != null && currentUptimeSec < previousUptimeSec)
            return new(CounterOutcome.DeviceRestarted, null);
        // If the device rebooted during the interval its uptime is shorter than the interval.
        if (currentUptimeSec != null && currentUptimeSec < seconds - 5)
            return new(CounterOutcome.DeviceRestarted, null);

        ulong delta;
        if (current.Value >= previous.Value) delta = current.Value - previous.Value;
        else
        {
            if (is64Bit) return new(CounterOutcome.CounterReset, null); // a 64-bit counter does not wrap in practice
            const ulong max32 = uint.MaxValue;
            if (previous.Value > max32) return new(CounterOutcome.CounterReset, null);
            var wrapped = max32 - previous.Value + current.Value + 1;
            // A single 32-bit wrap is only accepted if the resulting rate is physically possible on the link;
            // otherwise the counter was cleared ("clear counters") and this interval is discarded.
            if (maxPlausiblePerSecond is > 0 && wrapped / seconds > maxPlausiblePerSecond.Value * 1.2)
                return new(CounterOutcome.CounterReset, null);
            delta = wrapped;
        }
        var rate = delta / seconds;
        if (maxPlausiblePerSecond is > 0 && rate > maxPlausiblePerSecond.Value * 1.2) return new(CounterOutcome.ImplausibleRate, null);
        return new(CounterOutcome.Ok, rate);
    }

    /// <summary>Interface utilization percentage from a bits-per-second rate and the negotiated speed.</summary>
    public static double? Utilization(double? bps, long? speedMbps) =>
        bps == null || speedMbps is null or <= 0 ? null : Math.Min(100.0, bps.Value / (speedMbps.Value * 1_000_000.0) * 100.0);

    public static string FormatBps(double? bps)
    {
        if (bps == null) return "—";
        var v = bps.Value;
        string[] u = { "bps", "Kbps", "Mbps", "Gbps", "Tbps" };
        var i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
        return $"{v:0.##} {u[i]}";
    }

    public static string FormatSpeed(long? mbps) => mbps switch
    {
        null => "—",
        >= 1000 when mbps % 1000 == 0 => $"{mbps / 1000}G",
        >= 1000 => $"{mbps / 1000.0:0.#}G",
        _ => $"{mbps}M",
    };

    public static string FormatUptime(long? seconds)
    {
        if (seconds == null) return "—";
        var t = TimeSpan.FromSeconds(seconds.Value);
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m" : $"{t.Hours}h {t.Minutes}m";
    }
}
