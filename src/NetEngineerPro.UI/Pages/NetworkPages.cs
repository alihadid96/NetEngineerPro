using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Reporting;
using NetEngineerPro.Topology;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Pages;

/// <summary>Automatic network topology with drag-and-drop, zoom/pan, confirmed vs inferred links and PNG/SVG export (spec §16).</summary>
public sealed class TopologyPage : PageBase
{
    readonly Canvas _canvas = new() { Width = 1600, Height = 900 };
    readonly ScaleTransform _zoom = new(1, 1);
    readonly CheckBox _endpoints = new() { Content = "Show endpoints" };
    readonly ComboBox _site = new() { Width = 160 };
    TopologyGraph? _graph;
    readonly Dictionary<string, Border> _nodes = new();
    ScrollViewer _scroll = null!;
    bool _fitted;

    public TopologyPage()
    {
        _canvas.LayoutTransform = _zoom;
        _canvas.SetResourceReference(Panel.BackgroundProperty, "Surface");
        _endpoints.Checked += async (_, _) => await RefreshAsync(); _endpoints.Unchecked += async (_, _) => await RefreshAsync();
        _site.SelectionChanged += async (_, _) => { if (IsLoaded) await RefreshAsync(); };
        var scroll = _scroll = new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control) { var f = e.Delta > 0 ? 1.1 : 0.9; _zoom.ScaleX = _zoom.ScaleY = Math.Clamp(_zoom.ScaleX * f, 0.3, 3); e.Handled = true; } };
        var legend = Ui.Row(Line("Ok", false), Ui.Text("Healthy  ", 12), Line("Error", false), Ui.Text("Failed  ", 12), Line("Warn", false), Ui.Text("Congested/warning  ", 12), Line("TextMuted", true), Ui.Text("Redundant (STP blocked)  ", 12), Line("Accent", true), Ui.Text("Inferred / unverified", 12));
        Content = new DockPanel
        {
            Margin = new Thickness(20, 16, 12, 16),
            Children =
            {
                Top(Ui.PageHeader(Loc.T("nav.topology"), "Built from LLDP/CDP (confirmed links, solid) and MAC tables (inferred, dashed). Only Huawei, Cisco, Aruba and NETGEAR switches are managed; other devices appear as discovered neighbors. Drag nodes; Ctrl+wheel to zoom; click a switch to open its ports.",
                    _site, _endpoints, Ui.Button("Auto layout", async () => { await AppHost.Store.SetSettingAsync($"topology-layout:{Project!.Id}", ""); await RefreshAsync(); }, ""),
                    Ui.Button("Save layout", async () => { if (_graph != null) { await AppHost.Get<TopologyBuilder>().SaveLayoutAsync(Project!.Id, _graph); Toast.Ok("Layout saved."); } }, ""),
                    Ui.Button("Fit", () => _zoom.ScaleX = _zoom.ScaleY = 0.75, ""),
                    Ui.Button("Export PNG", ExportPng, ""), Ui.Button("Export SVG", ExportSvg, ""))),
                Top(legend),
                scroll,
            },
        };
    }

    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }
    static UIElement Line(string brush, bool dashed) { var l = new Line { X1 = 0, X2 = 24, Y1 = 8, Y2 = 8, StrokeThickness = 3, Margin = new Thickness(0, 0, 4, 0) }; l.SetResourceReference(Shape.StrokeProperty, brush); if (dashed) l.StrokeDashArray = new DoubleCollection { 3, 2 }; return l; }

    protected override async Task LoadAsync()
    {
        var devices = await AppHost.Store.GetDevicesAsync(Project!.Id);
        if (_site.ItemsSource == null) { _site.ItemsSource = new[] { "All sites" }.Concat(devices.Select(d => d.Site).Where(s => s.Length > 0).Distinct()).ToList(); _site.SelectedIndex = 0; }
        var builder = AppHost.Get<TopologyBuilder>();
        _graph = await builder.BuildAsync(Project.Id, _endpoints.IsChecked == true, _site.SelectedIndex > 0 ? _site.SelectedItem as string : null);
        _canvas.Width = Math.Max(1400, _graph.Nodes.GroupBy(n => n.Layer).Select(g => g.Count()).DefaultIfEmpty(1).Max() * 130 + 200);
        TopologyBuilder.Layout(_graph, _canvas.Width, await builder.LoadLayoutAsync(Project.Id));
        _canvas.Height = Math.Max(700, _graph.Nodes.Select(n => n.Y).DefaultIfEmpty(0).Max() + 140);
        Draw();
        if (!_fitted) { _fitted = true; _ = Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded); }
    }

    /// <summary>Scales the drawing so the whole topology fits the visible area.</summary>
    void Fit()
    {
        if (_graph == null || _graph.Nodes.Count == 0 || _scroll.ViewportWidth <= 0) return;
        var w = _graph.Nodes.Max(n => n.X) + 120; var h = _graph.Nodes.Max(n => n.Y) + 60;
        var s = Math.Clamp(Math.Min(_scroll.ViewportWidth / w, _scroll.ViewportHeight / h), 0.3, 1.0);
        _zoom.ScaleX = _zoom.ScaleY = s;
        _scroll.ScrollToHome();
    }

    void Draw()
    {
        _canvas.Children.Clear(); _nodes.Clear();
        if (_graph == null) return;
        foreach (var e in _graph.Edges)
        {
            var a = _graph.Node(e.From); var b = _graph.Node(e.To);
            if (a == null || b == null) continue;
            var line = new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, StrokeThickness = e.SpeedMbps >= 10000 ? 4 : 2.5, Tag = e };
            line.SetResourceReference(Shape.StrokeProperty, e.State switch { LinkState.Failed => "Error", LinkState.Congested or LinkState.Warning => "Warn", LinkState.Redundant => "TextMuted", LinkState.Unverified => "Accent", _ => e.Confirmed ? "Ok" : "Accent" });
            if (!e.Confirmed || e.State == LinkState.Redundant) line.StrokeDashArray = new DoubleCollection { 4, 3 };
            line.ToolTip = $"{a.Name} {e.FromPort} ↔ {b.Name} {e.ToPort}\n{e.State} · {(e.Confirmed ? "confirmed" : "inferred")} ({e.Source})\nSpeed {CounterMath.FormatSpeed(e.SpeedMbps)}{(e.Utilization != null ? $" · {e.Utilization:0}% used" : "")}\n{e.Vlans}{(e.Lag.Length > 0 ? $"\nLAG {e.Lag}" : "")}";
            _canvas.Children.Add(line);
        }
        foreach (var n in _graph.Nodes)
        {
            var b = new Border { CornerRadius = new CornerRadius(n.Managed ? 6 : 14), Padding = new Thickness(8, 4, 8, 4), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Tag = n };
            b.SetResourceReference(Border.BackgroundProperty, n.Managed ? "Surface2" : "Surface");
            b.SetResourceReference(Border.BorderBrushProperty, n.Managed ? n.Status == DeviceStatus.Online ? "Ok" : n.Status is DeviceStatus.Offline or DeviceStatus.Unreachable ? "Error" : "Warn" : "BorderC");
            b.Child = Ui.Col(Ui.Row(Ui.Icon(Glyph(n.Kind), 14), Ui.Text(" " + n.Name, 12, n.Managed)), Ui.Text(n.Managed ? $"{n.Vendor} · {n.Address}" : n.Kind.ToString(), 10, false, "TextMuted"));
            ((StackPanel)((StackPanel)b.Child).Children[0]).Margin = new Thickness(0);
            b.ToolTip = n.Detail;
            Place(b, n);
            Drag(b, n);
            _canvas.Children.Add(b);
            _nodes[n.Id] = b;
        }
    }

    static string Glyph(NodeKind k) => k switch
    {
        NodeKind.CoreSwitch or NodeKind.DistributionSwitch or NodeKind.AccessSwitch or NodeKind.Switch => "", NodeKind.Router => "", NodeKind.Firewall => "",
        NodeKind.AccessPoint => "", NodeKind.Phone => "", NodeKind.Camera => "", NodeKind.Printer => "", NodeKind.Server => "", NodeKind.Computer => "", _ => "",
    };

    void Place(FrameworkElement b, TopoNode n)
    {
        b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(b, n.X - b.DesiredSize.Width / 2); Canvas.SetTop(b, n.Y - b.DesiredSize.Height / 2);
    }

    void Drag(Border b, TopoNode n)
    {
        Point? start = null; var moved = false;
        b.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(_canvas); moved = false; b.CaptureMouse(); e.Handled = true; };
        b.MouseMove += (_, e) =>
        {
            if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_canvas);
            if ((p - start.Value).Length < 3 && !moved) return;
            moved = true; n.X = p.X; n.Y = p.Y; Place(b, n);
            foreach (var l in _canvas.Children.OfType<Line>())
                if (l.Tag is TopoEdge te) { if (te.From == n.Id) { l.X1 = n.X; l.Y1 = n.Y; } if (te.To == n.Id) { l.X2 = n.X; l.Y2 = n.Y; } }
        };
        b.MouseLeftButtonUp += (_, _) => { b.ReleaseMouseCapture(); if (!moved && n.DeviceId is { } id) MainWindow.Instance?.OpenPort(id, null); start = null; };
    }

    void ExportPng()
    {
        var dlg = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = "topology.png" };
        if (dlg.ShowDialog() != true) return;
        SaveCanvasPng(_canvas, dlg.FileName);
        Toast.Ok($"Saved {dlg.FileName}");
    }

    public static void SaveCanvasPng(FrameworkElement el, string path)
    {
        var rtb = new RenderTargetBitmap((int)Math.Max(1, el.ActualWidth), (int)Math.Max(1, el.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    void ExportSvg()
    {
        if (_graph == null) return;
        var dlg = new SaveFileDialog { Filter = "SVG drawing (*.svg)|*.svg", FileName = "topology.svg" };
        if (dlg.ShowDialog() != true) return;
        var sb = new System.Text.StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{_canvas.Width:0}\" height=\"{_canvas.Height:0}\" font-family=\"Segoe UI\" font-size=\"11\">");
        foreach (var e in _graph.Edges)
        {
            var a = _graph.Node(e.From); var b = _graph.Node(e.To); if (a == null || b == null) continue;
            var color = e.State switch { LinkState.Failed => "#d93025", LinkState.Congested or LinkState.Warning => "#f28c28", LinkState.Redundant => "#999", _ => e.Confirmed ? "#22a447" : "#1a73e8" };
            sb.Append($"<line x1=\"{a.X:0}\" y1=\"{a.Y:0}\" x2=\"{b.X:0}\" y2=\"{b.Y:0}\" stroke=\"{color}\" stroke-width=\"2.5\"{(e.Confirmed && e.State != LinkState.Redundant ? "" : " stroke-dasharray=\"4,3\"")}/>");
        }
        foreach (var n in _graph.Nodes) sb.Append($"<rect x=\"{n.X - 60:0}\" y=\"{n.Y - 14:0}\" width=\"120\" height=\"28\" rx=\"6\" fill=\"#eef2f7\" stroke=\"#555\"/><text x=\"{n.X:0}\" y=\"{n.Y + 4:0}\" text-anchor=\"middle\">{System.Net.WebUtility.HtmlEncode(n.Name)}</text>");
        sb.Append("</svg>");
        File.WriteAllText(dlg.FileName, sb.ToString());
        Toast.Ok($"Saved {dlg.FileName}");
    }
}

