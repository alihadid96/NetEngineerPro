using System.Globalization;
using System.Text;
using NetEngineerPro.Core.Models;

namespace NetEngineerPro.Core.Protocols;

public enum SnmpValueKind { Null, Integer, OctetString, ObjectId, IpAddress, Counter32, Gauge32, TimeTicks, Counter64, Opaque, NoSuchObject, NoSuchInstance, EndOfMibView }

/// <summary>A transport-neutral SNMP value so vendor adapters can be tested against recorded/simulated responses.</summary>
public sealed record SnmpValue(SnmpValueKind Kind, long? Number = null, ulong? Unsigned = null, byte[]? Bytes = null, string? Text = null)
{
    public static SnmpValue Int(long v) => new(SnmpValueKind.Integer, Number: v);
    public static SnmpValue Gauge(ulong v) => new(SnmpValueKind.Gauge32, Unsigned: v);
    public static SnmpValue C32(ulong v) => new(SnmpValueKind.Counter32, Unsigned: v);
    public static SnmpValue C64(ulong v) => new(SnmpValueKind.Counter64, Unsigned: v);
    public static SnmpValue Ticks(ulong v) => new(SnmpValueKind.TimeTicks, Unsigned: v);
    public static SnmpValue Str(string s) => new(SnmpValueKind.OctetString, Bytes: Encoding.UTF8.GetBytes(s));
    public static SnmpValue Raw(byte[] b) => new(SnmpValueKind.OctetString, Bytes: b);
    public static SnmpValue Oid(string oid) => new(SnmpValueKind.ObjectId, Text: oid);
    public static SnmpValue Ip(string ip) => new(SnmpValueKind.IpAddress, Text: ip);
    public static readonly SnmpValue NoSuchObject = new(SnmpValueKind.NoSuchObject);
    public static readonly SnmpValue NoSuchInstance = new(SnmpValueKind.NoSuchInstance);

    public bool Exists => Kind is not (SnmpValueKind.NoSuchObject or SnmpValueKind.NoSuchInstance or SnmpValueKind.EndOfMibView or SnmpValueKind.Null);

    public long? AsLong() => Kind switch
    {
        SnmpValueKind.Integer => Number,
        SnmpValueKind.Counter32 or SnmpValueKind.Gauge32 or SnmpValueKind.TimeTicks or SnmpValueKind.Counter64 => Unsigned is { } u ? (long)Math.Min(u, long.MaxValue) : null,
        SnmpValueKind.OctetString when long.TryParse(AsString().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => l,
        _ => null,
    };

    public ulong? AsULong() => Kind switch
    {
        SnmpValueKind.Counter32 or SnmpValueKind.Gauge32 or SnmpValueKind.TimeTicks or SnmpValueKind.Counter64 => Unsigned,
        SnmpValueKind.Integer when Number >= 0 => (ulong)Number!.Value,
        _ => null,
    };

    public string AsString()
    {
        if (Text != null) return Text;
        if (Bytes != null)
        {
            var s = Encoding.UTF8.GetString(Bytes);
            return s.TrimEnd('\0');
        }
        if (Number != null) return Number.Value.ToString(CultureInfo.InvariantCulture);
        if (Unsigned != null) return Unsigned.Value.ToString(CultureInfo.InvariantCulture);
        return "";
    }

    /// <summary>Formats a 6-byte octet string as aa:bb:cc:dd:ee:ff (BRIDGE-MIB, ifPhysAddress, LLDP chassis IDs).</summary>
    public string AsMac() => Bytes is { Length: 6 } b ? MacAddress.Format(b) : MacAddress.Normalize(AsString());

    public override string ToString() => Kind switch
    {
        SnmpValueKind.OctetString when Bytes != null && Bytes.Any(c => c < 9 || (c > 13 && c < 32)) => Convert.ToHexString(Bytes),
        _ => AsString(),
    };
}

public sealed record SnmpVarBind(string Oid, SnmpValue Value)
{
    /// <summary>The OID suffix after a table column root, e.g. "12" for ifDescr.12, used as the row index.</summary>
    public string IndexAfter(string root) => Oid.Length > root.Length + 1 && Oid.StartsWith(root + ".", StringComparison.Ordinal) ? Oid[(root.Length + 1)..] : "";
}

public sealed class SnmpException : Exception
{
    public SnmpErrorKind Kind { get; }
    public SnmpException(SnmpErrorKind kind, string message, Exception? inner = null) : base(message, inner) { Kind = kind; }
}

/// <summary>
/// Why an SNMP request failed. SNMPv1/v2c cannot distinguish a wrong community from a disabled agent
/// (both are a timeout), so that case is reported as <see cref="Timeout"/> with that explanation.
/// </summary>
public enum SnmpErrorKind { Timeout, AuthenticationFailed, UnknownUser, PrivacyFailed, ProtocolError, NetworkError }

public interface ISnmpTransport : IDisposable
{
    string Host { get; }
    Task<SnmpValue> GetAsync(string oid, CancellationToken ct = default);
    Task<IReadOnlyList<SnmpVarBind>> GetManyAsync(IReadOnlyList<string> oids, CancellationToken ct = default);
    /// <summary>Walks a subtree (GETBULK for v2c/v3, GETNEXT for v1). Returns an empty list if the subtree is not implemented.</summary>
    Task<IReadOnlyList<SnmpVarBind>> WalkAsync(string rootOid, CancellationToken ct = default);
    Task SetAsync(string oid, SnmpValue value, CancellationToken ct = default);
}

public static class SnmpTransportExtensions
{
    /// <summary>Walks a table column and returns index → value.</summary>
    public static async Task<Dictionary<string, SnmpValue>> ColumnAsync(this ISnmpTransport t, string columnOid, CancellationToken ct = default)
    {
        var rows = await t.WalkAsync(columnOid, ct).ConfigureAwait(false);
        var d = new Dictionary<string, SnmpValue>(StringComparer.Ordinal);
        foreach (var vb in rows) if (vb.Value.Exists) d[vb.IndexAfter(columnOid)] = vb.Value;
        return d;
    }

