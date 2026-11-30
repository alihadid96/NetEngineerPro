using System.Text.Json;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Diagnostics;

namespace NetEngineerPro.Monitoring;

public sealed class MaintenanceWindow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? DeviceId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string Reason { get; set; } = "";
    public bool Covers(Guid? deviceId, DateTime nowUtc) => nowUtc >= StartUtc && nowUtc <= EndUtc && (DeviceId == null || DeviceId == deviceId);
}

public sealed class NotificationPolicy
{
    public Severity MinimumSeverity { get; set; } = Severity.Major;
    public bool NotifyRecovery { get; set; } = true;
    public int EscalateAfterMinutes { get; set; } = 30;
}

/// <summary>
/// Raises, refreshes, groups and clears alarms from poll results (spec §25). Duplicate conditions update one alarm (count/last seen);
/// downstream switch alarms are grouped under the probable upstream failure; maintenance windows suppress notifications.
/// </summary>
public sealed class AlarmEngine
{
    readonly INetworkStore _store;
    readonly DiagnosticThresholds _t;
    readonly IReadOnlyList<INotificationSink> _sinks;
    public NotificationPolicy Policy { get; set; } = new();
    public event Action<Alarm, bool>? AlarmChanged;

    public AlarmEngine(INetworkStore store, DiagnosticThresholds thresholds, IEnumerable<INotificationSink> sinks)
    {
        _store = store; _t = thresholds; _sinks = sinks.ToList();
    }

    sealed record Condition(AlarmType Type, Severity Severity, int? IfIndex, string Port, string Message);