/// <summary>Network Path Finder (spec §17).</summary>
public sealed class PathFinderPage : PageBase
{
    readonly TextBox _a = new() { Width = 220 }, _b = new() { Width = 220 };
    readonly StackPanel _out = new();
    public PathFinderPage()
    {
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.path"), "Select two endpoints (IP, MAC or hostname). The probable Layer-2 path is computed from topology and forwarding tables; it is not presented as a guaranteed packet path."),
            Ui.Card(Ui.Row(Ui.Text("Source ", 13), _a, Ui.Text("  Destination ", 13), _b, Ui.Button("Find path", async () => await FindAsync(), "", accent: true))), _out));
    }
    protected override Task LoadAsync() => Task.CompletedTask;

    async Task FindAsync()
    {
        _out.Children.Clear();
        var r = await AppHost.Get<PathFinder>().FindAsync(Project!.Id, _a.Text.Trim(), _b.Text.Trim());
        var s = new StackPanel();
        s.Children.Add(Ui.Text(r.Complete ? "Probable path" : "Path incomplete", 15, true, r.Complete ? "Ok" : "Warn"));
        s.Children.Add(Ui.Muted(r.Disclaimer));
        var flow = new WrapPanel { Margin = new Thickness(0, 10, 0, 10) };
        foreach (var h in r.Hops)
        {
            var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 6) };
            card.SetResourceReference(Border.BackgroundProperty, h.Node.Managed ? "Surface2" : "Surface"); card.SetResourceReference(Border.BorderBrushProperty, "BorderC");
            card.Child = Ui.Col(Ui.Text(h.Node.Name, 13, true), Ui.Text(h.Node.Managed ? $"{h.Node.Kind} · {h.Node.Vendor}" : h.Node.Detail, 11, false, "TextMuted"), Ui.Text($"{(h.InPort.Length > 0 ? "in " + h.InPort : "")} {(h.OutPort.Length > 0 ? "out " + h.OutPort : "")}", 11));
            flow.Children.Add(card);
            if (h != r.Hops.Last()) flow.Children.Add(Ui.Text(" → ", 18, true, h.Via?.State is LinkState.Congested ? "Warn" : "TextMuted"));
        }
        s.Children.Add(flow);
        foreach (var m in r.Missing) s.Children.Add(Ui.Text("Missing information: " + m, 12.5, false, "Warn", true));
        foreach (var x in r.RiskPoints) s.Children.Add(Ui.Text("Possible point of failure: " + x, 12.5, false, "Error", true));
        _out.Children.Add(Ui.Card(s));
    }
}

