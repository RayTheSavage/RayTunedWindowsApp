namespace RayTuned.Core;

/// <summary>
/// A ROM file. The definitions and the checksums go by one size for each kind of ECU, which is what RayTuned works on. For some
/// ECUs the files come in other sizes too: with more ahead of the ROM or behind it, or without the parts that are never written.
/// Such a file is lined up when it's opened, with FF where it has nothing, and put back at its own size when it's saved.
/// Whatever it has besides the ROM is kept in <see cref="Outside"/> just as it was. Every other file is the ROM, byte for byte.
/// </summary>
/// <param name="Size">How long the file is.</param>
/// <param name="Outside">What the file has ahead of the ROM, and then what it has behind it. Null when there's nothing.</param>
public sealed record RomFile(byte[] Rom, int Size, byte[]? Outside = null)
{
    /// <summary>Another size a kind of ROM comes in.</summary>
    /// <param name="At">Where in the ROM the file starts. Under 0, the file has that much ahead of the ROM.</param>
    private sealed record Shape(RomLayout Layout, int Size, int At)
    {
        /// <summary>The part of the ROM the file has.</summary>
        public int From => Math.Max(0, At);
        public int To => Math.Min(Layout.Size, At + Size);
        /// <summary>How much of the file is ahead of the ROM, and how much is behind it.</summary>
        public int Ahead => From - At;
        public int Behind => At + Size - To;
    }

    /// <summary>Worked out from real files: 33, 66, 30, 17, 101 and 20 of them. All that's missing from a shorter one is boot area, which is never written, and the 256 bytes behind the checksums.</summary>
    private static readonly Shape[] Shapes =
    {
        new(RomLayout.Rh850, 0x400000, -0x10000),    // 2022+ WRX
        new(RomLayout.Mpc5746, 0x400000, -0x10000),  // 2019–2021 non-turbo cars
        new(RomLayout.Mpc5746, 0x3DFF00, 0x4000),    // 2022+ BRZ and GR86
        new(RomLayout.Mpc5746, 0x3D3F00, 0x10000),   // 2019–2021 non-turbo cars, only what's written
        new(RomLayout.Mpc5743, 0x180000, 0x8000),    // 2017–2021 non-turbo cars
        new(RomLayout.Mpc5743, 0x173F00, 0x10000),   // the same, only what's written
    };

    /// <summary>No ROM file comes near this.</summary>
    public const long MostBytes = 8_000_000;

    /// <summary>A file that is only the ROM.</summary>
    public RomFile(byte[] rom) : this(rom, rom.Length) { }

    /// <summary>Reads a ROM file. Throws if it's far too big to be one.</summary>
    public static RomFile Read(string path)
    {
        if (new FileInfo(path).Length > MostBytes) throw new InvalidDataException("That file is too big to be an ECU ROM.");
        return From(File.ReadAllBytes(path));
    }

    /// <summary>Lines a file up with its ROM. The size alone doesn't say, because two ECUs have files of 4 MB and two have files of 1.5 MB, so the calibration has to be in the right place too.</summary>
    public static RomFile From(byte[] file)
    {
        foreach (var s in Shapes.Where(s => s.Size == file.Length))
        {
            var rom = new byte[s.Layout.Size];
            Array.Fill(rom, (byte)0xFF);
            file.AsSpan(s.Ahead, s.To - s.From).CopyTo(rom.AsSpan(s.From));
            if (CalFamily.For(s.Layout.CalId(rom))?.Layout != s.Layout) continue;
            return new(rom, file.Length, s.Ahead + s.Behind == 0 ? null : file[..s.Ahead].Concat(file[^s.Behind..]).ToArray());
        }
        return new(file);
    }

    /// <summary>The bytes for the file: the ROM at the size the file had, with what was around it put back.</summary>
    public byte[] ToBytes()
    {
        if (Size == Rom.Length) return Rom;
        var s = Shapes.First(s => s.Size == Size && s.Layout.Size == Rom.Length);
        var file = new byte[Size];
        Rom.AsSpan(s.From, s.To - s.From).CopyTo(file.AsSpan(s.Ahead));
        if (Outside != null)
        {
            Outside.AsSpan(0, s.Ahead).CopyTo(file);
            Outside.AsSpan(s.Ahead).CopyTo(file.AsSpan(Size - s.Behind));
        }
        return file;
    }
}
