using NetEngineerPro.Core.Models;

namespace NetEngineerPro.Core.Vendors;

/// <summary>Selects the adapter for a device and answers capability questions from the compatibility database.</summary>
public sealed class VendorRegistry
{
    readonly List<IVendorAdapter> _adapters;
    public VendorRegistry(IEnumerable<IVendorAdapter> adapters) { _adapters = adapters.ToList(); }

    public IReadOnlyList<IVendorAdapter> Adapters => _adapters;

    public IVendorAdapter? For(Vendor v) => _adapters.FirstOrDefault(a => a.Vendor == v);

    /// <summary>Identifies the manufacturer from sysObjectID (enterprise number) and sysDescr. Returns null for unsupported vendors.</summary>
    public (IVendorAdapter Adapter, VendorMatch Match)? Detect(string sysObjectId, string sysDescr)
    {
        foreach (var a in _adapters)
        {
            var m = a.Detect(sysObjectId ?? "", sysDescr ?? "");
            if (m != null) return (a, m);
        }
        return null;
    }

    public IEnumerable<CompatibilityEntry> AllCompatibility => _adapters.SelectMany(a => a.Compatibility);

    /// <summary>Most specific database entry for the device's family/model/firmware, or null if the family is unknown.</summary>
    public CompatibilityEntry? Lookup(Device d, string? family = null)
    {
        var fam = family ?? FamilyOf(d);
        return AllCompatibility.Where(e => e.Vendor == d.Vendor && e.Matches(fam, d.Model, d.FirmwareVersion))
            .OrderByDescending(e => e.Specificity).FirstOrDefault();
    }

    public CapabilityLevel Capability(Device d, Capability c) => Lookup(d)?.Get(c) ?? CapabilityLevel.NotYetVerified;

    public string FamilyOf(Device d) => For(d.Vendor)?.Detect(d.SysObjectId, d.SysDescr)?.Family ?? "";
}
