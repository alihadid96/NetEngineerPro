using System.Net;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using SnmpVersionCode = Lextm.SharpSnmpLib.VersionCode;
using SnmpException = NetEngineerPro.Core.Protocols.SnmpException;

namespace NetEngineerPro.Infrastructure.Snmp;

/// <summary>
/// SNMP v1/v2c/v3 over UDP using #SNMP (Lextm.SharpSnmpLib, MIT). Blocking library calls run on the thread pool with the
/// profile's timeout and retry count; GETBULK is used for walks on v2c/v3.
/// </summary>
public sealed class SharpSnmpTransport : ISnmpTransport
{
    readonly SnmpCredentials _c;
    readonly IPEndPoint _ep;
    ReportMessage? _report;
    IPrivacyProvider? _priv;
    const int MaxRepetitions = 25;

    // SNMP-USER-BASED-SM-MIB usmStats counters returned in REPORT PDUs (RFC 3414)
    const string UsmUnknownUserNames = "1.3.6.1.6.3.15.1.1.3.0";
    const string UsmWrongDigests = "1.3.6.1.6.3.15.1.1.5.0";
    const string UsmDecryptionErrors = "1.3.6.1.6.3.15.1.1.6.0";
    const string UsmNotInTimeWindows = "1.3.6.1.6.3.15.1.1.2.0";

    public string Host { get; }

    public SharpSnmpTransport(string host, SnmpCredentials credentials)
    {
        Host = host; _c = credentials;
        var ip = IPAddress.TryParse(host, out var parsed) ? parsed : Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        _ep = new IPEndPoint(ip, credentials.Port <= 0 ? 161 : credentials.Port);
    }

    SnmpVersionCode Version => _c.Version switch { Core.Models.SnmpVersion.V1 => SnmpVersionCode.V1, Core.Models.SnmpVersion.V2c => SnmpVersionCode.V2, _ => SnmpVersionCode.V3 };
    int Timeout => Math.Max(500, _c.TimeoutMs);

