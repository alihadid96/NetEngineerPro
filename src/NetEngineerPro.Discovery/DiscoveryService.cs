using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Discovery;

public enum DiscoveryOutcome { Pending, Skipped, NoResponse, ReachableNoSnmp, AuthenticationFailed, Unsupported, Supported, AlreadyRegistered }

public sealed class DiscoveryItem
{
    public string Target { get; init; } = "";
    public string Address { get; set; } = "";
    public DiscoveryOutcome Outcome { get; set; }
    public string Detail { get; set; } = "";
    public bool PingReplied { get; set; }
    public Vendor Vendor { get; set; }
    public string Family { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string OperatingSystem { get; set; } = "";
    public string SysObjectId { get; set; } = "";
    public string SysDescr { get; set; } = "";
    public long? UptimeSeconds { get; set; }
    public int PhysicalPorts { get; set; }
    public Guid? CredentialProfileId { get; set; }
    public string CredentialProfileName { get; set; } = "";
    public Guid? ExistingDeviceId { get; set; }
    public ImportRow? Metadata { get; set; }
    public bool Selected { get; set; }
}

public sealed class DiscoveryOptions
{
    public int MaxConcurrency { get; set; } = 32;
    public bool PingFirst { get; set; } = true;
    public int PingTimeoutMs { get; set; } = 800;
    /// <summary>Probe SNMP even when ping fails (ICMP is often filtered on management networks).</summary>
    public bool ProbeWithoutPing { get; set; } = true;
    /// <summary>Delay between starting probes, to avoid bursts of management traffic.</summary>
    public int StartIntervalMs { get; set; } = 10;
}

/// <summary>Optional per-device metadata from CSV/Excel import.</summary>
public sealed class ImportRow
{
    public string Address { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Site { get; set; } = "";
    public string Building { get; set; } = "";
    public string Floor { get; set; } = "";
    public string Cabinet { get; set; } = "";
    public string Department { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Country { get; set; } = "";
    public string City { get; set; } = "";
    public string Role { get; set; } = "";
    public string CredentialProfile { get; set; } = "";
    public string AssetTag { get; set; } = "";
}

/// <summary>
/// Authorized network discovery (spec §6): expands targets, checks authorization, pings, probes SNMP with each credential profile,
/// identifies the manufacturer and model, and classifies each address. Concurrency is bounded and probes are paced.
/// </summary>
public sealed class DiscoveryService
{
    readonly INetworkStore _store;
    readonly ITransportFactory _transports;
    readonly IPinger _pinger;
    readonly VendorRegistry _vendors;
    readonly Func<CredentialProfile, SnmpCredentials> _toSnmp;

    public DiscoveryService(INetworkStore store, ITransportFactory transports, IPinger pinger, VendorRegistry vendors, Func<CredentialProfile, SnmpCredentials> toSnmp)
    {
        _store = store; _transports = transports; _pinger = pinger; _vendors = vendors; _toSnmp = toSnmp;
    }

    public async Task<List<DiscoveryItem>> DiscoverAsync(NetworkProject project, string targets, IReadOnlyList<CredentialProfile> profiles, DiscoveryOptions options,
        IProgress<DiscoveryItem>? progress, CancellationToken ct, IReadOnlyList<ImportRow>? metadata = null)
    {
        var parsed = IpTools.ParseTargets(targets, out var errors);
        var items = new ConcurrentBag<DiscoveryItem>();
        foreach (var e in errors) { var bad = new DiscoveryItem { Target = e, Outcome = DiscoveryOutcome.Skipped, Detail = "Invalid target" }; items.Add(bad); progress?.Report(bad); }
        var existing = await _store.GetDevicesAsync(project.Id).ConfigureAwait(false);
        var meta = (metadata ?? Array.Empty<ImportRow>()).GroupBy(m => m.Address.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        using var gate = new SemaphoreSlim(Math.Clamp(options.MaxConcurrency, 1, 256));
        var tasks = new List<Task>();
        foreach (var t in parsed)
        {
            ct.ThrowIfCancellationRequested();
            await gate.WaitAsync(ct).ConfigureAwait(false);
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var item = await ProbeAsync(project, t, profiles, options, existing, ct).ConfigureAwait(false);
                    if (meta.TryGetValue(t.Text.ToLowerInvariant(), out var m) || meta.TryGetValue(item.Address, out m)) item.Metadata = m;
                    items.Add(item); progress?.Report(item);
                }
                finally { gate.Release(); }
            }, ct));
            if (options.StartIntervalMs > 0) await Task.Delay(options.StartIntervalMs, ct).ConfigureAwait(false);
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);

