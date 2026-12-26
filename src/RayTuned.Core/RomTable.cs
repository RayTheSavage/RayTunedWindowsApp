using System.Globalization;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>One run of values in the ROM (a table's data or an axis), read and written in real units.</summary>
public sealed class ValueCodec
{
    private readonly ScalingExpr _toReal, _toRaw;
    private readonly bool _signed, _float, _little;

    public string Name { get; }
    public int Address { get; }
    public int BytesPer { get; }
    public int Count { get; }
    /// <summary>Bytes from one value to the next. The same as <see cref="BytesPer"/> unless something else sits in between.</summary>
    public int Stride { get; }
    /// <summary>Bytes from the first value to the end of the last.</summary>
    public int Size => (Count - 1) * Stride + BytesPer;
    public int Decimals { get; }
    public string Units { get; }
    public Scaling Scaling { get; }

    public ValueCodec(string name, int? address, Scaling? scaling, int count, int? stride = null)
    {
        Name = name;
        Address = address ?? throw new InvalidDataException($"{name} has no address in this definition");
        Scaling = scaling ?? throw new InvalidDataException($"{name}: its scaling is missing from the definition");
        if (scaling.ToExpr == null) throw new InvalidDataException($"{name}: scaling has no conversion");
        if (scaling.FromExpr == null) throw new InvalidDataException($"{name}: scaling has no reverse conversion");
        var endian = (scaling.Endian ?? "big").ToLowerInvariant();
        if (endian != "big" && endian != "little") throw new InvalidDataException($"{name}: byte order {scaling.Endian} isn't supported");
        _little = endian == "little";
        (BytesPer, _signed, _float) = (scaling.StorageType ?? "").ToLowerInvariant() switch
        {
            "uint8" => (1, false, false),
            "int8" => (1, true, false),
            "uint16" => (2, false, false),
            "int16" => (2, true, false),
            "uint32" => (4, false, false),
            "int32" => (4, true, false),
            "float" => (4, true, true),
            _ => throw new InvalidDataException($"{name}: storage type {scaling.StorageType} isn't supported"),
        };
        _toReal = new ScalingExpr(scaling.ToExpr);
        _toRaw = new ScalingExpr(scaling.FromExpr);
        Count = count;
        Stride = stride ?? BytesPer;
        Units = scaling.Units ?? "";
        var m = Regex.Match(scaling.Format ?? "", @"\.(\d+)f");
        Decimals = m.Success ? Math.Min(6, int.Parse(m.Groups[1].Value)) : 2;
    }

    public int CellAddress(int i) => Address + i * Stride;

    /// <summary>True if one value's bytes are the same in two ROMs.</summary>
    public bool SameCell(byte[] a, byte[] b, int i) => a.AsSpan(CellAddress(i), BytesPer).SequenceEqual(b.AsSpan(CellAddress(i), BytesPer));

    /// <summary>True if every value's bytes are the same in two ROMs.</summary>
    public bool Same(byte[] a, byte[] b)
    {
        if (Stride == BytesPer) return a.AsSpan(Address, Size).SequenceEqual(b.AsSpan(Address, Size));
        for (int i = 0; i < Count; i++) if (!SameCell(a, b, i)) return false;
        return true;
    }

    private double RawAt(byte[] rom, int i) => RawFrom(rom, CellAddress(i));

    private double RawFrom(byte[] rom, int a)
    {
        Span<byte> b = stackalloc byte[4];
        for (int k = 0; k < BytesPer; k++) b[k] = rom[a + (_little ? BytesPer - 1 - k : k)]; // b[0] = most significant
        if (_float)
        {
            uint bits = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            return BitConverter.UInt32BitsToSingle(bits);
        }
        ulong v = 0;
        for (int k = 0; k < BytesPer; k++) v = (v << 8) | b[k];
        if (_signed && v >= 1UL << (8 * BytesPer - 1)) return (double)((long)v - (1L << (8 * BytesPer)));
        return v;
    }

    public double[] Read(byte[] rom)
    {
        if (Address < 0 || Address + Size > rom.Length) throw new InvalidDataException($"{Name} is outside the ROM");
        var r = new double[Count];
        for (int i = 0; i < Count; i++) r[i] = _toReal.Eval(RawAt(rom, i));
        return r;
    }

    public string Format(double v) =>
        double.IsFinite(v) ? v.ToString("F" + Decimals, CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);

    /// <summary>The step for nudging near [v]: the definition's own if it has one, else the smallest the ROM can store.</summary>
    public double StepNear(double v)
    {
        if (Scaling.Step is double s && s > 0) return s;
        return SmallestStep(v);
    }

    /// <summary>What one raw count is worth near [v], whatever step the definition suggests for nudging.</summary>
    public double SmallestStep(double v)
    {
        if (_float) return Math.Pow(10, -Decimals);
        double raw = _toRaw.Eval(v);
        double step = Math.Abs(_toReal.Eval(raw + 1) - _toReal.Eval(raw));
        return step > 0 && double.IsFinite(step) ? step : Math.Pow(10, -Decimals);
    }

    /// <summary>
    /// The lowest value a cell can hold: what fits in its bytes, or the definition's limit if that's higher. Minus infinity if
    /// nothing limits it. For values that only rise, or only fall, with the raw number.
    /// </summary>
    public double Lowest
    {
        get
        {
            double low = double.NegativeInfinity;
            if (!_float)
            {
                double first = _toReal.Eval(_signed ? -(1L << (8 * BytesPer - 1)) : 0), last = _toReal.Eval((1L << (8 * BytesPer - (_signed ? 1 : 0))) - 1);
                if (double.IsFinite(first) && double.IsFinite(last)) low = Math.Min(first, last);
            }
            return Scaling.Min is double min && min > low ? Quantize(min) : low;
        }
    }

    /// <summary>Bytes for one value in real units, or throws with a plain reason. Never clips quietly.</summary>
    public byte[] Encode(double v)
    {
        if (!double.IsFinite(v)) throw new ArgumentException("Not a number");
        if (Scaling.Min is double mn && v < mn - 1e-9) throw new ArgumentException($"{Format(v)} is below this table's minimum ({mn.ToString(CultureInfo.InvariantCulture)})");
        if (Scaling.Max is double mx && v > mx + 1e-9) throw new ArgumentException($"{Format(v)} is above this table's maximum ({mx.ToString(CultureInfo.InvariantCulture)})");
        double raw = _toRaw.Eval(v);
        var outb = new byte[BytesPer];
        if (_float)
        {
            uint bits = BitConverter.SingleToUInt32Bits((float)raw);
            for (int k = 0; k < 4; k++) outb[k] = (byte)(bits >> (24 - 8 * k));
        }
        else
        {
            if (!double.IsFinite(raw)) throw new ArgumentException($"{Format(v)} can't be stored");
            long r = (long)Math.Round(raw, MidpointRounding.AwayFromZero);
            long lo = _signed ? -(1L << (8 * BytesPer - 1)) : 0;
            long hi = _signed ? (1L << (8 * BytesPer - 1)) - 1 : (1L << (8 * BytesPer)) - 1;
            if (r < lo || r > hi) throw new ArgumentException($"{Format(v)} doesn't fit in this table");
            ulong bits = r < 0 ? (ulong)(r + (1L << (8 * BytesPer))) : (ulong)r;
            for (int k = BytesPer - 1; k >= 0; k--) { outb[k] = (byte)bits; bits >>= 8; }
        }
        if (_little) Array.Reverse(outb);
        return outb;
    }

    /// <summary>What [v] becomes once stored (rounded to the nearest value the ROM can hold).</summary>
    public double Quantize(double v)
    {
        return _toReal.Eval(RawFrom(Encode(v), 0));
    }
}

/// <summary>An axis of a table: real values from the ROM, or fixed labels from the definition.</summary>
public sealed class TableAxis
{
    public required string Name { get; init; }
    public string Units { get; init; } = "";
    public ValueCodec? Codec { get; init; }
    public string[]? FixedLabels { get; init; }

    public string[] Labels(byte[] rom) => Codec != null ? Codec.Read(rom).Select(Codec.Format).ToArray() : FixedLabels ?? Array.Empty<string>();

    /// <summary>The axis as numbers. Some definitions write an axis as fixed labels (the WRX's MAF voltage axis is one),
    /// so labels that are all numbers count too. Null if it has no numeric values.</summary>
    public double[]? Values(byte[] rom) => Codec != null ? Codec.Read(rom) : _labelValues ??= ParseLabels();

    private double[]? _labelValues;

    private double[]? ParseLabels()
    {
        if (FixedLabels is not { Length: > 0 }) return null;
        var v = new double[FixedLabels.Length];
        for (int i = 0; i < v.Length; i++)
            if (!double.TryParse(FixedLabels[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
        return v;
    }
}

/// <summary>
/// An on/off or mode switch. Two kinds: a "bloblist" switch whose bytes must be exactly one of the
/// definition's option values, and a BitwiseSwitch (<see cref="Mask"/> set) that toggles only the masked
/// bit(s) of one byte and leaves the other bits — often other switches sharing the same byte — untouched.
/// </summary>
public sealed class SwitchTable
{
    public required TableDef Def { get; init; }
    public required int Address { get; init; }
    public required int Length { get; init; }
    public required List<(string Name, byte[] Value)> Options { get; init; }
    /// <summary>Non-zero for a BitwiseSwitch: the bits of the byte at <see cref="Address"/> this switch owns.</summary>
    public byte Mask { get; init; }
    public bool IsBitwise => Mask != 0;
    public string Name => Def.Name;

    /// <summary>The option the ROM currently holds, or -1 if it matches none (shown as "unknown", and left alone).</summary>
    public int Current(byte[] rom)
    {
        if (IsBitwise)
        {
            int bits = rom[Address] & Mask;
            if (bits == 0) return 0;      // all owned bits clear → "Off"
            if (bits == Mask) return 1;   // all owned bits set → "On"
            return -1;                    // a partial pattern we didn't write → leave it alone
        }
        for (int i = 0; i < Options.Count; i++)
            if (rom.AsSpan(Address, Options[i].Value.Length).SequenceEqual(Options[i].Value)) return i;
        return -1;
    }

    /// <summary>The exact byte(s) to write at <see cref="Address"/> for an option. For a BitwiseSwitch only the
    /// masked bits change; every other bit of the current byte is preserved.</summary>
    public byte[] NewBytes(byte[] rom, int option)
    {
        if (IsBitwise)
        {
            byte keep = (byte)(rom[Address] & ~Mask);
            return new[] { (byte)(keep | (option == 1 ? Mask : 0)) };
        }
        return Options[option].Value;
    }

    public static bool IsSwitch(ResolvedDefinition def, TableDef t) =>
        t.Type == "BitwiseSwitch" || (def.Scalings.TryGetValue(t.Scaling ?? "", out var s) && s.IsSwitch);

    public static SwitchTable Open(ResolvedDefinition def, string name)
    {
        var t = def.Tables.FirstOrDefault(x => x.Name == name) ?? throw new KeyNotFoundException($"{name} isn't in this definition");
        if (t.Address is not int a) throw new InvalidDataException($"{name} has no address in this definition");

        if (t.Type == "BitwiseSwitch")
        {
            if (t.Bits.Count == 0) throw new InvalidDataException($"{name}: the switch defines no bit to toggle");
            if (t.Bits.Count > 1) throw new InvalidDataException($"{name}: this switch sets {t.Bits.Count} bits at once, which RayTuned can't map to a simple on/off — it's read-only.");
            var (pos, bitName) = t.Bits[0];
            if (pos is < 0 or > 7) throw new InvalidDataException($"{name}: bit position {pos} is out of range");
            byte mask = (byte)(1 << pos);
            return new SwitchTable
            {
                Def = t,
                Address = a,
                Length = 1,
                Mask = mask,
                Options = new() { ("Off", new byte[] { 0 }), (string.IsNullOrWhiteSpace(bitName) ? "On" : bitName, new[] { mask }) },
            };
        }

        if (!def.Scalings.TryGetValue(t.Scaling ?? "", out var s) || !s.IsSwitch) throw new InvalidDataException($"{name} isn't a switch");
        if (s.Options.Count == 0) throw new InvalidDataException($"{name}: the switch has no options");
        int len = s.Options[0].Value.Length;
        if (s.Options.Any(o => o.Value.Length != len)) throw new InvalidDataException($"{name}: the switch options have different lengths");
        return new SwitchTable { Def = t, Address = a, Length = len, Options = s.Options };
    }
}

/// <summary>A table ready to show and edit: grid size, value codec and axes.</summary>
public sealed class RomTable
{
    public required TableDef Def { get; init; }
    public required int Rows { get; init; }
    public required int Cols { get; init; }
    public required ValueCodec Codec { get; init; }
    public TableAxis? X { get; init; }
    public TableAxis? Y { get; init; }

    public string Name => Def.Name;
    public int Cells => Rows * Cols;
    /// <summary>Values are stored row by row, X fastest (same for EcuFlash and RomRaider).</summary>
    public int Index(int row, int col) => row * Cols + col;

    public static RomTable Open(ResolvedDefinition def, string name)
    {
        var t = def.Tables.FirstOrDefault(x => x.Name == name) ?? throw new KeyNotFoundException($"{name} isn't in this definition");
        def.Scalings.TryGetValue(t.Scaling ?? "", out var scaling);
        static bool IsX(TableDef a) => (a.Type ?? "").Contains('X');
        static bool IsY(TableDef a) => (a.Type ?? "").Contains('Y');
        // EcuFlash puts the length on the axis; RomRaider puts sizex/sizey on the table (or lists fixed labels).
        static int? Len(TableDef? a, int? size) =>
            a?.Elements ?? size ?? (a != null && a.StaticData.Count > 0 ? a.StaticData.Count : null);

        int rows, cols;
        TableDef? xa = null, ya = null;
        switch (t.Type)
        {
            case "1D":
                rows = t.Elements ?? 1;
                cols = 1;
                break;
            case "2D":
                ya = t.Axes.FirstOrDefault() ?? throw new InvalidDataException($"{name} has no axis");
                rows = t.Axes.Select(a => a.Elements).FirstOrDefault(e => e != null)
                       ?? Len(ya, IsX(ya) ? t.SizeX ?? t.SizeY : t.SizeY ?? t.SizeX)
                       ?? throw new InvalidDataException($"{name}: axis length unknown");
                cols = 1;
                break;
            case "3D":
                xa = t.Axes.FirstOrDefault(IsX) ?? throw new InvalidDataException($"{name}: no X axis");
                ya = t.Axes.FirstOrDefault(IsY) ?? throw new InvalidDataException($"{name}: no Y axis");
                cols = Len(xa, t.SizeX) ?? throw new InvalidDataException($"{name}: X axis length unknown");
                rows = Len(ya, t.SizeY) ?? throw new InvalidDataException($"{name}: Y axis length unknown");
                break;
            default:
                throw new InvalidDataException($"{name}: {t.Type ?? "this kind of"} table can't be shown");
        }

        TableAxis? Axis(TableDef? a, int n)
        {
            if (a == null) return null;
            if (a.Address == null)
            {
                var labels = a.StaticData.Count == n ? a.StaticData.ToArray() : Enumerable.Range(1, n).Select(i => i.ToString()).ToArray();
                return new TableAxis { Name = a.Name, FixedLabels = labels };
            }
            def.Scalings.TryGetValue(a.Scaling ?? "", out var s);
            var c = new ValueCodec($"{name} / {a.Name}", a.Address, s, n);
            return new TableAxis { Name = a.Name, Units = c.Units, Codec = c };
        }

        return new RomTable
        {
            Def = t,
            Rows = rows,
            Cols = cols,
            Codec = new ValueCodec(name, t.Address, scaling, rows * cols, t.Stride),
            X = Axis(xa, cols),
            Y = Axis(ya, rows),
        };
    }
}
