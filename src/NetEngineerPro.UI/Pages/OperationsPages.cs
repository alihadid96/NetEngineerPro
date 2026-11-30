using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Discovery;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Pages;

/// <summary>Network Discovery (spec §6).</summary>
public sealed class DiscoveryPage : PageBase
{
    readonly TextBox _targets = new() { Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 620, HorizontalAlignment = HorizontalAlignment.Left };
    readonly ListBox _profiles = new() { SelectionMode = SelectionMode.Multiple, Height = 90, Width = 300, HorizontalAlignment = HorizontalAlignment.Left, DisplayMemberPath = "Name" };
    readonly TextBox _concurrency = new() { Width = 60, Text = "32" };
    readonly CheckBox _ping = new() { Content = "Ping first", IsChecked = true };
    readonly ObservableCollection<DiscoveryItem> _items = new();
    readonly TextBlock _status = Ui.Muted("");
    List<ImportRow>? _metadata;
    CancellationTokenSource? _cts;

    public DiscoveryPage()
    {
        var grid = new DataGrid { ItemsSource = _items, IsReadOnly = false, Height = 420 };
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Add", Binding = new Binding("Selected") });
        foreach (var (h, p, w) in new[] { ("Target", "Target", 130.0), ("Address", "Address", 120.0), ("Result", "Outcome", 150.0), ("Manufacturer", "Vendor", 100.0), ("Family", "Family", 140.0), ("Model", "Model", 160.0), ("Serial", "Serial", 140.0), ("Firmware", "Firmware", 130.0), ("Hostname", "Hostname", 140.0), ("Ports", "PhysicalPorts", 60.0), ("Credentials", "CredentialProfileName", 140.0), ("Detail", "Detail", 400.0) })
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new Binding(p), IsReadOnly = true, Width = w });
        var start = Ui.Button(Loc.T("start"), async () => await RunAsync(), "", accent: true);
        var stop = Ui.Button(Loc.T("stop"), () => _cts?.Cancel(), "");
        var import = Ui.Button("Import CSV / Excel…", ImportFile, "");
        var add = Ui.Button("Add selected switches", async () => await AddAsync(), "", accent: true);
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.discovery"), "Add switches by IP, list, range, CIDR, hostname, CSV/Excel or manual entry. Probes are paced with a concurrency limit; results distinguish reachable, authenticated, unsupported and authentication failures."),
            Ui.Card(Ui.Col(
                Ui.Labeled("Targets", _targets),
                Ui.Labeled("Credential profiles", Ui.Row(_profiles, Ui.Muted("Each profile is tried in order until one authenticates."))),
                Ui.Labeled("Options", Ui.Row(Ui.Text("Concurrency ", 13), _concurrency, _ping)),
                Ui.Row(start, stop, import, Ui.Button("Manual registration…", ManualAdd, "")), _status)),
            Ui.Card(Ui.Col(Ui.Row(add, Ui.Button("Select all supported", () => { foreach (var i in _items) i.Selected = i.Outcome == DiscoveryOutcome.Supported; grid.Items.Refresh(); })), grid), "Results")));
    }

    protected override async Task LoadAsync()
    {
        var profiles = await AppHost.Store.GetCredentialProfilesAsync(Project!.Id);
        _profiles.ItemsSource = profiles;
        _profiles.SelectAll();
        if (_targets.Text.Length == 0) _targets.Text = Project.AuthorizedRanges;
    }

    async Task RunAsync()
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
        var profiles = _profiles.SelectedItems.Cast<CredentialProfile>().ToList();
        if (profiles.Count == 0) { MessageBox.Show("Create or select a credential profile first (Settings → Credentials)."); return; }
        _cts = new CancellationTokenSource();
        _items.Clear();
        var count = 0;
        var progress = new Progress<DiscoveryItem>(i => { count++; _status.Text = $"{count} probed · last {i.Target}: {i.Outcome}"; });
        var opts = new DiscoveryOptions { MaxConcurrency = int.TryParse(_concurrency.Text, out var c) ? c : 32, PingFirst = _ping.IsChecked == true };
        var targets = _metadata != null ? string.Join(",", _metadata.Select(m => m.Address)) : _targets.Text;
        var result = await AppHost.Get<DiscoveryService>().DiscoverAsync(Project!, targets, profiles, opts, progress, _cts.Token, _metadata);
        _items.ReplaceWith(result);
        _status.Text = $"{result.Count(r => r.Outcome == DiscoveryOutcome.Supported)} supported · {result.Count(r => r.Outcome == DiscoveryOutcome.AuthenticationFailed)} authentication failed · {result.Count(r => r.Outcome == DiscoveryOutcome.Unsupported)} unsupported · {result.Count(r => r.Outcome == DiscoveryOutcome.ReachableNoSnmp)} reachable without SNMP · {result.Count(r => r.Outcome == DiscoveryOutcome.AlreadyRegistered)} already registered · {result.Count(r => r.Outcome == DiscoveryOutcome.NoResponse)} no response";
    }

    async Task AddAsync()
    {
        var added = await AppHost.Get<DiscoveryService>().RegisterAsync(Project!, _items.Where(i => i.Selected));
        _status.Text = $"Added {added.Count} switch(es). Collecting interfaces, MAC tables and neighbors…";
        foreach (var d in added) await AppHost.Get<PollingEngine>().PollAsync(d, Core.Vendors.CollectionScope.Full);
        AppHost.Get<MonitoringScheduler>().ResetSchedules();
        Toast.Ok($"{added.Count} switch(es) added and polled.");
        _status.Text = $"Added {added.Count} switch(es).";
    }

    void ImportFile()
    {
        var dlg = new OpenFileDialog { Filter = "CSV or Excel (*.csv;*.xlsx)|*.csv;*.xlsx" };
        if (dlg.ShowDialog() != true) return;
        List<string> errors;
        _metadata = dlg.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ExcelIO.ReadDeviceImport(dlg.FileName, out errors) : DiscoveryService.ParseCsv(File.ReadAllText(dlg.FileName), out errors);
        _targets.Text = string.Join(", ", _metadata.Select(m => m.Address));
        _status.Text = $"{_metadata.Count} row(s) imported with site/building/floor/cabinet metadata{(errors.Count > 0 ? $"; {errors.Count} error(s): {string.Join("; ", errors.Take(3))}" : "")}. Press Start to probe them.";
    }

    void ManualAdd()
    {
        var ip = Prompt.Show("Manual registration", "Management IP address of the switch (it will be probed with the selected credentials):", "");
        if (string.IsNullOrWhiteSpace(ip)) return;
        _targets.Text = ip.Trim();
        _ = RunAsync();
    }
}

