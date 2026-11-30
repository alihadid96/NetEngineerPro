using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Pages;

public sealed class DeviceRow
{
    public required Device Device { get; init; }
    public string Name => Device.ToString();
    public string Sub => $"{(Device.Vendor == Vendor.Netgear ? "NETGEAR" : Device.Vendor.ToString())} · {Device.ManagementIp}";
    public string StatusBrush => Ui.StatusBrush(Device.Status);
    public string Status => Device.Status.ToString();
}

public sealed class PortRow
{
    public required Port Port { get; init; }
    public required PortAssessment A { get; init; }
    public int IfIndex => Port.IfIndex;
    public string Name => Port.Name;
    public string Description => Port.Alias;
    public string State => A.StatusLabel;
    public string StateBrush => FrontPanel.StateBrush(A.VisualState);
    public string Speed => Port.OperStatus == OperStatus.Up ? $"{CounterMath.FormatSpeed(Port.SpeedMbps)} {Port.Duplex}" : "";
    public string Vlan => Port.Mode == SwitchportMode.Trunk ? $"trunk ({Port.NativeVlan})" : Port.AccessVlan?.ToString() ?? "";
    public string Neighbor => Port.NeighborName.Length > 0 ? $"{Port.NeighborName} {Port.NeighborPort}" : Port.EndpointCount > 0 ? $"{Port.EndpointCount} MAC" : "";
    public string Traffic => Port.InBps == null ? "" : $"{CounterMath.FormatBps(Port.InBps)} / {CounterMath.FormatBps(Port.OutBps)}";
    public string Errors => Port.CrcPerMinute is > 0 ? $"{Port.CrcPerMinute:0.#} CRC/min" : "";
    public string Poe => Port.PoeStatus;
    public string Problem => A.Primary.Problem == ProblemType.Healthy ? "" : $"{Labels.Problem(A.Primary.Problem)} ({Labels.Confidence(A.Primary.Confidence)})";
}

/// <summary>Switch Port Monitor: device list, interactive front panel, port details, actions (spec §9, §10, §12).</summary>
public sealed class PortMonitorPage : PageBase
{
    readonly ObservableCollection<DeviceRow> _devices = new();
    readonly ListBox _list = new() { Width = 250 };
    readonly TextBox _filter = new() { Margin = new Thickness(0, 0, 0, 8) };
    readonly StackPanel _header = new();
    readonly FrontPanel _panel = new();
    readonly ContentControl _details = new();
    readonly DataGrid _grid;
    readonly ObservableCollection<PortRow> _rows = new();
    Device? _device;
    Port? _port;
    Data.Snapshot? _snap;
    int? _pendingIfIndex;
    Guid? _pendingDevice;

