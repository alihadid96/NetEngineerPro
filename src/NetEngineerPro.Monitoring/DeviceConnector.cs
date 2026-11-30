using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Monitoring;

/// <summary>Turns a device + its credential profile into SNMP/SSH access. Secrets are decrypted only in memory for the call.</summary>
public sealed class DeviceConnector : IDeviceConnector
{
    readonly INetworkStore _store;
    readonly ITransportFactory _transports;
    readonly ICredentialProtector _protector;
    readonly VendorRegistry _vendors;
    readonly IHostKeyStore _hostKeys;

    public DeviceConnector(INetworkStore store, ITransportFactory transports, ICredentialProtector protector, VendorRegistry vendors, IHostKeyStore hostKeys)
    {
        _store = store; _transports = transports; _protector = protector; _vendors = vendors; _hostKeys = hostKeys;
    }

    public IVendorAdapter? AdapterFor(Device device) => _vendors.For(device.Vendor);

    public bool HasCliCredentials(Device device)
    {
        var p = device.CredentialProfileId is { } id ? _store.GetCredentialProfileAsync(id).GetAwaiter().GetResult() : null;
        return p != null && p.SshUser.Length > 0 && (p.SshPasswordProtected != null || p.SshPrivateKeyProtected != null);
    }

    public async Task<AdapterContext> CreateContextAsync(Device device, CancellationToken ct = default)
    {
        var profile = device.CredentialProfileId is { } id ? await _store.GetCredentialProfileAsync(id).ConfigureAwait(false) : null;
        if (profile == null) throw new SnmpException(SnmpErrorKind.AuthenticationFailed, "No credential profile is assigned to this device.");
        var snmp = _transports.CreateSnmp(device.ManagementIp, ToSnmp(profile));
        Func<CancellationToken, Task<ICliSession>>? cli = null;
        if (profile.SshUser.Length > 0 && (profile.SshPasswordProtected != null || profile.SshPrivateKeyProtected != null))
        {
            var ssh = ToSsh(profile);
            cli = c => _transports.OpenCliAsync(device.ManagementIp, ssh, _hostKeys, c);
        }
        return new AdapterContext
        {
            Device = device, Snmp = snmp, OpenCli = cli, Origin = device.Origin,
            EnablePassword = profile.EnablePasswordProtected is { } ep ? _protector.Unprotect(ep) : null,
        };
    }

    public SnmpCredentials ToSnmp(CredentialProfile p) => new(
        p.SnmpVersion, p.SnmpCommunityProtected is { } c ? _protector.Unprotect(c) : "", p.SnmpV3User, p.SnmpAuth,
        p.SnmpAuthKeyProtected is { } a ? _protector.Unprotect(a) : "", p.SnmpPriv, p.SnmpPrivKeyProtected is { } pk ? _protector.Unprotect(pk) : "",
        p.SnmpPort, p.TimeoutMs, p.Retries);

    public SshCredentials ToSsh(CredentialProfile p) => new(
        p.SshUser, p.SshPasswordProtected is { } pw ? _protector.Unprotect(pw) : null, p.SshPrivateKeyProtected is { } k ? _protector.Unprotect(k) : null, p.SshPort, Math.Max(5000, p.TimeoutMs * 3));
}

/// <summary>Trust-on-first-use host keys stored per device; a changed key is refused until the engineer approves it.</summary>
public sealed class StoreHostKeyStore : IHostKeyStore
{
    readonly INetworkStore _store;
    public StoreHostKeyStore(INetworkStore store) { _store = store; }

    public bool Verify(string host, string fingerprint, out string message)
    {
        var key = $"hostkey:{host}";
        var known = _store.GetSettingAsync(key).GetAwaiter().GetResult();
        if (known == null)
        {
            _store.SetSettingAsync(key, fingerprint).GetAwaiter().GetResult();
            message = $"New SSH host key for {host} recorded ({fingerprint}).";
            return true;
        }
        if (known == fingerprint) { message = ""; return true; }
        message = $"SSH host key for {host} CHANGED (was {known}, now {fingerprint}). Connection refused — approve the new key in Device settings if the change is expected.";
        return false;
    }

    public Task ApproveAsync(string host, string fingerprint) => _store.SetSettingAsync($"hostkey:{host}", fingerprint);
}