        // Duplicate detection inside one run: the same switch answering on several addresses (same serial).
        var list = items.ToList();
        foreach (var g in list.Where(i => i.Outcome == DiscoveryOutcome.Supported && i.Serial.Length > 0).GroupBy(i => i.Serial).Where(g => g.Count() > 1))
            foreach (var dup in g.Skip(1)) { dup.Outcome = DiscoveryOutcome.AlreadyRegistered; dup.Detail = $"Same switch as {g.First().Address} (serial {g.Key})"; }
        foreach (var i in list) i.Selected = i.Outcome == DiscoveryOutcome.Supported;
        return list.OrderBy(i => i.Outcome == DiscoveryOutcome.Supported ? 0 : 1).ThenBy(i => SortKey(i.Address)).ToList();
    }

    static string SortKey(string a) => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? IpTools.ToUInt(ip).ToString("D10", CultureInfo.InvariantCulture) : a;

    async Task<DiscoveryItem> ProbeAsync(NetworkProject project, IpTarget t, IReadOnlyList<CredentialProfile> profiles, DiscoveryOptions o, List<Device> existing, CancellationToken ct)
    {
        var item = new DiscoveryItem { Target = t.Text };
        IPAddress? ip = t.Address;
        if (ip == null && t.Hostname != null)
        {
            try { ip = (await Dns.GetHostAddressesAsync(t.Hostname, ct).ConfigureAwait(false)).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork); }
            catch (Exception) { }
            if (ip == null) { item.Outcome = DiscoveryOutcome.NoResponse; item.Detail = "Hostname could not be resolved"; return item; }
        }
        item.Address = ip!.ToString();
        if (!IpTools.IsAuthorized(project.AuthorizedRanges, ip)) { item.Outcome = DiscoveryOutcome.Skipped; item.Detail = "Outside the project's authorized management ranges"; return item; }
        var dup = existing.FirstOrDefault(d => d.ManagementIp == item.Address);
        if (dup != null) { item.Outcome = DiscoveryOutcome.AlreadyRegistered; item.ExistingDeviceId = dup.Id; item.Hostname = dup.Hostname; item.Vendor = dup.Vendor; item.Model = dup.Model; item.Detail = "Already registered"; return item; }

        if (o.PingFirst)
        {
            var r = await _pinger.PingAsync(item.Address, o.PingTimeoutMs, ct).ConfigureAwait(false);
            item.PingReplied = r.Success;
            if (!r.Success && !o.ProbeWithoutPing) { item.Outcome = DiscoveryOutcome.NoResponse; item.Detail = "No ICMP reply"; return item; }
        }
        if (profiles.Count == 0) { item.Outcome = item.PingReplied ? DiscoveryOutcome.ReachableNoSnmp : DiscoveryOutcome.NoResponse; item.Detail = "No credential profile to try"; return item; }

