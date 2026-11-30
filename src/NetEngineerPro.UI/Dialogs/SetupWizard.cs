using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Discovery;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;

namespace NetEngineerPro.UI.Dialogs;

/// <summary>Credential profile editor (SNMPv3 preferred; v1/v2c allowed but flagged as insecure). Secrets are protected immediately.</summary>
public sealed class CredentialEditor : StackPanel
{
    readonly TextBox _name = new() { Width = 260, Text = "Default" };
    readonly ComboBox _ver = new() { ItemsSource = Enum.GetValues<SnmpVersion>(), SelectedItem = SnmpVersion.V3, Width = 100 };
    readonly PasswordBox _community = new() { Width = 200 };
    readonly TextBox _user = new() { Width = 200 };
    readonly ComboBox _auth = new() { ItemsSource = Enum.GetValues<SnmpAuthProtocol>(), SelectedItem = SnmpAuthProtocol.Sha256, Width = 110 };
    readonly PasswordBox _authKey = new() { Width = 200 };
    readonly ComboBox _priv = new() { ItemsSource = Enum.GetValues<SnmpPrivProtocol>(), SelectedItem = SnmpPrivProtocol.Aes128, Width = 110 };
    readonly PasswordBox _privKey = new() { Width = 200 };
    readonly TextBox _sshUser = new() { Width = 200 };
    readonly PasswordBox _sshPass = new() { Width = 200 };
    readonly PasswordBox _enable = new() { Width = 200 };
    readonly TextBox _key = new() { Width = 360, Height = 60, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, ToolTip = "Optional OpenSSH/PEM private key" };
    readonly TextBox _timeout = new() { Width = 80, Text = "3000" };
    readonly TextBlock _warn = Ui.Text("SNMPv1/v2c send the community in clear text. Prefer SNMPv3 with authentication and privacy.", 12, false, "Warn", true);
    CredentialProfile? _existing;

    public CredentialEditor(CredentialProfile? existing = null)
    {
        _existing = existing;
        Children.Add(Ui.Labeled("Profile name", _name));
        Children.Add(Ui.Labeled("SNMP version", _ver));
        Children.Add(Ui.Labeled("Community (v1/v2c)", _community));
        Children.Add(Ui.Labeled("SNMPv3 user", _user));
        Children.Add(Ui.Labeled("Authentication", Ui.Row(_auth, _authKey)));
        Children.Add(Ui.Labeled("Privacy", Ui.Row(_priv, _privKey)));
        Children.Add(_warn);
        Children.Add(Ui.Labeled("SSH user", _sshUser));
        Children.Add(Ui.Labeled("SSH password", _sshPass));
        Children.Add(Ui.Labeled("SSH private key", _key));
        Children.Add(Ui.Labeled("Enable password", _enable));
        Children.Add(Ui.Labeled("Timeout (ms)", _timeout));
        Children.Add(Ui.Muted("Secrets are encrypted with Windows DPAPI as soon as they are saved and are never shown again. Leave a secret empty to keep the stored value."));
        _ver.SelectionChanged += (_, _) => _warn.Visibility = (SnmpVersion)_ver.SelectedItem! == SnmpVersion.V3 ? Visibility.Collapsed : Visibility.Visible;
        _warn.Visibility = Visibility.Collapsed;
        if (existing != null)
        {
            _name.Text = existing.Name; _ver.SelectedItem = existing.SnmpVersion; _user.Text = existing.SnmpV3User; _auth.SelectedItem = existing.SnmpAuth; _priv.SelectedItem = existing.SnmpPriv;
            _sshUser.Text = existing.SshUser; _timeout.Text = existing.TimeoutMs.ToString();
        }
    }

    public CredentialProfile Build(Guid projectId)
    {
        var p = AppHost.Get<ICredentialProtector>();
        var c = _existing ?? new CredentialProfile { ProjectId = projectId };
        c.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : "Default";
        c.SnmpVersion = (SnmpVersion)_ver.SelectedItem!; c.SnmpV3User = _user.Text.Trim(); c.SnmpAuth = (SnmpAuthProtocol)_auth.SelectedItem!; c.SnmpPriv = (SnmpPrivProtocol)_priv.SelectedItem!;
        c.SshUser = _sshUser.Text.Trim(); c.TimeoutMs = int.TryParse(_timeout.Text, out var t) ? Math.Clamp(t, 500, 30000) : 3000;
        if (_community.Password.Length > 0) c.SnmpCommunityProtected = p.Protect(_community.Password);
        if (_authKey.Password.Length > 0) c.SnmpAuthKeyProtected = p.Protect(_authKey.Password);
        if (_privKey.Password.Length > 0) c.SnmpPrivKeyProtected = p.Protect(_privKey.Password);
        if (_sshPass.Password.Length > 0) c.SshPasswordProtected = p.Protect(_sshPass.Password);
        if (_key.Text.Trim().Length > 0) c.SshPrivateKeyProtected = p.Protect(_key.Text.Trim());
        if (_enable.Password.Length > 0) c.EnablePasswordProtected = p.Protect(_enable.Password);
        return c;
    }
}

