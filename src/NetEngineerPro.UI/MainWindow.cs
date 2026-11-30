using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NetEngineerPro.Core.Models;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;
using NetEngineerPro.UI.Pages;

namespace NetEngineerPro.UI;

/// <summary>A navigation entry. <see cref="Planned"/> marks modules of later phases (shown honestly, never as working).</summary>
public sealed record NavItem(string Key, string Glyph, Func<PageBase> Factory, string Status = "");

/// <summary>Main shell: collapsible sidebar with the 31 modules, project selector, global search, mode/language/theme, tabbed pages.</summary>
public sealed class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    readonly TabControl _tabs = new() { Margin = new Thickness(0) };
    readonly StackPanel _nav = new();
    readonly ColumnDefinition _navCol = new() { Width = new GridLength(232) };
    readonly ComboBox _projects = new() { Width = 240, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _toast = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly TextBlock _monitor = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), FontSize = 12 };
    readonly Border _simBanner = new() { Padding = new Thickness(12, 5, 12, 5) };
    readonly Button _modeButton = new();
    readonly ObservableCollection<NetworkProject> _projectList = new();
    bool _collapsed;
    readonly NotificationPopup _popup = new();

    public static readonly NavItem[] Items =
    {
        new("dashboard", "", () => new DashboardPage()),
        new("discovery", "", () => new DiscoveryPage()),
        new("devices", "", () => new DevicesPage()),
        new("ports", "", () => new PortMonitorPage()),
        new("faults", "", () => new FaultsPage()),
        new("available", "", () => new AvailablePortsPage()),
        new("topology", "", () => new TopologyPage()),
        new("path", "", () => new PathFinderPage()),
        new("locator", "", () => new LocatorPage()),
        new("vlan", "", () => new VlanPage(), "partial"),
        new("stp", "", () => new StpPage(), "partial"),
        new("lag", "", () => new LagPage(), "partial"),
        new("ipam", "", () => new PlannedPage("ipam", "Phase 3", "Integrated IPv4/IPv6 address management (subnets, reservations, DHCP/DNS integration, conflicts, history, Excel/CSV import)."), "planned"),
        new("performance", "", () => new PerformancePage()),
        new("traffic", "", () => new TrafficPage(), "partial"),
        new("poe", "", () => new PoePage()),
        new("fiber", "", () => new FiberPage()),
        new("backups", "", () => new BackupsPage()),
        new("templates", "", () => new PlannedPage("templates", "Phase 3–4", "Manufacturer-specific configuration templates and bulk operations with compatibility validation, previews, approvals, per-device results and rollback."), "planned"),
        new("ssh", "", () => new SshPage()),
        new("toolbox", "", () => new ToolboxPage()),
        new("inventory", "", () => new InventoryPage(), "partial"),
        new("rack", "", () => new PlannedPage("rack", "Phase 4", "Graphical rack, patch panel and cable documentation with drag-and-drop placement and label printing."), "planned"),
        new("security", "", () => new SecurityPage(), "partial"),
        new("firmware", "", () => new FirmwarePage(), "partial"),
        new("alarms", "", () => new AlarmsPage()),
        new("timeline", "", () => new TimelinePage()),
        new("incidents", "", () => new PlannedPage("incidents", "Phase 4", "Incident tickets created from alarms, assignment, notes, root cause, MTTD/MTTR statistics and ITSM integration."), "planned"),
        new("reports", "", () => new ReportsPage()),
        new("ai", "", () => new AssistantPage()),
        new("settings", "", () => new SettingsPage()),
    };

    public MainWindow()
    {
        Instance = this;
        Title = "NetEngineer Pro";
        Width = 1440; Height = 900; MinWidth = 1000; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (AppHost.Smoke) WindowState = WindowState.Maximized;
        Icon = new BitmapImage(new Uri("pack://application:,,,/NetEngineerPro;component/Assets/app.png"));
        SetResourceReference(BackgroundProperty, "Bg");
        FlowDirection = Loc.Flow;
        Content = Build();
        Loc.Changed += () => Dispatcher.Invoke(Rebuild);
        AppHost.ProjectChanged += () => Dispatcher.Invoke(OnProjectChanged);
        Toast.Shown += (kind, msg) => { _toast.Text = msg; _toast.SetResourceReference(TextBlock.ForegroundProperty, kind == "error" ? "Error" : kind == "ok" ? "Ok" : "TextMuted"); };
        Loaded += async (_, _) => { await LoadProjectsAsync(); Open("dashboard"); StartAlarmWatcher(); };
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Open("dashboard")), Key.D1, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Open("ports")), Key.D2, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Open("faults")), Key.D3, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Open("locator")), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => { if (_tabs.SelectedItem is TabItem t) CloseTab(t); }), Key.W, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(async () => { if (_tabs.SelectedItem is TabItem { Content: PageBase p }) await p.RefreshAsync(); }), Key.F5, ModifierKeys.None));
    }

    static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    UIElement Build()
    {
        foreach (var e in new FrameworkElement[] { _tabs, _nav, _projects, _toast, _monitor, _simBanner, _modeButton, _popup }) Detach(e);
        if (Content is Grid old) old.ColumnDefinitions.Clear();
        var root = new Grid();
        root.ColumnDefinitions.Add(_navCol);
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        // Sidebar
        var side = new DockPanel();
        side.SetResourceReference(Panel.BackgroundProperty, "NavBg");
        Grid.SetRowSpan(side, 4);
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 12, 8, 12) };
        brand.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/NetEngineerPro;component/Assets/app.png")), Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0) });
        var bt = Ui.Text("NetEngineer Pro", 15, true, "NavText"); brand.Children.Add(bt);
        DockPanel.SetDock(brand, Dock.Top); side.Children.Add(brand);
        var toggle = new Button { Content = Ui.Icon("", 14, "NavText"), Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 6), ToolTip = "Collapse / expand navigation" };
        toggle.Click += (_, _) => SetCollapsed(!_collapsed);
        DockPanel.SetDock(toggle, Dock.Top); side.Children.Add(toggle);
        BuildNav();
        side.Children.Add(new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(side);

        // Top bar
        var top = new DockPanel { LastChildFill = false, Margin = new Thickness(12, 0, 12, 0) };
        top.SetResourceReference(Panel.BackgroundProperty, "Bg");
        Grid.SetColumn(top, 1);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Ui.Text(Loc.T("project"), 12, false, "TextMuted"));
        _projects.ItemsSource = _projectList; _projects.DisplayMemberPath = "Name";
        _projects.SelectionChanged += async (_, _) => { if (_projects.SelectedItem is NetworkProject p && p.Id != AppHost.Project?.Id) await AppHost.SwitchProjectAsync(p); };
        left.Children.Add(_projects);
        var search = new TextBox { Width = 360, ToolTip = Loc.T("search") };
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter && search.Text.Trim().Length > 0) { OpenSearch(search.Text.Trim()); } };
        var searchWrap = new Grid();
        var ph = Ui.Text(Loc.T("search"), 12, false, "TextMuted"); ph.Margin = new Thickness(8, 0, 0, 0); ph.IsHitTestVisible = false;
        search.TextChanged += (_, _) => ph.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        searchWrap.Children.Add(search); searchWrap.Children.Add(ph);
        left.Children.Add(searchWrap);
        DockPanel.SetDock(left, Dock.Left); top.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _monitor.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        right.Children.Add(_monitor);
        UpdateModeButton();
        _modeButton.Click += (_, _) => ToggleMode();
        right.Children.Add(_modeButton);
        var lang = Ui.Button(Loc.IsRtl ? "English" : "العربية", async () => { Loc.Set(Loc.IsRtl ? "en" : "ar"); await SavePrefs(); }, "");
        lang.ToolTip = Loc.T("language");
        right.Children.Add(lang);
        right.Children.Add(Ui.Button("", async () => { AppHost.ApplyTheme(!AppHost.Dark); await SavePrefs(); }, ""));
        var user = Ui.Text($"{AppHost.User.Account} · {AppHost.User.Role}", 12, false, "TextMuted"); user.Margin = new Thickness(8, 0, 0, 0);
        right.Children.Add(user);
        DockPanel.SetDock(right, Dock.Right); top.Children.Add(right);
        root.Children.Add(top);

        // Simulation banner
        _simBanner.SetResourceReference(Border.BackgroundProperty, "SimBanner");
        _simBanner.Child = Ui.Text("⚠ " + Loc.T("simulated") + " — data on every page is simulated and is never mixed with live monitoring.", 12.5, true, "SimBannerText");
        Grid.SetColumn(_simBanner, 1); Grid.SetRow(_simBanner, 1);
        root.Children.Add(_simBanner);

        Grid.SetColumn(_tabs, 1); Grid.SetRow(_tabs, 2);
        root.Children.Add(_tabs);

        var status = new DockPanel();
        status.SetResourceReference(Panel.BackgroundProperty, "Surface2");
        Grid.SetColumn(status, 1); Grid.SetRow(status, 3);
        _toast.FontSize = 12;
        status.Children.Add(_toast);
        root.Children.Add(status);
        root.Children.Add(_popup);
        Grid.SetColumnSpan(_popup, 2); Grid.SetRowSpan(_popup, 4);
        OnProjectChanged();
        return root;
    }

    void BuildNav()
    {
        _nav.Children.Clear();
        foreach (var item in Items)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Ui.Icon(item.Glyph, 15, "NavText"); icon.Width = 22; sp.Children.Add(icon);
            if (!_collapsed)
            {
                var label = Ui.Text(Loc.T("nav." + item.Key), 13, false, "NavText"); label.Margin = new Thickness(8, 0, 0, 0); sp.Children.Add(label);
                if (item.Status == "planned") { var b = Ui.Badge(Loc.T("planned"), "NavSelected", "NavText"); b.Margin = new Thickness(8, 0, 0, 0); sp.Children.Add(b); }
            }
            var rb = new RadioButton { Content = sp, GroupName = "nav", Tag = item.Key, ToolTip = Loc.T("nav." + item.Key) + (item.Status == "planned" ? " (" + Loc.T("planned") + ")" : item.Status == "partial" ? " (" + Loc.T("partial") + ")" : "") };
            rb.SetResourceReference(StyleProperty, "NavButton");
            rb.Checked += (_, _) => Open(item.Key);
            _nav.Children.Add(rb);
        }
    }

    void SetCollapsed(bool c)
    {
        _collapsed = c;
        _navCol.Width = new GridLength(c ? 56 : 232);
        BuildNav();
    }

    void Rebuild()
    {
        var open = _tabs.Items.OfType<TabItem>().Select(t => (t.Content as PageBase)?.Key).Where(k => k != null).ToList();
        var selected = (_tabs.SelectedItem as TabItem)?.Content is PageBase sp ? sp.Key : "dashboard";
        _tabs.Items.Clear();
        FlowDirection = Loc.Flow;
        Content = Build();
        foreach (var k in open.Where(k => Items.Any(i => i.Key == k))) Open(k!);
        Open(Items.Any(i => i.Key == selected) ? selected : "dashboard");
        _ = LoadProjectsAsync();
    }

    public Task ReloadProjectsAsync() => LoadProjectsAsync();

    async Task LoadProjectsAsync()
    {
        _projectList.ReplaceWith(await AppHost.Store.GetProjectsAsync());
        _projects.SelectedItem = _projectList.FirstOrDefault(p => p.Id == AppHost.Project?.Id);
    }

    void OnProjectChanged()
    {
        _simBanner.Visibility = AppHost.Project?.IsSimulation == true ? Visibility.Visible : Visibility.Collapsed;
        _monitor.Text = $"Monitoring: {App.MonitoringMode}";
        foreach (var t in _tabs.Items.OfType<TabItem>()) if (t.Content is PageBase p) _ = p.RefreshAsync();
        if (_projects.SelectedItem is NetworkProject sel && sel.Id != AppHost.Project?.Id) _projects.SelectedItem = _projectList.FirstOrDefault(p => p.Id == AppHost.Project?.Id);
    }

    void UpdateModeButton()
    {
        var change = AppHost.User.ChangeModeEnabled;
        _modeButton.Content = Ui.Text((change ? "🔓 " : "🔒 ") + Loc.T(change ? "changemode" : "readonly"), 12.5, true, change ? "Warn" : "Text");
        _modeButton.ToolTip = change ? "Configuration changes and disruptive tests are allowed (with confirmation). Click to return to read-only monitoring."
                                     : "Read-only monitoring (default). Click to enable configuration-changing operations for this session.";
    }

    void ToggleMode()
    {
        if (!AppHost.User.ChangeModeEnabled)
        {
            if (!Security.RolePolicy.Can(AppHost.User.Role, Permission.ChangePortState)) { MessageBox.Show($"Your role ({AppHost.User.Role}) is read-only.", "NetEngineer Pro"); return; }
            if (MessageBox.Show("Enable Change mode?\n\nConfiguration changes, PoE restarts, port enable/disable and disruptive cable tests become available. Every action still requires confirmation and is written to the audit log.",
                                "NetEngineer Pro", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }
        AppHost.User.ChangeModeEnabled = !AppHost.User.ChangeModeEnabled;
        UpdateModeButton();
    }

    async Task SavePrefs() => await AppHost.SavePreferencesAsync(new AppHost.Preferences { Language = Loc.Language, Dark = AppHost.Dark, SidebarCollapsed = _collapsed });

    /// <summary>Opens (or focuses) a module tab.</summary>
    public PageBase Open(string key)
    {
        var existing = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Content as PageBase)?.Key == key && (t.Content as PageBase)?.Singleton == true);
        if (existing != null) { _tabs.SelectedItem = existing; SyncNav(key); return (PageBase)existing.Content; }
        var item = Items.First(i => i.Key == key);
        var page = item.Factory();
        page.Key = key;
        return AddTab(page, Loc.T("nav." + key), item.Glyph);
    }

    public PageBase AddTab(PageBase page, string title, string glyph)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = Ui.Icon(glyph, 12); ic.Margin = new Thickness(0, 0, 6, 0); header.Children.Add(ic);
        header.Children.Add(Ui.Text(title, 12.5));
        var tab = new TabItem { Content = page };
        var close = new Button { Content = Ui.Icon("", 9), Padding = new Thickness(3), Margin = new Thickness(8, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = Loc.T("close") };
        close.Click += (_, _) => CloseTab(tab);
        header.Children.Add(close);
        tab.Header = header;
        _tabs.Items.Add(tab);
        _tabs.SelectedItem = tab;
        // Keep the tab strip usable: close the least recently added tabs beyond 10.
        while (_tabs.Items.Count > 10 && _tabs.Items[0] is TabItem oldest && oldest != tab) CloseTab(oldest);
        SyncNav(page.Key);
        _ = page.RefreshAsync();
        return page;
    }

    void CloseTab(TabItem t)
    {
        if (t.Content is PageBase p) p.OnClosed();
        _tabs.Items.Remove(t);
    }

    void SyncNav(string key)
    {
        foreach (var rb in _nav.Children.OfType<RadioButton>())
            if ((string)rb.Tag == key && rb.IsChecked != true) rb.IsChecked = true;
    }

    public PortMonitorPage OpenPort(Guid deviceId, int? ifIndex)
    {
        var page = (PortMonitorPage)Open("ports");
        _ = page.ShowDeviceAsync(deviceId, ifIndex);
        return page;
    }

    void OpenSearch(string q) => AddTab(new SearchPage(q) { Key = "search:" + q, Singleton = false }, "🔎 " + q, "");

    /// <summary>Windows desktop notifications: a popup for new critical/major alarms (polled from the shared database).</summary>
    void StartAlarmWatcher()
    {
        var seen = new HashSet<Guid>();
        var first = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += async (_, _) =>
        {
            if (AppHost.Project == null) return;
            try
            {
                var active = await AppHost.Store.GetAlarmsAsync(AppHost.Project.Id, true);
                foreach (var a in active.Where(a => a.Severity <= Severity.Major && !a.Acknowledged && a.ParentAlarmId == null))
                    if (seen.Add(a.Id) && !first) _popup.Show(a);
                first = false;
            }
            catch { }
        };
        timer.Start();
    }
}

