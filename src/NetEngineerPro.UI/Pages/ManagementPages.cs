using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Pages;

/// <summary>Configuration backup, history and side-by-side comparison (spec §25). Restore is planned for Phase 3.</summary>
public sealed class BackupsPage : PageBase
{
    readonly ComboBox _device = new() { Width = 220, DisplayMemberPath = "Hostname" };
    readonly ListBox _list = new() { Height = 420, Width = 330 };
    readonly Grid _diff = new();
    readonly TextBlock _summary = Ui.Text("", 13, true);
    List<ConfigBackup> _backups = new();

    public BackupsPage()
    {
        _list.SelectionMode = SelectionMode.Extended;
        _list.SetResourceReference(BackgroundProperty, "Surface");
        _list.SetResourceReference(ForegroundProperty, "Text");
        _device.SelectionChanged += async (_, _) => await LoadBackupsAsync();
        _list.SelectionChanged += (_, _) => ShowSelection();
        var left = Ui.Col(Ui.Muted("Select one backup to view it, or two to compare them (Ctrl+click)."), _list);
        var diffScroll = new ScrollViewer { Content = _diff, Height = 520, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new DockPanel();
        DockPanel.SetDock(left, Dock.Left); left.Margin = new Thickness(0, 0, 12, 0);
        body.Children.Add(left);
        body.Children.Add(Ui.Col(_summary, diffScroll));
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.backups"), "Running configurations are retrieved with read-only commands, stored encrypted and fingerprinted (SHA-256). Volatile lines (timestamps, uptime) are ignored in comparisons.",
                _device,
                Ui.Button("Back up now", async () => await BackupAsync(false), "", accent: true),
                Ui.Button("Back up all switches", async () => await BackupAsync(true), ""),
                Ui.Button("Export selected…", ExportSelected, ""),
                Ui.Badge("Restore: planned (Phase 3)", "Warn")),
            Ui.Card(body)));
    }

    protected override async Task LoadAsync()
    {
        var devices = await AppHost.Store.GetDevicesAsync(Project!.Id);
        var sel = (_device.SelectedItem as Device)?.Id;
        _device.ItemsSource = devices;
        _device.SelectedItem = devices.FirstOrDefault(d => d.Id == sel) ?? devices.FirstOrDefault();
    }

    async Task LoadBackupsAsync()
    {
        if (_device.SelectedItem is not Device d) return;
        _backups = await AppHost.Store.GetConfigBackupsAsync(d.Id);
        _list.ItemsSource = _backups.Select(b => $"{b.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm}  ·  {b.Trigger}  ·  {(b.Success ? $"{b.Lines} lines" : "FAILED: " + b.Error)}").ToList();
        _diff.Children.Clear(); _diff.RowDefinitions.Clear(); _diff.ColumnDefinitions.Clear();
        _summary.Text = _backups.Count == 0 ? "No backups yet for this switch." : $"{_backups.Count} backup(s)";
    }

    async Task BackupAsync(bool all)
    {
        var svc = AppHost.Get<ConfigBackupService>();
        var targets = all ? (List<Device>)_device.ItemsSource : _device.SelectedItem is Device d ? new List<Device> { d } : new();
        int ok = 0, fail = 0;
        foreach (var t in targets.Where(t => t.Status == DeviceStatus.Online))
        {
            try { var b = await svc.BackupAsync(t, "Manual (" + AppHost.User.Account + ")"); if (b.Success) ok++; else { fail++; Toast.Error($"{t}: {b.Error}"); } }
            catch (Exception e) { fail++; Toast.Error($"{t}: {e.Message}"); }
        }
        Toast.Ok($"Backups completed: {ok} succeeded, {fail} failed.");
        await LoadBackupsAsync();
    }

    List<ConfigBackup> Selected() => _list.SelectedItems.Cast<string>().Select(s => _backups[((List<string>)_list.ItemsSource).IndexOf(s)]).OrderBy(b => b.TimestampUtc).ToList();

    void ShowSelection()
    {
        var sel = Selected().Where(b => b.Success).ToList();
        _diff.Children.Clear(); _diff.RowDefinitions.Clear(); _diff.ColumnDefinitions.Clear();
        if (sel.Count == 0) return;
        var svc = AppHost.Get<ConfigBackupService>();
        if (sel.Count == 1)
        {
            var text = svc.Read(sel[0]);
            _summary.Text = $"{sel[0].TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm} · SHA-256 {sel[0].Sha256[..Math.Min(16, sel[0].Sha256.Length)]}…";
            _diff.Children.Add(new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, AcceptsReturn = true, BorderThickness = new Thickness(0) });
            return;
        }
        var a = ConfigBackupService.Normalize(svc.Read(sel[0])); var b = ConfigBackupService.Normalize(svc.Read(sel[^1]));
        var lines = TextDiff.Compare(a, b);
        var (add, rem, mod) = TextDiff.Stats(lines);
        _summary.Text = $"{sel[0].TimestampUtc.ToLocalTime():g}  →  {sel[^1].TimestampUtc.ToLocalTime():g}:   +{add} added   −{rem} removed   ~{mod} modified" +
            (add + rem + mod == 0 ? "   (no differences)" : "   · sections: " + string.Join(", ", lines.Where(l => l.Kind != DiffKind.Same).Select(l => l.Section).Distinct()));
        _diff.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _diff.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var shown = lines.Where((l, i) => l.Kind != DiffKind.Same || lines.Skip(Math.Max(0, i - 2)).Take(5).Any(x => x.Kind != DiffKind.Same)).ToList();
        if (shown.Count == 0) shown = lines.Take(200).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var l = shown[i];
            _diff.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var left = Cell($"{l.LeftNo,5}  {l.Left}", l.Kind is DiffKind.Removed or DiffKind.Modified ? "Error" : null);
            var right = Cell($"{l.RightNo,5}  {l.Right}", l.Kind is DiffKind.Added or DiffKind.Modified ? "Ok" : null);
            Grid.SetRow(left, i); Grid.SetRow(right, i); Grid.SetColumn(right, 1);
            _diff.Children.Add(left); _diff.Children.Add(right);
        }
    }

    static Border Cell(string text, string? tone)
    {
        var b = new Border { Padding = new Thickness(4, 0, 4, 0), Child = new TextBlock { Text = text, FontFamily = new FontFamily("Consolas"), FontSize = 12 } };
        ((TextBlock)b.Child).SetResourceReference(TextBlock.ForegroundProperty, "Text");
        if (tone != null) { b.SetResourceReference(Border.BackgroundProperty, tone); b.Opacity = 0.85; ((TextBlock)b.Child).SetResourceReference(TextBlock.ForegroundProperty, "AccentText"); }
        return b;
    }

    void ExportSelected()
    {
        if (!AppHost.RequirePermission(Permission.ViewAudit) && !AppHost.Can(Permission.ChangeConfiguration)) return;
        var sel = Selected().Where(b => b.Success).ToList();
        if (sel.Count == 0 || _device.SelectedItem is not Device d) return;
        var dlg = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = $"{d.Hostname}-{sel[^1].TimestampUtc:yyyyMMdd-HHmm}.txt" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, AppHost.Get<ConfigBackupService>().Read(sel[^1]));
        _ = AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, ProjectId = Project!.Id, DeviceId = d.Id, DeviceName = d.Hostname, Operation = "Configuration backup exported", Result = dlg.FileName });
        Toast.Ok("Configuration exported. It may contain password hashes — store it securely.");
    }
}

