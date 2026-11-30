using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace NetEngineerPro.Core.Util;

public sealed record IpTarget(string Text, IPAddress? Address, string? Hostname);

/// <summary>Parses discovery input (single IPs, lists, ranges, CIDR, hostnames) and implements subnet math.</summary>
public static class IpTools
{
    public const int MaxTargets = 65_536;

    /// <summary>
    /// Accepts comma/semicolon/newline separated items: 10.0.0.5, 10.0.0.1-10.0.0.40, 10.0.0.1-40, 10.0.0.0/24, sw-core-01.
    /// Network and broadcast addresses of /24../30 subnets are skipped.
    /// </summary>
    public static List<IpTarget> ParseTargets(string input, out List<string> errors)
    {
        errors = new();
        var result = new List<IpTarget>();
        var seen = new HashSet<string>();
        foreach (var raw in (input ?? "").Split(new[] { ',', ';', '\n', '\r', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var item = raw.Trim();
            try
            {
                foreach (var t in ExpandOne(item))
                {
                    if (result.Count >= MaxTargets) { errors.Add($"Target list truncated at {MaxTargets} addresses."); return result; }
                    if (seen.Add(t.Text)) result.Add(t);
                }
            }
            catch (FormatException e) { errors.Add($"{item}: {e.Message}"); }
        }
        return result;
    }

    static IEnumerable<IpTarget> ExpandOne(string item)
    {
        if (item.Contains('/'))
        {
            var (net, prefix) = ParseCidr(item);
            if (net.AddressFamily != AddressFamily.InterNetwork) throw new FormatException("IPv6 subnets cannot be swept; enter IPv6 addresses individually.");
            if (prefix < 16) throw new FormatException("Subnets larger than /16 are not swept (too much management traffic).");
            var start = ToUInt(net);
            var count = 1u << (32 - prefix);
            var skipEnds = prefix <= 30;
            for (uint i = 0; i < count; i++)
            {
                if (skipEnds && (i == 0 || i == count - 1)) continue;
                var a = FromUInt(start + i);
                yield return new IpTarget(a.ToString(), a, null);
            }
            yield break;
        }
        if (item.Contains('-') && IPAddress.TryParse(item.Split('-', 2)[0], out _))
        {
            var parts = item.Split('-', 2);
            if (!IPAddress.TryParse(parts[0], out var a) || a.AddressFamily != AddressFamily.InterNetwork) throw new FormatException("invalid range start");
            IPAddress b;
            if (parts[1].Contains('.') && IPAddress.TryParse(parts[1], out var full)) b = full;
            else if (byte.TryParse(parts[1], out var last)) { var bytes = a.GetAddressBytes(); bytes[3] = last; b = new IPAddress(bytes); }
            else throw new FormatException("invalid range end");
            var s = ToUInt(a); var e = ToUInt(b);
            if (e < s) throw new FormatException("range end is before start");
            if (e - s + 1 > MaxTargets) throw new FormatException("range too large");
            for (var i = s; i <= e; i++) { var x = FromUInt(i); yield return new IpTarget(x.ToString(), x, null); if (i == uint.MaxValue) break; }
            yield break;
        }
        if (IPAddress.TryParse(item, out var ip)) { yield return new IpTarget(ip.ToString(), ip, null); yield break; }
        if (IsValidHostname(item)) { yield return new IpTarget(item.ToLowerInvariant(), null, item); yield break; }
        throw new FormatException("not an IP address, range, subnet or hostname");
    }

    public static bool IsValidHostname(string s) =>
        s.Length is > 0 and <= 253 && s.Split('.').All(l => l.Length is > 0 and <= 63 && l.All(c => char.IsLetterOrDigit(c) || c == '-') && l[0] != '-' && l[^1] != '-')
        && !s.All(c => char.IsDigit(c) || c == '.');

    public static (IPAddress Network, int Prefix) ParseCidr(string cidr)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || !int.TryParse(parts[1], out var prefix)) throw new FormatException("invalid CIDR");
        var max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > max) throw new FormatException("invalid prefix length");
        return (Network(ip, prefix), prefix);
    }

    public static IPAddress Network(IPAddress ip, int prefix)
    {
        var bytes = ip.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(bytes);
    }

    public static bool Contains(string cidrOrRangeOrIp, IPAddress ip)
    {
        var item = cidrOrRangeOrIp.Trim();
        if (item.Length == 0) return false;
        try
        {
            if (item.Contains('/'))
            {
                var (net, prefix) = ParseCidr(item);
                return net.AddressFamily == ip.AddressFamily && Network(ip, prefix).Equals(net);
            }
            if (item.Contains('-'))
            {
                if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
                var parts = item.Split('-', 2);
                var s = ToUInt(IPAddress.Parse(parts[0]));
                var e = parts[1].Contains('.') && IPAddress.TryParse(parts[1], out var full) ? ToUInt(full) : (s & 0xFFFFFF00) | byte.Parse(parts[1]);
                var v = ToUInt(ip);
                return v >= s && v <= e;
            }
            return IPAddress.TryParse(item, out var single) && single.Equals(ip);
        }
        catch { return false; }
    }

    /// <summary>True if no authorized ranges are configured, or the address is inside one of them.</summary>
    public static bool IsAuthorized(string authorizedRanges, IPAddress ip)
    {
        var items = (authorizedRanges ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return items.Length == 0 || items.Any(i => Contains(i, ip));
    }

    public static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    public static IPAddress FromUInt(uint v) => new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

    public static SubnetInfo Subnet(string input)
    {
        var text = input.Trim();
        IPAddress ip; int prefix;
        if (text.Contains('/')) { var p = text.Split('/'); ip = IPAddress.Parse(p[0]); prefix = int.Parse(p[1]); }
        else if (text.Contains(' '))
        {
            var p = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            ip = IPAddress.Parse(p[0]); prefix = MaskToPrefix(IPAddress.Parse(p[1]));
        }
        else { ip = IPAddress.Parse(text); prefix = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128; }
        return ip.AddressFamily == AddressFamily.InterNetwork ? SubnetV4(ip, prefix) : SubnetV6(ip, prefix);
    }

    public static int MaskToPrefix(IPAddress mask)
    {
        var v = ToUInt(mask);
        var prefix = BitOperations.PopCount(v);
        if (prefix != 32 && (v << prefix) != 0) throw new FormatException("non-contiguous subnet mask");
        return prefix;
    }

    static SubnetInfo SubnetV4(IPAddress ip, int prefix)
    {
        if (prefix is < 0 or > 32) throw new FormatException("prefix must be 0-32");
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var net = ToUInt(ip) & mask;
        var bc = net | ~mask;
        ulong total = 1UL << (32 - prefix);
        ulong usable = prefix switch { 32 => 1, 31 => 2, _ => total - 2 };
        var first = prefix >= 31 ? net : net + 1;
        var last = prefix >= 31 ? bc : bc - 1;
        return new SubnetInfo
        {
            Address = ip.ToString(), Prefix = prefix, Network = FromUInt(net).ToString(), Mask = FromUInt(mask).ToString(),
            Wildcard = FromUInt(~mask).ToString(), Broadcast = prefix >= 31 ? "—" : FromUInt(bc).ToString(),
            FirstHost = FromUInt(first).ToString(), LastHost = FromUInt(last).ToString(), TotalAddresses = total.ToString(),
            UsableHosts = usable.ToString(), Class = ClassOf(ip), IsPrivate = IsPrivate(ip),
        };
    }

    static SubnetInfo SubnetV6(IPAddress ip, int prefix)
    {
        if (prefix is < 0 or > 128) throw new FormatException("prefix must be 0-128");
        var net = Network(ip, prefix);
        var bytes = net.GetAddressBytes();
        var last = (byte[])bytes.Clone();
        for (var i = 0; i < 16; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            last[i] |= (byte)(0xFF >> bits);
        }
        var total = BigInteger.One << (128 - prefix);
        return new SubnetInfo
        {
            Address = ip.ToString(), Prefix = prefix, Network = net.ToString(), Mask = $"/{prefix}", Wildcard = "—", Broadcast = "— (IPv6 has no broadcast)",
            FirstHost = net.ToString(), LastHost = new IPAddress(last).ToString(), TotalAddresses = total.ToString(), UsableHosts = total.ToString(),
            Class = ip.IsIPv6LinkLocal ? "Link-local" : ip.IsIPv6UniqueLocal ? "Unique local (ULA)" : ip.IsIPv6Multicast ? "Multicast" : "Global unicast",
            IsPrivate = ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal,
        };
    }

    static string ClassOf(IPAddress ip)
    {
        var b = ip.GetAddressBytes()[0];
        return b < 128 ? "A" : b < 192 ? "B" : b < 224 ? "C" : b < 240 ? "D (multicast)" : "E (reserved)";
    }

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    /// <summary>Splits a network into equal subnets of a longer prefix (CIDR calculator).</summary>
    public static List<string> Split(string cidr, int newPrefix, int max = 256)
    {
        var (net, prefix) = ParseCidr(cidr);
        if (net.AddressFamily != AddressFamily.InterNetwork) throw new FormatException("IPv4 only");
        if (newPrefix < prefix || newPrefix > 32) throw new FormatException("new prefix must be longer than the network prefix");
        var list = new List<string>();
        var size = 1UL << (32 - newPrefix);
        var start = (ulong)ToUInt(net);
        var count = 1UL << (newPrefix - prefix);
        for (ulong i = 0; i < count && list.Count < max; i++) list.Add($"{FromUInt((uint)(start + i * size))}/{newPrefix}");
        return list;
    }
}

public sealed class SubnetInfo
{
    public string Address { get; init; } = "";
    public int Prefix { get; init; }
    public string Network { get; init; } = "";
    public string Mask { get; init; } = "";
    public string Wildcard { get; init; } = "";
    public string Broadcast { get; init; } = "";
    public string FirstHost { get; init; } = "";
    public string LastHost { get; init; } = "";
    public string TotalAddresses { get; init; } = "";
    public string UsableHosts { get; init; } = "";
    public string Class { get; init; } = "";
    public bool IsPrivate { get; init; }
}