/// <summary>First-time setup wizard (spec §5): project, company, language, sites, authorized ranges, credentials, test, discover, review, start.</summary>
public sealed class SetupWizard : DialogBase
{
    public NetworkProject? CreatedProject { get; private set; }
    readonly ContentControl _page = new();
    readonly TextBlock _stepTitle = Ui.Text("", 18, true);
    int _step;
    readonly TextBox _project = new() { Width = 320, Text = "Head Office" };
    readonly TextBox _company = new() { Width = 320 };
    readonly ComboBox _lang = new() { ItemsSource = new[] { "English", "العربية" }, SelectedIndex = 0, Width = 160 };
    readonly TextBox _sites = new() { Width = 420, Height = 80, AcceptsReturn = true, Text = "Head Office" };
    readonly TextBox _ranges = new() { Width = 420, Height = 80, AcceptsReturn = true };
    readonly CredentialEditor _cred = new();
    readonly TextBox _testIp = new() { Width = 200 };
    readonly TextBlock _testResult = Ui.Text("", 12.5, false, "Text", true);
    readonly TextBox _targets = new() { Width = 420, Height = 70, AcceptsReturn = true };
    readonly ObservableCollection<DiscoveryItem> _found = new();
    readonly TextBlock _discStatus = Ui.Muted("");
    readonly Button _back, _next;
    NetworkProject? _draft;
    CredentialProfile? _profile;

    static readonly string[] Titles = { "1. Create a network project", "2. Company information", "3. Application language", "4. Sites and locations", "5. Authorized management IP ranges",
        "6. SSH and SNMP credentials", "7. Test connectivity", "8. Discover switches", "9. Review discovered devices", "10. Start monitoring" };

    public SetupWizard() : base(Loc.T("setup.title"), 820, 640)
    {
        _back = Ui.Button("Back", () => Go(_step - 1));
        _next = Ui.Button("Next", async () => await NextAsync(), accent: true);
        var demo = Ui.Button("Use the demonstration network instead", async () =>
        {
            _next.IsEnabled = false;
            CreatedProject = await AppHost.Get<DemoProjectFactory>().CreateAsync();
            DialogResult = true;
        }, "");
        var root = new DockPanel { Margin = new Thickness(24) };
        var top = Ui.Col(Ui.Text("Welcome to NetEngineer Pro", 24, true), Ui.Muted("Set up your first network in a few steps — no configuration files to edit. You can also explore everything with the built-in simulated network (clearly labelled, never mixed with live data)."), _stepTitle);
        _stepTitle.Margin = new Thickness(0, 16, 0, 10);
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        var nav = Ui.Row(_back, _next, demo); nav.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(nav, Dock.Bottom); root.Children.Add(nav);
        root.Children.Add(new ScrollViewer { Content = _page });
        Content = root;
        Go(0);
    }

    void Go(int step)
    {
        _step = Math.Clamp(step, 0, Titles.Length - 1);
        _stepTitle.Text = Titles[_step];
        _back.IsEnabled = _step > 0;
        _next.Content = Ui.Text(_step == Titles.Length - 1 ? "Finish and start monitoring" : "Next", 13, true, "AccentText");
        _page.Content = _step switch
        {
            0 => Ui.Col(Ui.Labeled("Project name", _project), Ui.Muted("A project is an independent environment (head office, a branch, a customer network). Devices, credentials, alarms and reports are separate per project.")),
            1 => Ui.Col(Ui.Labeled("Company name", _company), Ui.Muted("Shown on reports.")),
            2 => Ui.Col(Ui.Labeled("Language", _lang), Ui.Muted("Arabic switches the interface to right-to-left. You can change this any time from the top bar.")),
            3 => Ui.Col(Ui.Labeled("Sites (one per line)", _sites), Ui.Muted("Buildings, floors and cabinets can be set per device later or imported from CSV/Excel.")),
            4 => Ui.Col(Ui.Labeled("Authorized ranges", _ranges), Ui.Muted("CIDR, ranges or addresses (e.g. 10.10.0.0/16, 192.168.1.10-192.168.1.60). Discovery and active operations are limited to these. Leave empty to allow any address you enter explicitly.")),
            5 => _cred,
            6 => Ui.Col(Ui.Labeled("Switch IP address", _testIp), Ui.Button("Test ping + SNMP + SSH", async () => await TestAsync(), ""), _testResult),
            7 => Ui.Col(Ui.Labeled("Targets", _targets), Ui.Muted("Addresses, ranges (10.0.0.1-40), subnets (10.0.0.0/24) or hostnames. Probes are paced and run with a concurrency limit."), _discStatus),
            8 => ReviewGrid(),
            _ => Ui.Col(Ui.Text("Monitoring will start now.", 14, true), Ui.Muted("If the NetEngineer Pro service is installed it keeps monitoring while the application is closed. Otherwise the application monitors while it is open.")),
        };
    }

