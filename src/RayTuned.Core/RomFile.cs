namespace RayTuned.Core;

/// <summary>
/// A ROM file. A 2022+ (RH850) ROM comes in two sizes: 4,032 KB, which is what the definitions and the checksum go by, and
/// the whole 4 MB, which has 64 KB of the ECU's own ahead of that. RayTuned works on the 4,032 KB and keeps the rest in
/// <see cref="Front"/> just as it was, so a file is saved at the size it was opened. Every other ROM is its file, byte for byte.
/// </summary>
public sealed record RomFile(byte[] Rom, byte[]? Front = null)
{
    /// <summary>What a whole 2022+ file has ahead of the ROM.</summary>
    public const int FrontSize = 0x10000;
    /// <summary>No ROM file comes near this.</summary>
    public const long MostBytes = 8_000_000;

    /// <summary>Reads a ROM file. Throws if it's far too big to be one.</summary>
    public static RomFile Read(string path)
    {
        if (new FileInfo(path).Length > MostBytes) throw new InvalidDataException("That file is too big to be an ECU ROM.");
        return From(File.ReadAllBytes(path));
    }

    /// <summary>Takes a file apart. The size alone doesn't say: whole files of the 2019+ non-turbo cars are 4 MB too, so it goes by the calibration.</summary>
    public static RomFile From(byte[] file)
    {
        if (file.Length != FrontSize + RomLayout.Rh850.Size) return new(file);
        var rom = file[FrontSize..];
        return CalFamily.For(RomLayout.Rh850.CalId(rom))?.Layout == RomLayout.Rh850 ? new(rom, file[..FrontSize]) : new(file);
    }

    /// <summary>The bytes for the file: the ROM, with what was ahead of it put back.</summary>
    public byte[] ToBytes() => Front == null ? Rom : Front.Concat(Rom).ToArray();
}
