using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NetEngineerPro.AI;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Database;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.Security;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Pages;

/// <summary>Report centre (spec §37): every report kind, preview, PDF/XLSX/CSV/HTML export.</summary>
public sealed class ReportsPage : PageBase
{
    readonly ListBox _kinds = new() { Width = 300, Height = 520 };
    readonly ComboBox _site = new() { Width = 160 };
    readonly WebBrowser _preview = new() { Height = 560 };
    ReportDocument? _doc;

    public ReportsPage()
    {
        _kinds.ItemsSource = Enum.GetValues<ReportKind>().Select(ReportBuilder.Title).ToList();
        _kinds.SetResourceReference(BackgroundProperty, "Surface"); _kinds.SetResourceReference(ForegroundProperty, "Text");
        _kinds.SelectionChanged += async (_, _) => await BuildAsync();
        var body = new DockPanel();
        var left = Ui.Col(Ui.Text("Report", 13, true), _kinds); left.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(left, Dock.Left);
        body.Children.Add(left);
        body.Children.Add(new Border { BorderThickness = new Thickness(1), Child = _preview }.Brush(Border.BorderBrushProperty, "BorderC"));
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.reports"), "Reports contain collected data only; values never collected appear as “—”. Simulated projects are watermarked.", Ui.Text("Site ", 13), _site,
                Ui.Button(Loc.T("export") + "…", () => { if (_doc != null) ExportDialog.Export(_doc, _doc.Title.Replace(' ', '-').ToLowerInvariant()); }, "", accent: true)),
            Ui.Card(body)));
    }

    public ReportKind? Selected => _kinds.SelectedIndex < 0 ? null : Enum.GetValues<ReportKind>()[_kinds.SelectedIndex];

    protected override async Task LoadAsync()
    {
        var devices = await AppHost.Store.GetDevicesAsync(Project!.Id);
        if (_site.ItemsSource == null) { _site.ItemsSource = new[] { "All sites" }.Concat(devices.Select(d => d.Site).Where(s => s.Length > 0).Distinct()).ToList(); _site.SelectedIndex = 0; }
        if (_kinds.SelectedIndex < 0) _kinds.SelectedIndex = 0; else await BuildAsync();
    }

    public async Task BuildAsync()
    {
        if (Selected is not { } k || Project == null) return;
        _doc = await AppHost.Get<ReportBuilder>().BuildAsync(Project, k, _site.SelectedIndex > 0 ? _site.SelectedItem as string : null, AppHost.User.Account);
        try { _preview.NavigateToString(ReportRenderers.Html(_doc)); } catch { }
    }
}

/// <summary>NetEngineer AI chat (spec §35). Answers separate facts, hypotheses, next steps and missing information; it never applies changes.</summary>
public sealed class AssistantPage : PageBase
{
    readonly StackPanel _chat = new();
    readonly ScrollViewer _scroll;
    readonly TextBox _q = new() { MinWidth = 520, FontSize = 14, Padding = new Thickness(8, 6, 8, 6) };

    public AssistantPage()
    {
        _scroll = new ScrollViewer { Content = _chat, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 500 };
        _q.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await AskAsync(_q.Text); };
        var examples = new WrapPanel();
        foreach (var x in NetEngineerAssistant.ExampleQuestions.Take(12)) { var b = Ui.Button(x, async () => await AskAsync(x)); b.FontSize = 11.5; examples.Children.Add(b); }
        Content = Ui.Scroll(Ui.Col(
            Ui.PageHeader(Loc.T("nav.ai"), "Answers come from the local analysis engine using collected evidence. An optional AI provider (e.g. a local Ollama server) can be enabled in Settings; it only receives redacted summaries and can never execute commands."),
            examples,
            Ui.Card(_scroll),
            Ui.Row(_q, Ui.Button("Ask", async () => await AskAsync(_q.Text), "", accent: true))));
    }
    protected override Task LoadAsync() => Task.CompletedTask;

    public async Task AskAsync(string question)
    {
        question = question.Trim();
        if (question.Length == 0 || Project == null) return;
        _q.Clear();
        _chat.Children.Add(Bubble(Ui.Text(question, 13.5, true), true));
        var thinking = Ui.Muted("Analyzing collected data…");
        _chat.Children.Add(thinking); _scroll.ScrollToEnd();
        AssistantAnswer a;
        try { a = await AppHost.Get<NetEngineerAssistant>().AskAsync(Project, question); }
        catch (Exception e) { _chat.Children.Remove(thinking); _chat.Children.Add(Bubble(Ui.Text("The assistant could not answer: " + e.Message, 13, false, "Error", true), false)); return; }
        _chat.Children.Remove(thinking);
        var s = new StackPanel();
        if (a.Simulated) s.Children.Add(Ui.Badge(Loc.T("simulated"), "SimBanner", "SimBannerText"));
        s.Children.Add(Ui.Text(a.Summary, 13.5, true, "Text", true));
        void Section(string title, List<string> items, string tone)
        {
            if (items.Count == 0) return;
            s.Children.Add(Ui.Text(title, 12.5, true, tone));
            foreach (var i in items) s.Children.Add(Ui.Text("• " + i, 12.5, false, "Text", true));
        }
        Section("Facts (from collected data)", a.Facts, "Ok");
        Section("Hypotheses (interpretation — verify)", a.Hypotheses, "Warn");
        Section("Recommended next steps", a.NextSteps, "Accent");
        Section("Missing information", a.MissingInformation, "TextMuted");
        s.Children.Add(Ui.Muted("Source: " + a.Source));
        _chat.Children.Add(Bubble(s, false));
        _scroll.ScrollToEnd();
    }

    static Border Bubble(UIElement content, bool user)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(user ? 120 : 0, 4, user ? 0 : 120, 4), Child = content, HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        b.SetResourceReference(Border.BackgroundProperty, user ? "Selection" : "Surface2");
        if (content is TextBlock tb) tb.TextWrapping = TextWrapping.Wrap;
        return b;
    }
}