/// <summary>VLAN view and consistency checks (spec §18) — VLAN changes are planned for Phase 3.</summary>
public sealed class VlanPage : PageBase
{
    readonly StackPanel _root = new();
    public VlanPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.vlan"), "VLANs, access/trunk assignments and consistency checks collected from Q-BRIDGE-MIB / CISCO-VTP-MIB.", Ui.Badge(Loc.T("partial") + ": VLAN create/rename/assign operations are planned (Phase 3)", "Warn"),
            Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.VlanAssignments, user: AppHost.User.Account), "vlans"), "")));
        var vlansByDevice = new Dictionary<Guid, List<Vlan>>();
        foreach (var d in snap.Devices) vlansByDevice[d.Id] = await AppHost.Store.GetVlansAsync(d.Id);
        var all = vlansByDevice.SelectMany(kv => kv.Value.Select(v => v.VlanId)).Distinct().OrderBy(v => v).ToList();
        var matrix = new DataGrid { Height = 260, AutoGenerateColumns = false };
        var rows = all.Select(v => new { Vlan = v, Name = vlansByDevice.Values.SelectMany(x => x).FirstOrDefault(x => x.VlanId == v)?.Name ?? "", Present = string.Join(", ", snap.Devices.Where(d => vlansByDevice[d.Id].Any(x => x.VlanId == v)).Select(d => d.Hostname)), AccessPorts = snap.Physical.Count(p => p.AccessVlan == v && p.Mode == SwitchportMode.Access), Trunks = snap.Physical.Count(p => p.Mode == SwitchportMode.Trunk && VlanList.Expand(p.AllowedVlans).Contains(v)) }).ToList();
        matrix.ItemsSource = rows;
        foreach (var (h, p, w) in new[] { ("VLAN", "Vlan", 60.0), ("Name", "Name", 160.0), ("Access ports", "AccessPorts", 90.0), ("Trunks carrying", "Trunks", 110.0), ("Defined on", "Present", 600.0) })
            matrix.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(p), Width = w });
        _root.Children.Add(Ui.Card(matrix, "VLAN distribution across switches"));
        var issues = new List<string>();
        foreach (var p in snap.Physical.Where(p => p.Mode == SwitchportMode.Access && p.AccessVlan is { } av && vlansByDevice[p.DeviceId].Count > 0 && vlansByDevice[p.DeviceId].All(v => v.VlanId != av)))
            issues.Add($"{snap.ById[p.DeviceId]} {p.Name}: access VLAN {p.AccessVlan} does not exist on the switch.");
        foreach (var p in snap.Physical.Where(p => p.Mode == SwitchportMode.Trunk && p.NeighborName.Length > 0))
        {
            var rd = snap.Devices.FirstOrDefault(d => d.Hostname.Equals(p.NeighborName, StringComparison.OrdinalIgnoreCase));
            var rp = rd == null ? null : snap.Ports.FirstOrDefault(x => x.DeviceId == rd.Id && x.Name == p.NeighborPort);
            if (rp is { Mode: SwitchportMode.Trunk } && rp.NativeVlan != p.NativeVlan && p.DeviceId.CompareTo(rd!.Id) < 0) issues.Add($"Native VLAN mismatch: {snap.ById[p.DeviceId]} {p.Name} ({p.NativeVlan}) ↔ {rd} {rp.Name} ({rp.NativeVlan}).");
            if (rp is { Mode: SwitchportMode.Trunk } && p.DeviceId.CompareTo(rd!.Id) < 0)
            {
                var a = VlanList.Expand(p.AllowedVlans); var b = VlanList.Expand(rp.AllowedVlans);
                if (a.Count > 0 && b.Count > 0 && !a.SetEquals(b)) issues.Add($"Trunk allowed-VLAN difference: {snap.ById[p.DeviceId]} {p.Name} [{p.AllowedVlans}] vs {rd} {rp.Name} [{rp.AllowedVlans}].");
            }
        }
        foreach (var v in all.Where(v => v != 1 && snap.Physical.All(p => p.AccessVlan != v) && snap.Physical.All(p => !VlanList.Expand(p.AllowedVlans).Contains(v)))) issues.Add($"VLAN {v} is defined but not assigned to any port (potentially unused).");
        _root.Children.Add(Ui.Card(issues.Count == 0 ? Ui.Muted("No VLAN inconsistencies detected.") : Ui.Col(issues.Select(i => (UIElement)Ui.Text("• " + i, 12.5, false, "Warn", true)).ToArray()), "Consistency checks"));
    }
}