/// <summary>SSH terminal with tabs, vendor command library and auditing (spec §27–28).</summary>
public sealed class SshPage : PageBase
{
    static SshPage? _instance;
    readonly TabControl _tabs = new();
    readonly ComboBox _device = new() { Width = 220, DisplayMemberPath = "Hostname" };

    public SshPage() { _instance = this; Content = new DockPanel { Margin = new Thickness(20, 16, 12, 16), Children = { Top(Ui.PageHeader(Loc.T("nav.ssh"), "Each command is executed in its own shell and recorded in the audit log. In Read-only mode only display commands may be sent; configuration commands require Change mode and confirmation.", _device, Ui.Button("Open session", () => { if (_device.SelectedItem is Device d) OpenSession(d); }, "", accent: true))), _tabs } }; }
    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }

    protected override async Task LoadAsync() { _device.ItemsSource = (await AppHost.Store.GetDevicesAsync(Project!.Id)).Where(d => AppHost.Get<IDeviceConnector>().HasCliCredentials(d)).ToList(); if (_device.SelectedIndex < 0) _device.SelectedIndex = 0; }

    public static void OpenFor(Device d)
    {
        MainWindow.Instance?.Open("ssh");
        (_instance)?.OpenSession(d);
    }

    void OpenSession(Device d)
    {
        var term = new TerminalView(d);
        var header = Ui.Row(Ui.Text(d.Hostname + "  ", 12), new Button { Content = "✕", Padding = new Thickness(4, 0, 4, 0), Command = new RelayCommand(_ => { term.Dispose(); _tabs.Items.Remove(_tabs.Items.Cast<TabItem>().First(t => t.Content == term)); }) });
        var tab = new TabItem { Header = header, Content = term };
        _tabs.Items.Add(tab); _tabs.SelectedItem = tab;
    }

    public override void OnClosed() { foreach (var t in _tabs.Items.Cast<TabItem>()) (t.Content as TerminalView)?.Dispose(); }

    /// <summary>Commands that change state. Anything else is treated as read-only display.</summary>
    static readonly Regex ChangeCommand = new(@"^\s*(conf(igure)?|system-view|sys\b|interface|int\b|shut|shutdown|no\s|undo\s|reload|reboot|reset|write|wr\b|save|copy|delete|del\b|erase|format|clear|debug|test\s|power|poe|vlan\s|spanning|stp\s|commit|apply|boot|upgrade|install|crypto|username|aaa|snmp-server|snmp-agent|ip\s|switchport|port\s|set\s|cablestatus|virtual-cable-test)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool IsChangeCommand(string cmd) => ChangeCommand.IsMatch(cmd) && !Regex.IsMatch(cmd, @"^\s*(show|display|dis\b|sh\b|ping|traceroute|tracert)", RegexOptions.IgnoreCase);

    sealed class TerminalView : DockPanel, IDisposable
    {
        readonly Device _d;
        readonly TextBox _out = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 13, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap, Background = new SolidColorBrush(Color.FromRgb(16, 20, 28)), Foreground = new SolidColorBrush(Color.FromRgb(210, 230, 210)), BorderThickness = new Thickness(0), Padding = new Thickness(8) };
        readonly TextBox _in = new() { FontFamily = new FontFamily("Consolas"), FontSize = 13, Padding = new Thickness(6, 4, 6, 4) };
        readonly ListBox _library = new() { Width = 340 };
        readonly List<string> _history = new(); int _hi;
        AdapterContext? _ctx; ICliSession? _session; IVendorAdapter? _adapter;

        public TerminalView(Device d)
        {
            _d = d;
            _adapter = AppHost.Get<IDeviceConnector>().AdapterFor(d);
            var lib = _adapter?.CommandLibrary(d) ?? Array.Empty<LibraryCommand>();
            _libIndex = new Dictionary<string, LibraryCommand>();
            var items = new List<string>();
            foreach (var g in lib.GroupBy(c => c.Category))
            {
                items.Add($"— {g.Key} —");
                foreach (var c in g) { var key = new LibItem(c).ToString(); if (_libIndex.TryAdd(key, c)) items.Add(key); }
            }
            _library.ItemsSource = items;
            _library.SetResourceReference(BackgroundProperty, "Surface"); _library.SetResourceReference(ForegroundProperty, "Text");
            _library.MouseDoubleClick += (_, e) =>
            {
                if (_library.SelectedItem is not string s || !_libIndex.TryGetValue(s, out var c)) return;
                var iface = c.NeedsInterface ? Prompt.Show(c.Title, "Interface name (e.g. GigabitEthernet0/0/1):", "") : null;
                if (c.NeedsInterface && string.IsNullOrWhiteSpace(iface)) return;
                _in.Text = c.Render(iface); _in.Focus(); _in.CaretIndex = _in.Text.Length; e.Handled = true;
            };
            var libPanel = Ui.Col(Ui.Text($"Command library · {d.Vendor}", 13, true), Ui.Muted("Double-click to insert. ⚠ marks commands that change the switch; ‘unverified’ entries are not confirmed for every firmware."), _library);
            _library.Height = 460;
            DockPanel.SetDock(libPanel, Dock.Right); libPanel.Margin = new Thickness(10, 0, 0, 0);
            var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var send = Ui.Button("Send", async () => await SendAsync(), "", accent: true);
            var save = Ui.Button("Save log", SaveLog, "");
            DockPanel.SetDock(send, Dock.Right); DockPanel.SetDock(save, Dock.Right);
            bottom.Children.Add(save); bottom.Children.Add(send); bottom.Children.Add(_in);
            DockPanel.SetDock(bottom, Dock.Bottom);
            Children.Add(libPanel); Children.Add(bottom); Children.Add(_out);
            _in.KeyDown += async (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await SendAsync(); }
                else if (e.Key == System.Windows.Input.Key.Up && _history.Count > 0) { _hi = Math.Max(0, _hi - 1); _in.Text = _history[_hi]; _in.CaretIndex = _in.Text.Length; }
                else if (e.Key == System.Windows.Input.Key.Down && _history.Count > 0) { _hi = Math.Min(_history.Count, _hi + 1); _in.Text = _hi < _history.Count ? _history[_hi] : ""; }
            };
            Append($"NetEngineer Pro SSH · {d.Hostname} ({d.ManagementIp}) · {d.Vendor} {d.Model}{(d.Origin == DataOrigin.Simulated ? "  [SIMULATED DEVICE]" : "")}\n");
            Loaded += async (_, _) => await ConnectAsync();
        }

        readonly Dictionary<string, LibraryCommand> _libIndex;

        sealed record LibItem(LibraryCommand C) { public override string ToString() => $"{(C.ReadOnly ? "" : "⚠ ")}{C.Title}{(C.DocumentationVerified ? "" : " (unverified)")}  ·  {C.Command}"; }

        async Task ConnectAsync()
        {
            if (_session != null) return;
            try
            {
                Append("Connecting…\n");
                _ctx = await AppHost.Get<IDeviceConnector>().CreateContextAsync(_d);
                if (_ctx.OpenCli == null) { Append("No SSH credentials are configured for this switch.\n"); return; }
                _session = await _ctx.OpenCli(CancellationToken.None);
                Append($"Connected. Host key {_session.HostKeyFingerprint}\n");
            }
            catch (Exception e) { Append($"Connection failed: {e.Message}\n"); }
        }

        async Task SendAsync()
        {
            var cmd = _in.Text.Trim();
            if (cmd.Length == 0) return;
            if (_session == null) { await ConnectAsync(); if (_session == null) return; }
            var change = IsChangeCommand(cmd);
            if (change)
            {
                if (!AppHost.RequirePermission(Permission.ChangeConfiguration)) return;
                if (MessageBox.Show($"“{cmd}” may change the configuration or state of {_d.Hostname}.\n\nNo automatic backup or rollback is performed for free-form terminal commands. Continue?", "Confirm configuration command", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }
            _history.Add(cmd); _hi = _history.Count; _in.Clear();
            Append($"\n{_d.Hostname}> {cmd}\n");
            var steps = _adapter?.WithSessionPreamble(_ctx!, new[] { new CliStep(cmd) }) ?? new[] { new CliStep(cmd) };
            string result;
            try { result = CliText.Clean(await _session.RunAsync(steps, TimeSpan.FromSeconds(60))); Append(result + "\n"); }
            catch (Exception e) { result = "ERROR: " + e.Message; Append(result + "\n"); }
            await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, ProjectId = _d.ProjectId, DeviceId = _d.Id, DeviceName = _d.Hostname, Operation = change ? "SSH configuration command" : "SSH command", ProposedConfiguration = cmd, Result = result.Length > 400 ? result[..400] + "…" : result, Approval = change ? "Confirmed in terminal" : "" });
        }

        void Append(string s) { _out.AppendText(s); _out.ScrollToEnd(); }

        void SaveLog()
        {
            var dlg = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = $"{_d.Hostname}-session-{DateTime.Now:yyyyMMdd-HHmm}.txt" };
            if (dlg.ShowDialog() == true) File.WriteAllText(dlg.FileName, _out.Text);
        }

        public void Dispose() { try { _session?.DisposeAsync().AsTask().Wait(2000); } catch { } _ctx?.Snmp.Dispose(); _session = null; }
    }
}

