using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshException = NetEngineerPro.Core.Protocols.SshException;

namespace NetEngineerPro.Infrastructure.Ssh;

/// <summary>
/// Interactive switch CLI over SSH (SSH.NET). Network devices generally need an interactive shell rather than exec channels,
/// so commands are written to a shell stream and output is read until the device prompt returns. Pagers are answered with a space.
/// Host keys are verified with the trust-on-first-use store before authentication.
/// </summary>
public sealed class SshNetCliSession : ICliSession
{
    readonly SshClient _client;
    readonly ShellStream _shell;
    readonly Regex _prompt;
    static readonly Regex Pager = new(@"(--More--|---- More ----|-- MORE --|--More or \(q\)uit--|Press any key to continue|<--- More --->)\s*$", RegexOptions.Compiled);
    public string Host { get; }
    public string HostKeyFingerprint { get; private set; } = "";

    SshNetCliSession(string host, SshClient client, ShellStream shell, Regex prompt) { Host = host; _client = client; _shell = shell; _prompt = prompt; }

    public static async Task<ICliSession> OpenAsync(string host, SshCredentials c, IHostKeyStore hostKeys, CancellationToken ct)
    {
        var methods = new List<AuthenticationMethod>();
        if (!string.IsNullOrEmpty(c.PrivateKeyPem))
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(c.PrivateKeyPem));
            methods.Add(new PrivateKeyAuthenticationMethod(c.User, new PrivateKeyFile(ms)));
        }
        if (!string.IsNullOrEmpty(c.Password))
        {
            methods.Add(new PasswordAuthenticationMethod(c.User, c.Password));
            var kbd = new KeyboardInteractiveAuthenticationMethod(c.User);
            kbd.AuthenticationPrompt += (_, e) => { foreach (var p in e.Prompts) p.Response = c.Password; };
            methods.Add(kbd);
        }
        var info = new ConnectionInfo(host, c.Port <= 0 ? 22 : c.Port, c.User, methods.ToArray()) { Timeout = TimeSpan.FromMilliseconds(Math.Max(3000, c.TimeoutMs)) };
        var client = new SshClient(info);
        string fingerprint = "", rejection = "";
        client.HostKeyReceived += (_, e) =>
        {
            fingerprint = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = hostKeys.Verify(host, fingerprint, out rejection);
        };
        try { await Task.Run(() => client.Connect(), ct).ConfigureAwait(false); }
        catch (SshConnectionException e) when (rejection.Length > 0) { client.Dispose(); throw new SshException(SshErrorKind.HostKeyMismatch, rejection, e); }
        catch (SshAuthenticationException e) { client.Dispose(); throw new SshException(SshErrorKind.AuthenticationFailed, $"SSH authentication failed for {c.User}@{host}: {e.Message}", e); }
        catch (SshOperationTimeoutException e) { client.Dispose(); throw new SshException(SshErrorKind.Timeout, $"SSH connection to {host} timed out.", e); }
        catch (SocketException e) { client.Dispose(); throw new SshException(e.SocketErrorCode == SocketError.ConnectionRefused ? SshErrorKind.ConnectionRefused : SshErrorKind.NetworkError, $"SSH to {host}: {e.Message}", e); }
        catch (Exception e) when (e is not OperationCanceledException && e is not SshException)
        {
            client.Dispose();
            throw new SshException(rejection.Length > 0 ? SshErrorKind.HostKeyMismatch : SshErrorKind.NetworkError, rejection.Length > 0 ? rejection : $"SSH to {host}: {e.Message}", e);
        }

        var shell = client.CreateShellStream("vt100", 512, 48, 0, 0, 1 << 16);
        // Read the banner until the first prompt to learn the hostname part of the prompt.
        var banner = await ReadUntilAsync(shell, CliText.PromptPattern, null, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var last = CliText.Clean(banner).Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
        var name = Regex.Match(last, @"^[<\[(]?([A-Za-z0-9_\-\.]+)").Groups[1].Value;
        var prompt = name.Length > 0
            ? new Regex($@"(^|\n)[<\[(]?{Regex.Escape(name)}[^\r\n]{{0,80}}?([#>\]]|\)\s?[#>])\s*$", RegexOptions.Compiled)
            : CliText.PromptPattern;
        return new SshNetCliSession(host, client, shell, prompt) { HostKeyFingerprint = fingerprint };
    }

    static async Task<string> ReadUntilAsync(ShellStream shell, Regex prompt, Regex? extra, TimeSpan timeout, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var deadline = DateTime.UtcNow + timeout;
        var idleSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = shell.Read();
            if (!string.IsNullOrEmpty(chunk))
            {
                sb.Append(chunk); idleSince = DateTime.UtcNow;
                var tail = sb.Length > 400 ? sb.ToString(sb.Length - 400, 400) : sb.ToString();
                if (Pager.IsMatch(tail)) { shell.Write(" "); continue; }
                if (extra != null && extra.IsMatch(tail)) return sb.ToString();
                if (prompt.IsMatch(tail.TrimEnd('\r', '\n', ' ') + " ") || prompt.IsMatch(tail)) return sb.ToString();
            }
            else await Task.Delay(40, ct).ConfigureAwait(false);
        }
        throw new SshException(SshErrorKind.Timeout, $"Timed out waiting for the switch prompt. Last output: {CliText.Clean(sb.ToString()).Split('\n').LastOrDefault()}");
    }

    public async Task<string> RunAsync(IReadOnlyList<CliStep> steps, TimeSpan timeout, CancellationToken ct = default)
    {
        var all = new StringBuilder();
        foreach (var step in steps)
        {
            _shell.WriteLine(step.Command);
            var expect = step.ExpectPrompt != null ? new Regex(step.ExpectPrompt, RegexOptions.IgnoreCase) : null;
            var output = await ReadUntilAsync(_shell, _prompt, expect, timeout, ct).ConfigureAwait(false);
            all.Append(output);
            if (expect != null && expect.IsMatch(output.Length > 400 ? output[^400..] : output))
            {
                if (step.Answer == null) { _shell.Write("\u0003"); break; } // no approval for this confirmation: abort
                _shell.WriteLine(step.Answer);
                all.Append(await ReadUntilAsync(_shell, _prompt, null, timeout, ct).ConfigureAwait(false));
            }
            if (step.WaitAfterMs > 0)
            {
                await Task.Delay(step.WaitAfterMs, ct).ConfigureAwait(false);
                var late = _shell.Read();
                if (!string.IsNullOrEmpty(late)) all.Append(late);
            }
        }
        return all.ToString();
    }

    public ITerminalStream? OpenTerminal(int cols, int rows) => new Terminal(_client.CreateShellStream("xterm-256color", (uint)cols, (uint)rows, 0, 0, 1 << 16));

    public ValueTask DisposeAsync()
    {
        try { _shell.Dispose(); } catch { }
        try { if (_client.IsConnected) _client.Disconnect(); } catch { }
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    sealed class Terminal : ITerminalStream
    {
        readonly ShellStream _s;
        public event Action<string>? DataReceived;
        public event Action? Closed;
        public Terminal(ShellStream s)
        {
            _s = s;
            _s.DataReceived += (_, e) => DataReceived?.Invoke(Encoding.UTF8.GetString(e.Data));
            _s.Closed += (_, _) => Closed?.Invoke();
        }
        public void Write(string text) { _s.Write(text); _s.Flush(); }
        public void Resize(int cols, int rows) { /* window-change is not exposed by the SSH.NET release used; the session keeps its initial size */ }
        public void Dispose() => _s.Dispose();
    }
}

/// <summary>Live transports: SNMP via #SNMP and SSH via SSH.NET.</summary>
public sealed class LiveTransportFactory : ITransportFactory
{
    public ISnmpTransport CreateSnmp(string host, SnmpCredentials credentials) => new Snmp.SharpSnmpTransport(host, credentials);
    public Task<ICliSession> OpenCliAsync(string host, SshCredentials credentials, IHostKeyStore hostKeys, CancellationToken ct) => SshNetCliSession.OpenAsync(host, credentials, hostKeys, ct);
}