/// <summary>Spanning Tree port states (spec §19) — root bridge/topology-change history planned.</summary>
public sealed class StpPage : PageBase
{
    readonly StackPanel _root = new();
    public StpPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.stp"), "Per-port STP states from BRIDGE-MIB (dot1dStpPortState). NetEngineer Pro never changes Spanning Tree configuration.", Ui.Badge(Loc.T("partial") + ": root bridge, priorities and topology-change history are planned", "Warn")));
        var rows = snap.Physical.Where(p => p.StpState.Length > 0 && p.OperStatus == OperStatus.Up).OrderBy(p => p.StpState == "Forwarding").ThenBy(p => snap.ById[p.DeviceId].Hostname)
            .Select(p => new { Switch = snap.ById[p.DeviceId].Hostname, Port = p.Name, State = p.StpState, Uplink = p.IsUplink ? "Yes" : "", Neighbor = p.NeighborName }).ToList();
        var g = Ui.Grid(rows, ("Switch", "Switch", 150), ("Port", "Port", 180), ("STP state", "State", 120), ("Uplink", "Uplink", 70), ("Neighbor", "Neighbor", 0)); g.Height = 460;
        _root.Children.Add(Ui.Card(Ui.Col(Ui.Text($"{rows.Count(r => r.State is "Blocking" or "Discarding")} blocking port(s) — expected on redundant links; unexpected on access ports.", 13), g)));
    }
}