public sealed class DeviceGridRow
{
    public required Device D { get; init; }
    public required int Total { get; init; }
    public required int Connected { get; init; }
    public required int Disconnected { get; init; }
    public required int Available { get; init; }
    public required int Disabled { get; init; }
    public required int Faulty { get; init; }
    public string Status => D.Status.ToString();
    public string StatusBrush => Ui.StatusBrush(D.Status);
    public string Hostname => D.Hostname;
    public string Ip => D.ManagementIp;
    public string Vendor => D.Vendor == Core.Models.Vendor.Netgear ? "NETGEAR" : D.Vendor.ToString();
    public string Model => D.Model;
    public string Serial => D.SerialNumber;
    public string Firmware => D.FirmwareVersion;
    public string Site => D.Site;
    public string Building => D.Building;
    public string Floor => D.Floor;
    public string Cabinet => D.Cabinet;
    public string Country => D.Country;
    public string City => D.City;
    public string Department => D.Department;
    public string Customer => D.Customer;
    public string Role => D.Role.ToString();
    public string Cpu => D.CpuPercent is { } c ? $"{c:0}%" : "N/A";
    public string Memory => D.MemoryPercent is { } m ? $"{m:0}%" : "N/A";
    public string Temperature => D.TemperatureC is { } t ? $"{t:0} °C" : "N/A";
    public string Uptime => CounterMath.FormatUptime(D.UptimeSeconds);
    public string LastPoll => D.LastSuccessUtc?.ToLocalTime().ToString("g") ?? "never";
    public string Origin => D.Origin == DataOrigin.Simulated ? "Simulated" : "Live";
}

/// <summary>Centralized switch management (spec §7).</summary>
public sealed class DevicesPage : PageBase
{
    readonly ObservableCollection<DeviceGridRow> _rows = new();
    readonly DataGrid _grid;
    readonly TextBox _search = new() { Width = 260 };
    readonly ComboBox _group = new() { Width = 170, ItemsSource = new[] { "No grouping", "Vendor", "Country", "City", "Site", "Building", "Floor", "Department", "Cabinet", "Customer", "Role" }, SelectedIndex = 0 };

