using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;

namespace NetEngineerPro.Monitoring;

public sealed class SchedulerStatus
{
    public DateTime HeartbeatUtc { get; set; }
    public string Host { get; set; } = "";
    public int Devices { get; set; }
    public int QueueLength { get; set; }
    public int InFlight { get; set; }
    public double AveragePollMs { get; set; }
    public int FailedDevices { get; set; }
    public int AuthErrors { get; set; }
    public long PollsCompleted { get; set; }
    public DateTime? LastBackupRunUtc { get; set; }
    public DateTime? LastHealthScanUtc { get; set; }
    public DateTime? LastPurgeUtc { get; set; }
    public double ProcessCpuSeconds { get; set; }
    public long ProcessMemoryBytes { get; set; }
    public string Mode { get; set; } = "";
}

/// <summary>
/// Background monitoring loop used by the Windows service (and by the desktop app when the service is not installed).
/// Adaptive per-device schedules, bounded concurrency, cancellation, and no disruptive operations — cable tests are never
/// part of normal polling.
/// </summary>
public sealed class MonitoringScheduler
{
    readonly INetworkStore _store;
    readonly PollingEngine _poller;
    readonly AlarmEngine _alarms;
    readonly ConfigBackupService _backup;
    readonly HealthScanner _scanner;
    readonly VendorRegistry _vendors;
    readonly ConcurrentDictionary<(Guid, string), DateTime> _lastRun = new();
    readonly ConcurrentQueue<double> _durations = new();
    public PollingSettings Settings { get; set; } = new();
    public SchedulerStatus Status { get; } = new();
    public string Mode { get; init; } = "service";
    public event Action<PollResult>? Polled;

    public MonitoringScheduler(INetworkStore store, PollingEngine poller, AlarmEngine alarms, ConfigBackupService backup, HealthScanner scanner, VendorRegistry vendors)
    {
        _store = store; _poller = poller; _alarms = alarms; _backup = backup; _scanner = scanner; _vendors = vendors;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        Status.Host = Environment.MachineName; Status.Mode = Mode;
        await LoadSettingsAsync().ConfigureAwait(false);
        var lastSettingsLoad = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if ((DateTime.UtcNow - lastSettingsLoad).TotalMinutes >= 1) { await LoadSettingsAsync().ConfigureAwait(false); lastSettingsLoad = DateTime.UtcNow; }
                await TickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // A failing tick must never stop monitoring; the next tick retries. Errors are visible through the device status/logs.
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    async Task LoadSettingsAsync()
    {
        var json = await _store.GetSettingAsync("polling").ConfigureAwait(false);
        if (!string.IsNullOrEmpty(json)) Settings = JsonSerializer.Deserialize<PollingSettings>(json) ?? Settings;
        var pol = await _store.GetSettingAsync("notification-policy").ConfigureAwait(false);
        if (!string.IsNullOrEmpty(pol)) _alarms.Policy = JsonSerializer.Deserialize<NotificationPolicy>(pol) ?? _alarms.Policy;
    }

    /// <summary>One scheduling pass: polls every device whose interval elapsed.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var projects = (await _store.GetProjectsAsync().ConfigureAwait(false)).Where(p => p.MonitoringEnabled).ToList();
        var work = new List<(Device Device, CollectionScope Scope)>();
        foreach (var project in projects)
        {
            var devices = (await _store.GetDevicesAsync(project.Id).ConfigureAwait(false)).Where(d => d.MonitoringEnabled).ToList();
            var scale = Settings.ScaleFor(devices.Count);
            foreach (var d in devices)
            {
                CollectionScope scope = 0;
                // Unreachable devices are retried at the availability interval with the cheapest request.
                if (d.Status is DeviceStatus.Unreachable or DeviceStatus.Offline)
                {
                    if (Due(d.Id, "avail", Settings.AvailabilitySeconds * scale, now)) scope = CollectionScope.Full;
                }
                else
                {
                    if (Due(d.Id, "if", Settings.InterfaceSeconds * scale, now)) scope |= CollectionScope.Fast;
                    if (Due(d.Id, "health", Settings.HealthSeconds * scale, now)) scope |= CollectionScope.Identity | CollectionScope.Interfaces | CollectionScope.Health | CollectionScope.Poe;
                    if (Due(d.Id, "mac", Settings.MacTableSeconds * scale, now)) scope |= CollectionScope.Identity | CollectionScope.Interfaces | CollectionScope.MacTable | CollectionScope.Arp | CollectionScope.Neighbors;
                    if (Due(d.Id, "vlan", Settings.VlanSeconds * scale, now)) scope |= CollectionScope.Identity | CollectionScope.Interfaces | CollectionScope.Vlans;
                    // A full poll needs everything so the merge refreshes slow-polled fields together.
                    if (scope.HasFlag(CollectionScope.MacTable)) scope |= CollectionScope.Poe | CollectionScope.Health | CollectionScope.Vlans;
                }
                if (scope != 0) work.Add((d, scope));
            }
        }
        Status.Devices = work.Count;
        Status.QueueLength = work.Count;
        using var gate = new SemaphoreSlim(Math.Max(1, Settings.MaxConcurrency));
        var tasks = work.Select(async w =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            Interlocked.Increment(ref _inFlight);
            try
            {
                var r = await _poller.PollAsync(w.Device, w.Scope, ct).ConfigureAwait(false);
                await _alarms.EvaluateAsync(r.Device, ct).ConfigureAwait(false);
                _durations.Enqueue(r.Duration.TotalMilliseconds);
                while (_durations.Count > 200) _durations.TryDequeue(out _);
                Interlocked.Increment(ref _polls);
                Polled?.Invoke(r);
            }
            finally { Interlocked.Decrement(ref _inFlight); gate.Release(); Interlocked.Decrement(ref _queued); }
        }).ToList();
        _queued = tasks.Count;
        await Task.WhenAll(tasks).ConfigureAwait(false);

