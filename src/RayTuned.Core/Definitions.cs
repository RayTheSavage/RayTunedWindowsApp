using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace RayTuned.Core;

/// <summary>Which ROM a definition is for. The ID string at the ID address must match the ROM's bytes.</summary>
public sealed record RomId
{
    public required string XmlId { get; init; }
    public int? InternalIdAddress { get; init; }
    public string? InternalIdString { get; init; }
    public string? Year { get; init; }
    public string? Market { get; init; }
    public string? Make { get; init; }
    public string? Model { get; init; }
    public string? Submodel { get; init; }
    public string? Transmission { get; init; }
    public string? MemModel { get; init; }

    public string CarText => string.Join(" ", new[] { Year, Market, Make, Model, Submodel, Transmission }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool MatchesRom(byte[] rom)
    {
        if (InternalIdAddress is not int a || string.IsNullOrEmpty(InternalIdString)) return false;
        if (a < 0 || a + InternalIdString.Length > rom.Length) return false;
        for (int i = 0; i < InternalIdString.Length; i++)
            if (rom[a + i] != (byte)InternalIdString[i]) return false;
        return true;
    }
}

/// <summary>How raw bytes become real units (and back).</summary>
public sealed record Scaling
{
    public required string Name { get; init; }
    public string? Units { get; init; }
    public string? ToExpr { get; init; }
    public string? FromExpr { get; init; }
    public string? Format { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public string? StorageType { get; init; }
    public string? Endian { get; init; }
    /// <summary>For a switch ("bloblist"): each option's name and the exact bytes it stores.</summary>
    public List<(string Name, byte[] Value)> Options { get; init; } = new();
    public bool IsSwitch => string.Equals(StorageType, "bloblist", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One table (or one axis of a table) as written in a definition file.</summary>
public sealed record TableDef
{
    public required string Name { get; init; }
    public string? Category { get; init; }
    public string? Type { get; init; }
    public int? Address { get; init; }
    public int? Elements { get; init; }
    public int? SizeX { get; init; }
    public int? SizeY { get; init; }
    public string? Scaling { get; init; }
    public int? Level { get; init; }
    public string? Description { get; init; }
    public List<TableDef> Axes { get; init; } = new();
    public List<string> StaticData { get; init; } = new();
    /// <summary>For a BitwiseSwitch: the bit(s) it toggles, as (position 0–7, state name). Empty for other tables.</summary>
    public List<(int Position, string Name)> Bits { get; init; } = new();
}

/// <summary>One definition as read from a file. Base definitions (no ID string) are only used through includes.</summary>
public sealed class Definition
{
    public required RomId RomId { get; init; }
    public List<string> Includes { get; init; } = new();
    public Dictionary<string, Scaling> Scalings { get; init; } = new();
    public List<TableDef> Tables { get; init; } = new();
    public string Format { get; init; } = "EcuFlash";
    public string? SourceFile { get; set; }
    public bool IsBase => RomId.InternalIdString == null;
}

/// <summary>A definition for one ROM with its includes merged in, ready to use.</summary>
public sealed class ResolvedDefinition
{
    public required RomId RomId { get; init; }
    public required Dictionary<string, Scaling> Scalings { get; init; }
    public required List<TableDef> Tables { get; init; }
    public required List<string> MissingIncludes { get; init; }
    public string? SourceFile { get; init; }
    public string Format { get; init; } = "EcuFlash";

    /// <summary>The definition says it's for another tool's modified ROM (ECUtek RaceROM, Cobb...), so it's wrong for a factory ROM.</summary>
    public bool IsForTunerRom
    {
        get
        {
            var s = $"{RomId.Market} {RomId.Submodel} {RomId.Model} {RomId.XmlId}";
            return new[] { "ecutek", "racerom", "cobb", "accessport" }.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));
        }
    }
}

/// <summary>Reads EcuFlash and RomRaider definition files.</summary>
public static class DefinitionReader
{
    /// <summary>Every definition in a file: EcuFlash files hold one, RomRaider files can hold several.</summary>
    public static List<Definition> Parse(string xml, string? sourceFile = null)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (Exception e) { throw new FormatException($"Not a readable XML file ({e.Message})"); }
        var root = doc.Root ?? throw new FormatException("Empty XML file");
        var list = root.Name.LocalName switch
        {
            "roms" => ParseRomRaider(root),
            "rom" => new List<Definition> { ParseEcuFlash(root) },
            _ => throw new FormatException("Not an EcuFlash or RomRaider definition"),
        };
        foreach (var d in list) d.SourceFile = sourceFile;
        return list;
    }

