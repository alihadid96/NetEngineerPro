namespace NetEngineerPro.Core.Util;

public enum DiffKind { Same, Added, Removed, Modified }

public enum ConfigSection { Other, Vlan, Interface, Security, Routing }

public sealed record DiffLine(DiffKind Kind, int? LeftNo, string Left, int? RightNo, string Right, ConfigSection Section);

/// <summary>Line-based diff (longest common subsequence) for side-by-side configuration comparison.</summary>
public static class TextDiff
{
    public static List<DiffLine> Compare(string left, string right)
    {
        var a = Split(left); var b = Split(right);
        int n = a.Length, m = b.Length;
        if ((long)n * m > 25_000_000) return Fallback(a, b);
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var raw = new List<DiffLine>();
        int x = 0, y = 0;
        string ctxA = "", ctxB = "";
        while (x < n || y < m)
        {
            if (x < n && y < m && a[x] == b[y]) { ctxA = Ctx(ctxA, a[x]); ctxB = Ctx(ctxB, b[y]); raw.Add(new(DiffKind.Same, x + 1, a[x], y + 1, b[y], Section(ctxB, b[y]))); x++; y++; }
            else if (x < n && (y == m || lcs[x + 1, y] >= lcs[x, y + 1])) { ctxA = Ctx(ctxA, a[x]); raw.Add(new(DiffKind.Removed, x + 1, a[x], null, "", Section(ctxA, a[x]))); x++; }
            else { ctxB = Ctx(ctxB, b[y]); raw.Add(new(DiffKind.Added, null, "", y + 1, b[y], Section(ctxB, b[y]))); y++; }
        }
        // Pair adjacent removed/added runs into "modified" rows for side-by-side display.
        var result = new List<DiffLine>();
        for (var i = 0; i < raw.Count;)
        {
            if (raw[i].Kind == DiffKind.Removed)
            {
                var rem = new List<DiffLine>(); while (i < raw.Count && raw[i].Kind == DiffKind.Removed) rem.Add(raw[i++]);
                var add = new List<DiffLine>(); while (i < raw.Count && raw[i].Kind == DiffKind.Added) add.Add(raw[i++]);
                var k = 0;
                for (; k < Math.Min(rem.Count, add.Count); k++) result.Add(new(DiffKind.Modified, rem[k].LeftNo, rem[k].Left, add[k].RightNo, add[k].Right, add[k].Section));
                result.AddRange(rem.Skip(k)); result.AddRange(add.Skip(k));
            }
            else result.Add(raw[i++]);
        }
        return result;
    }

    static string[] Split(string s) => (s ?? "").Replace("\r\n", "\n").Split('\n');

    static string Ctx(string current, string line) => line.Length > 0 && !char.IsWhiteSpace(line[0]) && line != "!" && line != "#" ? line : current;

    static ConfigSection Section(string ctx, string line)
    {
        var t = (ctx + " " + line).ToLowerInvariant();
        if (t.Contains("interface") || t.StartsWith("port ")) return ConfigSection.Interface;
        if (t.Contains("vlan")) return ConfigSection.Vlan;
        if (t.Contains("aaa") || t.Contains("snmp") || t.Contains("password") || t.Contains("secret") || t.Contains("user") || t.Contains("ssh") || t.Contains("acl") || t.Contains("access-list") || t.Contains("port-security") || t.Contains("dot1x") || t.Contains("radius")) return ConfigSection.Security;
        if (t.Contains("router") || t.Contains("ip route") || t.Contains("ospf") || t.Contains("bgp") || t.Contains("static")) return ConfigSection.Routing;
        return ConfigSection.Other;
    }

    static List<DiffLine> Fallback(string[] a, string[] b)
    {
        var setB = b.ToHashSet(); var setA = a.ToHashSet();
        var r = a.Select((l, i) => new DiffLine(setB.Contains(l) ? DiffKind.Same : DiffKind.Removed, i + 1, l, null, "", ConfigSection.Other)).ToList();
        r.AddRange(b.Select((l, i) => (l, i)).Where(t => !setA.Contains(t.l)).Select(t => new DiffLine(DiffKind.Added, null, "", t.i + 1, t.l, ConfigSection.Other)));
        return r;
    }

    public static (int Added, int Removed, int Modified) Stats(IEnumerable<DiffLine> d)
    {
        var l = d.ToList();
        return (l.Count(x => x.Kind == DiffKind.Added), l.Count(x => x.Kind == DiffKind.Removed), l.Count(x => x.Kind == DiffKind.Modified));
    }
}