    async Task<T> RunAsync<T>(Func<T> op, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= Math.Max(0, _c.Retries); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await Task.Run(op, ct).ConfigureAwait(false); }
            catch (Lextm.SharpSnmpLib.Messaging.TimeoutException e) { last = e; _report = null; }
            catch (SocketException e) { throw new SnmpException(SnmpErrorKind.NetworkError, e.Message, e); }
            catch (SnmpException) { throw; }
            catch (ErrorException e) { throw Classify(e); }
        }
        throw new SnmpException(SnmpErrorKind.Timeout, $"No SNMP response from {Host} after {_c.Retries + 1} attempt(s) ({Timeout} ms timeout)." +
            (_c.Version != Core.Models.SnmpVersion.V3 ? " With SNMPv1/v2c a wrong community also looks like a timeout." : ""), last);
    }

    static SnmpException Classify(ErrorException e)
    {
        var text = e.ToString();
        if (text.Contains(UsmWrongDigests)) return new SnmpException(SnmpErrorKind.AuthenticationFailed, "SNMPv3 authentication failed (wrong digest/auth key).", e);
        if (text.Contains(UsmUnknownUserNames)) return new SnmpException(SnmpErrorKind.UnknownUser, "SNMPv3 user name unknown to the switch.", e);
        if (text.Contains(UsmDecryptionErrors)) return new SnmpException(SnmpErrorKind.PrivacyFailed, "SNMPv3 decryption failed (wrong privacy key/protocol).", e);
        if (text.Contains("authorizationError", StringComparison.OrdinalIgnoreCase) || text.Contains("noAccess", StringComparison.OrdinalIgnoreCase))
            return new SnmpException(SnmpErrorKind.AuthenticationFailed, "SNMP access denied by the switch view/ACL.", e);
        return new SnmpException(SnmpErrorKind.ProtocolError, e.Message, e);
    }

    // ------------------------------------------------------------------ v3 security

    IPrivacyProvider Privacy()
    {
        if (_priv != null) return _priv;
        IAuthenticationProvider auth = _c.Auth switch
        {
            Core.Models.SnmpAuthProtocol.Md5 => new MD5AuthenticationProvider(new OctetString(_c.AuthKey)),
            Core.Models.SnmpAuthProtocol.Sha1 => new SHA1AuthenticationProvider(new OctetString(_c.AuthKey)),
            Core.Models.SnmpAuthProtocol.Sha256 => new SHA256AuthenticationProvider(new OctetString(_c.AuthKey)),
            Core.Models.SnmpAuthProtocol.Sha384 => new SHA384AuthenticationProvider(new OctetString(_c.AuthKey)),
            Core.Models.SnmpAuthProtocol.Sha512 => new SHA512AuthenticationProvider(new OctetString(_c.AuthKey)),
            _ => DefaultAuthenticationProvider.Instance,
        };
        _priv = _c.Priv switch
        {
            Core.Models.SnmpPrivProtocol.Des => new DESPrivacyProvider(new OctetString(_c.PrivKey), auth),
            Core.Models.SnmpPrivProtocol.Aes128 => new AESPrivacyProvider(new OctetString(_c.PrivKey), auth),
            Core.Models.SnmpPrivProtocol.Aes192 => new AES192PrivacyProvider(new OctetString(_c.PrivKey), auth),
            Core.Models.SnmpPrivProtocol.Aes256 => new AES256PrivacyProvider(new OctetString(_c.PrivKey), auth),
            _ => new DefaultPrivacyProvider(auth),
        };
        return _priv;
    }

    ReportMessage Report()
    {
        if (_report != null) return _report;
        var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
        _report = discovery.GetResponse(Timeout, _ep);
        return _report;
    }

    IList<Variable> V3Get(IList<Variable> vars)
    {
        var request = new GetRequestMessage(SnmpVersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, new OctetString(_c.V3User), vars, Privacy(), Messenger.MaxMessageSize, Report());
        var reply = request.GetResponse(Timeout, _ep);
        if (reply.Pdu().TypeCode == SnmpType.ReportPdu) throw ReportError(reply);
        if (reply.Pdu().ErrorStatus.ToInt32() != 0) throw new SnmpException(SnmpErrorKind.ProtocolError, $"SNMP error status {reply.Pdu().ErrorStatus.ToInt32()}");
        return reply.Pdu().Variables;
    }

    static SnmpException ReportError(ISnmpMessage reply)
    {
        var oid = reply.Pdu().Variables.FirstOrDefault()?.Id.ToString() ?? "";
        return oid switch
        {
            UsmWrongDigests => new SnmpException(SnmpErrorKind.AuthenticationFailed, "SNMPv3 authentication failed (wrong digest/auth key)."),
            UsmUnknownUserNames => new SnmpException(SnmpErrorKind.UnknownUser, "SNMPv3 user name unknown to the switch."),
            UsmDecryptionErrors => new SnmpException(SnmpErrorKind.PrivacyFailed, "SNMPv3 decryption failed (wrong privacy key/protocol)."),
            UsmNotInTimeWindows => new SnmpException(SnmpErrorKind.Timeout, "SNMPv3 message outside the time window (engine time resync needed)."),
            _ => new SnmpException(SnmpErrorKind.ProtocolError, $"SNMPv3 report {oid}"),
        };
    }

    // ------------------------------------------------------------------ operations

    public async Task<SnmpValue> GetAsync(string oid, CancellationToken ct = default) =>
        (await GetManyAsync(new[] { oid }, ct).ConfigureAwait(false))[0].Value;

    public Task<IReadOnlyList<SnmpVarBind>> GetManyAsync(IReadOnlyList<string> oids, CancellationToken ct = default) => RunAsync<IReadOnlyList<SnmpVarBind>>(() =>
    {
        var vars = oids.Select(o => new Variable(new ObjectIdentifier(o.TrimStart('.')))).ToList();
        IList<Variable> result;
        if (Version == SnmpVersionCode.V3) result = V3Get(vars);
        else
        {
            try { result = Messenger.Get(Version, _ep, new OctetString(_c.Community), vars, Timeout); }
            catch (ErrorException) when (Version == SnmpVersionCode.V1 && vars.Count > 1)
            {
                // SNMPv1 fails the whole request on one missing object; retry one by one.
                result = vars.Select(v =>
                {
                    try { return Messenger.Get(Version, _ep, new OctetString(_c.Community), new List<Variable> { v }, Timeout)[0]; }
                    catch (ErrorException) { return new Variable(v.Id, new NoSuchObject()); }
                }).ToList();
            }
        }
        return result.Select(v => new SnmpVarBind(v.Id.ToString(), Convert(v.Data))).ToList();
    }, ct);

    public Task<IReadOnlyList<SnmpVarBind>> WalkAsync(string rootOid, CancellationToken ct = default) => RunAsync<IReadOnlyList<SnmpVarBind>>(() =>
    {
        var list = new List<Variable>();
        var table = new ObjectIdentifier(rootOid.TrimStart('.'));
        switch (Version)
        {
            case SnmpVersionCode.V1:
                Messenger.Walk(Version, _ep, new OctetString(_c.Community), table, list, Timeout, WalkMode.WithinSubtree);
                break;
            case SnmpVersionCode.V2:
                Messenger.BulkWalk(Version, _ep, new OctetString(_c.Community), OctetString.Empty, table, list, Timeout, MaxRepetitions, WalkMode.WithinSubtree, null, null);
                break;
            default:
                Messenger.BulkWalk(Version, _ep, new OctetString(_c.V3User), OctetString.Empty, table, list, Timeout, MaxRepetitions, WalkMode.WithinSubtree, Privacy(), Report());
                break;
        }
        return list.Where(v => v.Data.TypeCode is not (SnmpType.EndOfMibView or SnmpType.NoSuchObject or SnmpType.NoSuchInstance))
                   .Select(v => new SnmpVarBind(v.Id.ToString(), Convert(v.Data))).ToList();
    }, ct);

    public Task SetAsync(string oid, SnmpValue value, CancellationToken ct = default) => RunAsync<int>(() =>
    {
        ISnmpData data = value.Kind switch
        {
            SnmpValueKind.Integer => new Integer32((int)(value.Number ?? 0)),
            SnmpValueKind.OctetString => new OctetString(value.Bytes ?? Array.Empty<byte>()),
            _ => throw new SnmpException(SnmpErrorKind.ProtocolError, $"SET of {value.Kind} not supported"),
        };
        var vars = new List<Variable> { new(new ObjectIdentifier(oid.TrimStart('.')), data) };
        if (Version == SnmpVersionCode.V3)
        {
            var request = new SetRequestMessage(SnmpVersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, new OctetString(_c.V3User), vars, Privacy(), Messenger.MaxMessageSize, Report());
            var reply = request.GetResponse(Timeout, _ep);
            if (reply.Pdu().TypeCode == SnmpType.ReportPdu) throw ReportError(reply);
            if (reply.Pdu().ErrorStatus.ToInt32() != 0) throw new SnmpException(SnmpErrorKind.ProtocolError, $"SNMP SET error status {reply.Pdu().ErrorStatus.ToInt32()}");
        }
        else Messenger.Set(Version, _ep, new OctetString(_c.Community), vars, Timeout);
        return 0;
    }, ct);

    public static SnmpValue Convert(ISnmpData d) => d.TypeCode switch
    {
        SnmpType.Integer32 => SnmpValue.Int(((Integer32)d).ToInt32()),
        SnmpType.OctetString => SnmpValue.Raw(((OctetString)d).GetRaw()),
        SnmpType.ObjectIdentifier => SnmpValue.Oid(d.ToString()!),
        SnmpType.IPAddress => SnmpValue.Ip(d.ToString()!),
        SnmpType.Counter32 => SnmpValue.C32(((Counter32)d).ToUInt32()),
        SnmpType.Gauge32 => SnmpValue.Gauge(((Gauge32)d).ToUInt32()),
        SnmpType.TimeTicks => SnmpValue.Ticks(((TimeTicks)d).ToUInt32()),
        SnmpType.Counter64 => SnmpValue.C64(((Counter64)d).ToUInt64()),
        SnmpType.NoSuchObject => SnmpValue.NoSuchObject,
        SnmpType.NoSuchInstance => SnmpValue.NoSuchInstance,
        SnmpType.EndOfMibView => new SnmpValue(SnmpValueKind.EndOfMibView),
        SnmpType.Null => new SnmpValue(SnmpValueKind.Null),
        _ => new SnmpValue(SnmpValueKind.Opaque, Text: d.ToString()),
    };

    public void Dispose() { }
}