/// <summary>Global search results (spec §38): switches, ports, descriptions, VLANs, MAC, IP, alarms.</summary>
public sealed class SearchPage : PageBase
{
    readonly string _q;
    readonly StackPanel _root = new();
    public SearchPage(string q) { _q = q; Content = Ui.Scroll(_root); }

    protected override async Task LoadAsync()
    {
        var q = _q;
        var snap = await Data.LoadAsync(assess: false);
        _root.Children.Clear();
        _root.Children.Add(Ui.PageHeader($"Search: {q}", null));
        bool M(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);

        var devices = snap.Devices.Where(d => M(d.Hostname) || M(d.ManagementIp) || M(d.Model) || M(d.SerialNumber) || M(d.Site) || M(d.SysLocation) || M(d.AssetTag)).ToList();
        AddSection("Switches", devices.Select(d => (UIElement)Link($"{d.Hostname} · {d.ManagementIp} · {d.Vendor} {d.Model} · {d.Site}", () => MainWindow.Instance?.OpenPort(d.Id, null))).ToList());

        var ports = snap.Physical.Where(p => M(p.Name) || M(p.Alias) || M(p.NeighborName) || M(p.SfpSerial) || (int.TryParse(q, out var v) && p.AccessVlan == v)).Take(200).ToList();
        AddSection("Ports", ports.Select(p => (UIElement)Link($"{snap.ById[p.DeviceId].Hostname} {p.Name} · {p.OperStatus} · VLAN {p.AccessVlan?.ToString() ?? "—"} · {p.Alias}", () => MainWindow.Instance?.OpenPort(p.DeviceId, p.IfIndex))).ToList());

        if (q.Length >= 4)
        {
            var hits = await AppHost.Get<EndpointLocator>().LocateAsync(Project!.Id, q);
            AddSection("Endpoints (MAC/IP)", hits.Take(50).Select(h => (UIElement)Link($"{h.Mac} {h.IpAddress} {h.Hostname} → {h.Switch?.Hostname} {h.PortName} · VLAN {h.Vlan?.ToString() ?? "—"} · {h.Status}", () => { var page = MainWindow.Instance?.Open("locator") as LocatorPage; _ = page?.LocateAsync(q); })).ToList());
        }

        var alarms = (await AppHost.Store.GetAlarmsAsync(Project!.Id, false, DateTime.UtcNow.AddDays(-30))).Where(a => M(a.Message) || M(a.DeviceName) || M(a.PortName)).Take(100).ToList();
        AddSection("Alarms (30 days)", alarms.Select(a => (UIElement)Ui.Text($"{a.FirstSeenUtc.ToLocalTime():g} · {a.Severity} · {a.DeviceName} {a.PortName} · {a.Message}{(a.Cleared ? " (cleared)" : "")}", 12.5, false, Ui.SeverityBrush(a.Severity), true)).ToList());

        if (_root.Children.Count == 1) _root.Children.Add(Ui.Muted("No results."));
    }

    void AddSection(string title, List<UIElement> items)
    {
        if (items.Count == 0) return;
        _root.Children.Add(Ui.Card(Ui.Col(items.ToArray()), $"{title} ({items.Count})"));
    }

    static UIElement Link(string text, Action click)
    {
        var t = Ui.Text(text, 12.5, false, "Accent", true);
        t.Cursor = Cursors.Hand; t.Margin = new Thickness(0, 2, 0, 2);
        t.MouseLeftButtonUp += (_, _) => click();
        return t;
    }
}