        foreach (var p in projects)
        {
            await _alarms.CorrelateAsync(p.Id).ConfigureAwait(false);
            await _alarms.EscalateAsync(p.Id, ct).ConfigureAwait(false);
        }
        if (Due(Guid.Empty, "scan", 900, now))
        {
            foreach (var p in projects) await _scanner.ScanAsync(p.Id, ct: ct).ConfigureAwait(false);
            Status.LastHealthScanUtc = now;
        }
        if (Settings.AutomaticConfigBackup && Due(Guid.Empty, "backup-check", 600, now)) await RunDueBackupsAsync(projects, ct).ConfigureAwait(false);
        if (Due(Guid.Empty, "purge", 86_400, now))
        {
            await _store.PurgeHistoryAsync(now.AddDays(-Math.Max(7, Settings.RetentionDays))).ConfigureAwait(false);
            Status.LastPurgeUtc = now;
        }
        await WriteHeartbeatAsync(projects).ConfigureAwait(false);
    }

    int _inFlight, _queued; long _polls;

    async Task RunDueBackupsAsync(List<NetworkProject> projects, CancellationToken ct)
    {
        foreach (var p in projects)
            foreach (var d in (await _store.GetDevicesAsync(p.Id).ConfigureAwait(false)).Where(d => d.Status == DeviceStatus.Online && d.MonitoringEnabled))
            {
                var adapter = _vendors.For(d.Vendor);
                if (adapter?.ConfigBackupSteps(d) == null) continue;
                var last = (await _store.GetConfigBackupsAsync(d.Id).ConfigureAwait(false)).FirstOrDefault();
                if (last != null && (DateTime.UtcNow - last.TimestampUtc).TotalHours < Settings.BackupHours) continue;
                await _backup.BackupAsync(d, "Scheduled", ct).ConfigureAwait(false);
            }
        Status.LastBackupRunUtc = DateTime.UtcNow;
    }

    bool Due(Guid id, string kind, double seconds, DateTime now)
    {
        var key = (id, kind);
        if (_lastRun.TryGetValue(key, out var last) && (now - last).TotalSeconds < seconds) return false;
        _lastRun[key] = now;
        return true;
    }

    /// <summary>Forces all schedules to run on the next tick (used after adding devices or by "Poll now").</summary>
    public void ResetSchedules() => _lastRun.Clear();

    async Task WriteHeartbeatAsync(List<NetworkProject> projects)
    {
        Status.HeartbeatUtc = DateTime.UtcNow;
        Status.InFlight = _inFlight;
        Status.QueueLength = Math.Max(0, _queued);
        Status.PollsCompleted = Interlocked.Read(ref _polls);
        Status.AveragePollMs = _durations.IsEmpty ? 0 : _durations.Average();
        var all = new List<Device>();
        foreach (var p in projects) all.AddRange(await _store.GetDevicesAsync(p.Id).ConfigureAwait(false));
        Status.FailedDevices = all.Count(d => d.Status is DeviceStatus.Unreachable or DeviceStatus.Offline or DeviceStatus.MonitoringError);
        Status.AuthErrors = all.Count(d => d.Status == DeviceStatus.AuthFailed);
        var proc = Process.GetCurrentProcess();
        Status.ProcessCpuSeconds = proc.TotalProcessorTime.TotalSeconds;
        Status.ProcessMemoryBytes = proc.WorkingSet64;
        await _store.SetSettingAsync($"heartbeat:{Mode}", JsonSerializer.Serialize(Status)).ConfigureAwait(false);
    }
}