    public DevicesPage()
    {
        _grid = Ui.Grid(_rows, ("Hostname", "Hostname", 140), ("IP address", "Ip", 110), ("Manufacturer", "Vendor", 95), ("Model", "Model", 170), ("Serial number", "Serial", 140), ("Firmware", "Firmware", 140),
            ("Site", "Site", 110), ("Building", "Building", 90), ("Floor", "Floor", 70), ("Cabinet", "Cabinet", 80), ("Role", "Role", 90), ("Total ports", "Total", 70), ("Connected", "Connected", 75), ("Disconnected", "Disconnected", 85),
            ("Available", "Available", 70), ("Disabled", "Disabled", 70), ("Faulty", "Faulty", 60), ("CPU", "Cpu", 60), ("Memory", "Memory", 70), ("Temp", "Temperature", 65), ("Uptime", "Uptime", 100), ("Last poll", "LastPoll", 130), ("Data", "Origin", 80));
        _grid.Columns.Insert(0, Ui.StatusColumn(Loc.T("status"), "Status", "StatusBrush", 130));
        _grid.MouseDoubleClick += (_, _) => { if (_grid.SelectedItem is DeviceGridRow r) MainWindow.Instance?.OpenPort(r.D.Id, null); };
        _search.TextChanged += (_, _) => ApplyView();
        _group.SelectionChanged += (_, _) => ApplyView();
        var menu = new ContextMenu();
        void M(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += (_, _) => a(); menu.Items.Add(i); }
        M("Open port monitor", () => { if (_grid.SelectedItem is DeviceGridRow r) MainWindow.Instance?.OpenPort(r.D.Id, null); });
        M("Edit location / role…", async () => await EditAsync());
        M(Loc.T("pollnow"), async () => await PollSelectedAsync());
        M("Assign credential profile…", async () => await AssignCredentialsAsync());
        M("Enable / disable monitoring", async () => await ToggleMonitoringAsync());
        M("Backup configuration now", async () => { foreach (var r in Selected()) await AppHost.Get<ConfigBackupService>().BackupAsync(r.D, "Manual"); Toast.Ok("Backup finished — see Configuration Backups."); });
        M("Delete from inventory…", async () => await DeleteAsync());
        _grid.ContextMenu = menu;
        Content = new DockPanel
        {
            Margin = new Thickness(20, 16, 12, 16),
            Children =
            {
                Dock(Ui.PageHeader(Loc.T("nav.devices"), "Searchable, sortable inventory. Double-click a switch to open its front panel. Select several rows for bulk actions (right-click).",
                    Ui.Text("Search ", 12, false, "TextMuted"), _search, Ui.Text(" Group by ", 12, false, "TextMuted"), _group,
                    Ui.Button(Loc.T("pollnow"), async () => await PollSelectedAsync(), ""),
                    Ui.Button(Loc.T("export"), () => _ = ExportAsync(), ""),
                    Ui.Button("Import…", () => MainWindow.Instance?.Open("discovery"), ""))),
                _grid,
            },
        };
    }

    static UIElement Dock(UIElement e) { DockPanel.SetDock(e, System.Windows.Controls.Dock.Top); return e; }
    IEnumerable<DeviceGridRow> Selected() => _grid.SelectedItems.Cast<DeviceGridRow>().ToList();

    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync();
        var now = DateTime.UtcNow;
        _rows.ReplaceWith(snap.Devices.Select(d =>
        {
            var phys = snap.Physical.Where(p => p.DeviceId == d.Id).ToList();
            return new DeviceGridRow
            {
                D = d, Total = phys.Count, Connected = phys.Count(p => p.OperStatus == OperStatus.Up), Disabled = phys.Count(p => p.AdminStatus == AdminStatus.Down),
                Disconnected = phys.Count(p => p.OperStatus != OperStatus.Up && p.AdminStatus == AdminStatus.Up),
                Available = phys.Count(p => AvailablePortsFinder.Classify(d, p, now).Class == AvailabilityClass.Available),
                Faulty = phys.Count(p => snap.Of(p).VisualState is PortVisualState.ConfirmedFault or PortVisualState.SuspectedFault),
            };
        }));
        ApplyView();
    }

    void ApplyView()
    {
        var view = CollectionViewSource.GetDefaultView(_rows);
        view.Filter = o => _search.Text.Length == 0 || o is DeviceGridRow r && (r.Hostname + r.Ip + r.Vendor + r.Model + r.Serial + r.Site + r.Building + r.Cabinet).Contains(_search.Text, StringComparison.OrdinalIgnoreCase);
        view.GroupDescriptions.Clear();
        if (_group.SelectedIndex > 0) view.GroupDescriptions.Add(new PropertyGroupDescription((string)_group.SelectedItem! == "Vendor" ? "Vendor" : (string)_group.SelectedItem!));
        if (_grid.GroupStyle.Count == 0)
        {
            var hf = new FrameworkElementFactory(typeof(TextBlock));
            hf.SetBinding(TextBlock.TextProperty, new Binding("Name") { StringFormat = "▸ {0}" });
            hf.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); hf.SetValue(MarginProperty, new Thickness(4, 8, 0, 4)); hf.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            _grid.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = hf } });
        }
    }

    async Task PollSelectedAsync()
    {
        var list = Selected().ToList();
        if (list.Count == 0) list = _rows.ToList();
        foreach (var r in list) await AppHost.Get<PollingEngine>().PollAsync(r.D, Core.Vendors.CollectionScope.Full);
        Toast.Ok($"{list.Count} switch(es) polled.");
        await RefreshAsync();
    }

    async Task EditAsync()
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices) || _grid.SelectedItem is not DeviceGridRow r) return;
        var d = r.D;
        var w = new DeviceEditDialog(d);
        if (w.ShowDialog() == true) { await AppHost.Store.SaveDeviceAsync(d); await RefreshAsync(); }
    }

    async Task AssignCredentialsAsync()
    {
        if (!AppHost.RequirePermission(Permission.ManageCredentials)) return;
        var profiles = await AppHost.Store.GetCredentialProfilesAsync(Project!.Id);
        var name = Prompt.Show("Assign credential profile", "Profile name (" + string.Join(", ", profiles.Select(p => p.Name)) + "):", profiles.FirstOrDefault()?.Name ?? "");
        var p = profiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (p == null) return;
        foreach (var r in Selected()) { r.D.CredentialProfileId = p.Id; await AppHost.Store.SaveDeviceAsync(r.D); }
        Toast.Ok($"Profile '{p.Name}' assigned.");
    }

    async Task ToggleMonitoringAsync()
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
        foreach (var r in Selected()) { r.D.MonitoringEnabled = !r.D.MonitoringEnabled; await AppHost.Store.SaveDeviceAsync(r.D); }
        Toast.Ok("Monitoring setting updated.");
    }

    async Task DeleteAsync()
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
        var list = Selected().ToList();
        if (list.Count == 0) return;
        if (MessageBox.Show($"Remove {list.Count} switch(es) and their collected data from NetEngineer Pro? Nothing is changed on the switches.", Loc.T("confirm.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        foreach (var r in list) await AppHost.Store.DeleteDeviceAsync(r.D.Id);
        await RefreshAsync();
    }

    async Task ExportAsync()
    {
        var doc = await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.SwitchInventory, user: AppHost.User.Account);
        ExportDialog.Export(doc, "switch-inventory");
    }
}