/// <summary>Link aggregation interfaces (spec §20) — member mapping planned.</summary>
public sealed class LagPage : PageBase
{
    readonly StackPanel _root = new();
    public LagPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.lag"), "Aggregate interfaces (Eth-Trunk, Port-channel, LAG, Trk) from IF-MIB (ifType ieee8023adLag).", Ui.Badge(Loc.T("partial") + ": member/LACP partner details via IEEE8023-LAG-MIB are planned", "Warn")));
        var rows = snap.Ports.Where(p => p.IfType == 161).Select(p => new { Switch = snap.ById[p.DeviceId].Hostname, Lag = p.Name, Status = $"{p.AdminStatus}/{p.OperStatus}", Speed = CounterMath.FormatSpeed(p.SpeedMbps), Utilization = p.UtilizationPercent is { } u ? $"{u:0}%" : "", Description = p.Alias }).ToList();
        _root.Children.Add(Ui.Card(rows.Count == 0 ? Ui.Muted("No link aggregation interfaces were reported by the monitored switches.") : Ui.Grid(rows, ("Switch", "Switch", 150), ("Aggregate", "Lag", 160), ("Status", "Status", 120), ("Effective speed", "Speed", 110), ("Utilization", "Utilization", 90), ("Description", "Description", 0))));
    }
}

/// <summary>Performance monitoring with time ranges (spec §23).</summary>
public sealed class PerformancePage : PageBase
{
    readonly ComboBox _device = new() { Width = 200, DisplayMemberPath = "Hostname" };
    readonly ComboBox _port = new() { Width = 220, DisplayMemberPath = "Name" };
    readonly ComboBox _range = new() { Width = 130, ItemsSource = new[] { "Last 5 minutes", "Last hour", "Last 24 hours", "Last 7 days", "Last 30 days", "Last 90 days" }, SelectedIndex = 2 };
    readonly StackPanel _charts = new();
    public PerformancePage()
    {
        _device.SelectionChanged += async (_, _) => { if (_device.SelectedItem is Device d) { _port.ItemsSource = (await AppHost.Store.GetPortsAsync(d.Id)).Where(p => p.IsPhysical || p.IfType == 161).ToList(); _port.SelectedIndex = 0; await DrawAsync(); } };
        _port.SelectionChanged += async (_, _) => await DrawAsync();
        _range.SelectionChanged += async (_, _) => await DrawAsync();
        Content = Ui.Scroll(Ui.Col(Ui.PageHeader(Loc.T("nav.performance"), "Rates are computed from counter differences and timestamps; counter resets, 32-bit wraparound and device restarts are detected and the affected interval is discarded.", _device, _port, _range), _charts));
    }

    protected override async Task LoadAsync()
    {
        var devices = await AppHost.Store.GetDevicesAsync(Project!.Id);
        _device.ItemsSource = devices;
        if (_device.SelectedIndex < 0 && devices.Count > 0) _device.SelectedIndex = 0; else await DrawAsync();
    }