    UIElement ReviewGrid()
    {
        var g = new DataGrid { ItemsSource = _found, IsReadOnly = false, Height = 320, AutoGenerateColumns = false };
        g.Columns.Add(new DataGridCheckBoxColumn { Header = "Add", Binding = new System.Windows.Data.Binding("Selected") });
        foreach (var (h, p) in new[] { ("Address", "Address"), ("Result", "Outcome"), ("Manufacturer", "Vendor"), ("Model", "Model"), ("Hostname", "Hostname"), ("Detail", "Detail") })
            g.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(p), IsReadOnly = true });
        return Ui.Col(Ui.Muted("Supported switches are selected. Reachable but unsupported, authentication failures and unreachable addresses are listed separately so you can fix credentials or ACLs."), g);
    }

    async Task NextAsync()
    {
        var store = AppHost.Store;
        switch (_step)
        {
            case 0 when _project.Text.Trim().Length == 0: MessageBox.Show("Enter a project name."); return;
            case 2: Loc.Set(_lang.SelectedIndex == 1 ? "ar" : "en"); break;
            case 4:
                foreach (var r in _ranges.Text.Split('\n', ',', ';').Select(x => x.Trim()).Where(x => x.Length > 0))
                    if (!r.Contains('/') && !r.Contains('-') && !System.Net.IPAddress.TryParse(r, out _)) { MessageBox.Show($"'{r}' is not a valid range."); return; }
                break;
            case 5:
                _draft ??= new NetworkProject();
                _draft.Name = _project.Text.Trim(); _draft.CompanyName = _company.Text.Trim(); _draft.Language = _lang.SelectedIndex == 1 ? "ar" : "en"; _draft.AuthorizedRanges = _ranges.Text.Trim();
                await store.SaveProjectAsync(_draft);
                foreach (var s in _sites.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)) await store.SaveSiteAsync(new Site { ProjectId = _draft.Id, Name = s });
                _profile = _cred.Build(_draft.Id);
                await store.SaveCredentialProfileAsync(_profile);
                if (_targets.Text.Length == 0) _targets.Text = _ranges.Text;
                break;
            case 7:
                if (_targets.Text.Trim().Length == 0) { MessageBox.Show("Enter at least one target."); return; }
                _next.IsEnabled = false;
                _discStatus.Text = "Discovering…";
                var progress = new Progress<DiscoveryItem>(i => _discStatus.Text = $"{i.Address} → {i.Outcome}");
                var items = await AppHost.Get<DiscoveryService>().DiscoverAsync(_draft!, _targets.Text, new[] { _profile! }, new DiscoveryOptions(), progress, CancellationToken.None);
                _found.Clear(); foreach (var i in items) _found.Add(i);
                _next.IsEnabled = true;
                break;
            case 9:
                _next.IsEnabled = false;
                var added = await AppHost.Get<DiscoveryService>().RegisterAsync(_draft!, _found.Where(f => f.Selected));
                foreach (var d in added) await AppHost.Get<PollingEngine>().PollAsync(d, Core.Vendors.CollectionScope.Full);
                CreatedProject = _draft;
                DialogResult = true;
                return;
        }
        Go(_step + 1);
    }

    async Task TestAsync()
    {
        var ip = _testIp.Text.Trim();
        if (!System.Net.IPAddress.TryParse(ip, out _)) { _testResult.Text = "Enter an IP address."; return; }
        _testResult.Text = "Testing…";
        var ping = await AppHost.Get<IPinger>().PingAsync(ip, 1500);
        var lines = new List<string> { ping.Success ? $"Ping: reply in {ping.RoundTripMs:0} ms" : $"Ping: no reply ({ping.Status}) — ICMP may be filtered" };
        var profile = _profile ?? _cred.Build(Guid.Empty);
        try
        {
            using var snmp = AppHost.Get<ITransportFactory>().CreateSnmp(ip, AppHost.Get<DeviceConnector>().ToSnmp(profile));
            var descr = await snmp.GetAsync(Core.Protocols.Oids.SysDescr);
            var oid = await snmp.GetAsync(Core.Protocols.Oids.SysObjectId);
            var match = AppHost.Get<Core.Vendors.VendorRegistry>().Detect(oid.AsString(), descr.AsString());
            lines.Add($"SNMP: OK — {descr.AsString().Split('\n')[0]}");
            lines.Add(match == null ? "Manufacturer: NOT SUPPORTED (only Huawei, Cisco, Aruba, NETGEAR)" : $"Manufacturer: {match.Value.Adapter.Vendor} ({match.Value.Match.Family})");
        }
        catch (Exception e) { lines.Add($"SNMP: {e.Message}"); }
        if (profile.SshUser.Length > 0)
        {
            try
            {
                await using var cli = await AppHost.Get<ITransportFactory>().OpenCliAsync(ip, AppHost.Get<DeviceConnector>().ToSsh(profile), AppHost.Get<IHostKeyStore>(), CancellationToken.None);
                lines.Add($"SSH: OK (host key {cli.HostKeyFingerprint})");
            }
            catch (Exception e) { lines.Add($"SSH: {e.Message}"); }
        }
        _testResult.Text = string.Join("\n", lines);
    }
}