public sealed class DeviceEditDialog : DialogBase
{
    public DeviceEditDialog(Device d) : base($"Edit {d}", 520, 560)
    {
        var fields = new (string Label, Func<string> Get, Action<string> SetV)[]
        {
            ("Hostname", () => d.Hostname, v => d.Hostname = v), ("Site", () => d.Site, v => d.Site = v), ("Building", () => d.Building, v => d.Building = v), ("Floor", () => d.Floor, v => d.Floor = v),
            ("Cabinet", () => d.Cabinet, v => d.Cabinet = v), ("Department", () => d.Department, v => d.Department = v), ("Customer", () => d.Customer, v => d.Customer = v),
            ("Country", () => d.Country, v => d.Country = v), ("City", () => d.City, v => d.City = v), ("Asset tag", () => d.AssetTag, v => d.AssetTag = v), ("Notes", () => d.Notes, v => d.Notes = v),
        };
        var s = new StackPanel { Margin = new Thickness(18) };
        var boxes = new List<(TextBox, Action<string>)>();
        foreach (var f in fields) { var t = new TextBox { Text = f.Get(), Width = 280 }; boxes.Add((t, f.SetV)); s.Children.Add(Ui.Labeled(f.Label, t, 120)); }
        var role = new ComboBox { ItemsSource = Enum.GetValues<DeviceRole>(), SelectedItem = d.Role, Width = 160 };
        s.Children.Add(Ui.Labeled("Role", role, 120));
        s.Children.Add(Ui.Row(Ui.Button(Loc.T("save"), () => { foreach (var (t, set) in boxes) set(t.Text.Trim()); d.Role = (DeviceRole)role.SelectedItem!; DialogResult = true; }, accent: true), Ui.Button(Loc.T("cancel"), () => DialogResult = false)));
        Content = new ScrollViewer { Content = s };
    }
}

public sealed class FaultRow
{
    public required FaultRecord F { get; init; }
    public string Severity => F.Severity.ToString();
    public string SevBrush => Ui.SeverityBrush(F.Severity);
    public string Confidence => Labels.Confidence(F.Confidence);
    public string Site => F.Site;
    public string Switch => F.DeviceName;
    public string Vendor => F.Vendor.ToString();
    public string Ip => F.IpAddress;
    public string Interface => F.Interface;
    public string Problem => Labels.Problem(F.Problem);
    public string Evidence => F.Evidence;
    public string Recommendation => F.Recommendation;
    public string First => F.FirstDetectedUtc.ToLocalTime().ToString("g");
    public string Last => F.LastDetectedUtc.ToLocalTime().ToString("g");
    public string Resolution => F.ResolutionStatus;
    public int Impact => F.ImpactScore;
}

/// <summary>Network Health Scan / central fault table (spec §13).</summary>
public sealed class FaultsPage : PageBase
{
    readonly ObservableCollection<FaultRow> _rows = new();
    readonly ComboBox _sev = new() { ItemsSource = new[] { "All severities", "Critical", "Major", "Minor", "Warning", "Info" }, SelectedIndex = 0, Width = 140 };
    readonly TextBlock _summary = Ui.Muted("");

