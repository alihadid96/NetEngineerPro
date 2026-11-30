using NetEngineerPro.Core.Models;

namespace NetEngineerPro.Core.Util;

/// <summary>
/// Merges a freshly collected port with its stored state: computes traffic/error rates from counter deltas,
/// records link up/down transitions, and carries over documentation fields (reservation, first-seen, history)
/// and slower-polled data (PoE, neighbors, optics) that the fast poll does not refresh.
/// </summary>
public static class PortStateMerger
{
    public sealed record MergeResult(Port Port, List<PortEvent> Events, PortSample Sample);

    public static MergeResult Merge(Port? stored, Port fresh, Guid deviceId, DateTime nowUtc, long? previousUptime, long? currentUptime, bool fullScope)
    {
        fresh.DeviceId = deviceId;
        var events = new List<PortEvent>();
        if (stored != null)
        {
            fresh.Id = stored.Id;
            fresh.FirstObservedUtc = stored.FirstObservedUtc ?? nowUtc;
            fresh.EverConnected = stored.EverConnected;
            fresh.LastConnectedUtc = stored.LastConnectedUtc;
            fresh.LastLinkUpUtc = stored.LastLinkUpUtc;
            fresh.LastLinkDownUtc = stored.LastLinkDownUtc;
            fresh.Reserved = stored.Reserved; fresh.ReservedFor = stored.ReservedFor; fresh.ReservedBy = stored.ReservedBy; fresh.ReservedUtc = stored.ReservedUtc;
            fresh.FlapCount24h = stored.FlapCount24h;
            if (!fullScope)
            {
                // Slow-polled attributes are kept from the last full poll.
                fresh.PoeCapable = stored.PoeCapable; fresh.PoeAdminEnabled = stored.PoeAdminEnabled; fresh.PoeStatus = stored.PoeStatus; fresh.PoeWatts = stored.PoeWatts;
                fresh.PoeAllocatedWatts = stored.PoeAllocatedWatts; fresh.PoeClass = stored.PoeClass;
                fresh.NeighborName = stored.NeighborName; fresh.NeighborPort = stored.NeighborPort; fresh.NeighborProtocol = stored.NeighborProtocol; fresh.NeighborPlatform = stored.NeighborPlatform;
                fresh.EndpointCount = stored.EndpointCount; fresh.IsUplink = stored.IsUplink; fresh.UplinkReason = stored.UplinkReason;
                if (fresh.Mode == SwitchportMode.Unknown) { fresh.Mode = stored.Mode; fresh.AccessVlan = stored.AccessVlan; fresh.NativeVlan = stored.NativeVlan; fresh.AllowedVlans = stored.AllowedVlans; fresh.VoiceVlan = stored.VoiceVlan; }
                if (string.IsNullOrEmpty(fresh.StpState)) fresh.StpState = stored.StpState;
            }
            // Optics/port-security come from on-demand CLI reads; keep them until refreshed.
            fresh.SfpPresent ??= stored.SfpPresent; if (fresh.SfpType == "") fresh.SfpType = stored.SfpType; if (fresh.SfpVendor == "") fresh.SfpVendor = stored.SfpVendor;
            if (fresh.SfpPartNumber == "") fresh.SfpPartNumber = stored.SfpPartNumber; if (fresh.SfpSerial == "") fresh.SfpSerial = stored.SfpSerial;
            fresh.SfpWavelengthNm ??= stored.SfpWavelengthNm; fresh.RxPowerDbm ??= stored.RxPowerDbm; fresh.TxPowerDbm ??= stored.TxPowerDbm; fresh.SfpTemperatureC ??= stored.SfpTemperatureC;
            fresh.SfpVoltage ??= stored.SfpVoltage; fresh.SfpBiasMa ??= stored.SfpBiasMa;
            fresh.RxLowWarnDbm ??= stored.RxLowWarnDbm; fresh.RxLowAlarmDbm ??= stored.RxLowAlarmDbm; fresh.TxLowWarnDbm ??= stored.TxLowWarnDbm; fresh.TxHighWarnDbm ??= stored.TxHighWarnDbm;
            fresh.PortSecurityEnabled ??= stored.PortSecurityEnabled;
            fresh.UnsupportedTransceiver = fresh.UnsupportedTransceiver || stored.UnsupportedTransceiver;
            if (fresh.OperStatus == OperStatus.Up) { fresh.ErrDisabled = false; fresh.PortSecurityViolation = false; }
            else { fresh.ErrDisabled = stored.ErrDisabled; fresh.ErrDisabledReason = stored.ErrDisabledReason; fresh.PortSecurityViolation = stored.PortSecurityViolation; }
            // An uplink that fails loses its LLDP neighbor and MAC addresses; it stays an uplink until it is seen up again.
            if (stored.IsUplink && !fresh.IsUplink && fresh.OperStatus != OperStatus.Up)
            {
                fresh.IsUplink = true;
                fresh.UplinkReason = stored.UplinkReason.StartsWith("was uplink") ? stored.UplinkReason : $"was uplink before going down ({stored.UplinkReason})";
                if (fresh.NeighborName.Length == 0) { fresh.NeighborName = stored.NeighborName; fresh.NeighborPort = stored.NeighborPort; fresh.NeighborProtocol = stored.NeighborProtocol; }
            }
            if (fresh.MaxSpeedMbps == null || stored.MaxSpeedMbps > fresh.MaxSpeedMbps) fresh.MaxSpeedMbps = stored.MaxSpeedMbps ?? fresh.MaxSpeedMbps;

            var linkMax = fresh.SpeedMbps is > 0 ? fresh.SpeedMbps.Value * 1_000_000.0 / 8 : (double?)null;
            var is64 = (fresh.InOctets ?? 0) > uint.MaxValue || (stored.InOctets ?? 0) > uint.MaxValue || fresh.SpeedMbps >= 1000;
            var inR = CounterMath.Rate(stored.InOctets, stored.LastPolledUtc, fresh.InOctets, nowUtc, is64, previousUptime, currentUptime, linkMax);
            var outR = CounterMath.Rate(stored.OutOctets, stored.LastPolledUtc, fresh.OutOctets, nowUtc, is64, previousUptime, currentUptime, linkMax);
            fresh.InBps = inR.HasValue ? inR.PerSecond * 8 : null;
            fresh.OutBps = outR.HasValue ? outR.PerSecond * 8 : null;
            fresh.UtilizationPercent = fresh.InBps == null && fresh.OutBps == null ? null : CounterMath.Utilization(Math.Max(fresh.InBps ?? 0, fresh.OutBps ?? 0), fresh.SpeedMbps);
            fresh.CrcPerMinute = PerMinute(stored.CrcErrors, fresh.CrcErrors, stored.LastPolledUtc, nowUtc, previousUptime, currentUptime);
            fresh.ErrorsPerMinute = PerMinute(stored.InErrors, fresh.InErrors, stored.LastPolledUtc, nowUtc, previousUptime, currentUptime);
            var dIn = PerMinute(stored.InDiscards, fresh.InDiscards, stored.LastPolledUtc, nowUtc, previousUptime, currentUptime);
            var dOut = PerMinute(stored.OutDiscards, fresh.OutDiscards, stored.LastPolledUtc, nowUtc, previousUptime, currentUptime);
            fresh.DiscardsPerMinute = dIn == null && dOut == null ? null : (dIn ?? 0) + (dOut ?? 0);

            if (stored.OperStatus != fresh.OperStatus && stored.OperStatus != OperStatus.Unknown)
            {
                var up = fresh.OperStatus == OperStatus.Up;
                events.Add(new PortEvent { DeviceId = deviceId, IfIndex = fresh.IfIndex, TimestampUtc = nowUtc, Event = up ? "LinkUp" : "LinkDown", Detail = $"{stored.OperStatus} → {fresh.OperStatus}" });
                if (up) fresh.LastLinkUpUtc = nowUtc; else fresh.LastLinkDownUtc = nowUtc;
            }
            else if (fresh.LastChangeTicks != null && stored.LastChangeTicks != null && fresh.LastChangeTicks != stored.LastChangeTicks && previousUptime != null && currentUptime >= previousUptime)
            {
                // ifLastChange moved but the state is the same at both polls: the link bounced between polls.
                events.Add(new PortEvent { DeviceId = deviceId, IfIndex = fresh.IfIndex, TimestampUtc = nowUtc, Event = "Flap", Detail = "Link changed state between polls (ifLastChange)" });
            }
            if (stored.AdminStatus != fresh.AdminStatus && stored.AdminStatus != AdminStatus.Unknown)
                events.Add(new PortEvent { DeviceId = deviceId, IfIndex = fresh.IfIndex, TimestampUtc = nowUtc, Event = fresh.AdminStatus == AdminStatus.Up ? "AdminEnabled" : "AdminDisabled" });
            if (stored.Alias != fresh.Alias && stored.Alias.Length + fresh.Alias.Length > 0)
                events.Add(new PortEvent { DeviceId = deviceId, IfIndex = fresh.IfIndex, TimestampUtc = nowUtc, Event = "DescriptionChanged", Detail = $"'{stored.Alias}' → '{fresh.Alias}'" });
        }
        else fresh.FirstObservedUtc = nowUtc;

        if (fresh.OperStatus == OperStatus.Up)
        {
            fresh.EverConnected = true;
            fresh.LastConnectedUtc = nowUtc;
            fresh.LastLinkUpUtc ??= nowUtc;
        }
        fresh.LastPolledUtc = nowUtc;
        var sample = new PortSample
        {
            DeviceId = deviceId, IfIndex = fresh.IfIndex, TimestampUtc = nowUtc, OperUp = fresh.OperStatus == OperStatus.Up,
            InBps = fresh.InBps, OutBps = fresh.OutBps, CrcPerMinute = fresh.CrcPerMinute, ErrorsPerMinute = fresh.ErrorsPerMinute, PoeWatts = fresh.PoeWatts, RxPowerDbm = fresh.RxPowerDbm,
        };
        return new MergeResult(fresh, events, sample);
    }

    static double? PerMinute(ulong? prev, ulong? cur, DateTime? prevUtc, DateTime nowUtc, long? prevUp, long? curUp)
    {
        var r = CounterMath.Rate(prev, prevUtc, cur, nowUtc, true, prevUp, curUp);
        return r.HasValue ? r.PerSecond * 60 : null;
    }
}