    async Task DrawAsync()
    {
        if (_device.SelectedItem is not Device d) return;
        var now = DateTime.UtcNow;
        var from = now - (_range.SelectedIndex switch { 0 => TimeSpan.FromMinutes(5), 1 => TimeSpan.FromHours(1), 2 => TimeSpan.FromHours(24), 3 => TimeSpan.FromDays(7), 4 => TimeSpan.FromDays(30), _ => TimeSpan.FromDays(90) });
        var ds = await AppHost.Store.GetDeviceSamplesAsync(d.Id, from, now);
        _charts.Children.Clear();
        var health = new LineChart { Height = 200, Unit = "" };
        health.Series = new[]
        {
            new ChartSeries { Name = "CPU %", BrushKey = "Accent", Points = ds.Where(s => s.CpuPercent != null).Select(s => (s.TimestampUtc, s.CpuPercent!.Value)).ToList() },
            new ChartSeries { Name = "Memory %", BrushKey = "Poe", Points = ds.Where(s => s.MemoryPercent != null).Select(s => (s.TimestampUtc, s.MemoryPercent!.Value)).ToList() },
            new ChartSeries { Name = "Temperature °C", BrushKey = "Warn", Points = ds.Where(s => s.TemperatureC != null).Select(s => (s.TimestampUtc, s.TemperatureC!.Value)).ToList() },
        };
        var lat = new LineChart { Height = 150, Unit = " ms" };
        lat.Series = new[] { new ChartSeries { Name = "Poll response time", BrushKey = "Ok", Points = ds.Where(s => s.ResponseMs != null).Select(s => (s.TimestampUtc, s.ResponseMs!.Value)).ToList() } };
        var wrap = new WrapPanel();
        wrap.Children.Add(Ui.Card(health, $"{d.Hostname} — CPU, memory, temperature", 640));
        wrap.Children.Add(Ui.Card(lat, "Management response time", 520));
        if (_port.SelectedItem is Port p)
        {
            var ps = await AppHost.Store.GetPortSamplesAsync(d.Id, p.IfIndex, from, now);
            var t = new LineChart { Height = 200, Format = v => CounterMath.FormatBps(v) };
            t.Series = new[] { new ChartSeries { Name = "In", BrushKey = "Accent", Points = ps.Where(s => s.InBps != null).Select(s => (s.TimestampUtc, s.InBps!.Value)).ToList() }, new ChartSeries { Name = "Out", BrushKey = "Poe", Points = ps.Where(s => s.OutBps != null).Select(s => (s.TimestampUtc, s.OutBps!.Value)).ToList() } };
            wrap.Children.Add(Ui.Card(t, $"{p.Name} bandwidth", 640));
            var e = new LineChart { Height = 150 };
            e.Series = new[] { new ChartSeries { Name = "CRC/min", BrushKey = "Error", Points = ps.Where(s => s.CrcPerMinute != null).Select(s => (s.TimestampUtc, s.CrcPerMinute!.Value)).ToList() }, new ChartSeries { Name = "Input errors/min", BrushKey = "Warn", Points = ps.Where(s => s.ErrorsPerMinute != null).Select(s => (s.TimestampUtc, s.ErrorsPerMinute!.Value)).ToList() } };
            wrap.Children.Add(Ui.Card(e, $"{p.Name} errors", 520));
            if (ps.Any(s => s.RxPowerDbm != null))
            {
                var o = new LineChart { Height = 150, Unit = " dBm" };
                o.Series = new[] { new ChartSeries { Name = "RX power", BrushKey = "Uplink", Points = ps.Where(s => s.RxPowerDbm != null).Select(s => (s.TimestampUtc, s.RxPowerDbm!.Value)).ToList() } };
                wrap.Children.Add(Ui.Card(o, $"{p.Name} optical RX power", 520));
            }
        }
        _charts.Children.Add(wrap);
    }
}