    public FaultsPage()
    {
        var grid = Ui.Grid(_rows, ("Confidence", "Confidence", 120), ("Site", "Site", 100), ("Switch", "Switch", 120), ("Manufacturer", "Vendor", 85), ("IP address", "Ip", 105), ("Interface", "Interface", 150),
            ("Detected problem", "Problem", 210), ("Evidence", "Evidence", 330), ("Recommended solution", "Recommendation", 330), ("First detected", "First", 120), ("Last detected", "Last", 120), ("Impact", "Impact", 60), ("Status", "Resolution", 90));
        grid.Columns.Insert(0, Ui.StatusColumn("Severity", "Severity", "SevBrush", 100));
        grid.MouseDoubleClick += (_, _) => { if (grid.SelectedItem is FaultRow r) MainWindow.Instance?.OpenPort(r.F.DeviceId, r.F.IfIndex); };
        var menu = new ContextMenu();
        void M(string t, string status) { var i = new MenuItem { Header = t }; i.Click += async (_, _) => { foreach (FaultRow r in grid.SelectedItems) r.F.ResolutionStatus = status; await AppHost.Store.SaveFaultsAsync(Project!.Id, _rows.Select(x => x.F).ToList()); grid.Items.Refresh(); }; menu.Items.Add(i); }
        M("Mark as in progress", "In progress"); M("Mark as resolved", "Resolved"); M("Mark as open", "Open");
        grid.ContextMenu = menu;
        _sev.SelectionChanged += (_, _) => CollectionViewSource.GetDefaultView(_rows).Filter = o => _sev.SelectedIndex == 0 || ((FaultRow)o).Severity == (string)_sev.SelectedItem!;
        Content = new DockPanel
        {
            Margin = new Thickness(20, 16, 12, 16),
            Children =
            {
                Top(Ui.PageHeader(Loc.T("nav.faults"), "Passive analysis of all monitored switches (no disruptive tests are run). Sorted by severity and operational impact. Double-click a row to open the port.",
                    _sev, Ui.Button(Loc.T("scan"), async () => await ScanAsync(), "", accent: true), Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.CableAndPortFaults, user: AppHost.User.Account), "faults"), ""))),
                Top(_summary),
                grid,
            },
        };
    }

    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }

    protected override async Task LoadAsync()
    {
        var faults = await AppHost.Store.GetFaultsAsync(Project!.Id);
        if (faults.Count == 0) faults = await AppHost.Get<HealthScanner>().ScanAsync(Project.Id);
        Show(faults);
    }

    async Task ScanAsync() { _summary.Text = "Scanning…"; Show(await AppHost.Get<HealthScanner>().ScanAsync(Project!.Id)); Toast.Ok("Network Health Scan finished."); }

    void Show(List<FaultRecord> faults)
    {
        _rows.ReplaceWith(faults.Select(f => new FaultRow { F = f }));
        _summary.Text = $"{faults.Count} finding(s): {string.Join(" · ", faults.GroupBy(f => f.Severity).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"))}. Disconnected ports without evidence of a fault are not listed.";
    }
}

/// <summary>Available Ports Finder (spec §14).</summary>
public sealed class AvailablePortsPage : PageBase
{
    readonly ObservableCollection<PortAvailability> _rows = new();
    readonly ComboBox _site = new() { Width = 150 }, _building = new() { Width = 110 }, _floor = new() { Width = 100 }, _cabinet = new() { Width = 100 }, _vendor = new() { Width = 110 }, _type = new() { Width = 110 }, _unused = new() { Width = 120 };
    readonly TextBox _vlan = new() { Width = 60 }, _speed = new() { Width = 70 };
    readonly CheckBox _poe = new() { Content = "PoE" }, _disabled = new() { Content = "Include admin-disabled", IsChecked = true };
    readonly TextBlock _summary = Ui.Muted("");
    readonly StackPanel _capacity = new();
    List<Device> _devices = new();

