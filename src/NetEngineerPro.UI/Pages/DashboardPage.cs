using System.Windows;
using System.Windows.Controls;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;

namespace NetEngineerPro.UI.Pages;

/// <summary>Network Operations Center dashboard (spec §8).</summary>
public sealed class DashboardPage : PageBase
{
    readonly StackPanel _root = new();
    readonly ComboBox _site = new() { Width = 180 };
    readonly ComboBox _vendor = new() { Width = 140 };
    readonly ComboBox _range = new() { Width = 120 };
    readonly ComboBox _severity = new() { Width = 130 };

    public DashboardPage()
    {
        _range.ItemsSource = new[] { "Last 24 hours", "Last 7 days", "Last 30 days" }; _range.SelectedIndex = 0;
        _vendor.ItemsSource = new[] { "All manufacturers", "Huawei", "Cisco", "Aruba", "Netgear" }; _vendor.SelectedIndex = 0;
        _severity.ItemsSource = new[] { "All severities", "Critical", "Major", "Minor", "Warning" }; _severity.SelectedIndex = 0;
        foreach (var c in new[] { _site, _vendor, _range, _severity }) { c.Margin = new Thickness(0, 0, 8, 0); c.SelectionChanged += async (_, _) => { if (IsLoaded) await RefreshAsync(); }; }
        Content = Ui.Scroll(_root);
    }

    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync();
        var store = AppHost.Store;
        var now = DateTime.UtcNow;
        var hours = _range.SelectedIndex switch { 1 => 24 * 7, 2 => 24 * 30, _ => 24 };
        var sites = new[] { "All sites" }.Concat(snap.Devices.Select(d => d.Site).Where(s => s.Length > 0).Distinct().OrderBy(s => s)).ToList();
        if (_site.ItemsSource == null || ((IEnumerable<string>)_site.ItemsSource).Count() != sites.Count) { _site.ItemsSource = sites; _site.SelectedIndex = 0; }
        var siteFilter = _site.SelectedIndex > 0 ? _site.SelectedItem as string : null;
        var vendorFilter = _vendor.SelectedIndex > 0 ? Enum.Parse<Vendor>((string)_vendor.SelectedItem!) : (Vendor?)null;
        var devices = snap.Devices.Where(d => (siteFilter == null || d.Site == siteFilter) && (vendorFilter == null || d.Vendor == vendorFilter)).ToList();
        var ids = devices.Select(d => d.Id).ToHashSet();
        var phys = snap.Physical.Where(p => ids.Contains(p.DeviceId)).ToList();
        var alarms = (await store.GetAlarmsAsync(Project!.Id, true)).Where(a => a.DeviceId == null || ids.Contains(a.DeviceId.Value)).ToList();
        var faults = (await store.GetFaultsAsync(Project.Id)).Where(f => ids.Contains(f.DeviceId)).ToList();
        if (_severity.SelectedIndex > 0) { var sev = Enum.Parse<Severity>((string)_severity.SelectedItem!); faults = faults.Where(f => f.Severity == sev).ToList(); alarms = alarms.Where(a => a.Severity == sev).ToList(); }