    public PortMonitorPage()
    {
        _list.ItemsSource = _devices;
        _list.ItemTemplate = DeviceTemplate();
        _list.SetResourceReference(BackgroundProperty, "Surface");
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is DeviceRow r && r.Device.Id != _device?.Id) _ = ShowDeviceAsync(r.Device.Id, null); };
        _filter.TextChanged += (_, _) => CollectionViewSource.GetDefaultView(_devices).Filter = o => _filter.Text.Length == 0 || ((DeviceRow)o).Name.Contains(_filter.Text, StringComparison.OrdinalIgnoreCase) || ((DeviceRow)o).Sub.Contains(_filter.Text, StringComparison.OrdinalIgnoreCase);
        _panel.PortSelected += p => { _port = p; ShowPort(); };
        _panel.MenuFactory = PortMenu;
        _grid = Ui.Grid(_rows, ("ifIndex", "IfIndex", 60), ("Interface", "Name", 170), ("Description", "Description", 170), ("Speed", "Speed", 100), ("VLAN", "Vlan", 90), ("Neighbor / endpoints", "Neighbor", 200), ("In / out", "Traffic", 170), ("Errors", "Errors", 110), ("PoE", "Poe", 120), ("Diagnosis", "Problem", 0));
        _grid.Columns.Insert(2, Ui.StatusColumn("State", "State", "StateBrush", 140));
        _grid.Height = 320;
        _grid.SelectionChanged += (_, _) => { if (_grid.SelectedItem is PortRow r) { _port = r.Port; _panel.SelectByIfIndex(r.IfIndex); ShowPort(); } };
        _grid.ContextMenuOpening += (_, e) => { if (_grid.SelectedItem is PortRow r) _grid.ContextMenu = PortMenu(r.Port); else e.Handled = true; };

        var left = new DockPanel { Margin = new Thickness(16, 16, 8, 16) };
        var fl = Ui.Text("Switches", 15, true); DockPanel.SetDock(fl, Dock.Top); left.Children.Add(fl);
        DockPanel.SetDock(_filter, Dock.Top); left.Children.Add(_filter);
        left.Children.Add(_list);

        var right = new StackPanel();
        right.Children.Add(_header);
        right.Children.Add(Ui.Card(new ScrollViewer { Content = _panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }, "Front panel"));
        right.Children.Add(_details);
        right.Children.Add(Ui.Card(_grid, "All interfaces"));
        var scroll = Ui.Scroll(right);

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(left);
        Grid.SetColumn(scroll, 1); g.Children.Add(scroll);
        Content = g;
    }

    static DataTemplate DeviceTemplate()
    {
        var f = new FrameworkElementFactory(typeof(StackPanel));
        f.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        f.SetValue(MarginProperty, new Thickness(2, 4, 2, 4));
        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.SetValue(WidthProperty, 10.0); dot.SetValue(HeightProperty, 10.0); dot.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding("StatusBrush") { Converter = ResourceBrushConverter.Instance });
        f.AppendChild(dot);
        var col = new FrameworkElementFactory(typeof(StackPanel));
        var t1 = new FrameworkElementFactory(typeof(TextBlock)); t1.SetBinding(TextBlock.TextProperty, new Binding("Name")); t1.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); t1.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var t2 = new FrameworkElementFactory(typeof(TextBlock)); t2.SetBinding(TextBlock.TextProperty, new Binding("Sub")); t2.SetValue(TextBlock.FontSizeProperty, 11.0); t2.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        var t3 = new FrameworkElementFactory(typeof(TextBlock)); t3.SetBinding(TextBlock.TextProperty, new Binding("Status")); t3.SetValue(TextBlock.FontSizeProperty, 11.0); t3.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        col.AppendChild(t1); col.AppendChild(t2); col.AppendChild(t3);
        f.AppendChild(col);
        return new DataTemplate { VisualTree = f };
    }

    protected override async Task LoadAsync()
    {
        _snap = await Data.LoadAsync();
        var selected = _device?.Id;
        _devices.ReplaceWith(_snap.Devices.OrderBy(d => d.Site).ThenBy(d => d.Hostname).Select(d => new DeviceRow { Device = d }));
        var target = _pendingDevice ?? selected ?? _snap.Devices.OrderBy(d => d.Hostname).FirstOrDefault()?.Id;
        _pendingDevice = null;
        if (target != null) await ShowDeviceAsync(target.Value, _pendingIfIndex ?? (target == selected ? _port?.IfIndex : null), reload: false);
    }

    public async Task ShowDeviceAsync(Guid deviceId, int? ifIndex, bool reload = true)
    {
        if (_snap == null) { _pendingDevice = deviceId; _pendingIfIndex = ifIndex; return; }
        if (reload) _snap = await Data.LoadAsync();
        if (!_snap.ById.TryGetValue(deviceId, out var d)) return;
        _device = d;
        _list.SelectedItem = _devices.FirstOrDefault(r => r.Device.Id == deviceId);
        var ports = _snap.Ports.Where(p => p.DeviceId == d.Id).OrderBy(p => p.IfIndex).ToList();
        var views = ports.Select(p => new PortView { Port = p, Assessment = _snap.Of(p) }).ToList();
        BuildHeader(d, views);
        _panel.Show(d, views);
        _rows.ReplaceWith(views.Where(v => v.Port.IsPhysical || v.Port.IfType == 161).Select(v => new PortRow { Port = v.Port, A = v.Assessment }));
        var sel = ifIndex;
        _pendingIfIndex = null;
        _port = sel != null ? ports.FirstOrDefault(p => p.IfIndex == sel) : null;
        if (_port != null) { _panel.SelectByIfIndex(_port.IfIndex); ShowPort(); }
        else _details.Content = Ui.Card(Ui.Muted("Select a port on the front panel or in the table to see its details. Right-click a port for actions."), "Port details");
    }

    void BuildHeader(Device d, List<PortView> views)
    {
        _header.Children.Clear();
        var phys = views.Where(v => v.Port.IsPhysical && v.Port.MediaType != PortMediaType.Management).ToList();
        var diag = Ui.Button(Loc.T("diagnose"), () => { if (_port != null) Diagnose(_port); else Toast.Info("Select a port first."); }, "", accent: true);
        _header.Children.Add(Ui.PageHeader($"{d.Hostname}", $"{(d.Vendor == Vendor.Netgear ? "NETGEAR" : d.Vendor.ToString())} {d.Model} · {d.ManagementIp} · {d.OperatingSystem} {d.FirmwareVersion} · S/N {d.SerialNumber} · {d.Site} {d.Building} {d.Floor} {d.Cabinet}",
            diag,
            Ui.Button(Loc.T("pollnow"), async () => { await AppHost.Get<PollingEngine>().PollAsync(d, Core.Vendors.CollectionScope.Full); await ShowDeviceAsync(d.Id, _port?.IfIndex); Toast.Ok($"{d} polled."); }, ""),
            Ui.Button("SSH", () => SshPage.OpenFor(d), "")));
        var w = new WrapPanel();
        w.Children.Add(Ui.Kpi(Loc.T("status"), d.Status.ToString(), Ui.StatusBrush(d.Status), d.StatusDetail.Length > 60 ? d.StatusDetail[..60] + "…" : d.StatusDetail, 200));
        w.Children.Add(Ui.Kpi(Loc.T("ports.connected"), $"{phys.Count(v => v.Port.OperStatus == OperStatus.Up)}/{phys.Count}", "Ok"));
        w.Children.Add(Ui.Kpi("Faults / suspected", $"{phys.Count(v => v.Assessment.VisualState == PortVisualState.ConfirmedFault)} / {phys.Count(v => v.Assessment.VisualState == PortVisualState.SuspectedFault)}", phys.Any(v => v.Assessment.VisualState is PortVisualState.ConfirmedFault or PortVisualState.SuspectedFault) ? "Error" : "Ok"));
        w.Children.Add(Ui.Kpi(Loc.T("cpu"), d.CpuPercent is { } c ? $"{c:0}%" : "N/A", d.CpuPercent >= 80 ? "Error" : "Text"));
        w.Children.Add(Ui.Kpi(Loc.T("memory"), d.MemoryPercent is { } m ? $"{m:0}%" : "N/A"));
        w.Children.Add(Ui.Kpi(Loc.T("temperature"), d.TemperatureC is { } t ? $"{t:0} °C" : "N/A"));
        w.Children.Add(Ui.Kpi(Loc.T("uptime"), CounterMath.FormatUptime(d.UptimeSeconds)));
        w.Children.Add(Ui.Kpi(Loc.T("lastpoll"), Ui.Ago(d.LastSuccessUtc), d.LastSuccessUtc is { } ls && (DateTime.UtcNow - ls).TotalMinutes > 5 ? "Warn" : "Text"));
        _header.Children.Add(w);
    }

    void ShowPort()
    {
        if (_port == null || _device == null || _snap == null) return;
        var p = _port; var a = _snap.Of(p);
        string NA(object? v, string? unit = null) => v switch { null => "Not Available", string s when s.Length == 0 => "Not Available", _ => unit == null ? v.ToString()! : $"{v}{unit}" };
        var fields = new List<(string, string)>
        {
            ("Interface", $"{p.Name} (ifIndex {p.IfIndex}, port {p.PortNumber}{(p.Unit > 1 ? $", unit {p.Unit}" : "")})"), ("Description", NA(p.Alias)), ("Media", p.MediaType.ToString()),
            ("Administrative status", p.AdminStatus.ToString()), ("Operational status", p.OperStatus.ToString()),
            ("Negotiated speed", p.OperStatus == OperStatus.Up ? CounterMath.FormatSpeed(p.SpeedMbps) : "—"), ("Maximum speed", CounterMath.FormatSpeed(p.MaxSpeedMbps)),
            ("Duplex", p.Duplex == DuplexMode.Unknown ? "Unknown" : p.Duplex.ToString()), ("Auto-negotiation", p.AutoNegotiation?.ToString() ?? "Unknown"), ("MTU", NA(p.Mtu)),
            ("Mode", p.Mode.ToString()), ("Access VLAN", NA(p.AccessVlan)), ("Native VLAN", NA(p.NativeVlan)), ("Allowed VLANs", NA(p.AllowedVlans)), ("Voice VLAN", NA(p.VoiceVlan)),
            ("Neighbor", p.NeighborName.Length > 0 ? $"{p.NeighborProtocol}: {p.NeighborName} / {p.NeighborPort}" : "None"), ("Neighbor platform", NA(p.NeighborPlatform)),
            ("Endpoints (MAC)", p.EndpointCount.ToString()), ("Uplink", p.IsUplink ? $"Yes — {p.UplinkReason}" : "No"),
            ("Input / output", $"{CounterMath.FormatBps(p.InBps)} / {CounterMath.FormatBps(p.OutBps)}"), ("Utilization", p.UtilizationPercent is { } u ? $"{u:0.#}%" : "Not Available"),
            ("Input / output errors", $"{NA(p.InErrors)} / {NA(p.OutErrors)}"), ("CRC/FCS errors", p.CrcErrors == null ? "Not Supported" : $"{p.CrcErrors} total, {(p.CrcPerMinute is { } cr ? $"{cr:0.#}/min" : "rate pending")}"),
            ("Discards in / out", $"{NA(p.InDiscards)} / {NA(p.OutDiscards)}"), ("Broadcast / multicast in", $"{NA(p.InBroadcast)} / {NA(p.InMulticast)}"),
            ("Link changes (24 h)", p.FlapCount24h.ToString()), ("Last link up", p.LastLinkUpUtc?.ToLocalTime().ToString("g") ?? "Unknown"), ("Last link down", p.LastLinkDownUtc?.ToLocalTime().ToString("g") ?? "Unknown"),
            ("Last polled", p.LastPolledUtc?.ToLocalTime().ToString("g") ?? "Never"), ("Ever connected", p.EverConnected ? $"Yes (last {p.LastConnectedUtc?.ToLocalTime():g})" : $"Not since monitoring started"),
            ("PoE", p.PoeCapable == true ? $"{p.PoeStatus} {p.PoeClass} {(p.PoeWatts != null ? $"{p.PoeWatts:0.0} W" : "")}" : "Not Supported / not reported"),
            ("Spanning Tree", NA(p.StpState)), ("Port security", p.PortSecurityViolation ? "VIOLATION" : p.PortSecurityEnabled?.ToString() ?? "Unknown"), ("Err-disabled", p.ErrDisabled ? $"Yes {p.ErrDisabledReason}" : "No / unknown"),
            ("Link aggregation", NA(p.LagName)),
            ("SFP", p.MediaType is PortMediaType.Rj45 ? "—" : $"{NA(p.SfpType)} {p.SfpVendor} {p.SfpPartNumber} {p.SfpSerial}".Trim()),
            ("Optical RX / TX", p.RxPowerDbm == null ? (p.MediaType is PortMediaType.Rj45 ? "—" : "Not Available (run Diagnose Port / Fiber Diagnostics)") : $"{p.RxPowerDbm:0.00} / {p.TxPowerDbm:0.00} dBm (RX low warn {NA(p.RxLowWarnDbm)})"),
            ("Reservation", p.Reserved ? $"{p.ReservedFor} ({p.ReservedBy})" : "—"),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
        var c1 = new StackPanel(); var c2 = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        for (var i = 0; i < fields.Count; i++) (i < (fields.Count + 1) / 2 ? c1 : c2).Children.Add(Ui.Labeled(fields[i].Item1, Ui.Text(fields[i].Item2, 12.5, false, "Text", true), 160));
        grid.Children.Add(c1); Grid.SetColumn(c2, 1); grid.Children.Add(c2);

        var diagPanel = new StackPanel();
        foreach (var d in a.Diagnoses)
        {
            var dp = Ui.Col(Ui.Row(Ui.Badge(d.Severity.ToString(), Ui.SeverityBrush(d.Severity)), Ui.Badge(Labels.Confidence(d.Confidence), "Surface2", "Text"), Ui.Text(Labels.Problem(d.Problem), 14, true)),
                            Ui.Text(d.ProbableCause, 12.5, false, "Text", true));
            foreach (var e in d.Evidence) dp.Children.Add(Ui.Text("• " + e, 12, false, "TextMuted", true));
            foreach (var r in d.Recommendations.Take(4)) dp.Children.Add(Ui.Text("→ " + r, 12, false, "Text", true));
            dp.Margin = new Thickness(0, 0, 0, 10);
            diagPanel.Children.Add(dp);
        }
        diagPanel.Children.Add(Ui.Muted("Passive assessment from monitoring data. Use Diagnose Port for the full 14-step workflow with CLI evidence and (if supported and confirmed) a cable test."));

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Details", Content = grid });
        tabs.Items.Add(new TabItem { Header = "Assessment", Content = diagPanel });
        var history = new TabItem { Header = "History" };
        history.Content = Ui.Muted("Loading…");
        _ = LoadHistoryAsync(history, p);
        tabs.Items.Add(history);
        var endpoints = new TabItem { Header = "Connected devices" };
        _ = LoadEndpointsAsync(endpoints, p);
        tabs.Items.Add(endpoints);
        var tests = new TabItem { Header = "Cable tests" };
        _ = LoadTestsAsync(tests, p);
        tabs.Items.Add(tests);

        var title = $"Port {p.Name} — {a.StatusLabel}";
        _details.Content = Ui.Card(Ui.Col(
            Ui.Row(Ui.Button(Loc.T("diagnose"), () => Diagnose(p), "", accent: true), Ui.Button("Export", () => ExportPort(p), ""), Ui.Button(Loc.T("locate") + "…", () => MainWindow.Instance?.Open("locator"), "")),
            tabs), title);
    }

    async Task LoadHistoryAsync(TabItem tab, Port p)
    {
        var now = DateTime.UtcNow;
        var samples = await AppHost.Store.GetPortSamplesAsync(p.DeviceId, p.IfIndex, now.AddDays(-7), now);
        var events = await AppHost.Store.GetPortEventsAsync(p.DeviceId, p.IfIndex, now.AddDays(-30));
        var chart = new LineChart { Height = 170, Format = v => CounterMath.FormatBps(v) };
        chart.Series = new[]
        {
            new ChartSeries { Name = "In", BrushKey = "Accent", Points = samples.Where(s => s.InBps != null).Select(s => (s.TimestampUtc, s.InBps!.Value)).ToList() },
            new ChartSeries { Name = "Out", BrushKey = "Poe", Points = samples.Where(s => s.OutBps != null).Select(s => (s.TimestampUtc, s.OutBps!.Value)).ToList() },
        };
        var s = new StackPanel();
        s.Children.Add(Ui.Text("Traffic (7 days)", 13, true));
        s.Children.Add(chart);
        if (samples.Any(x => x.CrcPerMinute > 0))
        {
            var crc = new LineChart { Height = 120 };
            crc.Series = new[] { new ChartSeries { Name = "CRC/min", BrushKey = "Warn", Points = samples.Where(x => x.CrcPerMinute != null).Select(x => (x.TimestampUtc, x.CrcPerMinute!.Value)).ToList() } };
            s.Children.Add(Ui.Text("CRC errors per minute", 13, true)); s.Children.Add(crc);
        }
        s.Children.Add(Ui.Text("Events (30 days)", 13, true));
        foreach (var e in events.OrderByDescending(e => e.TimestampUtc).Take(40)) s.Children.Add(Ui.Text($"{e.TimestampUtc.ToLocalTime():g}  {e.Event}  {e.Detail}", 12));
        if (events.Count == 0) s.Children.Add(Ui.Muted("No recorded events."));
        tab.Content = s;
    }

    async Task LoadEndpointsAsync(TabItem tab, Port p)
    {
        var macs = (await AppHost.Store.GetMacEntriesAsync(Project!.Id, includeHistory: true)).Where(m => m.DeviceId == p.DeviceId && m.IfIndex == p.IfIndex).OrderByDescending(m => m.LastSeenUtc).ToList();
        var rows = macs.Select(m => new { m.Mac, m.IpAddress, m.Hostname, m.Manufacturer, Vlan = m.Vlan?.ToString() ?? "", State = m.Current ? "Current" : "History", First = m.FirstSeenUtc.ToLocalTime().ToString("g"), Last = m.LastSeenUtc.ToLocalTime().ToString("g") }).ToList();
        var g = Ui.Grid(rows, ("MAC", "Mac", 140), ("IP", "IpAddress", 120), ("Hostname", "Hostname", 140), ("Manufacturer", "Manufacturer", 140), ("VLAN", "Vlan", 60), ("State", "State", 80), ("First seen", "First", 140), ("Last seen", "Last", 0));
        g.MaxHeight = 260;
        tab.Content = rows.Count == 0 ? Ui.Muted(p.IsUplink ? "Uplink port: endpoints behind it belong to other switches." : "No MAC address has been learned on this port.") : g;
    }

    async Task LoadTestsAsync(TabItem tab, Port p)
    {
        var tests = await AppHost.Store.GetCableTestsAsync(p.DeviceId, p.IfIndex, 20);
        var s = new StackPanel();
        foreach (var t in tests)
            s.Children.Add(Ui.Text($"{t.TimestampUtc.ToLocalTime():g} · {t.Method} · {(t.Completed ? string.Join(", ", t.Pairs.Select(x => $"{x.Pair} {x.Status}{(x.FaultDistanceMeters is { } f ? $" @{f:0} m" : x.LengthMeters is { } l ? $" {l:0} m" : "")}")) : "incomplete: " + t.Error)}{(t.Origin == DataOrigin.Simulated ? " [simulated]" : "")}", 12.5, false, "Text", true));
        if (tests.Count == 0) s.Children.Add(Ui.Muted("No cable test has been run on this port. Cable tests run only from Diagnose Port, after confirmation."));
        tab.Content = s;
    }

    ContextMenu PortMenu(Port p)
    {
        var m = new ContextMenu();
        void Item(string text, Action a, bool enabled = true) { var i = new MenuItem { Header = text, IsEnabled = enabled }; i.Click += (_, _) => a(); m.Items.Add(i); }
        var d = _device!;
        var adapter = AppHost.Get<Core.Services.IDeviceConnector>().AdapterFor(d);
        Item("View port details", () => { _port = p; ShowPort(); });
        Item(Loc.T("diagnose"), () => Diagnose(p));
        Item("View cable test results", () => { _port = p; ShowPort(); });
        Item("View connected devices", () => { _port = p; ShowPort(); });
        Item("View VLAN configuration", () => MessageBox.Show(p.Mode == SwitchportMode.Trunk ? $"Trunk\nNative VLAN {p.NativeVlan}\nAllowed {p.AllowedVlans}" : $"Mode {p.Mode}\nAccess VLAN {p.AccessVlan}\nVoice VLAN {p.VoiceVlan?.ToString() ?? "—"}", p.Name));
        Item("View port history / traffic statistics", () => { _port = p; ShowPort(); });
        Item("Export port information", () => ExportPort(p));
        m.Items.Add(new Separator());
        Item(p.Reserved ? "Release reservation" : "Reserve port…", async () => await ReserveAsync(p));
        Item("Edit port description…", () =>
        {
            var text = Prompt.Show("Port description", $"New description for {p.Name}:", p.Alias);
            if (text != null) ChangeDialog.Run(d, p, adapter?.PlanPortDescription(d, p, text), async () => await ShowDeviceAsync(d.Id, p.IfIndex));
        }, adapter != null);
        Item(p.AdminStatus == AdminStatus.Down ? "Enable port…" : "Disable port…", () => ChangeDialog.Run(d, p, adapter?.PlanPortAdminState(d, p, p.AdminStatus == AdminStatus.Down), async () => await ShowDeviceAsync(d.Id, p.IfIndex)), adapter != null);
        Item("Restart PoE…", () => ChangeDialog.Run(d, p, adapter?.PlanPoeRestart(d, p), async () => await ShowDeviceAsync(d.Id, p.IfIndex)), p.PoeCapable == true && adapter?.PlanPoeRestart(d, p) != null);
        Item("Open SSH session", () => SshPage.OpenFor(d));
        return m;
    }

    async Task ReserveAsync(Port p)
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
        if (p.Reserved) { p.Reserved = false; p.ReservedFor = ""; p.ReservedBy = ""; }
        else
        {
            var why = Prompt.Show("Reserve port", $"Intended use for {p.Name}:", "");
            if (string.IsNullOrWhiteSpace(why)) return;
            p.Reserved = true; p.ReservedFor = why; p.ReservedBy = AppHost.User.Account; p.ReservedUtc = DateTime.UtcNow;
        }
        await AppHost.Store.UpdatePortAsync(p);
        await ShowDeviceAsync(p.DeviceId, p.IfIndex);
    }

    void Diagnose(Port p)
    {
        if (_device == null) return;
        var w = new DiagnoseWindow(_device, p) { Owner = Window.GetWindow(this) };
        w.Closed += async (_, _) => await ShowDeviceAsync(_device.Id, p.IfIndex);
        w.Show();
    }

    void ExportPort(Port p)
    {
        var a = _snap!.Of(p);
        var rep = new DiagnosticReport { Device = _device!, Port = p, Assessment = a, Origin = _device!.Origin, User = AppHost.User.Account };
        ExportDialog.Export(ReportBuilder.PortReport(rep, Project!), $"port-{_device.Hostname}-{p.Name.Replace('/', '-')}");
    }
}