    public AvailablePortsPage()
    {
        _unused.ItemsSource = new[] { "Any", "7 days", "30 days", "60 days", "90 days" }; _unused.SelectedIndex = 0;
        _type.ItemsSource = new[] { "Any type", "RJ45", "Fiber/SFP" }; _type.SelectedIndex = 0;
        var grid = new DataGrid { ItemsSource = _rows, Height = 420 };
        void C(string h, Func<PortAvailability, object?> f, double w) { grid.Columns.Add(new DataGridTextColumn { Header = h, Width = w, Binding = new Binding(".") { Converter = new FuncConverter(o => f((PortAvailability)o!)) } }); }
        C("Site", a => a.Device.Site, 110); C("Building", a => a.Device.Building, 90); C("Floor", a => a.Device.Floor, 70); C("Cabinet", a => a.Device.Cabinet, 80); C("Switch", a => a.Device.Hostname, 120);
        C("Manufacturer", a => a.Device.Vendor, 90); C("Port", a => a.Port.Name, 160); C("Type", a => a.Port.MediaType, 70); C("Max speed", a => CounterMath.FormatSpeed(a.Port.MaxSpeedMbps), 70);
        C("PoE", a => a.PoeAvailable ? "Yes" : "", 45); C("VLAN", a => a.Port.AccessVlan, 50); C("Class", a => a.Class, 110); C("Days unused", a => a.NeverConnected ? "never used" : a.DaysUnused?.ToString(), 90); C("Note", a => a.Note, 340);
        var menu = new ContextMenu();
        var res = new MenuItem { Header = "Reserve / release…" };
        res.Click += async (_, _) => { if (grid.SelectedItem is PortAvailability a) await ReserveAsync(a.Port); };
        var open = new MenuItem { Header = "Open in port monitor" };
        open.Click += (_, _) => { if (grid.SelectedItem is PortAvailability a) MainWindow.Instance?.OpenPort(a.Device.Id, a.Port.IfIndex); };
        menu.Items.Add(res); menu.Items.Add(open);
        grid.ContextMenu = menu;
        var filters = new WrapPanel();
        foreach (var (l, c) in new (string, FrameworkElement)[] { ("Site", _site), ("Building", _building), ("Floor", _floor), ("Cabinet", _cabinet), ("Manufacturer", _vendor), ("VLAN", _vlan), ("Min Mb/s", _speed), ("Port type", _type), ("Unused for", _unused) })
            filters.Children.Add(Ui.Row(Ui.Text(l + " ", 12, false, "TextMuted"), c));
        filters.Children.Add(_poe); filters.Children.Add(_disabled);
        filters.Children.Add(Ui.Button("Search", async () => await RefreshAsync(), "", accent: true));
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.available"), "Available = not connected, not reserved, not an uplink and not used during the last 7 days. Ports whose endpoint disconnected recently are excluded (probably temporary).",
                Ui.Button("Capacity report", async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.NetworkCapacity, user: AppHost.User.Account), "capacity"), "")),
            Ui.Card(filters), _summary, Ui.Card(grid, "Ports"), Ui.Card(_capacity, "Capacity by switch")));
    }

    protected override async Task LoadAsync()
    {
        var snap = await Data.LoadAsync(assess: false);
        _devices = snap.Devices;
        void Fill(ComboBox c, IEnumerable<string> values) { if (c.Items.Count == 0 || c.ItemsSource == null) { c.ItemsSource = new[] { "" }.Concat(values.Where(v => v.Length > 0).Distinct().OrderBy(v => v)).ToList(); c.SelectedIndex = 0; } }
        Fill(_site, _devices.Select(d => d.Site)); Fill(_building, _devices.Select(d => d.Building)); Fill(_floor, _devices.Select(d => d.Floor)); Fill(_cabinet, _devices.Select(d => d.Cabinet));
        Fill(_vendor, new[] { "Huawei", "Cisco", "Aruba", "Netgear" });
        var q = new AvailablePortQuery
        {
            Site = _site.SelectedItem as string, Building = _building.SelectedItem as string, Floor = _floor.SelectedItem as string, Cabinet = _cabinet.SelectedItem as string,
            Vendor = _vendor.SelectedItem is string v && v.Length > 0 ? Enum.Parse<Vendor>(v) : null, Vlan = int.TryParse(_vlan.Text, out var vl) ? vl : null,
            MinSpeedMbps = long.TryParse(_speed.Text, out var sp) ? sp : null, RequirePoe = _poe.IsChecked == true, IncludeAdminDisabled = _disabled.IsChecked == true,
            MediaType = _type.SelectedIndex == 1 ? PortMediaType.Rj45 : null,
            UnusedForDays = _unused.SelectedIndex switch { 1 => 7, 2 => 30, 3 => 60, 4 => 90, _ => null },
        };
        var list = AvailablePortsFinder.Find(snap.Devices, snap.Ports, q, DateTime.UtcNow).Where(a => _type.SelectedIndex != 2 || a.Fiber).ToList();
        _rows.ReplaceWith(list);
        _summary.Text = $"{list.Count} port(s): {list.Count(a => a.Class == AvailabilityClass.Available)} available, {list.Count(a => a.Class == AvailabilityClass.AdminDisabled)} admin-disabled, {list.Count(a => a.PoeAvailable)} PoE-capable, {list.Count(a => a.Fiber)} fiber, {list.Count(a => a.NeverConnected)} never used since monitoring started.";
        _capacity.Children.Clear();
        var bars = new BarChart { LabelWidth = 160 };
        var cap = AvailablePortsFinder.Capacity(snap.Devices, snap.Ports, DateTime.UtcNow);
        bars.Items = cap.Select(c => new BarItem { Label = c.Device.Hostname, Value = c.UsedPercent, Max = 100, ValueText = $"{c.UsedPercent:0}% used · {c.Available} free", BrushKey = c.UsedPercent >= 95 ? "Error" : c.UsedPercent >= 80 ? "Warn" : "Ok" }).ToList();
        _capacity.Children.Add(bars);
        foreach (var c in cap.Where(c => c.UsedPercent >= 80)) _capacity.Children.Add(Ui.Text($"{c.Device}: {c.Recommendation}", 12.5, false, "Warn"));
    }

    async Task ReserveAsync(Port p)
    {
        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
        if (p.Reserved) { p.Reserved = false; p.ReservedFor = ""; }
        else
        {
            var why = Prompt.Show("Reserve port", $"Intended use for {p.Name}:", "");
            if (string.IsNullOrWhiteSpace(why)) return;
            p.Reserved = true; p.ReservedFor = why; p.ReservedBy = AppHost.User.Account; p.ReservedUtc = DateTime.UtcNow;
        }
        await AppHost.Store.UpdatePortAsync(p);
        await RefreshAsync();
    }
}