        var assess = phys.Select(p => (p, a: snap.Of(p))).ToList();
        int online = devices.Count(d => d.Status == DeviceStatus.Online), offline = devices.Count(d => d.Status == DeviceStatus.Offline), unreach = devices.Count(d => d.Status == DeviceStatus.Unreachable);
        var monFail = devices.Count(d => d.Status is DeviceStatus.AuthFailed or DeviceStatus.MonitoringError);
        var connected = phys.Count(p => p.OperStatus == OperStatus.Up);
        var disabled = phys.Count(p => p.AdminStatus == AdminStatus.Down);
        var available = Diagnostics.AvailablePortsFinder.Find(devices, phys, new Diagnostics.AvailablePortQuery { IncludeAdminDisabled = false }, now).Count();
        var cableFaults = assess.Count(x => x.a.VisualState == PortVisualState.ConfirmedFault);
        var suspected = assess.Count(x => x.a.Diagnoses.Any(d => d.Problem == ProblemType.SuspectedFaultySwitchPort));
        var errors = assess.Count(x => x.a.VisualState == PortVisualState.HighErrors || (x.p.CrcPerMinute ?? 0) >= 5);
        var flapping = phys.Count(p => p.FlapCount24h >= 3);
        var highBw = phys.Count(p => (p.UtilizationPercent ?? 0) >= 80);
        var poe = devices.Sum(d => d.PoeConsumedW ?? 0); var poeBudget = devices.Sum(d => d.PoeBudgetW ?? 0);
        var samples = new List<DeviceSample>();
        foreach (var d in devices) samples.AddRange(await store.GetDeviceSamplesAsync(d.Id, now.AddHours(-hours), now));
        var availability = samples.Count == 0 ? (double?)null : 100.0 * samples.Count(s => s.Reachable) / samples.Count;
        var score = HealthScore.Compute(devices, phys, faults);

