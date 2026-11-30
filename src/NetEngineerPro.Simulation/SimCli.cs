using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Simulation;

/// <summary>
/// A simulated switch CLI. Output formats follow each vendor's documented command output so the production parsers are exercised.
/// Configuration commands are accepted and echoed but change nothing (the demo network is read-only).
/// </summary>
public sealed class SimCliSession : ICliSession
{
    readonly SimDevice _d;
    string _mode = "exec";      // exec | priv | config | iface
    string _iface = "";
    public string Host => _d.Ip;
    public string HostKeyFingerprint { get; }

    public SimCliSession(SimDevice d)
    {
        _d = d;
        HostKeyFingerprint = "SHA256:SIMULATED-" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(d.Hostname)))[..20];
        _mode = d.Vendor == Vendor.Netgear ? "exec" : "priv";
    }

    public string Prompt => _d.Vendor switch
    {
        Vendor.Huawei => _mode switch { "config" => $"[{_d.Hostname}]", "iface" => $"[{_d.Hostname}-{_iface}]", _ => $"<{_d.Hostname}>" },
        Vendor.Netgear => _mode switch { "exec" => $"({_d.Hostname}) >", "config" => $"({_d.Hostname}) (Config)#", "iface" => $"({_d.Hostname}) (Interface {_iface})#", _ => $"({_d.Hostname}) #" },
        _ => _mode switch { "config" => $"{_d.Hostname}(config)#", "iface" => $"{_d.Hostname}(config-if)#", _ => $"{_d.Hostname}#" },
    };

    public async Task<string> RunAsync(IReadOnlyList<CliStep> steps, TimeSpan timeout, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
            sb.Append(Prompt).Append(step.Command).Append('\n');
            var (output, confirm) = Execute(step.Command.Trim());
            sb.Append(output);
            if (confirm != null)
            {
                sb.Append(confirm.Prompt);
                if (step.Answer == null) break; // unanswered confirmation: stop, nothing executed
                sb.Append(step.Answer).Append('\n');
                if (step.Answer.StartsWith("Y", StringComparison.OrdinalIgnoreCase) || step.Answer.Length == 0) sb.Append(confirm.OnYes());
            }
            if (step.WaitAfterMs > 0) await Task.Delay(Math.Min(step.WaitAfterMs, 600), ct).ConfigureAwait(false);
        }
        sb.Append(Prompt);
        return sb.ToString();
    }

    public ITerminalStream? OpenTerminal(int cols, int rows) => new SimTerminal(this);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    sealed record Confirm(string Prompt, Func<string> OnYes);

    SimPort? FindPort(string name)
    {
        name = name.Trim();
        return _d.Ports.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || Abbrev(p.Name).Equals(name, StringComparison.OrdinalIgnoreCase)
                                            || p.Name.Replace(" ", "").Equals(name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
    }

    static string Abbrev(string n)
    {
        var m = Regex.Match(n, @"^([A-Za-z]+)(\d.*)$");
        if (!m.Success) return n;
        return m.Groups[1].Value.ToLowerInvariant() switch
        {
            "gigabitethernet" => "Gi", "tengigabitethernet" => "Te", "fastethernet" => "Fa", _ => m.Groups[1].Value,
        } + m.Groups[2].Value;
    }

    (string, Confirm?) Execute(string cmd)
    {
        var lower = cmd.ToLowerInvariant();
        if (cmd.Length == 0) return ("", null);

        // ---- mode changes common to all vendors
        if (_d.Vendor == Vendor.Netgear && lower == "enable") return ("", new Confirm("Password:", () => { _mode = "priv"; return ""; }));
        if (lower is "configure" or "configure terminal" or "system-view") { _mode = "config"; return (_d.Vendor == Vendor.Huawei ? "Enter system view, return user view with return command.\n" : "", null); }
        if (lower.StartsWith("interface ") && _mode is "config" or "iface")
        {
            var p = FindPort(cmd[10..]);
            if (p == null) return (Error(), null);
            _iface = p.Name; _mode = "iface"; return ("", null);
        }
        if (lower is "end" or "return") { _mode = "priv"; return ("", null); }
        if (lower is "exit" or "quit") { _mode = _mode == "iface" ? "config" : "priv"; return ("", null); }
        if (lower is "terminal length 0" or "no page" or "screen-length 0 temporary")
            return (lower.StartsWith("screen") ? "Info: The configuration takes effect on the current user terminal interface only.\n" : "", null);

        // ---- configuration commands are accepted but have no effect in demo mode
        if (_mode == "iface" && (lower is "shutdown" or "no shutdown" or "undo shutdown" or "enable" or "disable" or "poe" or "no poe" or "poe enable" or "undo poe enable"
                                 or "power inline never" or "power inline auto" or "power-over-ethernet" or "no power-over-ethernet" || lower.StartsWith("description") || lower.StartsWith("name ")
                                 || lower.StartsWith("no description") || lower.StartsWith("undo description")))
            return (_d.Vendor == Vendor.Huawei && lower.Contains("shutdown") ? "Info: Simulated network — configuration is not changed.\n" : "", null);

        return _d.Vendor switch
        {
            Vendor.Cisco => Cisco(cmd, lower),
            Vendor.Huawei => Huawei(cmd, lower),
            Vendor.Netgear => Netgear(cmd, lower),
            _ => Aruba(cmd, lower),
        };
    }

    string Error() => _d.Vendor switch
    {
        Vendor.Huawei => "                  ^\nError: Unrecognized command found at '^' position.\n",
        Vendor.Netgear => "\n% Invalid input detected at '^' marker.\n",
        _ => "                    ^\n% Invalid input detected at '^' marker.\n",
    };

    // ------------------------------------------------------------------ Cisco

    (string, Confirm?) Cisco(string cmd, string lower)
    {
        var net = _d.Net;
        Match m;
        if ((m = Regex.Match(cmd, @"^test cable-diagnostics tdr interface (\S+)$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            return ($"TDR test started on interface {Abbrev(p.Name)}\nA TDR test can take a few seconds to run on an interface\nUse 'show cable-diagnostics tdr' to read the TDR results.\n", null);
        }
        if ((m = Regex.Match(cmd, @"^show cable-diagnostics tdr interface (\S+)$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var sb = new StringBuilder();
            sb.Append($"TDR test last run on: {DateTime.Now.ToString("MMMM dd HH:mm:ss", CultureInfo.InvariantCulture)}\n\n");
            sb.Append("Interface Speed Local pair Pair length        Remote pair Pair status\n");
            sb.Append("--------- ----- ---------- ------------------ ----------- --------------------\n");
            var pairs = Tdr(p);
            for (var i = 0; i < 4; i++)
            {
                var (st, len) = pairs[i];
                var head = i == 0 ? $"{Abbrev(p.Name),-9} {(p.OperUp(net) ? "1000M" : "auto"),-5} " : new string(' ', 16);
                sb.Append($"{head}Pair {(char)('A' + i)}     {len,-4:0} +/- 4  meters {(p.OperUp(net) ? $"Pair {(char)('A' + i)}     " : "N/A         ")}{CiscoStatus(st)}\n");
            }
            return (sb.ToString(), null);
        }
        if ((m = Regex.Match(cmd, @"^show interfaces (\S+) status$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var status = p.ErrDisabled.Length > 0 ? "err-disabled" : !p.Admin ? "disabled" : p.OperUp(net) ? "connected" : "notconnect";
            return ($"\nPort      Name               Status       Vlan       Duplex  Speed Type\n{Abbrev(p.Name),-9} {Trunc(p.Desc, 18),-18} {status,-12} {(p.Mode == SwitchportMode.Trunk ? "trunk" : p.Access.ToString(CultureInfo.InvariantCulture)),-10} {(p.OperUp(net) ? "a-full" : "auto"),7} {(p.OperUp(net) ? "a-1000" : "auto"),6} 10/100/1000BaseTX\n", null);
        }
        if ((m = Regex.Match(cmd, @"^show port-security interface (\S+)$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var viol = p.ErrDisabled.Contains("psecure");
            return ($"Port Security              : {(viol ? "Enabled" : "Disabled")}\nPort Status                : {(viol ? "Secure-shutdown" : "Secure-down")}\nViolation Mode             : Shutdown\nAging Time                 : 0 mins\nMaximum MAC Addresses      : 1\nTotal MAC Addresses        : {(viol ? 1 : 0)}\nSecurity Violation Count   : {(viol ? 1 : 0)}\n", null);
        }
        if ((m = Regex.Match(cmd, @"^show logging \| include (.+)$", RegexOptions.IgnoreCase)).Success)
            return (string.Join("\n", Logs().Where(l => l.Contains(m.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase))) + "\n", null);
        if ((m = Regex.Match(cmd, @"^show interfaces (\S+) transceiver$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null || !p.Sfp) return ("% No transceiver present or interface is not a transceiver port\n", null);
            return ("If device is externally calibrated, only calibrated values are printed.\n++ : high alarm, +  : high warning, -  : low warning, -- : low alarm.\nNA or N/A: not applicable, Tx: transmit, Rx: receive.\nmA: milliamperes, dBm: decibels (milliwatts).\n\n" +
                    "                                     Optical   Optical\n           Temperature  Voltage  Current   Tx Power  Rx Power\nPort       (Celsius)    (Volts)  (mA)      (dBm)     (dBm)\n---------  -----------  -------  --------  --------  --------\n" +
                    $"{Abbrev(p.Name),-9}  {p.SfpTemp ?? 34,8:0.0}     {3.27,6:0.00}   {6.1,7:0.0}   {p.Tx ?? -2.2,7:0.0}   {p.Rx ?? -3.0,7:0.0}{(p.Rx <= p.RxAlarm ? " --" : p.Rx <= p.RxWarn ? " -" : "")}\n", null);
        }
        if ((m = Regex.Match(cmd, @"^show power inline (\S+)$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var oper = p.PoeState == 3 && p.OperUp(net) ? "on" : p.PoeState == 4 ? "faulty" : "off";
            return ($"Interface Admin  Oper       Power   Device              Class Max\n                           (Watts)\n--------- ------ ---------- ------- ------------------- ----- ----\n{Abbrev(p.Name),-9} auto   {oper,-10} {(oper == "on" ? p.PoeW : 0),7:0.0} {(oper == "on" ? "IEEE PD" : "n/a"),-19} {(oper == "on" ? "3" : "n/a"),-5} 30.0\n", null);
        }
        if (lower is "show mac address-table dynamic" or "show mac address-table")
        {
            var sb = new StringBuilder("          Mac Address Table\n-------------------------------------------\n\nVlan    Mac Address       Type        Ports\n----    -----------       --------    -----\n");
            foreach (var (mac, vlan, port) in SimFdb.For(_d))
            {
                var hex = mac.Replace(":", "");
                sb.Append($"{vlan,4}    {hex[..4]}.{hex[4..8]}.{hex[8..]}    DYNAMIC     {Abbrev(port.Name)}\n");
            }
            sb.Append($"Total Mac Addresses for this criterion: {SimFdb.For(_d).Count()}\n");
            return (sb.ToString(), null);
        }
        if (lower is "show running-config" or "show startup-config") return (CiscoConfig(), null);
        if (lower == "show version") return ($"{_d.SysDescr.Replace("\r", "")}\n\n{_d.Hostname} uptime is {Uptime()}\nModel Number                       : {_d.Model}\nSystem Serial Number               : {_d.Serial}\n", null);
        if (lower == "show interfaces status")
        {
            var sb = new StringBuilder("\nPort      Name               Status       Vlan       Duplex  Speed Type\n");
            foreach (var p in _d.Ports.Where(p => p.Physical))
                sb.Append($"{Abbrev(p.Name),-9} {Trunc(p.Desc, 18),-18} {(p.ErrDisabled.Length > 0 ? "err-disabled" : !p.Admin ? "disabled" : p.OperUp(_d.Net) ? "connected" : "notconnect"),-12} {(p.Mode == SwitchportMode.Trunk ? "trunk" : p.Access.ToString(CultureInfo.InvariantCulture)),-10} {"auto",7} {"auto",6}\n");
            return (sb.ToString(), null);
        }
        return Generic(cmd);
    }

    static string CiscoStatus(CablePairStatus s) => s switch
    {
        CablePairStatus.Normal => "Normal", CablePairStatus.Open => "Open", CablePairStatus.Short => "Short", CablePairStatus.ImpedanceMismatch => "Impedance Mis", _ => "Not Completed",
    };

    string CiscoConfig()
    {
        var sb = new StringBuilder($"Building configuration...\n\nCurrent configuration : 8412 bytes\n!\nversion 17.9\nservice timestamps log datetime msec\n!\nhostname {_d.Hostname}\n!\n");
        foreach (var (id, name) in _d.Vlans) sb.Append($"vlan {id}\n name {name}\n!\n");
        foreach (var p in _d.Ports.Where(p => p.Physical))
        {
            sb.Append($"interface {p.Name}\n");
            if (p.Desc.Length > 0) sb.Append($" description {p.Desc}\n");
            if (p.Mode == SwitchportMode.Trunk) sb.Append($" switchport trunk native vlan {p.Native}\n switchport trunk allowed vlan {p.Allowed}\n switchport mode trunk\n");
            else sb.Append($" switchport access vlan {p.Access}\n switchport mode access\n spanning-tree portfast\n");
            if (!p.Admin) sb.Append(" shutdown\n");
            sb.Append("!\n");
        }
        sb.Append("snmp-server group NOC v3 priv\nsnmp-server user netengineer NOC v3 auth sha <removed> priv aes 128 <removed>\nntp server 198.18.10.50\nlogging host 198.18.10.60\nend\n");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ Huawei

    (string, Confirm?) Huawei(string cmd, string lower)
    {
        Match m;
        if (lower == "virtual-cable-test" && _mode == "iface")
        {
            var p = FindPort(_iface)!;
            return ("", new Confirm("Warning: The command will stop service for a while. Continue? [Y/N]:", () =>
            {
                var sb = new StringBuilder("Info: This operation may take a few seconds. Please wait for a moment....done.\n");
                var pairs = Tdr(p);
                for (var i = 0; i < 4; i++) sb.Append($"Pair {(char)('A' + i)} length: {pairs[i].Meters:0}meter(s)\n");
                for (var i = 0; i < 4; i++) sb.Append($"Pair {(char)('A' + i)} state: {HuaweiStatus(pairs[i].Status)}\n");
                sb.Append("Info: The test result is only for reference.\n");
                return sb.ToString();
            }));
        }
        if ((m = Regex.Match(cmd, @"^display interface (\S+)$", RegexOptions.IgnoreCase)).Success && !lower.EndsWith("brief"))
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var up = p.OperUp(_d.Net);
            var state = !p.Admin ? "Administratively DOWN" : p.ErrDisabled.Length > 0 ? $"ERROR DOWN({p.ErrDisabled})" : up ? "UP" : "DOWN";
            return ($"{p.Name} current state : {state} (ifindex: {p.IfIndex})\nLine protocol current state : {(up ? "UP" : "DOWN")}\nDescription: {p.Desc}\nSwitch Port, PVID : {p.Access,4}, TPID : 8100(Hex), The Maximum Frame Length is 9216\nIP Sending Frames' Format is PKTFMT_ETHNT_2, Hardware address is {_d.Mac.Replace(":", "")[..4]}-{_d.Mac.Replace(":", "")[4..8]}-{_d.Mac.Replace(":", "")[8..]}\n" +
                    $"Port Mode: COMMON COPPER\nSpeed : {(up ? p.Speed : 1000)},  Loopback: NONE\nDuplex: {(up ? "FULL" : "AUTO")},  Negotiation: ENABLE\nMdi   : AUTO,  Flow-control: DISABLE\n", null);
        }
        if ((m = Regex.Match(cmd, @"^display logbuffer \| include (.+)$", RegexOptions.IgnoreCase)).Success)
            return (string.Join("\n", Logs().Where(l => l.Contains(m.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase))) + "\n", null);
        if ((m = Regex.Match(cmd, @"^display transceiver interface (\S+) verbose$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null || !p.Sfp) return ("Info: The transceiver does not exist.\n", null);
            return ($"\n{p.Name} transceiver information:\n-------------------------------------------------------------\nCommon information:\n  Transceiver Type                      :10GBASE_LR\n  Connector Type                        :LC\n  Wavelength(nm)                        :1310\n  Transfer Distance(m)                  :10000(9um)\n  Digital Diagnostic Monitoring         :YES\n  Vendor Name                           :HUAWEI\n  Vendor Part Number                    :02310QDJ\n  Vendor Serial Number                  :SIM{p.IfIndex:0000}T{Math.Abs(_d.Hostname.GetHashCode()) % 10000:0000}\n" +
                    $"-------------------------------------------------------------\nDiagnostic information:\n  Temperature(°C)                       :{p.SfpTemp ?? 35:0.00}\n  Voltage(V)                            :3.29\n  Bias Current(mA)                      :32.10\n  RX Power(dBm)                         :{p.Rx ?? -3:0.00}\n  TX Power(dBm)                         :{p.Tx ?? -2:0.00}\n" +
                    $"  RX Power Low Warning(dBm)             :{p.RxWarn ?? -14:0.00}\n  RX Power Low Threshold(dBm)           :{p.RxAlarm ?? -18:0.00}\n  TX Power Low Warning(dBm)             :-8.20\n  TX Power High Warning(dBm)            :0.50\n", null);
        }
        if (lower == "display current-configuration" || lower == "display saved-configuration")
        {
            var sb = new StringBuilder($"!Software Version V200R021C10SPC600\n#\nsysname {_d.Hostname}\n#\nvlan batch {string.Join(" ", _d.Vlans.Select(v => v.Id))}\n#\n");
            foreach (var p in _d.Ports.Where(p => p.Physical))
            {
                sb.Append($"interface {p.Name}\n");
                if (p.Desc.Length > 0) sb.Append($" description {p.Desc}\n");
                if (p.Mode == SwitchportMode.Trunk) sb.Append($" port link-type trunk\n port trunk pvid vlan {p.Native}\n port trunk allow-pass vlan {p.Allowed.Replace(",", " ")}\n");
                else sb.Append($" port link-type access\n port default vlan {p.Access}\n");
                if (!p.Admin) sb.Append(" shutdown\n");
                sb.Append("#\n");
            }
            sb.Append("snmp-agent sys-info version v3\nsnmp-agent usm-user v3 netengineer\n#\nreturn\n");
            return (sb.ToString(), null);
        }
        if (lower == "display version") return ($"{_d.SysDescr.Replace("\r", "")}\n{_d.Hostname} uptime is {Uptime()}\n", null);
        return Generic(cmd);
    }

    static string HuaweiStatus(CablePairStatus s) => s switch { CablePairStatus.Normal => "Ok", CablePairStatus.Open => "Open", CablePairStatus.Short => "Short", CablePairStatus.Crosstalk => "Crosstalk", _ => "Unknown" };

    // ------------------------------------------------------------------ NETGEAR

    (string, Confirm?) Netgear(string cmd, string lower)
    {
        Match m;
        if (_mode == "exec" && lower != "enable") return ("% Invalid input detected at '^' marker. (privileged command — use 'enable')\n", null);
        if ((m = Regex.Match(cmd, @"^cablestatus (\S+)$", RegexOptions.IgnoreCase)).Success)
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var pairs = Tdr(p);
            var worst = pairs.FirstOrDefault(x => x.Status != CablePairStatus.Normal);
            var status = worst == default ? "Normal" : worst.Status == CablePairStatus.Short ? "Short" : "Open";
            var sb = new StringBuilder($"\nCable Status................................... {status}\n");
            if (worst == default) sb.Append($"Cable Length................................... {pairs[0].Meters:0}m\n");
            else sb.Append($"Failure Location............................... {worst.Meters:0}m\n");
            return (sb.ToString(), null);
        }
        if ((m = Regex.Match(cmd, @"^show port (\S+)$", RegexOptions.IgnoreCase)).Success && !lower.EndsWith(" all"))
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var up = p.OperUp(_d.Net);
            return ($"\n                 Admin     Physical   Physical   Link   Link    LACP   Actor\nIntf      Type   Mode      Mode       Status     Status Trap    Mode   Timeout\n--------- ------ --------- ---------- ---------- ------ ------- ------ --------\n{p.Name,-9}        {(p.Admin ? "Enable" : "Disable"),-9} Auto       {(up ? "1000 Full" : ""),-10} {(up ? "Up" : "Down"),-6} Enable  Enable long\n", null);
        }
        if (lower == "show logging buffered") return (string.Join("\n", Logs()) + "\n", null);
        if (lower == "show running-config")
        {
            var sb = new StringBuilder($"!Current Configuration:\n!\n!System Description \"{_d.SysDescr}\"\n!System Software Version \"12.0.17.10\"\n!\nhostname \"{_d.Hostname}\"\nvlan database\n");
            foreach (var (id, name) in _d.Vlans.Where(v => v.Id != 1)) sb.Append($"vlan {id}\nvlan name {id} \"{name}\"\n");
            sb.Append("exit\n");
            foreach (var p in _d.Ports.Where(p => p.Physical))
            {
                sb.Append($"interface {p.Name}\n");
                if (p.Desc.Length > 0) sb.Append($"description \"{p.Desc}\"\n");
                if (p.Mode == SwitchportMode.Access) sb.Append($"vlan pvid {p.Access}\nvlan participation include {p.Access}\n");
                if (!p.Admin) sb.Append("shutdown\n");
                sb.Append("exit\n");
            }
            return (sb.Append("exit\n").ToString(), null);
        }
        return Generic(cmd);
    }

    // ------------------------------------------------------------------ Aruba

    (string, Confirm?) Aruba(string cmd, string lower)
    {
        Match m;
        if ((m = Regex.Match(cmd, @"^show interfaces? (\S+)$", RegexOptions.IgnoreCase)).Success && !lower.EndsWith("brief"))
        {
            var p = FindPort(m.Groups[1].Value);
            if (p == null) return (Error(), null);
            var up = p.OperUp(_d.Net);
            return ($"\nInterface {p.Name} is {(up ? "up" : "down")}\n Admin state is {(p.Admin ? "up" : "down")}\n{(up ? "" : " State information: Waiting for link\n")} Description: {p.Desc}\n Hardware: Ethernet, MAC Address: {_d.Mac}\n MTU 1500\n Type 1GbT\n Speed {(up ? p.Speed : 0)} Mb/s\n", null);
        }
        if (lower == "show running-config")
        {
            var sb = new StringBuilder($"Current configuration:\n!\n!Version {_d.SysDescr.Split(' ').Last()}\n!\nhostname {_d.Hostname}\n");
            foreach (var (id, name) in _d.Vlans) sb.Append($"vlan {id}\n    name {name}\n");
            foreach (var p in _d.Ports.Where(p => p.Physical))
            {
                sb.Append($"interface {p.Name}\n");
                if (p.Desc.Length > 0) sb.Append($"    description {p.Desc}\n");
                sb.Append(p.Admin ? "    no shutdown\n" : "    shutdown\n");
                sb.Append(p.Mode == SwitchportMode.Trunk ? $"    vlan trunk native {p.Native}\n    vlan trunk allowed {p.Allowed}\n" : $"    vlan access {p.Access}\n");
            }
            return (sb.ToString(), null);
        }
        return Generic(cmd);
    }

    // ------------------------------------------------------------------ shared

    (string, Confirm?) Generic(string cmd) =>
        ($"[Simulated network] Output for '{cmd}' is not modelled in demonstration mode. Connect to a real switch to see live output.\n", null);

    (CablePairStatus Status, double Meters)[] Tdr(SimPort p)
    {
        if (p.Tdr != null) return p.Tdr;
        var len = 5 + p.IfIndex * 7 % 60;
        if (p.OperUp(_d.Net)) return Enumerable.Repeat((CablePairStatus.Normal, (double)len), 4).ToArray();
        // Nothing plugged in at the far end of a patched run → all pairs open at the run length.
        return Enumerable.Repeat((CablePairStatus.Open, (double)(p.EverUp ? len : 2)), 4).ToArray();
    }

    IEnumerable<string> Logs()
    {
        var now = DateTime.Now;
        string Ts(TimeSpan ago) => (now - ago).ToString(_d.Vendor == Vendor.Huawei ? "MMM dd yyyy HH:mm:ss" : "MMM dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var p in _d.Ports.Where(p => p.Physical && (p.EverUp && !p.OperUp(_d.Net) || p.Flapping || p.ErrDisabled.Length > 0)))
        {
            if (p.ErrDisabled.Contains("psecure"))
            {
                yield return $"{Ts(p.DownFor)}: %PORT_SECURITY-2-PSECURE_VIOLATION: Security violation occurred, caused by MAC address 0011.2233.4455 on port {p.Name}.";
                yield return $"{Ts(p.DownFor)}: %PM-4-ERR_DISABLE: psecure-violation error detected on {Abbrev(p.Name)}, putting {Abbrev(p.Name)} in err-disable state";
                continue;
            }
            var count = p.Flapping ? 6 : 1;
            for (var i = count; i >= 1; i--)
            {
                var ago = p.Flapping ? TimeSpan.FromSeconds(75 * i) : p.DownFor;
                yield return _d.Vendor switch
                {
                    Vendor.Huawei => $"{Ts(ago)} {_d.Hostname} %%01IFNET/4/IF_STATE(l)[{100 + i}]:Interface {p.Name} has turned into {(i % 2 == 0 ? "UP" : "DOWN")} state.",
                    Vendor.Netgear => $"<189> {Ts(ago)} {_d.Ip}-1 TRAPMGR[trapTask]: traputil.c(721) {i}% Link Down: {p.Name}",
                    _ => $"{Ts(ago)}: %LINK-3-UPDOWN: Interface {p.Name}, changed state to {(i % 2 == 0 ? "up" : "down")}",
                };
            }
        }
    }

    string Uptime()
    {
        var t = TimeSpan.FromSeconds(_d.Net.Seconds);
        return $"{(int)t.TotalDays / 7} weeks, {(int)t.TotalDays % 7} days, {t.Hours} hours, {t.Minutes} minutes";
    }

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Line-oriented interactive terminal for the SSH Terminal page in demo mode.</summary>
    sealed class SimTerminal : ITerminalStream
    {
        readonly SimCliSession _s;
        readonly StringBuilder _line = new();
        public event Action<string>? DataReceived;
        public event Action? Closed;
        public SimTerminal(SimCliSession s) { _s = s; Task.Run(async () => { await Task.Delay(50); DataReceived?.Invoke($"[SIMULATED DEVICE — demonstration data]\r\n{s.Prompt}"); }); }
        public void Write(string text)
        {
            foreach (var c in text)
            {
                if (c is '\r' or '\n')
                {
                    var cmd = _line.ToString(); _line.Clear();
                    DataReceived?.Invoke("\r\n");
                    if (cmd.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase) && _s._mode is "priv" or "exec") { Closed?.Invoke(); return; }
                    var (o, confirm) = _s.Execute(cmd.Trim());
                    var output = o + (confirm != null ? confirm.Prompt + "N\r\nInfo: Operation cancelled (interactive confirmations are answered from Diagnose Port).\r\n" : "");
                    DataReceived?.Invoke(output.Replace("\n", "\r\n") + _s.Prompt);
                }
                else if (c == '\b' || c == (char)127) { if (_line.Length > 0) { _line.Length--; DataReceived?.Invoke("\b \b"); } }
                else if (c >= ' ') { _line.Append(c); DataReceived?.Invoke(c.ToString()); }
            }
        }
        public void Resize(int cols, int rows) { }
        public void Dispose() { }
    }
}

/// <summary>Transport factory that serves simulated switches; real addresses are delegated to the live factory.</summary>
public sealed class SimulationTransportFactory : NetEngineerPro.Core.Services.ITransportFactory
{
    readonly SimulatedNetwork _net;
    readonly NetEngineerPro.Core.Services.ITransportFactory? _live;
    public SimulationTransportFactory(SimulatedNetwork net, NetEngineerPro.Core.Services.ITransportFactory? live) { _net = net; _live = live; }

    public ISnmpTransport CreateSnmp(string host, NetEngineerPro.Core.Services.SnmpCredentials credentials)
    {
        if (SimulatedNetwork.IsSimulatedAddress(host))
        {
            var d = _net.Find(host);
            return d == null ? new UnreachableSnmp(host) : new SimSnmpAgent(d);
        }
        return _live?.CreateSnmp(host, credentials) ?? throw new InvalidOperationException("No live transport configured.");
    }

    public Task<ICliSession> OpenCliAsync(string host, NetEngineerPro.Core.Services.SshCredentials credentials, NetEngineerPro.Core.Services.IHostKeyStore hostKeys, CancellationToken ct)
    {
        if (SimulatedNetwork.IsSimulatedAddress(host))
        {
            var d = _net.Find(host);
            if (d == null || d.Offline) throw new SshException(SshErrorKind.Timeout, $"Connection to {host}:22 timed out (simulated).");
            if (d.RejectCredentials) throw new SshException(SshErrorKind.AuthenticationFailed, "Permission denied (password) (simulated).");
            return Task.FromResult<ICliSession>(new SimCliSession(d));
        }
        return _live?.OpenCliAsync(host, credentials, hostKeys, ct) ?? throw new InvalidOperationException("No live transport configured.");
    }

    sealed class UnreachableSnmp : ISnmpTransport
    {
        public UnreachableSnmp(string h) { Host = h; }
        public string Host { get; }
        Exception Ex => new SnmpException(SnmpErrorKind.Timeout, $"No SNMP response from {Host} (no simulated device at this address).");
        public Task<SnmpValue> GetAsync(string oid, CancellationToken ct = default) => Task.FromException<SnmpValue>(Ex);
        public Task<IReadOnlyList<SnmpVarBind>> GetManyAsync(IReadOnlyList<string> oids, CancellationToken ct = default) => Task.FromException<IReadOnlyList<SnmpVarBind>>(Ex);
        public Task<IReadOnlyList<SnmpVarBind>> WalkAsync(string rootOid, CancellationToken ct = default) => Task.FromException<IReadOnlyList<SnmpVarBind>>(Ex);
        public Task SetAsync(string oid, SnmpValue value, CancellationToken ct = default) => Task.FromException(Ex);
        public void Dispose() { }
    }
}