/// <summary>Network engineering toolbox (spec §29).</summary>
public sealed class ToolboxPage : PageBase
{
    readonly TextBox _out = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12.5, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 380, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _target = new() { Width = 300 };
    readonly TextBox _port = new() { Width = 70, Text = "443" };
    CancellationTokenSource? _cts;

    public ToolboxPage()
    {
        _out.SetResourceReference(BackgroundProperty, "Surface"); _out.SetResourceReference(ForegroundProperty, "Text");
        var tools = new WrapPanel();
        void Add(string t, Func<Task> a, string g) => tools.Children.Add(Ui.Button(t, async () => await RunAsync(a), g));
        Add("Ping", () => PingAsync(4), "");
        Add("Continuous ping", () => PingAsync(int.MaxValue), "");
        Add("Multi-ping (list/range)", MultiPingAsync, "");
        Add("Traceroute", TraceAsync, "");
        Add("DNS lookup", DnsAsync, "");
        Add("Reverse DNS", ReverseAsync, "");
        Add("TCP port test", TcpAsync, "");
        Add("Subnet calculator", () => { SubnetCalc(); return Task.CompletedTask; }, "");
        Add("Split subnet", () => { Split(); return Task.CompletedTask; }, "");
        Add("MAC vendor lookup", () => { MacVendor(); return Task.CompletedTask; }, "");
        Add("SNMP get/walk", SnmpAsync, "");
        tools.Children.Add(Ui.Button("Stop", () => _cts?.Cancel(), ""));
        tools.Children.Add(Ui.Button("Clear", () => _out.Clear(), ""));
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.toolbox"), "Utilities run from this computer. Tests against devices outside the project's authorized ranges ask for confirmation. Simulated demo addresses (198.18.0.0/15) answer from the simulator."),
            Ui.Card(Ui.Col(Ui.Row(Ui.Text("Target / input  ", 13), _target, Ui.Text("  TCP port ", 13), _port), Ui.Muted("Examples: 10.0.0.1 · core-sw.example.local · 10.0.0.1-50 · 10.0.0.0/24 · 2001:db8::/48 · 00:1A:2B:3C:4D:5E · 1.3.6.1.2.1.1 (SNMP walk on the device given as ‘device:oid’)"), tools)),
            Ui.Card(_out)));
    }
    protected override Task LoadAsync() => Task.CompletedTask;

    void W(string s) { _out.AppendText(s + "\n"); _out.ScrollToEnd(); }

    async Task RunAsync(Func<Task> a)
    {
        _cts?.Cancel(); _cts = new CancellationTokenSource();
        try { await a(); } catch (OperationCanceledException) { W("Stopped."); } catch (Exception e) { W("Error: " + e.Message); }
    }

    bool Authorized(string host)
    {
        if (Project == null || !IPAddress.TryParse(host, out var ip) || string.IsNullOrWhiteSpace(Project.AuthorizedRanges) || IpTools.IsAuthorized(Project.AuthorizedRanges, ip)) return true;
        return MessageBox.Show($"{host} is outside this project's authorized ranges ({Project.AuthorizedRanges}). Run the test anyway?", "Unauthorized range", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    async Task PingAsync(int count)
    {
        var h = _target.Text.Trim(); if (h.Length == 0 || !Authorized(h)) return;
        var pinger = AppHost.Get<IPinger>(); int ok = 0, sent = 0; var rtts = new List<double>();
        W($"Pinging {h}:");
        for (var i = 0; i < count && !_cts!.IsCancellationRequested; i++)
        {
            var r = await pinger.PingAsync(h, 1000, _cts.Token); sent++;
            if (r.Success) { ok++; rtts.Add(r.RoundTripMs ?? 0); W($"  reply from {h}: time={r.RoundTripMs:0.#} ms"); } else W($"  {r.Status}");
            await Task.Delay(1000, _cts.Token);
        }
        W($"  {sent} sent, {ok} received, {(sent == 0 ? 0 : 100.0 * (sent - ok) / sent):0}% loss{(rtts.Count > 0 ? $", min/avg/max {rtts.Min():0.#}/{rtts.Average():0.#}/{rtts.Max():0.#} ms" : "")}");
    }

    async Task MultiPingAsync()
    {
        var targets = IpTools.ParseTargets(_target.Text, out var errors);
        foreach (var e in errors) W("  " + e);
        if (targets.Count > 1024) { W("Limit multi-ping to 1024 addresses."); return; }
        if (targets.Count > 0 && targets[0].Address != null && !Authorized(targets[0].Address!.ToString())) return;
        var pinger = AppHost.Get<IPinger>();
        W($"Pinging {targets.Count} target(s)…");
        var sem = new SemaphoreSlim(32);
        var results = await Task.WhenAll(targets.Select(async t => { await sem.WaitAsync(_cts!.Token); try { return (t.Text, await pinger.PingAsync(t.Address?.ToString() ?? t.Hostname!, 800, _cts.Token)); } finally { sem.Release(); } }));
        foreach (var (t, r) in results) W($"  {t,-40} {(r.Success ? $"UP   {r.RoundTripMs:0.#} ms" : "DOWN " + r.Status)}");
        W($"  {results.Count(r => r.Item2.Success)} up, {results.Count(r => !r.Item2.Success)} down.");
    }

    async Task TraceAsync()
    {
        var h = _target.Text.Trim(); if (h.Length == 0 || !Authorized(h)) return;
        if (IPAddress.TryParse(h, out var sim) && IpTools.Contains("198.18.0.0/15", sim)) { W("Traceroute is not available for simulated addresses (no simulated routing hops)."); return; }
        W($"Tracing route to {h} (max 30 hops):");
        using var ping = new Ping();
        for (var ttl = 1; ttl <= 30 && !_cts!.IsCancellationRequested; ttl++)
        {
            var sw = Stopwatch.StartNew();
            var r = await ping.SendPingAsync(h, 2000, new byte[32], new PingOptions(ttl, true));
            sw.Stop();
            var host = r.Address?.ToString() ?? "*";
            string name = "";
            if (r.Address != null) try { name = (await Dns.GetHostEntryAsync(r.Address)).HostName; } catch { }
            W($"  {ttl,2}  {(r.Status is IPStatus.Success or IPStatus.TtlExpired ? $"{sw.ElapsedMilliseconds,4} ms" : "   *   ")}  {host} {(name.Length > 0 ? $"[{name}]" : "")}");
            if (r.Status == IPStatus.Success) break;
        }
    }

    async Task DnsAsync()
    {
        var h = _target.Text.Trim();
        var e = await Dns.GetHostEntryAsync(h, _cts!.Token);
        W($"{h} → {e.HostName}"); foreach (var a in e.AddressList) W("  " + a); foreach (var al in e.Aliases) W("  alias " + al);
    }

    async Task ReverseAsync()
    {
        if (!IPAddress.TryParse(_target.Text.Trim(), out var ip)) { W("Enter an IP address."); return; }
        try { W($"{ip} → {(await Dns.GetHostEntryAsync(ip)).HostName}"); } catch (Exception e) { W($"{ip}: no PTR record ({e.Message})"); }
    }

    async Task TcpAsync()
    {
        var h = _target.Text.Trim(); if (!int.TryParse(_port.Text, out var p) || p is < 1 or > 65535) { W("Invalid port."); return; }
        if (!Authorized(h)) return;
        using var c = new TcpClient();
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts!.Token); cts.CancelAfter(3000);
        try { await c.ConnectAsync(h, p, cts.Token); W($"{h}:{p} OPEN ({sw.ElapsedMilliseconds} ms)"); }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { W($"{h}:{p} no response within 3 s (filtered or host down)"); }
        catch (SocketException e) { W($"{h}:{p} {(e.SocketErrorCode == SocketError.ConnectionRefused ? "CLOSED (refused)" : e.SocketErrorCode.ToString())}"); }
    }

    void SubnetCalc()
    {
        try
        {
            var s = IpTools.Subnet(_target.Text.Trim());
            W($"Address {s.Address}/{s.Prefix}\n  Network    {s.Network}\n  Mask       {s.Mask}\n  Wildcard   {s.Wildcard}\n  Broadcast  {s.Broadcast}\n  First host {s.FirstHost}\n  Last host  {s.LastHost}\n  Addresses  {s.TotalAddresses}\n  Usable     {s.UsableHosts}\n  Class      {s.Class}{(s.IsPrivate ? " (private)" : "")}");
        }
        catch (Exception e) { W("Subnet calculator: " + e.Message); }
    }

    void Split()
    {
        var p = Prompt.Show("Split subnet", "New prefix length:", "26");
        if (!int.TryParse(p, out var n)) return;
        try { var parts = IpTools.Split(_target.Text.Trim(), n); W($"{_target.Text.Trim()} → {parts.Count} subnet(s) /{n}:"); foreach (var x in parts) W("  " + x); }
        catch (Exception e) { W("Split: " + e.Message); }
    }

    void MacVendor()
    {
        var oui = AppHost.Get<OuiRegistry>();
        if (oui.Count == 0) { W("No IEEE OUI registry has been imported (Settings → Data → Import OUI file). Vendor names are never guessed."); return; }
        var mac = MacAddress.Normalize(_target.Text.Trim());
        W($"{mac} → {oui.Lookup(mac) ?? "not found in the imported registry"}{(mac.Length >= 2 && (Convert.ToInt32(mac[..2], 16) & 2) != 0 ? " (locally administered / randomized address)" : "")}");
    }

    async Task SnmpAsync()
    {
        var input = _target.Text.Trim();
        var idx = input.LastIndexOf(':');
        if (idx <= 0) { W("Enter ‘device-hostname-or-ip:oid’, e.g. ACC-HW-01:1.3.6.1.2.1.1"); return; }
        var (host, oid) = (input[..idx], input[(idx + 1)..].Trim().TrimStart('.'));
        var d = (await AppHost.Store.GetDevicesAsync(Project!.Id)).FirstOrDefault(x => x.Hostname.Equals(host, StringComparison.OrdinalIgnoreCase) || x.ManagementIp == host);
        if (d == null) { W("The SNMP browser uses the credential profile of a monitored switch; add the device first."); return; }
        var ctx = await AppHost.Get<IDeviceConnector>().CreateContextAsync(d, _cts!.Token);
        using var snmp = ctx.Snmp;
        var rows = await snmp.WalkAsync(oid, _cts.Token);
        if (rows.Count == 0) { var v = await snmp.GetAsync(oid, _cts.Token); W($"{oid} = {v}"); return; }
        foreach (var r in rows.Take(2000)) W($"{r.Oid} = {r.Value}");
        if (rows.Count > 2000) W($"… {rows.Count - 2000} more rows not shown");
    }
}

/// <summary>Inventory view of switches, modules and transceivers (spec §31) — warranty/licence tracking planned.</summary>
public sealed class InventoryPage : PageBase
{
    readonly StackPanel _root = new();
    public InventoryPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.inventory"), "Hardware inventory collected from ENTITY-MIB and vendor MIBs.", Ui.Badge(Loc.T("partial") + ": purchase/warranty/licence/end-of-life fields are planned", "Warn"),
            Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.SwitchInventory, user: AppHost.User.Account), "inventory"), "")));
        var sw = snap.Devices.Select(d => new { d.Hostname, d.Vendor, d.Model, Serial = d.SerialNumber, Firmware = d.FirmwareVersion, Hardware = d.HardwareRevision, d.Site, Location = string.Join(" / ", new[] { d.Building, d.Floor, d.Cabinet }.Where(x => x.Length > 0)), d.AssetTag, Stack = d.StackMembers, Modules = d.Modules }).ToList();
        _root.Children.Add(Ui.Card(Ui.Grid(sw, ("Switch", "Hostname", 140), ("Vendor", "Vendor", 80), ("Model", "Model", 170), ("Serial", "Serial", 120), ("Firmware", "Firmware", 140), ("HW rev", "Hardware", 70), ("Site", "Site", 100), ("Location", "Location", 140), ("Asset", "AssetTag", 80), ("Stack", "Stack", 50), ("Modules", "Modules", 0)), $"Switches ({sw.Count})"));
        var sfp = snap.Ports.Where(p => p.SfpPresent == true || p.SfpPartNumber.Length > 0).Select(p => new { Switch = snap.ById[p.DeviceId].Hostname, Port = p.Name, Type = p.SfpType, Vendor = p.SfpVendor, Part = p.SfpPartNumber, Serial = p.SfpSerial, Wavelength = p.SfpWavelengthNm?.ToString("0") ?? "" }).ToList();
        _root.Children.Add(Ui.Card(sfp.Count == 0 ? Ui.Muted("No transceiver details collected yet (use Fiber/SFP → Read DOM).") : Ui.Grid(sfp, ("Switch", "Switch", 140), ("Port", "Port", 170), ("Type", "Type", 110), ("Vendor", "Vendor", 110), ("Part number", "Part", 140), ("Serial", "Serial", 130), ("λ nm", "Wavelength", 0)), $"Transceivers ({sfp.Count})"));
    }
}