/// <summary>Traffic analysis from interface counters (spec §24) — flow telemetry collector planned.</summary>
public sealed class TrafficPage : PageBase
{
    readonly StackPanel _root = new();
    public TrafficPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.traffic"), "Highest-bandwidth interfaces and switches from SNMP interface counters.", Ui.Badge(Loc.T("partial") + ": sFlow/NetFlow/IPFIX collector (top source/destination IPs) is planned — endpoint bandwidth is never inferred without flow data", "Warn")));
        var top = new BarChart { LabelWidth = 240 };
        top.Items = snap.Physical.Where(p => p.InBps != null || p.OutBps != null).OrderByDescending(p => Math.Max(p.InBps ?? 0, p.OutBps ?? 0)).Take(15)
            .Select(p => new BarItem { Label = $"{snap.ById[p.DeviceId].Hostname} {p.Name}", Value = Math.Max(p.InBps ?? 0, p.OutBps ?? 0), ValueText = $"{CounterMath.FormatBps(p.InBps)} in / {CounterMath.FormatBps(p.OutBps)} out", BrushKey = (p.UtilizationPercent ?? 0) >= 80 ? "Error" : "Accent" }).ToList();
        _root.Children.Add(Ui.Card(top, "Highest-bandwidth interfaces"));
        var sw = new BarChart { LabelWidth = 160 };
        sw.Items = snap.Devices.Select(d => (d, bps: snap.Physical.Where(p => p.DeviceId == d.Id && !p.IsUplink).Sum(p => (p.InBps ?? 0) + (p.OutBps ?? 0)))).OrderByDescending(x => x.bps)
            .Select(x => new BarItem { Label = x.d.Hostname, Value = x.bps, ValueText = CounterMath.FormatBps(x.bps) }).ToList();
        _root.Children.Add(Ui.Card(sw, "Switch edge traffic (sum of access ports)"));
        var vl = new BarChart { LabelWidth = 120 };
        vl.Items = snap.Physical.Where(p => p.Mode == SwitchportMode.Access && p.AccessVlan != null).GroupBy(p => p.AccessVlan!.Value).Select(g => (g.Key, bps: g.Sum(p => (p.InBps ?? 0) + (p.OutBps ?? 0)))).OrderByDescending(x => x.bps)
            .Select(x => new BarItem { Label = $"VLAN {x.Key}", Value = x.bps, ValueText = CounterMath.FormatBps(x.bps), BrushKey = "Poe" }).ToList();
        _root.Children.Add(Ui.Card(Ui.Col(vl, Ui.Muted("Attributed by access-port VLAN membership (trunk traffic is not attributable without flow data).")), "Traffic by VLAN (access ports)"));
    }
}

/// <summary>PoE dashboard and management (spec §21).</summary>
public sealed class PoePage : PageBase
{
    readonly StackPanel _root = new();
    public PoePage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync();
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.poe"), "POWER-ETHERNET-MIB budgets and per-port detection status. Restart PoE is a disruptive action: it requires Change mode, confirmation and is audited.",
            Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.PoeUtilization, user: AppHost.User.Account), "poe"), "")));
        var budget = new BarChart { LabelWidth = 150 };
        budget.Items = snap.Devices.Where(d => d.PoeBudgetW > 0).Select(d => new BarItem { Label = d.Hostname, Value = d.PoeConsumedW ?? 0, Max = d.PoeBudgetW, ValueText = $"{d.PoeConsumedW:0} / {d.PoeBudgetW:0} W ({(d.PoeConsumedW ?? 0) / d.PoeBudgetW!.Value * 100:0}%) · {d.PoeBudgetW - (d.PoeConsumedW ?? 0):0} W left", BrushKey = (d.PoeConsumedW ?? 0) / d.PoeBudgetW!.Value >= 0.9 ? "Error" : "Poe" }).ToList();
        _root.Children.Add(Ui.Card(budget, "Budget, consumption and remaining power"));
        var rows = snap.Physical.Where(p => p.PoeCapable == true).OrderBy(p => p.PoeStatus.Contains("ault") ? 0 : p.PoeStatus.Contains("Deliver") ? 1 : 2).ThenBy(p => snap.ById[p.DeviceId].Hostname).ThenBy(p => p.IfIndex)
            .Select(p => new PoeRow { Device = snap.ById[p.DeviceId], Port = p }).ToList();
        var g = Ui.Grid(rows, ("Switch", "Switch", 140), ("Port", "Name", 170), ("Description", "Desc", 160), ("Admin", "Admin", 80), ("Status", "Status", 140), ("Class", "Class", 80), ("Watts", "Watts", 80), ("Link", "Link", 80), ("Powered device", "Pd", 0));
        g.Height = 420;
        var menu = new ContextMenu(); var restart = new MenuItem { Header = "Restart PoE…" };
        restart.Click += (_, _) => { if (g.SelectedItem is PoeRow r) ChangeDialog.Run(r.Device, r.Port, AppHost.Get<Core.Services.IDeviceConnector>().AdapterFor(r.Device)?.PlanPoeRestart(r.Device, r.Port), async () => await RefreshAsync()); };
        menu.Items.Add(restart); g.ContextMenu = menu;
        _root.Children.Add(Ui.Card(Ui.Col(Ui.Muted($"{rows.Count(r => r.Port.PoeStatus.Contains("Deliver"))} delivering · {rows.Count(r => r.Port.PoeStatus.Contains("ault"))} faulted · per-port watts appear where the adapter can read them (Diagnose Port on Cisco). Right-click a row to restart PoE."), g), "PoE ports"));
    }

    public sealed class PoeRow
    {
        public required Device Device { get; init; }
        public required Port Port { get; init; }
        public string Switch => Device.Hostname;
        public string Name => Port.Name;
        public string Desc => Port.Alias;
        public string Admin => Port.PoeAdminEnabled == true ? "Enabled" : Port.PoeAdminEnabled == false ? "Disabled" : "";
        public string Status => Port.PoeStatus;
        public string Class => Port.PoeClass;
        public string Watts => Port.PoeWatts is { } w ? $"{w:0.0}" : "N/A";
        public string Link => Port.OperStatus.ToString();
        public string Pd => Port.NeighborPlatform.Length > 0 ? Port.NeighborPlatform : Port.Alias;
    }
}