public sealed class FuncConverter : IValueConverter
{
    readonly Func<object?, object?> _f;
    public FuncConverter(Func<object?, object?> f) { _f = f; }
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) { try { return _f(value)?.ToString() ?? ""; } catch { return ""; } }
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>MAC/IP locator (spec §15).</summary>
public sealed class LocatorPage : PageBase
{
    readonly TextBox _q = new() { Width = 360 };
    readonly StackPanel _results = new();
    public LocatorPage()
    {
        _q.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await LocateAsync(); };
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.locator"), "Search by MAC address (any format), IP address, hostname, interface description or VLAN. Uplink ports are never reported as an endpoint's final location."),
            Ui.Card(Ui.Row(_q, Ui.Button(Loc.T("locate"), async () => await LocateAsync(), "", accent: true))), _results));
    }
    protected override Task LoadAsync() => Task.CompletedTask;

    public async Task LocateAsync(string? query = null)
    {
        if (query != null) _q.Text = query;
        _results.Children.Clear();
        var hits = await AppHost.Get<EndpointLocator>().LocateAsync(Project!.Id, _q.Text);
        if (hits.Count == 0) { _results.Children.Add(Ui.Card(Ui.Muted("Not found in collected MAC address tables or ARP tables. The endpoint may be silent, behind an unmonitored device, or tables were not collected yet (MAC tables refresh every 5 minutes)."))); return; }
        foreach (var h in hits)
        {
            var s = new StackPanel();
            s.Children.Add(Ui.Row(Ui.Badge(h.Status, h.Current ? "Ok" : "PortDisconnected"), Ui.Badge(h.IsEdgePort ? "Edge port" : "Uplink", h.IsEdgePort ? "Accent" : "Warn"), Ui.Text($"{h.Mac}  {h.IpAddress}  {h.Hostname}", 15, true)));
            s.Children.Add(Ui.Text($"Switch {h.Switch?.Hostname} ({h.Switch?.ManagementIp}) · port {h.PortName} · VLAN {h.Vlan}", 13));
            s.Children.Add(Ui.Text($"Site {h.Switch?.Site} · building {h.Switch?.Building} · floor {h.Switch?.Floor} · cabinet {h.Switch?.Cabinet}", 12.5, false, "TextMuted"));
            s.Children.Add(Ui.Text($"Manufacturer: {(h.Manufacturer.Length > 0 ? h.Manufacturer : "unknown (import the IEEE OUI file in Settings → Data)")} · first seen {h.FirstSeenUtc.ToLocalTime():g} · last seen {h.LastSeenUtc.ToLocalTime():g}", 12.5, false, "TextMuted", true));
            s.Children.Add(Ui.Text(h.Confidence, 12.5, true, h.IsEdgePort ? "Ok" : "Warn"));
            foreach (var pl in h.PreviousLocations) s.Children.Add(Ui.Text("Previously: " + pl, 12, false, "TextMuted"));
            if (h.Switch != null) s.Children.Add(Ui.Button("Open port", () => MainWindow.Instance?.OpenPort(h.Switch.Id, h.Port?.IfIndex), ""));
            _results.Children.Add(Ui.Card(s));
        }
    }
}

public sealed class AlarmRow
{
    public required Alarm A { get; init; }
    public string Severity => A.Severity.ToString();
    public string SevBrush => Ui.SeverityBrush(A.Severity);
    public string Type => A.Type.ToString();
    public string Device => A.DeviceName;
    public string Port => A.PortName;
    public string Message => A.Message;
    public string First => A.FirstSeenUtc.ToLocalTime().ToString("g");
    public string Last => A.LastSeenUtc.ToLocalTime().ToString("g");
    public int Count => A.Count;
    public string State => A.Cleared ? "Cleared" : A.Suppressed ? "Suppressed" : A.Acknowledged ? $"Ack by {A.AcknowledgedBy}" : "Active";
    public string Group => A.ParentAlarmId != null ? "↳ grouped under upstream failure" : "";
    public string Assigned => A.AssignedTo;
    public string Comment => A.Comment;
    public string Data => A.Origin == DataOrigin.Simulated ? "Simulated" : "Live";
}