    public static List<Definition> ParseFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8), path);

    private static string? Attr(XElement e, string n)
    {
        var v = (string?)e.Attribute(n);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    private static string? Child(XElement e, string n)
    {
        var t = e.Element(n)?.Value.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }

    private static int? HexInt(string? s)
    {
        if (s == null) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static byte[]? HexBytes(string? s)
    {
        if (s == null) return null;
        s = s.Replace(" ", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (s.Length == 0 || s.Length % 2 != 0) return null;
        try { return Convert.FromHexString(s); } catch (FormatException) { return null; }
    }

    /// <summary>The &lt;bit position="N" name="…"/&gt; children of a BitwiseSwitch table (same spelling in EcuFlash and RomRaider).</summary>
    private static List<(int Position, string Name)> ReadBits(XElement el) =>
        el.Elements("bit")
            .Select(b => (Pos: DecInt(Attr(b, "position")), Name: Attr(b, "name")))
            .Where(b => b.Pos is >= 0 and <= 7)
            .Select(b => (b.Pos!.Value, b.Name ?? "on"))
            .ToList();

    private static int? DecInt(string? s) =>
        s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? Dbl(string? s) =>
        s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>A RomRaider internalidstring is either the literal ASCII to find at the ID address (WRX DIT defs),
    /// or a "0x…"-prefixed hex of the ID bytes (H4 NA FR-S/BRZ/86 defs, e.g. 0x5A41314A44303043 = "ZA1JD00C").
    /// Decode the hex form into the byte-per-char string <see cref="RomId.MatchesRom"/> compares; leave anything
    /// that isn't clean hex untouched.</summary>
    private static string? NormalizeIdString(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        var t = s.Trim();
        if (!t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return s;
        var hex = t[2..];
        if (hex.Length == 0 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit)) return s;
        var sb = new StringBuilder(hex.Length / 2);
        for (int i = 0; i < hex.Length; i += 2)
            sb.Append((char)Convert.ToInt32(hex.Substring(i, 2), 16));
        return sb.ToString();
    }

    private static RomId ReadRomId(XElement romIdEl)
    {
        var xmlId = Child(romIdEl, "xmlid") ?? throw new FormatException("Missing <xmlid>");
        return new RomId
        {
            XmlId = xmlId,
            InternalIdAddress = HexInt(Child(romIdEl, "internalidaddress")),
            InternalIdString = NormalizeIdString(Child(romIdEl, "internalidstring")),
            Year = Child(romIdEl, "year"),
            Market = Child(romIdEl, "market"),
            Make = Child(romIdEl, "make"),
            Model = Child(romIdEl, "model"),
            Submodel = Child(romIdEl, "submodel"),
            Transmission = Child(romIdEl, "transmission"),
            MemModel = Child(romIdEl, "memmodel"),
        };
    }

    private static Definition ParseEcuFlash(XElement root)
    {
        var romIdEl = root.Element("romid") ?? throw new FormatException("Missing <romid>");
        var scalings = new Dictionary<string, Scaling>();
        foreach (var s in root.Elements("scaling"))
        {
            var name = Attr(s, "name");
            if (name == null) continue;
            scalings[name] = new Scaling
            {
                Name = name,
                Units = Attr(s, "units"),
                ToExpr = Attr(s, "toexpr"),
                FromExpr = Attr(s, "frexpr"),
                Format = Attr(s, "format"),
                Min = Dbl(Attr(s, "min")),
                Max = Dbl(Attr(s, "max")),
                Step = Dbl(Attr(s, "inc")),
                StorageType = Attr(s, "storagetype"),
                Endian = Attr(s, "endian"),
                Options = s.Elements("data")
                    .Select(d => (Name: Attr(d, "name"), Value: HexBytes(Attr(d, "value"))))
                    .Where(o => o.Name != null && o.Value != null)
                    .Select(o => (o.Name!, o.Value!)).ToList(),
            };
        }

        TableDef? Table(XElement el, bool isAxis)
        {
            // Axes often have no name ("Static Y Axis" with labels), so they're called by their type.
            var name = Attr(el, "name") ?? (isAxis ? Attr(el, "type") : null);
            if (name == null) return null;
            return new TableDef
            {
                Name = name,
                Category = Attr(el, "category"),
                Type = Attr(el, "type"),
                Address = HexInt(Attr(el, "address")),
                Elements = DecInt(Attr(el, "elements")),
                Scaling = Attr(el, "scaling"),
                Level = DecInt(Attr(el, "level")),
                Description = Child(el, "description"),
                Axes = el.Elements("table").Select(a => Table(a, true)).OfType<TableDef>().ToList(),
                StaticData = el.Elements("data").Select(d => d.Value.Trim()).ToList(),
                Bits = ReadBits(el),
            };
        }

        return new Definition
        {
            RomId = ReadRomId(romIdEl),
            Includes = root.Elements("include").Select(e => e.Value.Trim()).Where(s => s.Length > 0).ToList(),
            Scalings = scalings,
            Tables = root.Elements("table").Select(t => Table(t, false)).OfType<TableDef>().ToList(),
            Format = "EcuFlash",
        };
    }

    private static List<Definition> ParseRomRaider(XElement root)
    {
        var defs = new List<Definition>();
        foreach (var romEl in root.Elements("rom"))
        {
            var romIdEl = romEl.Element("romid");
            if (romIdEl == null || Child(romIdEl, "xmlid") == null) continue;
            var romId = ReadRomId(romIdEl);
            var scalings = new Dictionary<string, Scaling>();

            // Each RomRaider table carries its own scaling; give it a unique name so merging works like EcuFlash.
            string? ScalingFor(XElement el, string key)
            {
                var s = el.Element("scaling");
                if (s == null) return null; // keep the base table's conversion
                // RomRaider's 32-bit Subaru/Toyota bases mark floats endian="little", but these Renesas ECUs store
                // everything big-endian and RomRaider reads them that way. Checked on ZA1JD00C (MAF scaling, load limits).
                scalings[key] = new Scaling
                {
                    Name = key,
                    Units = Attr(s, "units"),
                    ToExpr = Attr(s, "expression"),
                    FromExpr = Attr(s, "to_byte"),
                    Format = DecimalsFormat(Attr(s, "format")),
                    Min = Dbl(Attr(s, "min")),
                    Max = Dbl(Attr(s, "max")),
                    Step = Dbl(Attr(s, "fineincrement")),
                    StorageType = Attr(el, "storagetype"),
                    Endian = "big",
                };
                return key;
            }

            TableDef? Table(XElement el, string? parent)
            {
                var type = Attr(el, "type");
                var name = Attr(el, "name") ?? (parent != null ? type : null);
                if (name == null) return null;
                var key = $"{romId.XmlId}|{(parent != null ? parent + "|" + (type ?? name) : name)}";
                return new TableDef
                {
                    Name = name,
                    Category = Attr(el, "category"),
                    Type = type,
                    Address = HexInt(Attr(el, "storageaddress")),
                    SizeX = DecInt(Attr(el, "sizex")),
                    SizeY = DecInt(Attr(el, "sizey")),
                    Scaling = ScalingFor(el, key),
                    Level = DecInt(Attr(el, "userlevel")),
                    Description = Child(el, "description"),
                    Axes = el.Elements("table").Select(a => Table(a, name)).OfType<TableDef>().ToList(),
                    StaticData = el.Elements("data").Select(d => d.Value.Trim()).ToList(),
                    Bits = ReadBits(el),
                };
            }

            var basis = Attr(romEl, "base");
            defs.Add(new Definition
            {
                RomId = romId,
                Includes = basis != null ? new List<string> { basis } : new List<string>(),
                Scalings = scalings,
                Tables = romEl.Elements("table").Select(t => Table(t, null)).OfType<TableDef>().ToList(),
                Format = "RomRaider",
            });
        }
        if (defs.Count == 0) throw new FormatException("No <rom> definitions found in this RomRaider file");
        return defs;
    }

    /// <summary>RomRaider writes formats like "0.00"; turn that into "%0.2f".</summary>
    private static string DecimalsFormat(string? f)
    {
        if (f == null) return "%0.2f";
        int i = f.IndexOf('.');
        int d = i < 0 ? 0 : Math.Min(6, f.Length - i - 1);
        return $"%0.{d}f";
    }
}

/// <summary>Finds the definition for a ROM among many, and merges in the base definitions it includes.</summary>
public static class DefinitionResolver
{
    private static string? Slot(TableDef t)
    {
        var type = t.Type ?? "";
        if (t.Name == "X" || type.StartsWith("X Axis") || type == "Static X Axis") return "X";
        if (t.Name == "Y" || type.StartsWith("Y Axis") || type == "Static Y Axis") return "Y";
        return null;
    }

    /// <summary>Over-writes [b] with whatever [o] sets (EcuFlash's way of building on a base definition).</summary>
    private static TableDef Merge(TableDef b, TableDef o)
    {
        var axes = b.Axes.ToList();
        foreach (var a in o.Axes)
        {
            int i = axes.FindIndex(x => x.Name == a.Name || (Slot(x) != null && Slot(x) == Slot(a)));
            if (i >= 0) axes[i] = Merge(axes[i], a with { Name = axes[i].Name });
            else axes.Add(a);
        }
        return new TableDef
        {
            Name = b.Name,
            Category = o.Category ?? b.Category,
            Type = o.Type ?? b.Type,
            Address = o.Address ?? b.Address,
            Elements = o.Elements ?? b.Elements,
            SizeX = o.SizeX ?? b.SizeX,
            SizeY = o.SizeY ?? b.SizeY,
            Scaling = o.Scaling ?? b.Scaling,
            Level = o.Level ?? b.Level,
            Description = o.Description ?? b.Description,
            Axes = axes,
            StaticData = o.StaticData.Count > 0 ? o.StaticData : b.StaticData,
            Bits = o.Bits.Count > 0 ? o.Bits : b.Bits,
        };
    }

    /// <summary>The non-base definitions whose ID string is inside the ROM.</summary>
    public static IEnumerable<Definition> Matching(byte[] rom, IEnumerable<Definition> defs) =>
        defs.Where(d => !d.IsBase && d.RomId.MatchesRom(rom));

    public static ResolvedDefinition Resolve(Definition match, IEnumerable<Definition> all)
    {
        var byId = new Dictionary<string, Definition>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in all) byId.TryAdd(d.RomId.XmlId, d);
        var missing = new List<string>();
        var scalings = new Dictionary<string, Scaling>();
        var tables = new Dictionary<string, TableDef>();
        var order = new List<string>();

        void Apply(Definition d, HashSet<string> seen)
        {
            foreach (var inc in d.Includes)
            {
                if (!byId.TryGetValue(inc, out var included)) missing.Add(inc);
                else if (seen.Add(inc.ToUpperInvariant())) Apply(included, seen);
            }
            foreach (var kv in d.Scalings) scalings[kv.Key] = kv.Value;
            foreach (var t in d.Tables)
            {
                if (tables.TryGetValue(t.Name, out var existing)) tables[t.Name] = Merge(existing, t);
                else { tables[t.Name] = t; order.Add(t.Name); }
            }
        }

        Apply(match, new HashSet<string> { match.RomId.XmlId.ToUpperInvariant() });
        return new ResolvedDefinition
        {
            RomId = match.RomId,
            Scalings = scalings,
            Tables = order.Select(n => tables[n]).Where(t => t.Address != null).ToList(),
            MissingIncludes = missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            SourceFile = match.SourceFile,
            Format = match.Format,
        };
    }
}