        _root.Children.Clear();
        var freshest = devices.Max(d => d.LastSuccessUtc);
        var stale = devices.Where(d => d.Status == DeviceStatus.Online && d.LastSuccessUtc is { } t && (now - t).TotalMinutes > 5).ToList();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.dashboard"), $"{Project.Name} · {Loc.T("freshness")}: {Ui.Ago(freshest)}{(stale.Count > 0 ? $" · {stale.Count} switch(es) with stale data: {string.Join(", ", stale.Select(s => s.Hostname))}" : "")}",
            _site, _vendor, _range, _severity, Ui.Button(Loc.T("refresh"), async () => await RefreshAsync(), "")));

        var kpis = new WrapPanel();
        void K(string key, string value, string tone = "Text", string? sub = null, string? open = null)
        {
            var k = Ui.Kpi(Loc.T(key), value, tone, sub);
            if (open != null) { k.Cursor = System.Windows.Input.Cursors.Hand; k.MouseLeftButtonUp += (_, _) => MainWindow.Instance?.Open(open); }
            kpis.Children.Add(k);
        }
        K("kpi.health", $"{score}", score >= 85 ? "Ok" : score >= 65 ? "Warn" : "Error", "of 100", "faults");
        K("kpi.switches", devices.Count.ToString(), open: "devices");
        K("kpi.online", online.ToString(), "Ok");
        K("kpi.offline", (offline + unreach).ToString(), offline + unreach > 0 ? "Error" : "Ok", $"{offline} offline · {unreach} unreachable", "devices");
        K("kpi.unreachable", monFail.ToString(), monFail > 0 ? "Warn" : "Ok", "credential/SNMP problems", "devices");
        K("kpi.ports", phys.Count.ToString(), open: "ports");
        K("ports.connected", connected.ToString(), "Ok");
        K("ports.disconnected", (phys.Count - connected - disabled).ToString());
        K("ports.available", available.ToString(), "Text", null, "available");
        K("ports.disabled", disabled.ToString());
        K("kpi.cablefaults", cableFaults.ToString(), cableFaults > 0 ? "Error" : "Ok", null, "faults");
        K("kpi.suspected", suspected.ToString(), suspected > 0 ? "Warn" : "Ok", null, "faults");
        K("kpi.errors", errors.ToString(), errors > 0 ? "Warn" : "Ok");
        K("kpi.flapping", flapping.ToString(), flapping > 0 ? "Warn" : "Ok");
        K("kpi.critical", alarms.Count(a => a.Severity == Severity.Critical).ToString(), alarms.Any(a => a.Severity == Severity.Critical) ? "Error" : "Ok", null, "alarms");
        K("kpi.warning", alarms.Count(a => a.Severity is Severity.Major or Severity.Minor or Severity.Warning).ToString(), "Warn", null, "alarms");
        K("kpi.highbw", highBw.ToString(), highBw > 0 ? "Warn" : "Ok");
        K("kpi.poe", $"{poe:0} W", "Text", poeBudget > 0 ? $"of {poeBudget:0} W budget" : "no PoE data", "poe");
        K("kpi.availability", availability is { } av ? $"{av:0.00}%" : "—", availability >= 99.5 ? "Ok" : "Warn", "polls answered");
        _root.Children.Add(kpis);

        // Per manufacturer
        var vendors = new WrapPanel();
        foreach (var v in new[] { Vendor.Huawei, Vendor.Cisco, Vendor.Aruba, Vendor.Netgear })
        {
            var vd = devices.Where(d => d.Vendor == v).ToList(); var vids = vd.Select(d => d.Id).ToHashSet();
            var vp = phys.Where(p => vids.Contains(p.DeviceId)).ToList();
            var body = Ui.Col(
                Ui.Text($"{vd.Count(d => d.Status == DeviceStatus.Online)}/{vd.Count} switches online", 13),
                Ui.Text($"{vp.Count(p => p.OperStatus == OperStatus.Up)}/{vp.Count} ports connected", 13),
                Ui.Text($"{faults.Count(f => f.Vendor == v && f.Severity <= Severity.Major)} critical/major findings", 13, false, faults.Any(f => f.Vendor == v && f.Severity <= Severity.Major) ? "Warn" : "TextMuted"),
                Ui.Text($"{vd.Sum(d => d.PoeConsumedW ?? 0):0} W PoE", 12, false, "TextMuted"));
            vendors.Children.Add(Ui.Card(body, v == Vendor.Netgear ? "NETGEAR" : v.ToString(), 250));
        }
        _root.Children.Add(Ui.Text("Manufacturers", 15, true));
        _root.Children.Add(vendors);

        // Charts
        var charts = new WrapPanel();
        var availChart = new LineChart { Height = 190, Unit = "%", FixedMax = 100 };
        availChart.Series = new[] { new ChartSeries { Name = "Reachable %", BrushKey = "Ok", Points = samples.GroupBy(s => Bucket(s.TimestampUtc, hours)).OrderBy(g => g.Key).Select(g => (g.Key, 100.0 * g.Count(x => x.Reachable) / g.Count())).ToList() } };
        charts.Children.Add(Ui.Card(availChart, "Network availability", 560));

        var traffic = new List<(DateTime, double)>();
        var uplinks = phys.Where(p => p.IsUplink).Take(12).ToList();
        var trafficSamples = new List<PortSample>();
        foreach (var u in uplinks) trafficSamples.AddRange(await store.GetPortSamplesAsync(u.DeviceId, u.IfIndex, now.AddHours(-hours), now));
        var trafficChart = new LineChart { Height = 190, Format = v => CounterMath.FormatBps(v) };
        trafficChart.Series = new[]
        {
            new ChartSeries { Name = "Uplink in", BrushKey = "Accent", Points = trafficSamples.GroupBy(s => Bucket(s.TimestampUtc, hours)).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(x => x.InBps ?? 0))).ToList() },
            new ChartSeries { Name = "Uplink out", BrushKey = "Poe", Points = trafficSamples.GroupBy(s => Bucket(s.TimestampUtc, hours)).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(x => x.OutBps ?? 0))).ToList() },
        };
        charts.Children.Add(Ui.Card(trafficChart, "Network traffic (uplinks, SNMP counters)", 560));

        var util = new BarChart { LabelWidth = 200 };
        util.Items = phys.Where(p => p.UtilizationPercent != null).OrderByDescending(p => p.UtilizationPercent).Take(8)
            .Select(p => new BarItem { Label = $"{snap.ById[p.DeviceId].Hostname} {p.Name}", Value = p.UtilizationPercent!.Value, Max = 100, ValueText = $"{p.UtilizationPercent:0}%", BrushKey = p.UtilizationPercent >= 80 ? "Error" : "Accent" }).ToList();
        charts.Children.Add(Ui.Card(util, "Port utilization (top interfaces)", 560));

        var vendorDonut = new DonutChart();
        vendorDonut.Items = devices.GroupBy(d => d.Vendor).Select(g => new BarItem { Label = g.Key.ToString(), Value = g.Count(), BrushKey = Data.VendorBrush(g.Key) }).ToList();
        charts.Children.Add(Ui.Card(vendorDonut, "Device manufacturer distribution", 360));

        var portDonut = new DonutChart();
        portDonut.Items = assess.GroupBy(x => x.a.VisualState).Select(g => new BarItem { Label = g.Key.ToString(), Value = g.Count(), BrushKey = FrontPanel.StateBrush(g.Key) }).OrderByDescending(i => i.Value).ToList();
        charts.Children.Add(Ui.Card(portDonut, "Port states", 360));

        var faultDonut = new DonutChart();
        faultDonut.Items = faults.Where(f => f.IfIndex != null).GroupBy(f => f.Problem).OrderByDescending(g => g.Count()).Take(6)
            .Select((g, i) => new BarItem { Label = Labels.Problem(g.Key), Value = g.Count(), BrushKey = new[] { "PortFault", "PortSuspected", "PortErrors", "Uplink", "Poe", "PortDisconnected" }[i] }).ToList();
        charts.Children.Add(Ui.Card(faultDonut, "Cable / port fault distribution", 420));

        var health = new BarChart { LabelWidth = 120 };
        health.Items = devices.Where(d => d.CpuPercent != null).Select(d => new BarItem { Label = d.Hostname, Value = d.CpuPercent!.Value, Max = 100, ValueText = $"CPU {d.CpuPercent:0}%{(d.TemperatureC != null ? $" · {d.TemperatureC:0}°C" : "")}", BrushKey = d.CpuPercent >= 80 ? "Error" : "Ok" }).ToList();
        charts.Children.Add(Ui.Card(health, "Device health", 460));

        var poeBars = new BarChart { LabelWidth = 120 };
        poeBars.Items = devices.Where(d => d.PoeBudgetW > 0).Select(d => new BarItem { Label = d.Hostname, Value = d.PoeConsumedW ?? 0, Max = d.PoeBudgetW, ValueText = $"{d.PoeConsumedW:0}/{d.PoeBudgetW:0} W", BrushKey = (d.PoeConsumedW ?? 0) / d.PoeBudgetW!.Value >= 0.9 ? "Error" : "Poe" }).ToList();
        charts.Children.Add(Ui.Card(poeBars, "PoE capacity", 460));

        var history = await store.GetAlarmsAsync(Project.Id, false, now.AddDays(-7));
        var incidents = new BarChart { LabelWidth = 90 };
        incidents.Items = Enumerable.Range(0, 7).Select(i => now.Date.AddDays(-6 + i)).Select(day => new BarItem { Label = day.ToLocalTime().ToString("ddd dd"), Value = history.Count(a => a.FirstSeenUtc.Date == day && a.Severity <= Severity.Minor), BrushKey = "PortSuspected" }).ToList();
        charts.Children.Add(Ui.Card(incidents, "Historical incidents (alarms per day)", 460));

        var growth = new LineChart { Height = 160 };
        var ordered = snap.Devices.OrderBy(d => d.AddedUtc).ToList();
        growth.Series = new[] { new ChartSeries { Name = "Switches", BrushKey = "Accent", Points = ordered.Select((d, i) => (d.AddedUtc, (double)(i + 1))).Append((now, (double)ordered.Count)).ToList() } };
        charts.Children.Add(Ui.Card(growth, "Network growth (registered switches)", 460));
        _root.Children.Add(Ui.Text("Charts", 15, true));
        _root.Children.Add(charts);
    }

    static DateTime Bucket(DateTime t, int hours) => hours <= 24 ? new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute / 15 * 15, 0, DateTimeKind.Utc)
        : hours <= 24 * 7 ? new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, DateTimeKind.Utc) : new DateTime(t.Year, t.Month, t.Day, t.Hour / 6 * 6, 0, 0, DateTimeKind.Utc);
}