/// <summary>Security and compliance checks from collected data (spec §32) — config-policy checks planned.</summary>
public sealed class SecurityPage : PageBase
{
    readonly StackPanel _root = new();
    public SecurityPage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        var profiles = await AppHost.Store.GetCredentialProfilesAsync(Project!.Id);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.security"), "Checks derived from monitored data and credential profiles. NetEngineer Pro reports findings; it never changes security configuration automatically.",
            Ui.Badge(Loc.T("partial") + ": configuration-policy checks (Telnet/HTTP enabled, password policy, AAA, logging) on backups are planned (Phase 4)", "Warn")));
        var findings = new List<(string Sev, string Text)>();
        foreach (var p in profiles)
        {
            if (p.SnmpVersion != SnmpVersion.V3) findings.Add(("Warning", $"Credential profile “{p.Name}” uses SNMP {p.SnmpVersion} (community strings are sent in clear text). SNMPv3 authPriv is recommended."));
            else if (p.SnmpPriv == SnmpPrivProtocol.None) findings.Add(("Warning", $"Credential profile “{p.Name}” uses SNMPv3 without privacy (encryption)."));
            else if (p.SnmpAuth is SnmpAuthProtocol.Md5 or SnmpAuthProtocol.Sha1 || p.SnmpPriv == SnmpPrivProtocol.Des) findings.Add(("Minor", $"Credential profile “{p.Name}” uses legacy SNMPv3 algorithms ({p.SnmpAuth}/{p.SnmpPriv})."));
            if (p.SnmpVersion != SnmpVersion.V3 && p.SnmpCommunityProtected != null)
            {
                try { var c = AppHost.Get<ICredentialProtector>().Unprotect(p.SnmpCommunityProtected); if (c is "public" or "private") findings.Add(("Major", $"Credential profile “{p.Name}” uses a default SNMP community string.")); } catch { }
            }
            if (p.SshUser.Length == 0) findings.Add(("Info", $"Credential profile “{p.Name}” has no SSH access — CLI diagnostics and backups are unavailable for its switches."));
        }
        foreach (var d in snap.Devices.Where(d => d.SshHostKeyFingerprint.Length == 0 && d.Status == DeviceStatus.Online && AppHost.Get<IDeviceConnector>().HasCliCredentials(d))) findings.Add(("Info", $"{d}: SSH host key not yet recorded (trusted on first use at the next SSH connection)."));
        foreach (var p in snap.Physical.Where(p => p.ErrDisabled)) findings.Add(("Major", $"{snap.ById[p.DeviceId]} {p.Name}: error-disabled{(p.ErrDisabledReason.Length > 0 ? " (" + p.ErrDisabledReason + ")" : "")}."));
        foreach (var p in snap.Physical.Where(p => p.PortSecurityViolation)) findings.Add(("Major", $"{snap.ById[p.DeviceId]} {p.Name}: port-security violation."));
        var unused = snap.Physical.Count(p => p.AdminStatus == AdminStatus.Up && p.OperStatus != OperStatus.Up && (p.LastLinkUpUtc ?? p.FirstObservedUtc) is { } since90 && (DateTime.UtcNow - since90).TotalDays > 90 && !p.IsUplink);
        if (unused > 0) findings.Add(("Info", $"{unused} administratively enabled port(s) have been down for more than 90 days — consider shutting unused ports."));
        var defaultVlan = snap.Physical.Count(p => p.Mode == SwitchportMode.Access && p.AccessVlan == 1 && p.OperStatus == OperStatus.Up);
        if (defaultVlan > 0) findings.Add(("Minor", $"{defaultVlan} active access port(s) are in VLAN 1 (default VLAN)."));
        var audit = await AppHost.Store.GetAuditAsync(DateTime.UtcNow.AddDays(-7));
        _root.Children.Add(new WrapPanel { Children = { Ui.Kpi("Findings", findings.Count.ToString(), findings.Any(f => f.Sev == "Major") ? "Error" : "Text"), Ui.Kpi("Credential profiles", profiles.Count.ToString()), Ui.Kpi("Audited operations (7 days)", audit.Count.ToString()), Ui.Kpi("Changes (7 days)", audit.Count(a => a.ProposedConfiguration.Length > 0).ToString()) } });
        _root.Children.Add(Ui.Card(findings.Count == 0 ? Ui.Muted("No findings.") : Ui.Col(findings.OrderBy(f => f.Sev switch { "Major" => 0, "Warning" => 1, "Minor" => 2, _ => 3 }).Select(f => (UIElement)Ui.Row(Ui.Badge(f.Sev, f.Sev switch { "Major" => "Error", "Warning" or "Minor" => "Warn", _ => "Info" }), Ui.Text("  " + f.Text, 12.5, false, "Text", true))).ToArray()), "Findings"));
    }
}

