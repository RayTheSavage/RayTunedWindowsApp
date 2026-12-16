using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace RayTuned.Core;

/// <summary>One byte patch a feature applies: write <see cref="Enable"/> at <see cref="Address"/> to turn it on,
/// <see cref="Disable"/> to turn it off. Enable and Disable are the same length.</summary>
public sealed record RomFeaturePatch(int Address, byte[] Enable, byte[] Disable);

/// <summary>Which ROM a feature applies to. A null field matches anything; at least one must be set.</summary>
public sealed record RomFeatureTarget(string? Ecu, string? CalId)
{
    public bool Matches(string? ecu, string? calId) =>
        (Ecu != null || CalId != null) &&
        (Ecu == null || string.Equals(Ecu, ecu, StringComparison.OrdinalIgnoreCase)) &&
        (CalId == null || string.Equals(CalId, calId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A toggleable ROM feature (e.g. speed density, a valet mode) defined in rom-features.xml rather than in code,
/// so the set can be updated alongside the definitions. Toggling one writes its patches into the ROM through the
/// normal edit/save path, which fixes the checksums. No features ship with RayTuned yet.
/// </summary>
public sealed record RomFeature
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Credit { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<RomFeatureTarget> AppliesTo { get; init; } = Array.Empty<RomFeatureTarget>();
    public IReadOnlyList<RomFeaturePatch> Patches { get; init; } = Array.Empty<RomFeaturePatch>();

    public bool Matches(string? ecu, string? calId) => AppliesTo.Any(a => a.Matches(ecu, calId));

    /// <summary>Is this feature currently on in these ROM bytes? True if every patch's enable bytes are present,
    /// false if every patch's disable bytes are present, null if it's neither (unknown / out of range).</summary>
    public bool? IsEnabled(byte[] rom)
    {
        if (Patches.Count == 0) return null;
        bool allEnabled = true, allDisabled = true;
        foreach (var p in Patches)
        {
            if (!Fits(rom, p.Address, p.Enable.Length)) return null;
            if (!Equal(rom, p.Address, p.Enable)) allEnabled = false;
            if (!Equal(rom, p.Address, p.Disable)) allDisabled = false;
        }
        return allEnabled ? true : allDisabled ? false : null;
    }

    private static bool Fits(byte[] rom, int addr, int len) => addr >= 0 && addr + len <= rom.Length;
    private static bool Equal(byte[] rom, int addr, byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++) if (rom[addr + i] != bytes[i]) return false;
        return true;
    }
}

/// <summary>
/// Loads toggleable ROM features from <c>&lt;data&gt;/rom-features/rom-features.xml</c> (see
/// <see cref="AppPaths.RomFeatures"/>), matched to a loaded ROM by ECU id / calibration id. The file is optional
/// and ships empty; a missing or broken file simply means no features.
/// </summary>
public static class RomFeatures
{
    public static string DefaultFile => Path.Combine(AppPaths.RomFeatures, "rom-features.xml");

    /// <summary>Every feature in the file (or the given path). Empty if the file is missing or can't be read.</summary>
    public static IReadOnlyList<RomFeature> Load(string? path = null)
    {
        path ??= DefaultFile;
        if (!File.Exists(path)) return Array.Empty<RomFeature>();
        try
        {
            var doc = XDocument.Load(path);
            var list = new List<RomFeature>();
            foreach (var fe in doc.Root?.Elements("feature") ?? Enumerable.Empty<XElement>())
            {
                var id = (string?)fe.Attribute("id");
                var name = (string?)fe.Attribute("name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                var targets = fe.Elements("appliesTo")
                    .Select(a => new RomFeatureTarget((string?)a.Attribute("ecu"), (string?)a.Attribute("calId")))
                    .Where(t => t.Ecu != null || t.CalId != null)
                    .ToList();

                var patches = new List<RomFeaturePatch>();
                foreach (var w in fe.Elements("patch").Elements("write"))
                {
                    if (ParseAddress((string?)w.Attribute("address")) is not int addr) continue;
                    var en = ParseBytes((string?)w.Attribute("enable"));
                    var dis = ParseBytes((string?)w.Attribute("disable"));
                    if (en.Length == 0 || en.Length != dis.Length) continue;
                    patches.Add(new RomFeaturePatch(addr, en, dis));
                }

                list.Add(new RomFeature
                {
                    Id = id.Trim(),
                    Name = name.Trim(),
                    Credit = (string?)fe.Attribute("credit"),
                    Description = (string?)fe.Element("description") ?? (string?)fe.Attribute("description"),
                    AppliesTo = targets,
                    Patches = patches,
                });
            }
            return list;
        }
        catch { return Array.Empty<RomFeature>(); }
    }

    /// <summary>The features that apply to a ROM with this ECU id / calibration id.</summary>
    public static IReadOnlyList<RomFeature> ForRom(string? ecu, string? calId, string? path = null) =>
        Load(path).Where(f => f.Matches(ecu, calId)).ToList();

    private static int? ParseAddress(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(hex ? s[2..] : s, hex ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static byte[] ParseBytes(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return Array.Empty<byte>();
        s = s.Trim().Replace(" ", "").Replace("0x", "", StringComparison.OrdinalIgnoreCase);
        if (s.Length % 2 != 0) return Array.Empty<byte>();
        try { return Convert.FromHexString(s); } catch { return Array.Empty<byte>(); }
    }
}