    public async Task EvaluateAsync(Device d, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var conditions = new List<Condition>();
        var core = d.Role is DeviceRole.Core or DeviceRole.Distribution;
        switch (d.Status)
        {
            case DeviceStatus.Unreachable or DeviceStatus.Offline:
                conditions.Add(new(AlarmType.SwitchUnreachable, core ? Severity.Critical : Severity.Major, null, "", $"{d} ({d.ManagementIp}) is not responding: {d.StatusDetail}"));
                break;
            case DeviceStatus.AuthFailed:
                conditions.Add(new(AlarmType.AuthenticationFailure, Severity.Warning, null, "", $"Monitoring credentials rejected by {d}: the switch is reachable but cannot be monitored."));
                break;
        }
        var managedNow = d.Status == DeviceStatus.Online;
        if (managedNow)
        {
            if (d.CpuPercent is { } cpu && cpu >= _t.CpuWarning) conditions.Add(new(AlarmType.HighCpu, cpu >= 95 ? Severity.Major : Severity.Minor, null, "", $"CPU {cpu:0}% on {d}"));
            if (d.MemoryPercent is { } mem && mem >= _t.MemoryWarning) conditions.Add(new(AlarmType.HighMemory, Severity.Minor, null, "", $"Memory {mem:0}% on {d}"));
            if (d.TemperatureC is { } tc && tc >= _t.TemperatureWarningC) conditions.Add(new(AlarmType.HighTemperature, tc >= _t.TemperatureWarningC + 10 ? Severity.Major : Severity.Warning, null, "", $"Temperature {tc:0} °C on {d}"));
            if (d.FanStatus is "Failed" or "Warning") conditions.Add(new(AlarmType.FanFailure, Severity.Major, null, "", $"Fan {d.FanStatus.ToLowerInvariant()} on {d}"));
            if (d.PowerSupplyStatus is "Failed" or "Warning") conditions.Add(new(AlarmType.PowerSupplyFailure, Severity.Major, null, "", $"Power supply {d.PowerSupplyStatus.ToLowerInvariant()} on {d}"));
            if (d.PoeBudgetW is > 0 && d.PoeConsumedW is { } used && used / d.PoeBudgetW.Value * 100 >= _t.PoeBudgetWarningPercent)
                conditions.Add(new(AlarmType.PoeOverload, Severity.Warning, null, "", $"PoE budget {used:0}/{d.PoeBudgetW:0} W used on {d}"));

            var ports = await _store.GetPortsAsync(d.Id).ConfigureAwait(false);
            var events = await _store.GetPortEventsAsync(d.Id, null, now.AddHours(-1)).ConfigureAwait(false);
            foreach (var p in ports.Where(p => p.IsPhysical || p.IfType == 161))
            {
                if (p.IsUplink && p.AdminStatus == AdminStatus.Up && p.OperStatus != OperStatus.Up)
                    conditions.Add(new(AlarmType.UplinkFailure, core ? Severity.Critical : Severity.Major, p.IfIndex, p.Name, $"Uplink {p.Name} on {d} is down ({p.UplinkReason})"));
                else if (!p.IsUplink && p.AdminStatus == AdminStatus.Up && p.OperStatus != OperStatus.Up && p.EverConnected && p.LastLinkDownUtc is { } down && (now - down).TotalHours < 1)
                    conditions.Add(new(AlarmType.UnexpectedPortDisconnection, Severity.Info, p.IfIndex, p.Name, $"{d} {p.Name} ({p.Alias}) disconnected at {down.ToLocalTime():g}"));
                if (p.CrcPerMinute is { } crc && crc >= _t.CrcPerMinuteWarning)
                    conditions.Add(new(AlarmType.HighCrcErrors, crc >= _t.CrcPerMinuteMajor ? Severity.Major : Severity.Minor, p.IfIndex, p.Name, $"{crc:0.#} CRC errors/min on {d} {p.Name}"));
                if (p.DiscardsPerMinute is { } dsc && dsc >= _t.DiscardsPerMinuteWarning)
                    conditions.Add(new(AlarmType.ExcessiveDiscards, Severity.Warning, p.IfIndex, p.Name, $"{dsc:0} discards/min on {d} {p.Name}"));
                var flaps = events.Count(e => e.IfIndex == p.IfIndex && e.Event is "LinkUp" or "LinkDown" or "Flap");
                if (flaps >= _t.FlapsPerHourWarning)
                    conditions.Add(new(AlarmType.LinkFlapping, flaps >= _t.FlapsPerHourMajor ? Severity.Major : Severity.Minor, p.IfIndex, p.Name, $"{p.Name} on {d} changed state {flaps} times in the last hour"));
                if (p.PoeStatus.Contains("Fault", StringComparison.OrdinalIgnoreCase))
                    conditions.Add(new(AlarmType.PoeOverload, Severity.Major, p.IfIndex, p.Name, $"PoE fault on {d} {p.Name}"));
                if (p.RxPowerDbm is { } rx && (p.RxLowWarnDbm is { } w && rx < w || rx <= _t.OpticalNoLightDbm && p.OperStatus == OperStatus.Up))
                    conditions.Add(new(AlarmType.OpticalDegradation, p.RxLowAlarmDbm is { } al && rx < al ? Severity.Major : Severity.Warning, p.IfIndex, p.Name, $"RX optical power {rx:0.0} dBm on {d} {p.Name}"));
            }
        }

        var active = (await _store.GetAlarmsAsync(d.ProjectId, activeOnly: true).ConfigureAwait(false)).Where(a => a.DeviceId == d.Id).ToList();
        var windows = await MaintenanceWindowsAsync(d.ProjectId).ConfigureAwait(false);
        var suppressed = windows.Any(w => w.Covers(d.Id, now));
        foreach (var c in conditions)
        {
            var existing = active.FirstOrDefault(a => a.Type == c.Type && a.IfIndex == c.IfIndex);
            if (existing != null)
            {
                existing.LastSeenUtc = now; existing.Count++; existing.Message = c.Message;
                if (c.Severity < existing.Severity) existing.Severity = c.Severity;
                await _store.SaveAlarmAsync(existing).ConfigureAwait(false);
                active.Remove(existing);
                continue;
            }
            var alarm = new Alarm
            {
                ProjectId = d.ProjectId, DeviceId = d.Id, IfIndex = c.IfIndex, DeviceName = d.ToString(), PortName = c.Port, Type = c.Type, Severity = c.Severity,
                Message = c.Message, FirstSeenUtc = now, LastSeenUtc = now, Origin = d.Origin, Suppressed = suppressed,
            };
            await _store.SaveAlarmAsync(alarm).ConfigureAwait(false);
            AlarmChanged?.Invoke(alarm, false);
            if (!suppressed && alarm.Severity <= Policy.MinimumSeverity) await NotifyAsync(alarm, false, ct).ConfigureAwait(false);
        }
        // Conditions that are gone: clear (automatic recovery notification).
        foreach (var a in active)
        {
            if (a.Type is AlarmType.ConfigurationChanged or AlarmType.BackupFailed or AlarmType.CableFault or AlarmType.SuspectedPortFault) continue; // cleared by the engineer
            if (!managedNow && a.Type is not (AlarmType.SwitchUnreachable or AlarmType.AuthenticationFailure)) continue; // unknown while not polled
            a.Cleared = true; a.ClearedUtc = now;
            await _store.SaveAlarmAsync(a).ConfigureAwait(false);
            AlarmChanged?.Invoke(a, true);
            if (!a.Suppressed && Policy.NotifyRecovery && a.Severity <= Policy.MinimumSeverity) await NotifyAsync(a, true, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Raises a one-off alarm (backup failure, configuration change, confirmed cable fault).</summary>
    public async Task RaiseAsync(Device d, AlarmType type, Severity severity, string message, int? ifIndex = null, string port = "", CancellationToken ct = default)
    {
        var a = new Alarm { ProjectId = d.ProjectId, DeviceId = d.Id, DeviceName = d.ToString(), IfIndex = ifIndex, PortName = port, Type = type, Severity = severity, Message = message, Origin = d.Origin };
        await _store.SaveAlarmAsync(a).ConfigureAwait(false);
        AlarmChanged?.Invoke(a, false);
        if (severity <= Policy.MinimumSeverity) await NotifyAsync(a, false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Intelligent correlation: a switch that is unreachable because its upstream switch is unreachable, or because the upstream
    /// port toward it is down, is grouped under that upstream alarm.
    /// </summary>
    public async Task CorrelateAsync(Guid projectId)
    {
        var alarms = await _store.GetAlarmsAsync(projectId, activeOnly: true).ConfigureAwait(false);
        var devices = (await _store.GetDevicesAsync(projectId).ConfigureAwait(false)).ToDictionary(d => d.Id);
        var links = await _store.GetNeighborsAsync(projectId).ConfigureAwait(false);
        var ports = await _store.GetProjectPortsAsync(projectId).ConfigureAwait(false);
        foreach (var a in alarms.Where(a => a.Type == AlarmType.SwitchUnreachable && a.DeviceId != null))
        {
            if (!devices.TryGetValue(a.DeviceId!.Value, out var dev)) continue;
            Alarm? parent = null;
            // Upstream devices that saw this switch as an LLDP/CDP neighbor.
            foreach (var l in links.Where(l => l.RemoteName.Equals(dev.Hostname, StringComparison.OrdinalIgnoreCase) || l.RemoteAddress == dev.ManagementIp))
            {
                parent = alarms.FirstOrDefault(x => x.Type == AlarmType.SwitchUnreachable && x.DeviceId == l.DeviceId && x.Id != a.Id)
                         ?? alarms.FirstOrDefault(x => x.Type == AlarmType.UplinkFailure && x.DeviceId == l.DeviceId && x.IfIndex == l.LocalIfIndex);
                if (parent != null) break;
            }
            // Or an uplink port whose description names this switch (neighbor tables age out when the link is down).
            parent ??= alarms.FirstOrDefault(x => x.Type == AlarmType.UplinkFailure && ports.Any(p => p.DeviceId == x.DeviceId && p.IfIndex == x.IfIndex && p.Alias.Contains(dev.Hostname, StringComparison.OrdinalIgnoreCase)));
            if (parent != null && a.ParentAlarmId != parent.Id) { a.ParentAlarmId = parent.Id; await _store.SaveAlarmAsync(a).ConfigureAwait(false); }
        }
    }

    public async Task EscalateAsync(Guid projectId, CancellationToken ct = default)
    {
        if (Policy.EscalateAfterMinutes <= 0) return;
        var now = DateTime.UtcNow;
        foreach (var a in await _store.GetAlarmsAsync(projectId, activeOnly: true).ConfigureAwait(false))
        {
            if (a.Acknowledged || a.Suppressed || a.Severity > Severity.Major || a.ParentAlarmId != null || a.Comment.Contains("[escalated]")) continue;
            if ((now - a.FirstSeenUtc).TotalMinutes < Policy.EscalateAfterMinutes) continue;
            a.Comment = (a.Comment + " [escalated]").Trim();
            await _store.SaveAlarmAsync(a).ConfigureAwait(false);
            var esc = new Alarm { ProjectId = a.ProjectId, DeviceId = a.DeviceId, DeviceName = a.DeviceName, PortName = a.PortName, Type = a.Type, Severity = a.Severity, Message = $"ESCALATION — unacknowledged for {Policy.EscalateAfterMinutes} min: {a.Message}", Origin = a.Origin };
            await NotifyAsync(esc, false, ct).ConfigureAwait(false);
        }
    }

    async Task NotifyAsync(Alarm a, bool recovered, CancellationToken ct)
    {
        foreach (var s in _sinks)
        {
            try { await s.SendAsync(a, recovered, ct).ConfigureAwait(false); }
            catch (Exception) { /* a failing channel never blocks monitoring; delivery errors are logged by the sink */ }
        }
    }

    public async Task<List<MaintenanceWindow>> MaintenanceWindowsAsync(Guid projectId)
    {
        var json = await _store.GetSettingAsync($"maintenance:{projectId}").ConfigureAwait(false);
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<List<MaintenanceWindow>>(json) ?? new();
    }

    public Task SaveMaintenanceWindowsAsync(Guid projectId, List<MaintenanceWindow> windows) =>
        _store.SetSettingAsync($"maintenance:{projectId}", JsonSerializer.Serialize(windows.Where(w => w.EndUtc > DateTime.UtcNow.AddDays(-7)).ToList()));
}