/// <summary>In-window notification card for new alarms (bottom-right corner).</summary>
public sealed class NotificationPopup : Border
{
    readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(8) };
    public NotificationPopup()
    {
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Bottom; Margin = new Thickness(0, 0, 18, 40);
        Width = 360; CornerRadius = new CornerRadius(8); Padding = new Thickness(14); BorderThickness = new Thickness(1); Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "Surface"); SetResourceReference(BorderBrushProperty, "Error");
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, Opacity = 0.3, ShadowDepth = 3 };
        _hide.Tick += (_, _) => { Visibility = Visibility.Collapsed; _hide.Stop(); };
        MouseLeftButtonUp += (_, _) => { Visibility = Visibility.Collapsed; MainWindow.Instance?.Open("alarms"); };
    }

    public void Show(Alarm a)
    {
        Child = Ui.Col(Ui.Text($"{a.Severity}: {a.Type}", 13, true, Ui.SeverityBrush(a.Severity)), Ui.Text(a.Message, 12, false, "Text", true), Ui.Muted(a.Origin == DataOrigin.Simulated ? "Simulated alarm · click to open Alarms" : "Click to open Alarms"));
        Visibility = Visibility.Visible;
        _hide.Stop(); _hide.Start();
        System.Media.SystemSounds.Exclamation.Play();
    }
}