/// <summary>Firmware inventory (spec §33) — upgrade orchestration intentionally not automated (Phase 4/5, with approvals).</summary>
public sealed class FirmwarePage : PageBase
{
    readonly StackPanel _root = new();
    public FirmwarePage() { Content = Ui.Scroll(_root); }
    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        var reg = AppHost.Get<VendorRegistry>();
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader(Loc.T("nav.firmware"), "Firmware versions by vendor and model. Version consistency is computed from collected data; no vendor advisory feed is contacted (offline-first).", Ui.Badge(Loc.T("partial") + ": approved-version baselines, advisories and staged upgrades are planned", "Warn")));
        var groups = snap.Devices.GroupBy(d => (d.Vendor, d.Model)).Select(g => new
        {
            Vendor = g.Key.Vendor, Model = g.Key.Model, Family = reg.FamilyOf(g.First()), Count = g.Count(), Versions = string.Join(", ", g.Select(d => d.FirmwareVersion).Where(v => v.Length > 0).Distinct()),
            Consistent = g.Select(d => d.FirmwareVersion).Distinct().Count() <= 1 ? "Yes" : "No — mixed versions",
            Verified = reg.Lookup(g.First()) is { HardwareVerified: true } ? "Yes" : "Not yet verified",
        }).ToList();
        _root.Children.Add(Ui.Card(Ui.Grid(groups, ("Vendor", "Vendor", 80), ("Model", "Model", 200), ("Family", "Family", 150), ("Switches", "Count", 70), ("Versions", "Versions", 260), ("Consistent", "Consistent", 150), ("Hardware verified", "Verified", 0)), "Versions by model"));
        _root.Children.Add(Ui.Card(Ui.Grid(snap.Devices.Select(d => new { d.Hostname, d.Vendor, d.Model, d.FirmwareVersion, d.OperatingSystem, Uptime = d.UptimeSeconds is { } u ? TimeSpan.FromSeconds(u).ToString(@"d\d\ hh\h") : "" }).ToList(),
            ("Switch", "Hostname", 150), ("Vendor", "Vendor", 80), ("Model", "Model", 180), ("Firmware", "FirmwareVersion", 160), ("Operating system", "OperatingSystem", 160), ("Uptime", "Uptime", 0)), "Switches"));
    }
}