/// <summary>Fiber/SFP diagnostics with on-demand DOM read (spec §22).</summary>
public sealed class FiberPage : PageBase
{
    readonly StackPanel _root = new();
    public FiberPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync();
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.fiber"), "Transceiver DOM values are read over SSH (read-only commands). Assessments use the transceiver's own thresholds — never universal optical limits.",
            Ui.Button("Read DOM on all optical ports", async () => await ReadAllAsync(snap), "", accent: true),
            Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.FiberHealth, user: AppHost.User.Account), "fiber"), "")));
        var rows = snap.Physical.Where(p => p.MediaType is not PortMediaType.Rj45).OrderBy(p => p.RxPowerDbm ?? 99).Select(p => new
        {
            Switch = snap.ById[p.DeviceId].Hostname, Port = p.Name, Link = p.OperStatus.ToString(), Type = p.SfpType, Vendor = p.SfpVendor, Part = p.SfpPartNumber, Wavelength = p.SfpWavelengthNm?.ToString("0") ?? "",
            Rx = p.RxPowerDbm?.ToString("0.00") ?? "N/A", Tx = p.TxPowerDbm?.ToString("0.00") ?? "N/A", RxWarn = p.RxLowWarnDbm?.ToString("0.00") ?? "", RxAlarm = p.RxLowAlarmDbm?.ToString("0.00") ?? "", Temp = p.SfpTemperatureC?.ToString("0.0") ?? "",
            Assessment = snap.Of(p).StatusLabel, Problem = snap.Of(p).Primary.Problem == ProblemType.Healthy ? "" : Labels.Problem(snap.Of(p).Primary.Problem),
        }).ToList();
        var g = Ui.Grid(rows, ("Switch", "Switch", 120), ("Port", "Port", 170), ("Link", "Link", 70), ("Type", "Type", 100), ("Vendor", "Vendor", 80), ("Part", "Part", 90), ("λ nm", "Wavelength", 60), ("RX dBm", "Rx", 70), ("TX dBm", "Tx", 70), ("RX low warn", "RxWarn", 85), ("RX low alarm", "RxAlarm", 85), ("Temp °C", "Temp", 65), ("Assessment", "Assessment", 120), ("Problem", "Problem", 0));
        g.Height = 460;
        _root.Children.Add(Ui.Card(g, $"{rows.Count} optical/high-speed ports"));
    }

    async Task ReadAllAsync(Data.Snapshot snap)
    {
        var connector = AppHost.Get<Core.Services.IDeviceConnector>();
        var n = 0;
        foreach (var d in snap.Devices.Where(d => d.Status == DeviceStatus.Online && connector.HasCliCredentials(d)))
        {
            var adapter = connector.AdapterFor(d); if (adapter == null) continue;
            foreach (var p in snap.Physical.Where(p => p.DeviceId == d.Id && p.MediaType is not PortMediaType.Rj45))
            {
                try
                {
                    var ctx = await connector.CreateContextAsync(d);
                    var cli = await adapter.ReadPortDetailAsync(ctx, p);
                    if (cli?.RxPowerDbm == null) continue;
                    p.RxPowerDbm = cli.RxPowerDbm; p.TxPowerDbm = cli.TxPowerDbm; p.SfpTemperatureC = cli.SfpTemperatureC; p.RxLowWarnDbm = cli.RxLowWarnDbm ?? p.RxLowWarnDbm; p.RxLowAlarmDbm = cli.RxLowAlarmDbm ?? p.RxLowAlarmDbm;
                    if (cli.SfpType.Length > 0) p.SfpType = cli.SfpType; if (cli.SfpVendor.Length > 0) p.SfpVendor = cli.SfpVendor; if (cli.SfpPartNumber.Length > 0) p.SfpPartNumber = cli.SfpPartNumber;
                    p.SfpWavelengthNm = cli.WavelengthNm ?? p.SfpWavelengthNm; p.SfpPresent = true;
                    await AppHost.Store.UpdatePortAsync(p);
                    n++;
                }
                catch (Exception e) { Toast.Error($"{d} {p.Name}: {e.Message}"); }
            }
        }
        Toast.Ok($"DOM values read on {n} port(s).");
        await RefreshAsync();
    }
}