        var authFailures = new List<string>();
        foreach (var prof in profiles)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var snmp = _transports.CreateSnmp(item.Address, _toSnmp(prof));
                var sys = await snmp.GetManyAsync(new[] { Oids.SysDescr, Oids.SysObjectId, Oids.SysName, Oids.SysUpTime }, ct).ConfigureAwait(false);
                string V(string oid) => sys.FirstOrDefault(v => v.Oid == oid)?.Value is { Exists: true } x ? x.AsString().Trim() : "";
                item.SysDescr = V(Oids.SysDescr); item.SysObjectId = V(Oids.SysObjectId).TrimStart('.'); item.Hostname = V(Oids.SysName).Split('.')[0];
                item.UptimeSeconds = sys.FirstOrDefault(v => v.Oid == Oids.SysUpTime)?.Value.AsULong() is { } u ? (long)(u / 100) : null;
                item.CredentialProfileId = prof.Id; item.CredentialProfileName = prof.Name;
                var match = _vendors.Detect(item.SysObjectId, item.SysDescr);
                if (match == null)
                {
                    item.Outcome = DiscoveryOutcome.Unsupported;
                    item.Detail = $"Not a supported manufacturer (sysObjectID {item.SysObjectId}). Only Huawei, Cisco, Aruba and NETGEAR switches are managed.";
                    return item;
                }
                var (adapter, m) = match.Value;
                item.Vendor = adapter.Vendor; item.Family = m.Family;
                var ctx = new AdapterContext { Device = new Device { ManagementIp = item.Address, SysObjectId = item.SysObjectId, SysDescr = item.SysDescr, Vendor = adapter.Vendor }, Snmp = snmp, Origin = project.IsSimulation ? DataOrigin.Simulated : DataOrigin.Live };
                var snap = await adapter.CollectAsync(ctx, CollectionScope.Identity | CollectionScope.Interfaces, ct).ConfigureAwait(false);
                item.Model = snap.Model; item.Serial = snap.SerialNumber; item.Firmware = snap.FirmwareVersion; item.OperatingSystem = snap.OperatingSystem;
                item.PhysicalPorts = snap.Ports.Count(p => p.IsPhysical && p.MediaType != PortMediaType.Management);
                var bySerial = item.Serial.Length > 0 ? existing.FirstOrDefault(d => d.SerialNumber == item.Serial) : null;
                if (bySerial != null) { item.Outcome = DiscoveryOutcome.AlreadyRegistered; item.ExistingDeviceId = bySerial.Id; item.Detail = $"Already registered as {bySerial} ({bySerial.ManagementIp}) — same serial number"; return item; }
                item.Outcome = DiscoveryOutcome.Supported;
                item.Detail = $"{adapter.Vendor} {m.Family}";
                return item;
            }
            catch (SnmpException e) when (e.Kind is SnmpErrorKind.AuthenticationFailed or SnmpErrorKind.UnknownUser or SnmpErrorKind.PrivacyFailed)
            {
                authFailures.Add($"{prof.Name}: {e.Message}");
            }
            catch (SnmpException) { /* timeout with this profile: try the next */ }
        }
        if (authFailures.Count > 0) { item.Outcome = DiscoveryOutcome.AuthenticationFailed; item.Detail = string.Join("; ", authFailures); }
        else if (item.PingReplied) { item.Outcome = DiscoveryOutcome.ReachableNoSnmp; item.Detail = "Replies to ping but not to SNMP with any profile (SNMP disabled, ACL, or wrong v1/v2c community)"; }
        else { item.Outcome = DiscoveryOutcome.NoResponse; item.Detail = "No response to ping or SNMP"; }
        return item;
    }

    /// <summary>Registers the selected discoveries as devices (without polling; the caller triggers the first full poll).</summary>
    public async Task<List<Device>> RegisterAsync(NetworkProject project, IEnumerable<DiscoveryItem> selected)
    {
        var existing = await _store.GetDevicesAsync(project.Id).ConfigureAwait(false);
        var profiles = await _store.GetCredentialProfilesAsync(project.Id).ConfigureAwait(false);
        var added = new List<Device>();
        foreach (var i in selected.Where(i => i.Outcome == DiscoveryOutcome.Supported))
        {
            if (existing.Any(d => d.ManagementIp == i.Address || (i.Serial.Length > 0 && d.SerialNumber == i.Serial))) continue;
            var m = i.Metadata;
            var d = new Device
            {
                ProjectId = project.Id, ManagementIp = i.Address, Hostname = i.Hostname.Length > 0 ? i.Hostname : m?.Hostname ?? i.Address, Vendor = i.Vendor, Model = i.Model,
                SerialNumber = i.Serial, FirmwareVersion = i.Firmware, OperatingSystem = i.OperatingSystem, SysObjectId = i.SysObjectId, SysDescr = i.SysDescr,
                UptimeSeconds = i.UptimeSeconds, Status = DeviceStatus.Unknown, Origin = project.IsSimulation ? DataOrigin.Simulated : DataOrigin.Live,
                CredentialProfileId = m?.CredentialProfile is { Length: > 0 } cp ? profiles.FirstOrDefault(p => p.Name.Equals(cp, StringComparison.OrdinalIgnoreCase))?.Id ?? i.CredentialProfileId : i.CredentialProfileId,
                Site = m?.Site ?? "", Building = m?.Building ?? "", Floor = m?.Floor ?? "", Cabinet = m?.Cabinet ?? "", Department = m?.Department ?? "", Customer = m?.Customer ?? "",
                Country = m?.Country ?? "", City = m?.City ?? "", AssetTag = m?.AssetTag ?? "",
                Role = Enum.TryParse<DeviceRole>(m?.Role, true, out var role) ? role : GuessRole(i.Hostname),
            };
            await _store.SaveDeviceAsync(d).ConfigureAwait(false);
            existing.Add(d); added.Add(d);
        }
        return added;
    }

    public static DeviceRole GuessRole(string hostname)
    {
        var h = hostname.ToUpperInvariant();
        if (h.Contains("CORE")) return DeviceRole.Core;
        if (h.Contains("DIST") || h.Contains("AGG")) return DeviceRole.Distribution;
        if (h.Contains("ACC") || h.Contains("EDGE")) return DeviceRole.Access;
        return DeviceRole.Unknown;
    }

    /// <summary>
    /// Parses CSV import: a header row with any of address/ip, hostname, site, building, floor, cabinet, department, customer, country, city,
    /// role, credential_profile, asset_tag (case-insensitive). Returns the rows and a target string for discovery.
    /// </summary>
    public static List<ImportRow> ParseCsv(string csv, out List<string> errors)
    {
        errors = new();
        var lines = csv.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return new();
        var sep = lines[0].Count(c => c == ';') > lines[0].Count(c => c == ',') ? ';' : ',';
        var header = SplitCsv(lines[0], sep).Select(h => h.Trim().ToLowerInvariant().Replace(" ", "_")).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));
        var ip = Col("address", "ip", "ip_address", "management_ip", "host");
        if (ip < 0) { errors.Add("CSV header must contain an 'address' or 'ip' column."); return new(); }
        var rows = new List<ImportRow>();
        for (var i = 1; i < lines.Count; i++)
        {
            var f = SplitCsv(lines[i], sep);
            string G(int c) => c >= 0 && c < f.Count ? f[c].Trim() : "";
            var r = new ImportRow
            {
                Address = G(ip), Hostname = G(Col("hostname", "name")), Site = G(Col("site")), Building = G(Col("building")), Floor = G(Col("floor")), Cabinet = G(Col("cabinet", "rack")),
                Department = G(Col("department")), Customer = G(Col("customer")), Country = G(Col("country")), City = G(Col("city")), Role = G(Col("role")),
                CredentialProfile = G(Col("credential_profile", "credentials", "profile")), AssetTag = G(Col("asset_tag", "asset")),
            };
            if (r.Address.Length == 0) { errors.Add($"Line {i + 1}: missing address"); continue; }
            rows.Add(r);
        }
        return rows;
    }

    static List<string> SplitCsv(string line, char sep)
    {
        var r = new List<string>(); var sb = new System.Text.StringBuilder(); var q = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { if (q && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = !q; }
            else if (c == sep && !q) { r.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        r.Add(sb.ToString());
        return r;
    }
}