/// <summary>Network timeline (spec §35): port events, alarms, changes, backups and cable tests in one chronological view.</summary>
public sealed class TimelinePage : PageBase
{
    readonly ComboBox _range = new() { Width = 140, ItemsSource = new[] { "Last 24 hours", "Last 7 days", "Last 30 days" }, SelectedIndex = 0 };
    readonly TextBox _filter = new() { Width = 220 };
    readonly DataGrid _grid;
    List<Row> _rows = new();

    public sealed record Row(DateTime Time, string Kind, string Device, string Interface, string Detail, string Tone)
    {
        public string When => Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }

    public TimelinePage()
    {
        _grid = Ui.Grid(new List<Row>(), ("Time", "When", 150), ("Type", "Kind", 130), ("Switch", "Device", 130), ("Interface", "Interface", 160), ("Details", "Detail", 0));
        _grid.Height = 560;
        _range.SelectionChanged += async (_, _) => await RefreshAsync();
        _filter.TextChanged += (_, _) => Apply();
        Content = Ui.Scroll(Ui.Col(Ui.PageHeader(Loc.T("nav.timeline"), "Chronological view of what happened on the network.", _range, Ui.Text(" Filter ", 13), _filter), Ui.Card(_grid)));
    }

    protected override async Task LoadAsync()
    {
        var since = DateTime.UtcNow - (_range.SelectedIndex switch { 0 => TimeSpan.FromDays(1), 1 => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(30) });
        var devices = await AppHost.Store.GetDevicesAsync(Project!.Id);
        var rows = new List<Row>();
        foreach (var d in devices)
        {
            var ports = (await AppHost.Store.GetPortsAsync(d.Id)).ToDictionary(p => p.IfIndex, p => p.Name);
            foreach (var e in await AppHost.Store.GetPortEventsAsync(d.Id, null, since)) rows.Add(new(e.TimestampUtc, "Port event", d.Hostname, ports.GetValueOrDefault(e.IfIndex, e.IfIndex.ToString()), $"{e.Event} {e.Detail}".Trim(), e.Event.Contains("down", StringComparison.OrdinalIgnoreCase) ? "Warn" : "Text"));
            foreach (var t in (await AppHost.Store.GetCableTestsAsync(d.Id, null, 100)).Where(t => t.TimestampUtc >= since)) rows.Add(new(t.TimestampUtc, "Cable test", d.Hostname, t.PortName, t.Completed ? t.Interpretation : "Not completed: " + t.Error, "Info"));
            foreach (var b in (await AppHost.Store.GetConfigBackupsAsync(d.Id)).Where(b => b.TimestampUtc >= since)) rows.Add(new(b.TimestampUtc, "Config backup", d.Hostname, "", b.Success ? $"{b.Trigger} · {b.Lines} lines" : "Failed: " + b.Error, b.Success ? "Text" : "Error"));
        }
        foreach (var a in await AppHost.Store.GetAlarmsAsync(Project.Id, false, since))
        {
            rows.Add(new(a.FirstSeenUtc, "Alarm " + a.Severity, a.DeviceName, a.PortName, a.Message, Ui.SeverityBrush(a.Severity)));
            if (a.ClearedUtc is { } c) rows.Add(new(c, "Alarm cleared", a.DeviceName, a.PortName, a.Message, "Ok"));
        }
        foreach (var e in (await AppHost.Store.GetAuditAsync(since)).Where(e => e.ProjectId == Project.Id)) rows.Add(new(e.TimestampUtc, "Operation", e.DeviceName, e.Interface, $"{e.Operation} by {e.User}: {e.Result}", "Accent"));
        _rows = rows.OrderByDescending(r => r.Time).ToList();
        Apply();
    }

    void Apply()
    {
        var f = _filter.Text.Trim();
        _grid.ItemsSource = f.Length == 0 ? _rows : _rows.Where(r => $"{r.Kind} {r.Device} {r.Interface} {r.Detail}".Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