    /// <summary>Like <see cref="ColumnAsync"/> but returns an empty dictionary when the device does not implement the MIB or rejects the request.</summary>
    public static async Task<Dictionary<string, SnmpValue>> TryColumnAsync(this ISnmpTransport t, string columnOid, CancellationToken ct = default)
    {
        try { return await t.ColumnAsync(columnOid, ct).ConfigureAwait(false); }
        catch (SnmpException e) when (e.Kind is SnmpErrorKind.ProtocolError) { return new(); }
        catch (SnmpException e) when (e.Kind is SnmpErrorKind.Timeout) { return new(); }
    }

    public static async Task<SnmpValue> TryGetAsync(this ISnmpTransport t, string oid, CancellationToken ct = default)
    {
        try { return await t.GetAsync(oid, ct).ConfigureAwait(false); }
        catch (SnmpException e) when (e.Kind is SnmpErrorKind.ProtocolError) { return SnmpValue.NoSuchObject; }
    }
}

public static class MacAddress
{
    public static string Format(ReadOnlySpan<byte> b) => string.Join(":", b.ToArray().Select(x => x.ToString("x2")));

    /// <summary>Accepts aa:bb:cc:dd:ee:ff, aa-bb-..., aabb.ccdd.eeff (Cisco), aabb-ccdd-eeff (Huawei), aabbccddeeff.</summary>
    public static string Normalize(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return "";
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
        if (hex.Length != 12) return mac.Trim().ToLowerInvariant();
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public static bool IsValid(string? mac) => Normalize(mac).Length == 17 && Normalize(mac).Count(c => c == ':') == 5;

    /// <summary>BRIDGE-MIB / Q-BRIDGE-MIB tables index MAC addresses as six decimal sub-identifiers.</summary>
    public static string FromOidSuffix(string dotted)
    {
        var parts = dotted.Split('.');
        if (parts.Length < 6) return "";
        var last6 = parts[^6..];
        try { return string.Join(":", last6.Select(p => byte.Parse(p, CultureInfo.InvariantCulture).ToString("x2"))); }
        catch { return ""; }
    }

    public static string ToOidSuffix(string mac) => string.Join(".", Normalize(mac).Split(':').Select(h => Convert.ToByte(h, 16).ToString(CultureInfo.InvariantCulture)));

    public static string Oui(string mac) => Normalize(mac).Length >= 8 ? Normalize(mac)[..8].ToUpperInvariant() : "";
}