/// <summary>Settings (spec §39–§48): projects, credentials, monitoring, thresholds, notifications, users, data, health, compatibility, audit, about.</summary>
public sealed class SettingsPage : PageBase
{
    readonly TabControl _tabs = new();
    public SettingsPage()
    {
        Content = new DockPanel { Margin = new Thickness(20, 16, 12, 16), Children = { Top(Ui.PageHeader(Loc.T("nav.settings"), null)), _tabs } };
    }
    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }

    protected override async Task LoadAsync()
    {
        var sel = _tabs.SelectedIndex;
        _tabs.Items.Clear();
        Tab("Projects", await ProjectsAsync());
        Tab("Credentials", await CredentialsAsync());
        Tab("Monitoring", await MonitoringAsync());
        Tab("Notifications", await NotificationsAsync());
        Tab("Users & roles", await UsersAsync());
        Tab("AI assistant", await AiAsync());
        Tab("Data & backup", DataTab());
        Tab("Application health", await HealthAsync());
        Tab("Compatibility", Compatibility());
        Tab("Audit log", await AuditAsync());
        Tab("About", About());
        _tabs.SelectedIndex = Math.Max(0, sel);
    }

    void Tab(string header, UIElement content) => _tabs.Items.Add(new TabItem { Header = header, Content = Ui.Scroll(content) });

    public void Select(string header) { foreach (TabItem t in _tabs.Items) if ((string)t.Header == header) _tabs.SelectedItem = t; }

    // ---------------------------------------------------------------- Projects
    async Task<UIElement> ProjectsAsync()
    {
        var projects = await AppHost.Store.GetProjectsAsync();
        var g = Ui.Grid(projects.Select(p => new { p.Name, p.CompanyName, Type = p.IsSimulation ? "SIMULATION" : "Production", p.AuthorizedRanges, Created = p.CreatedUtc.ToLocalTime().ToString("d"), Current = p.Id == Project?.Id ? "●" : "" }).ToList(),
            ("", "Current", 30), ("Project", "Name", 220), ("Company", "CompanyName", 160), ("Type", "Type", 100), ("Authorized ranges", "AuthorizedRanges", 260), ("Created", "Created", 0));
        g.Height = 260;
        var cur = Project!;
        var name = new TextBox { Text = cur.Name, Width = 300 }; var company = new TextBox { Text = cur.CompanyName, Width = 300 };
        var ranges = new TextBox { Text = cur.AuthorizedRanges, Width = 420, Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var monitor = new CheckBox { Content = "Monitoring enabled for this project", IsChecked = cur.MonitoringEnabled };
        return Ui.Col(
            Ui.Card(Ui.Col(g, Ui.Row(
                Ui.Button("Switch to selected", async () => { if (g.SelectedIndex >= 0) await AppHost.SwitchProjectAsync(projects[g.SelectedIndex]); await RefreshAsync(); }, ""),
                Ui.Button("New project (setup wizard)…", async () => { var w = new SetupWizard(); if (w.ShowDialog() == true && w.CreatedProject != null) { await AppHost.SwitchProjectAsync(w.CreatedProject); await MainWindow.Instance!.ReloadProjectsAsync(); await RefreshAsync(); } }, "", accent: true),
                Ui.Button("Create demo project", async () =>
                {
                    if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                    var p = await AppHost.Get<DemoProjectFactory>().CreateAsync();
                    await AppHost.SwitchProjectAsync(p); await MainWindow.Instance!.ReloadProjectsAsync(); await RefreshAsync();
                }, ""),
                Ui.Button("Delete selected…", async () =>
                {
                    if (g.SelectedIndex < 0 || !AppHost.RequirePermission(Permission.ManageDevices)) return;
                    var p = projects[g.SelectedIndex];
                    if (Prompt.Show("Delete project", $"This permanently deletes “{p.Name}” and all of its history. Type the project name to confirm:", "") != p.Name) return;
                    await AppHost.Store.DeleteProjectAsync(p.Id);
                    await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = "Project deleted", Result = p.Name });
                    if (p.Id == Project?.Id) await AppHost.SwitchProjectAsync((await AppHost.Store.GetProjectsAsync()).FirstOrDefault());
                    await MainWindow.Instance!.ReloadProjectsAsync(); await RefreshAsync();
                }, ""))), "Projects"),
            Ui.Card(Ui.Col(
                Ui.Labeled("Name", name), Ui.Labeled("Company", company), Ui.Labeled("Authorized ranges", ranges), monitor,
                Ui.Muted("Discovery, scans, SNMP browsing and active tests are restricted to the authorized ranges (CIDR, ranges or single addresses separated by commas or new lines)."),
                Ui.Button("Save", async () =>
                {
                    if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                    _ = Core.Util.IpTools.ParseTargets(ranges.Text, out var errs);
                    if (errs.Count > 0) { Toast.Error(string.Join("; ", errs.Take(3))); return; }
                    cur.Name = name.Text.Trim(); cur.CompanyName = company.Text.Trim(); cur.AuthorizedRanges = ranges.Text.Trim(); cur.MonitoringEnabled = monitor.IsChecked == true;
                    await AppHost.Store.SaveProjectAsync(cur); await MainWindow.Instance!.ReloadProjectsAsync(); Toast.Ok("Project saved.");
                }, "", accent: true)), "Current project"));
    }

    // ---------------------------------------------------------------- Credentials
    async Task<UIElement> CredentialsAsync()
    {
        var profiles = await AppHost.Store.GetCredentialProfilesAsync(Project!.Id);
        var devices = await AppHost.Store.GetDevicesAsync(Project.Id);
        var g = Ui.Grid(profiles.Select(p => new
        {
            p.Name, Snmp = p.SnmpVersion == SnmpVersion.V3 ? $"v3 {p.SnmpV3User} ({p.SnmpAuth}/{p.SnmpPriv})" : $"{p.SnmpVersion} (community stored encrypted)",
            Ssh = p.SshUser.Length > 0 ? $"{p.SshUser}@{p.SshPort}{(p.SshPrivateKeyProtected != null ? " + key" : "")}" : "—", Enable = p.EnablePasswordProtected != null ? "Yes" : "",
            Devices = devices.Count(d => d.CredentialProfileId == p.Id),
        }).ToList(), ("Profile", "Name", 200), ("SNMP", "Snmp", 260), ("SSH", "Ssh", 200), ("Enable secret", "Enable", 100), ("Switches", "Devices", 0));
        g.Height = 260;
        var testHost = new TextBox { Width = 200 };
        var result = Ui.Muted("");
        return Ui.Col(Ui.Card(Ui.Col(
            Ui.Muted("Secrets are encrypted with Windows DPAPI (machine scope) and are never displayed, logged or exported. Leave secret fields blank when editing to keep the stored values."),
            g,
            Ui.Row(
                Ui.Button("Add…", async () => await EditCredentialAsync(null), "", accent: true),
                Ui.Button("Edit…", async () => { if (g.SelectedIndex >= 0) await EditCredentialAsync(profiles[g.SelectedIndex]); }, ""),
                Ui.Button("Delete", async () =>
                {
                    if (g.SelectedIndex < 0 || !AppHost.RequirePermission(Permission.ManageCredentials)) return;
                    var p = profiles[g.SelectedIndex];
                    if (devices.Any(d => d.CredentialProfileId == p.Id)) { Toast.Error("The profile is used by switches; assign another profile first."); return; }
                    await AppHost.Store.DeleteCredentialProfileAsync(p.Id);
                    await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, ProjectId = Project.Id, Operation = "Credential profile deleted", Result = p.Name });
                    await RefreshAsync();
                }, ""),
                Ui.Text("   Test SNMP against ", 13), testHost,
                Ui.Button("Test", async () =>
                {
                    if (g.SelectedIndex < 0 || testHost.Text.Trim().Length == 0) return;
                    var conn = AppHost.Get<DeviceConnector>();
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        using var snmp = AppHost.Get<ITransportFactory>().CreateSnmp(testHost.Text.Trim(), conn.ToSnmp(profiles[g.SelectedIndex]));
                        var v = await snmp.GetAsync("1.3.6.1.2.1.1.1.0");
                        result.Text = $"SNMP OK in {sw.ElapsedMilliseconds} ms — sysDescr: {v.AsString()}";
                    }
                    catch (Exception e) { result.Text = "SNMP test failed: " + e.Message; }
                }, "")),
            result), "Credential profiles"));
    }

    async Task EditCredentialAsync(CredentialProfile? existing)
    {
        if (!AppHost.RequirePermission(Permission.ManageCredentials)) return;
        var editor = new CredentialEditor(existing);
        var w = new Window { Title = existing == null ? "New credential profile" : "Edit credential profile", Width = 640, Height = 600, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Application.Current.MainWindow, FlowDirection = Loc.Flow };
        w.SetResourceReference(BackgroundProperty, "Bg");
        var ok = false;
        w.Content = Ui.Scroll(Ui.Col(editor, Ui.Row(Ui.Button("Save", () => { ok = true; w.Close(); }, "", accent: true), Ui.Button("Cancel", () => w.Close()))));
        w.ShowDialog();
        if (!ok) return;
        var p = editor.Build(Project!.Id);
        await AppHost.Store.SaveCredentialProfileAsync(p);
        await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, ProjectId = Project.Id, Operation = existing == null ? "Credential profile created" : "Credential profile changed", Result = p.Name });
        await RefreshAsync();
    }

    // ---------------------------------------------------------------- Monitoring & thresholds
    async Task<UIElement> MonitoringAsync()
    {
        var json = await AppHost.Store.GetSettingAsync("polling");
        var ps = string.IsNullOrEmpty(json) ? new PollingSettings() : JsonSerializer.Deserialize<PollingSettings>(json) ?? new();
        var th = AppHost.Get<DiagnosticThresholds>();
        var polForm = new PropertyForm(ps);
        var thForm = new PropertyForm(th);
        return Ui.Col(
            Ui.Card(Ui.Col(Ui.Muted("Intervals scale up automatically for large networks (×1.5 above 100 switches, ×2 above 500, ×3 above 1000). The monitoring service reloads these settings within a minute."), polForm,
                Ui.Button("Save", async () => { if (!AppHost.RequirePermission(Permission.ManageDevices)) return; polForm.Apply(); await AppHost.Store.SetSettingAsync("polling", JsonSerializer.Serialize(ps)); AppHost.Get<MonitoringScheduler>().Settings = ps; Toast.Ok("Monitoring settings saved."); }, "", accent: true)), "Polling intervals (seconds) and retention"),
            Ui.Card(Ui.Col(Ui.Muted("Thresholds used by the diagnostic engine and alarms. Optical assessments prefer each transceiver's own DOM thresholds over these defaults."), thForm,
                Ui.Button("Save", async () => { if (!AppHost.RequirePermission(Permission.ManageDevices)) return; thForm.Apply(); await AppHost.Store.SetSettingAsync("thresholds", JsonSerializer.Serialize(th)); Toast.Ok("Thresholds saved (the service applies them after restart)."); }, "", accent: true)), "Diagnostic thresholds"));
    }

    /// <summary>Simple editor for int/double/bool properties of a settings object.</summary>
    sealed class PropertyForm : WrapPanel
    {
        readonly object _target;
        readonly List<(System.Reflection.PropertyInfo P, Control C)> _fields = new();
        public PropertyForm(object target)
        {
            _target = target;
            foreach (var p in target.GetType().GetProperties().Where(p => p.CanWrite && (p.PropertyType == typeof(int) || p.PropertyType == typeof(double) || p.PropertyType == typeof(bool))))
            {
                Control c = p.PropertyType == typeof(bool) ? new CheckBox { IsChecked = (bool)p.GetValue(target)!, VerticalAlignment = VerticalAlignment.Center } : new TextBox { Width = 90, Text = Convert.ToString(p.GetValue(target), System.Globalization.CultureInfo.InvariantCulture) };
                _fields.Add((p, c));
                var label = System.Text.RegularExpressions.Regex.Replace(p.Name, "(?<=[a-z])([A-Z])", " $1");
                Children.Add(new StackPanel { Width = 380, Margin = new Thickness(0, 2, 10, 2), Children = { Ui.Labeled(label, c, 260) } });
            }
        }
        public void Apply()
        {
            foreach (var (p, c) in _fields)
            {
                if (c is CheckBox cb) p.SetValue(_target, cb.IsChecked == true);
                else if (c is TextBox tb)
                {
                    if (p.PropertyType == typeof(int) && int.TryParse(tb.Text, out var i) && i >= 0) p.SetValue(_target, i);
                    if (p.PropertyType == typeof(double) && double.TryParse(tb.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) p.SetValue(_target, d);
                }
            }
        }
    }

    // ---------------------------------------------------------------- Notifications
    async Task<UIElement> NotificationsAsync()
    {
        var n = await NotificationSettings.LoadAsync(AppHost.Store);
        var protector = AppHost.Get<ICredentialProtector>();
        var polJson = await AppHost.Store.GetSettingAsync("notification-policy");
        var pol = string.IsNullOrEmpty(polJson) ? new NotificationPolicy() : JsonSerializer.Deserialize<NotificationPolicy>(polJson) ?? new();
        var minSev = new ComboBox { ItemsSource = Enum.GetValues<Severity>(), SelectedItem = pol.MinimumSeverity, Width = 140 };
        var recov = new CheckBox { Content = "Notify when the condition recovers", IsChecked = pol.NotifyRecovery };
        var esc = new TextBox { Width = 70, Text = pol.EscalateAfterMinutes.ToString() };
        var email = new CheckBox { Content = "E-mail (SMTP)", IsChecked = n.EmailEnabled };
        var host = new TextBox { Width = 220, Text = n.SmtpHost }; var port = new TextBox { Width = 60, Text = n.SmtpPort.ToString() }; var ssl = new CheckBox { Content = "TLS", IsChecked = n.SmtpSsl };
        var user = new TextBox { Width = 200, Text = n.SmtpUser }; var pass = new PasswordBox { Width = 200 }; var from = new TextBox { Width = 220, Text = n.EmailFrom }; var to = new TextBox { Width = 300, Text = n.EmailTo };
        var teams = new CheckBox { Content = "Microsoft Teams (incoming webhook / workflow URL)", IsChecked = n.TeamsEnabled }; var teamsUrl = new PasswordBox { Width = 420 };
        var tg = new CheckBox { Content = "Telegram bot", IsChecked = n.TelegramEnabled }; var tgToken = new PasswordBox { Width = 300 }; var tgChat = new TextBox { Width = 160, Text = n.TelegramChatId };
        var wh = new CheckBox { Content = "Generic webhook (JSON POST)", IsChecked = n.WebhookEnabled }; var whUrl = new TextBox { Width = 420, Text = n.WebhookUrl };
        return Ui.Card(Ui.Col(
            Ui.Muted("Windows desktop notifications are always shown by the application. External channels are optional and require network access to the destination; secrets are stored encrypted (leave blank to keep)."),
            Ui.Labeled("Minimum severity", minSev), recov, Ui.Labeled("Escalate after (minutes)", esc),
            new Separator(), email, Ui.Labeled("SMTP server", Ui.Row(host, Ui.Text(" port ", 12), port, ssl)), Ui.Labeled("User / password", Ui.Row(user, pass)), Ui.Labeled("From", from), Ui.Labeled("To (comma separated)", to),
            new Separator(), teams, Ui.Labeled("URL", teamsUrl),
            new Separator(), tg, Ui.Labeled("Bot token / chat id", Ui.Row(tgToken, tgChat)),
            new Separator(), wh, Ui.Labeled("URL", whUrl),
            Ui.Row(
                Ui.Button("Save", async () =>
                {
                    if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                    n.EmailEnabled = email.IsChecked == true; n.SmtpHost = host.Text.Trim(); n.SmtpPort = int.TryParse(port.Text, out var pp) ? pp : 587; n.SmtpSsl = ssl.IsChecked == true; n.SmtpUser = user.Text.Trim(); n.EmailFrom = from.Text.Trim(); n.EmailTo = to.Text.Trim();
                    if (pass.Password.Length > 0) n.SmtpPasswordProtected = Convert.ToBase64String(protector.Protect(pass.Password));
                    n.TeamsEnabled = teams.IsChecked == true; if (teamsUrl.Password.Length > 0) n.TeamsWebhookUrlProtected = Convert.ToBase64String(protector.Protect(teamsUrl.Password));
                    n.TelegramEnabled = tg.IsChecked == true; n.TelegramChatId = tgChat.Text.Trim(); if (tgToken.Password.Length > 0) n.TelegramBotTokenProtected = Convert.ToBase64String(protector.Protect(tgToken.Password));
                    n.WebhookEnabled = wh.IsChecked == true; n.WebhookUrl = whUrl.Text.Trim();
                    await n.SaveAsync(AppHost.Store);
                    pol.MinimumSeverity = (Severity)minSev.SelectedItem!; pol.NotifyRecovery = recov.IsChecked == true; pol.EscalateAfterMinutes = int.TryParse(esc.Text, out var e) ? e : 30;
                    await AppHost.Store.SetSettingAsync("notification-policy", JsonSerializer.Serialize(pol));
                    Toast.Ok("Notification settings saved.");
                }, "", accent: true),
                Ui.Button("Send test notification", async () => { try { await AppHost.Get<ChannelNotificationSink>().SendTestAsync(); Toast.Ok("Test sent to enabled channels."); } catch (Exception e) { Toast.Error("Test failed: " + e.Message); } }, ""))));
    }

    // ---------------------------------------------------------------- Users
    async Task<UIElement> UsersAsync()
    {
        var users = await AppHost.Store.GetUsersAsync();
        var g = Ui.Grid(users.Select(u => new { u.WindowsAccount, u.DisplayName, u.Role, Enabled = u.Enabled ? "Yes" : "No" }).ToList(), ("Windows account", "WindowsAccount", 260), ("Display name", "DisplayName", 200), ("Role", "Role", 160), ("Enabled", "Enabled", 0));
        g.Height = 240;
        var role = new ComboBox { ItemsSource = Enum.GetValues<UserRole>(), Width = 170, SelectedIndex = 3 };
        var matrix = Ui.Grid(Enum.GetValues<Permission>().Select(p => new { Permission = p.ToString(), Admin = Y(UserRole.Administrator, p), Engineer = Y(UserRole.NetworkEngineer, p), Operator = Y(UserRole.NetworkOperator, p), Viewer = Y(UserRole.ReadOnlyViewer, p), Auditor = Y(UserRole.Auditor, p) }).ToList(),
            ("Permission", "Permission", 220), ("Administrator", "Admin", 100), ("Network Engineer", "Engineer", 120), ("Network Operator", "Operator", 120), ("Read-Only Viewer", "Viewer", 120), ("Auditor", "Auditor", 0));
        return Ui.Col(Ui.Card(Ui.Col(
            Ui.Muted("Users are identified by their Windows account. The first account to start the application becomes Administrator; new accounts start as Read-Only Viewer."),
            g,
            Ui.Row(Ui.Text("Set role ", 13), role,
                Ui.Button("Apply", async () =>
                {
                    if (g.SelectedIndex < 0 || !AppHost.RequirePermission(Permission.ManageUsers)) return;
                    var u = users[g.SelectedIndex];
                    if (u.Role == UserRole.Administrator && (UserRole)role.SelectedItem! != UserRole.Administrator && users.Count(x => x.Role == UserRole.Administrator && x.Enabled) <= 1) { Toast.Error("At least one enabled Administrator is required."); return; }
                    var old = u.Role; u.Role = (UserRole)role.SelectedItem!;
                    await AppHost.Store.SaveUserAsync(u);
                    await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = "User role changed", PreviousConfiguration = $"{u.WindowsAccount}: {old}", ProposedConfiguration = $"{u.WindowsAccount}: {u.Role}", Result = "OK" });
                    await RefreshAsync();
                }, ""),
                Ui.Button("Add user…", async () =>
                {
                    if (!AppHost.RequirePermission(Permission.ManageUsers)) return;
                    var acc = Prompt.Show("Add user", "Windows account (DOMAIN\\user):", "");
                    if (string.IsNullOrWhiteSpace(acc)) return;
                    await AppHost.Store.SaveUserAsync(new AppUser { WindowsAccount = acc.Trim(), DisplayName = acc.Trim(), Role = (UserRole)role.SelectedItem! });
                    await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = "User added", ProposedConfiguration = $"{acc}: {role.SelectedItem}", Result = "OK" });
                    await RefreshAsync();
                }, ""),
                Ui.Button("Enable/disable", async () =>
                {
                    if (g.SelectedIndex < 0 || !AppHost.RequirePermission(Permission.ManageUsers)) return;
                    var u = users[g.SelectedIndex];
                    if (u.WindowsAccount.Equals(AppHost.User.Account, StringComparison.OrdinalIgnoreCase)) { Toast.Error("You cannot disable your own account."); return; }
                    u.Enabled = !u.Enabled; await AppHost.Store.SaveUserAsync(u);
                    await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = u.Enabled ? "User enabled" : "User disabled", Result = u.WindowsAccount });
                    await RefreshAsync();
                }, ""))), "Users"),
            Ui.Card(matrix, "Role permissions"));
    }

    static string Y(UserRole r, Permission p) => RolePolicy.Can(r, p) ? "✔" : "";

    // ---------------------------------------------------------------- AI
    async Task<UIElement> AiAsync()
    {
        var json = await AppHost.Store.GetSettingAsync("ai");
        var s = string.IsNullOrEmpty(json) ? new ExternalAiSettings() : JsonSerializer.Deserialize<ExternalAiSettings>(json) ?? new();
        var en = new CheckBox { Content = "Use an AI provider for free-form questions (optional)", IsChecked = s.Enabled };
        var ep = new TextBox { Width = 420, Text = s.Endpoint }; var model = new TextBox { Width = 200, Text = s.Model }; var key = new PasswordBox { Width = 300 };
        return Ui.Card(Ui.Col(
            Ui.Muted("The local analysis engine always works offline. If enabled, an OpenAI-compatible endpoint (for example a local Ollama or LM Studio server) receives only a redacted summary of collected data — never credentials, community strings or configurations — and its suggestions are never executed."),
            en, Ui.Labeled("Endpoint", ep), Ui.Labeled("Model", model), Ui.Labeled("API key (optional)", key),
            Ui.Button("Save", async () =>
            {
                if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                s.Enabled = en.IsChecked == true; s.Endpoint = ep.Text.Trim(); s.Model = model.Text.Trim();
                if (key.Password.Length > 0) s.ApiKeyProtected = Convert.ToBase64String(AppHost.Get<ICredentialProtector>().Protect(key.Password));
                await AppHost.Store.SetSettingAsync("ai", JsonSerializer.Serialize(s));
                Toast.Ok("AI settings saved.");
            }, "", accent: true)), "AI provider");
    }

    // ---------------------------------------------------------------- Data & backup
    UIElement DataTab()
    {
        var cfg = AppHost.Get<AppConfiguration>();
        var info = Ui.Muted($"Data folder: {AppPaths.DataDir}\nDatabase: {cfg.DatabaseProvider}{(cfg.DatabaseProvider == "sqlite" ? " — " + AppPaths.SqlitePath : "")}\nLogs: {AppPaths.Logs}\nOUI registry entries loaded: {AppHost.Get<OuiRegistry>().Count}");
        return Ui.Col(
            Ui.Card(Ui.Col(info,
                Ui.Row(Ui.Button("Open data folder", () => Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true }), ""),
                       Ui.Button("Open logs", () => Process.Start(new ProcessStartInfo(AppPaths.Logs) { UseShellExecute = true }), ""))), "Storage"),
            Ui.Card(Ui.Col(
                Ui.Muted("Application backups (.nepbak) contain the database and settings, encrypted with a password you choose (AES-256-GCM, PBKDF2). Stored credentials are DPAPI-protected to this machine: after restoring on another computer, credential secrets must be re-entered."),
                Ui.Row(
                    Ui.Button("Create backup…", async () =>
                    {
                        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                        var pw = AskPassword("Backup password (min. 8 characters):"); if (pw == null) return;
                        if (pw.Length < 8) { Toast.Error("Password too short."); return; }
                        var dlg = new OpenFolderDialog { Title = "Backup destination" };
                        if (dlg.ShowDialog() != true) return;
                        var file = await AppBackupService.CreateAsync(cfg, pw, dlg.FolderName);
                        await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = "Application backup created", Result = file });
                        Toast.Ok("Backup created: " + file);
                    }, "", accent: true),
                    Ui.Button("Restore backup…", async () =>
                    {
                        if (!AppHost.RequirePermission(Permission.RestoreConfiguration)) return;
                        var dlg = new OpenFileDialog { Filter = "NetEngineer Pro backup (*.nepbak)|*.nepbak" };
                        if (dlg.ShowDialog() != true) return;
                        var pw = AskPassword("Backup password:"); if (pw == null) return;
                        try
                        {
                            var summary = await AppBackupService.VerifyAndStageAsync(dlg.FileName, pw);
                            await AppHost.Store.AppendAuditAsync(new AuditEntry { User = AppHost.User.Account, Operation = "Application restore staged", Result = summary });
                            MessageBox.Show($"Backup verified and staged:\n{summary}\n\nThe restore is applied the next time NetEngineer Pro (and the monitoring service) starts. The current database is kept as a copy.", "Restore", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        catch (Exception e) { Toast.Error("Restore failed: " + e.Message); }
                    }, ""),
                    Ui.Button("Check database integrity", () =>
                    {
                        if (cfg.DatabaseProvider != "sqlite") { Toast.Ok("Integrity check is available for SQLite; use the database server's tools for other providers."); return; }
                        var ok = DatabaseInitializer.CheckIntegrity(AppPaths.SqlitePath, out var r);
                        if (ok) Toast.Ok("Database integrity: " + r); else Toast.Error("Database integrity: " + r);
                    }, ""))), "Backup and recovery"),
            Ui.Card(Ui.Col(
                Ui.Muted("Import the IEEE MA-L registry (oui.csv from standards-oui.ieee.org) to show manufacturer names for MAC addresses. Without it, vendors are shown as unknown — they are never guessed."),
                Ui.Row(
                    Ui.Button("Import OUI file…", () =>
                    {
                        var dlg = new OpenFileDialog { Filter = "IEEE OUI (*.csv;*.txt)|*.csv;*.txt" };
                        if (dlg.ShowDialog() != true) return;
                        var dest = Path.Combine(AppPaths.DataDir, "oui.csv");
                        File.Copy(dlg.FileName, dest, true);
                        var n = AppHost.Get<OuiRegistry>().Load(dest);
                        Toast.Ok($"{n} OUI entries imported.");
                    }, ""),
                    Ui.Button("Purge history now", async () =>
                    {
                        if (!AppHost.RequirePermission(Permission.ManageDevices)) return;
                        var days = AppHost.Get<MonitoringScheduler>().Settings.RetentionDays;
                        if (MessageBox.Show($"Delete samples, events and cleared alarms older than {days} days?", "Retention", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                        var n = await AppHost.Store.PurgeHistoryAsync(DateTime.UtcNow.AddDays(-days));
                        Toast.Ok($"{n} historical record(s) removed.");
                    }, ""))), "Reference data and retention"));
    }

    static string? AskPassword(string message)
    {
        var pb = new PasswordBox { Width = 300 };
        var w = new Window { Title = "NetEngineer Pro", Width = 420, Height = 180, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Application.Current.MainWindow, ResizeMode = ResizeMode.NoResize };
        w.SetResourceReference(BackgroundProperty, "Bg");
        string? result = null;
        w.Content = new StackPanel { Margin = new Thickness(16), Children = { Ui.Text(message, 13), pb, Ui.Row(Ui.Button("OK", () => { result = pb.Password; w.Close(); }, accent: true), Ui.Button("Cancel", () => w.Close())) } };
        pb.Loaded += (_, _) => pb.Focus();
        w.ShowDialog();
        return result;
    }

    // ---------------------------------------------------------------- Health
    async Task<UIElement> HealthAsync()
    {
        SchedulerStatus? svc = null, app = null;
        try { var j = await AppHost.Store.GetSettingAsync("heartbeat:service"); if (!string.IsNullOrEmpty(j)) svc = JsonSerializer.Deserialize<SchedulerStatus>(j); } catch { }
        try { var j = await AppHost.Store.GetSettingAsync("heartbeat:app"); if (!string.IsNullOrEmpty(j)) app = JsonSerializer.Deserialize<SchedulerStatus>(j); } catch { }
        var proc = Process.GetCurrentProcess();
        var dbSize = File.Exists(AppPaths.SqlitePath) ? new FileInfo(AppPaths.SqlitePath).Length / 1024.0 / 1024.0 : (double?)null;
        var wrap = new WrapPanel();
        void K(string l, string v, string tone = "Text", string? sub = null) => wrap.Children.Add(Ui.Kpi(l, v, tone, sub, 200));
        var alive = svc != null && (DateTime.UtcNow - svc.HeartbeatUtc).TotalMinutes < 2;
        K("Monitoring service", alive ? "Running" : svc == null ? "Not installed / never ran" : "Stopped", alive ? "Ok" : "Warn", svc != null ? "heartbeat " + Ui.Ago(svc.HeartbeatUtc) : null);
        K("Monitoring mode", App.MonitoringMode);
        var st = alive ? svc! : app;
        if (st != null)
        {
            K("Monitored switches", st.Devices.ToString());
            K("Polling queue", st.QueueLength.ToString(), st.QueueLength > st.Devices ? "Warn" : "Text", $"{st.InFlight} in flight");
            K("Average poll time", $"{st.AveragePollMs:0} ms");
            K("Failed / auth errors", $"{st.FailedDevices} / {st.AuthErrors}", st.FailedDevices + st.AuthErrors > 0 ? "Warn" : "Ok");
            K("Polls completed", st.PollsCompleted.ToString("N0"));
            K("Last config backup run", Ui.Ago(st.LastBackupRunUtc));
            K("Last health scan", Ui.Ago(st.LastHealthScanUtc));
            K("Service memory", $"{st.ProcessMemoryBytes / 1024.0 / 1024.0:0} MB");
        }
        K("Application memory", $"{proc.WorkingSet64 / 1024.0 / 1024.0:0} MB");
        K("Application CPU time", $"{proc.TotalProcessorTime.TotalSeconds:0} s");
        if (dbSize != null) K("Database size", $"{dbSize:0.0} MB");
        var logs = Directory.Exists(AppPaths.Logs) ? Directory.GetFiles(AppPaths.Logs).Sum(f => new FileInfo(f).Length) / 1024.0 / 1024.0 : 0;
        K("Log files", $"{logs:0.0} MB");
        return Ui.Col(wrap, Ui.Muted("Service status is read from the heartbeat the NetEngineerPro Windows service writes every 30 seconds."));
    }

    // ---------------------------------------------------------------- Compatibility
    static UIElement Compatibility()
    {
        var reg = AppHost.Get<VendorRegistry>();
        var caps = Enum.GetValues<Capability>();
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, Height = 520, HeadersVisibility = DataGridHeadersVisibility.Column };
        var rows = reg.AllCompatibility.Select(e => new CompatRow(e)).ToList();
        grid.Columns.Add(new DataGridTextColumn { Header = "Vendor", Binding = new System.Windows.Data.Binding("Vendor"), Width = 80 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Family", Binding = new System.Windows.Data.Binding("Family"), Width = 170 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Hardware verified", Binding = new System.Windows.Data.Binding("Verified"), Width = 110 });
        foreach (var c in caps) grid.Columns.Add(new DataGridTextColumn { Header = c.ToString(), Binding = new System.Windows.Data.Binding($"[{c}]"), Width = 92 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = new System.Windows.Data.Binding("Notes"), Width = 400 });
        grid.ItemsSource = rows;
        return Ui.Col(Ui.Card(Ui.Col(
            Ui.Muted("Capability database for Huawei, Cisco, Aruba and NETGEAR families. ✔ Fully supported · ◐ Partially supported · ✖ Not supported · ? Not yet verified. No family is marked hardware-verified until it has been tested on real equipment and firmware; other manufacturers are not supported."),
            grid), "Compatibility matrix"));
    }

    public sealed class CompatRow
    {
        readonly CompatibilityEntry _e;
        public CompatRow(CompatibilityEntry e) { _e = e; }
        public string Vendor => _e.Vendor.ToString();
        public string Family => _e.Family;
        public string Verified => _e.HardwareVerified ? "Yes" : "Not yet";
        public string Notes => _e.Notes;
        public string this[string cap] => Enum.TryParse<Capability>(cap, out var c) ? _e.Get(c) switch { CapabilityLevel.FullySupported => "✔", CapabilityLevel.PartiallySupported => "◐", CapabilityLevel.NotSupported => "✖", _ => "?" } : "";
    }

    // ---------------------------------------------------------------- Audit
    async Task<UIElement> AuditAsync()
    {
        if (!AppHost.Can(Permission.ViewAudit)) return Ui.Card(Ui.Muted("Your role cannot view the audit log."));
        var entries = await AppHost.Store.GetAuditAsync(DateTime.UtcNow.AddDays(-90));
        var broken = AuditChain.Verify(entries.OrderBy(e => e.Id));
        var g = Ui.Grid(entries.OrderByDescending(e => e.Id).Take(2000).Select(e => new { When = e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), e.User, e.DeviceName, e.Interface, e.Operation, e.ProposedConfiguration, e.Result, e.Approval, e.RollbackResult }).ToList(),
            ("Time", "When", 140), ("User", "User", 130), ("Switch", "DeviceName", 110), ("Interface", "Interface", 120), ("Operation", "Operation", 180), ("Change", "ProposedConfiguration", 200), ("Result", "Result", 200), ("Approval", "Approval", 120), ("Rollback", "RollbackResult", 0));
        g.Height = 480;
        return Ui.Col(
            Ui.Row(Ui.Badge(broken == null ? "Hash chain intact" : $"Hash chain broken at entry {broken} — possible tampering", broken == null ? "Ok" : "Error"),
                   Ui.Text($"  {entries.Count} entries in the last 90 days. The database rejects updates and deletions of audit rows.", 12.5),
                   Ui.Button(Loc.T("export"), async () => ExportDialog.Export(await AppHost.Get<ReportBuilder>().BuildAsync(Project!, ReportKind.AuditLog, user: AppHost.User.Account), "audit-log"), "")),
            Ui.Card(g));
    }

    // ---------------------------------------------------------------- About
    static UIElement About()
    {
        var v = typeof(SettingsPage).Assembly.GetName().Version;
        return Ui.Card(Ui.Col(
            Ui.Text("NetEngineer Pro", 20, true),
            Ui.Text($"Version {v?.ToString(3)} · .NET {Environment.Version} · {(AppPaths.IsPortable ? "Portable edition" : "Installed edition")}", 13),
            Ui.Muted("Professional switch monitoring, diagnostics and management for Huawei, Cisco, Aruba and NETGEAR switches."),
            Ui.Muted("Third-party components: Lextm.SharpSnmpLib (MIT), SSH.NET (MIT), Entity Framework Core (MIT), Serilog (Apache-2.0), ClosedXML (MIT), QuestPDF (Community License — free for organizations under USD 1M annual revenue; larger organizations need a commercial QuestPDF license for PDF export)."),
            Ui.Muted("Hardware compatibility is documented in Settings → Compatibility. Capabilities are not claimed as verified until tested on real equipment.")), "About");
    }
}