/// <summary>Alarms and events (spec §25).</summary>
public sealed class AlarmsPage : PageBase
{
    readonly ObservableCollection<AlarmRow> _rows = new();
    readonly CheckBox _history = new() { Content = "Include cleared (30 days)" };
    readonly DataGrid _grid;
    public AlarmsPage()
    {
        _grid = Ui.Grid(_rows, ("Type", "Type", 170), ("Device", "Device", 120), ("Port", "Port", 140), ("Message", "Message", 380), ("Correlation", "Group", 190), ("First seen", "First", 120), ("Last seen", "Last", 120), ("Count", "Count", 55), ("State", "State", 130), ("Assigned", "Assigned", 100), ("Comment", "Comment", 160), ("Data", "Data", 75));
        _grid.Columns.Insert(0, Ui.StatusColumn("Severity", "Severity", "SevBrush", 100));
        _history.Checked += async (_, _) => await RefreshAsync(); _history.Unchecked += async (_, _) => await RefreshAsync();
        _grid.MouseDoubleClick += (_, _) => { if (_grid.SelectedItem is AlarmRow { A.DeviceId: { } id } r) MainWindow.Instance?.OpenPort(id, r.A.IfIndex); };
        Content = new DockPanel
        {
            Margin = new Thickness(20, 16, 12, 16),
            Children =
            {
                Top(Ui.PageHeader(Loc.T("nav.alarms"), "Duplicate conditions are grouped into one alarm (count, last seen). Downstream switch alarms are grouped under the probable upstream failure. Maintenance windows suppress notifications.",
                    _history,
                    Ui.Button("Acknowledge", async () => await UpdateAsync(a => { a.Acknowledged = true; a.AcknowledgedBy = AppHost.User.Account; }), ""),
                    Ui.Button("Assign…", async () => { var who = Prompt.Show("Assign alarm", "Engineer:", AppHost.User.Account); if (who != null) await UpdateAsync(a => a.AssignedTo = who); }, ""),
                    Ui.Button("Comment…", async () => { var c = Prompt.Show("Alarm comment", "Comment:", ""); if (c != null) await UpdateAsync(a => a.Comment = (a.Comment + " " + c).Trim()); }, ""),
                    Ui.Button("Suppress", async () => await UpdateAsync(a => a.Suppressed = !a.Suppressed), ""),
                    Ui.Button("Maintenance window…", async () => await MaintenanceAsync(), ""))),
                _grid,
            },
        };
    }

    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }

    protected override async Task LoadAsync()
    {
        var list = await AppHost.Store.GetAlarmsAsync(Project!.Id, _history.IsChecked != true, _history.IsChecked == true ? DateTime.UtcNow.AddDays(-30) : null);
        _rows.ReplaceWith(list.OrderBy(a => a.Cleared).ThenBy(a => a.ParentAlarmId != null).ThenBy(a => a.Severity).ThenByDescending(a => a.LastSeenUtc).Select(a => new AlarmRow { A = a }));
    }

    async Task UpdateAsync(Action<Alarm> change)
    {
        if (!AppHost.RequirePermission(Permission.AcknowledgeAlarms)) return;
        foreach (AlarmRow r in _grid.SelectedItems) { change(r.A); await AppHost.Store.SaveAlarmAsync(r.A); }
        await RefreshAsync();
    }

    async Task MaintenanceAsync()
    {
        if (!AppHost.RequirePermission(Permission.AcknowledgeAlarms)) return;
        var hours = Prompt.Show("Maintenance window", "Suppress notifications for the selected switch(es) (or the whole project if none selected) for how many hours?", "2");
        if (!double.TryParse(hours, out var h) || h <= 0) return;
        var engine = AppHost.Get<AlarmEngine>();
        var windows = await engine.MaintenanceWindowsAsync(Project!.Id);
        var devices = _grid.SelectedItems.Cast<AlarmRow>().Select(r => r.A.DeviceId).Distinct().ToList();
        if (devices.Count == 0) devices.Add(null);
        foreach (var d in devices) windows.Add(new MaintenanceWindow { DeviceId = d, StartUtc = DateTime.UtcNow, EndUtc = DateTime.UtcNow.AddHours(h), Reason = $"Set by {AppHost.User.Account}" });
        await engine.SaveMaintenanceWindowsAsync(Project.Id, windows);
        Toast.Ok($"Maintenance window active for {h:0.#} h.");
    }
}
