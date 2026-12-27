using System.Reflection;
using System.Text.Json;

namespace RayTuned.Core;

/// <param name="Rpm">The engine speed held for a launch.</param>
/// <param name="FlatFootRpm">The engine speed held while changing gear with the pedal down, or null for no flat-foot shift.</param>
public sealed record LaunchSettings(double Rpm, double? FlatFootRpm = null);

/// <summary>
/// Launch control and rolling launch: a few calls in the factory program go through code of ours, which has a block of settings.
/// Unlike map switching, neither copies any of the ROM's tables. Each has its own data file with RayTuned's code and the addresses.
/// </summary>
public abstract class LaunchCode : AddedCode
{
    private int _revLimit;

    /// <summary>Where the launch rpm is in the settings. The flat-foot rpm comes right after it.</summary>
    protected abstract int LaunchAt { get; }

    protected static T? Pick<T>(IEnumerable<T> all, byte[] rom) where T : LaunchCode => Pick(all, CalIdOf(rom));
    protected static T? Pick<T>(IEnumerable<T> all, string? calId) where T : LaunchCode => all.FirstOrDefault(m => m.CalIds.Contains(calId?.Trim()));

    protected static T[] Load<T>(string file) where T : LaunchCode, new()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file) ?? throw new InvalidOperationException(file + " is missing from the build");
        using var doc = JsonDocument.Parse(s);
        static string[] Ids(JsonElement list) => list.EnumerateArray().Select(x => x.GetString()!).ToArray();
        // A calibration with the same program as the car's hasn't run on a car itself. It gets an entry of its own, so the app can say so.
        return doc.RootElement.GetProperty("roms").EnumerateArray().SelectMany(r =>
        {
            var apart = r.TryGetProperty("onlyEmulated", out var e) ? Ids(e) : Array.Empty<string>();
            return new[] { Ids(r.GetProperty("calIds")).Except(apart).ToArray(), apart }.Where(ids => ids.Length > 0).Select(ids => (r, ids));
        }).Select(entry =>
        {
            var (r, ids) = entry;
            var t = new T
            {
                CalIds = ids,
                Program = (Hex(r.GetProperty("program")[0]), Hex(r.GetProperty("program")[1])),
                ProgramSha = r.GetProperty("programSha256").GetString()!,
                Start = Hex(r.GetProperty("start")),
                End = Hex(r.GetProperty("end")),
                SettingsAt = Hex(r.GetProperty("settingsAt")),
                _revLimit = Hex(r.GetProperty("revLimit")),
                Turbo = TurboIn(r),
            };
            t.ReadParts(r, new[] { (t.SettingsAt, Blob(r.GetProperty("settings"))) });
            return t;
        }).ToArray();
    }

    // ------------------------------------------------------------ turning it on and off

    public override string? WhyNot(byte[] rom) => NoRoom(rom, Start) ?? ((WithAPhone ?? Plain).Calls.All(c => c.At >= Program.Start && c.At < Program.End && Has(rom, c.At, c.Factory)) ? null : NotFactory);

    protected override List<(int Address, byte[] Bytes)> TurnOn(byte[] rom, Parts parts)
    {
        if (WhyNot(rom) is { } no) throw new InvalidOperationException(no);
        return parts.Code.Concat(parts.Settings).Concat(parts.Calls.Select(c => (c.At, c.Ours))).ToList();
    }

    public override List<(int Address, byte[] Bytes)> TurnOff(byte[] rom)
    {
        var calls = PartsIn(rom).Calls;
        if (!calls.All(c => Has(rom, c.At, c.Ours))) throw new InvalidOperationException($"{Name} isn't all there in this ROM, so it can't be taken out. Start again from a ROM without it.");
        var empty = new byte[End - Start];
        Array.Fill(empty, (byte)0xFF);
        return calls.Select(c => (c.At, c.Factory)).Append((Start, empty)).ToList();
    }

    public override byte[] ToCompare(byte[] rom, byte[] with)
    {
        if (Present(rom)) return rom;
        var r = (byte[])rom.Clone();
        Write(r, Plain.Settings);
        return r;
    }

    // ------------------------------------------------------------ its two speeds

    /// <summary>The factory rev limit in this ROM. Launch control only works below it. A BRZ stores it as a plain number of rpm.</summary>
    public double RevLimit(byte[] rom) => Turbo ? Bytes.U16(rom, _revLimit) * RpmPerCount : BitConverter.UInt32BitsToSingle(Bytes.U32(rom, _revLimit));

    /// <summary>The highest launch rpm worth setting in this ROM: just under the rev limit, in steps of 50.</summary>
    public double HighestRpm(byte[] rom) => Math.Min(HighestLaunchRpm, Math.Floor((RevLimit(rom) - 1) / 50) * 50);

    public LaunchSettings Read(byte[] rom)
    {
        double flat = Bytes.U16(rom, SettingsAt + LaunchAt + 2) * RpmPerCount;
        return new(Bytes.U16(rom, SettingsAt + LaunchAt) * RpmPerCount, flat < RevLimit(rom) ? flat : null);
    }

    /// <summary>What to write to set the two speeds. Throws with a plain reason if one of them can't be used.</summary>
    public List<(int Address, byte[] Bytes)> Set(byte[] rom, LaunchSettings s)
    {
        Check(rom, s);
        return new() { (SettingsAt + LaunchAt, RpmBytes(s.Rpm).Concat(s.FlatFootRpm is { } f ? RpmBytes(f) : new byte[] { 0xFF, 0xFF }).ToArray()) };
    }

    public void Check(byte[] rom, LaunchSettings s)
    {
        foreach (var (what, v) in new[] { ("launch", s.Rpm), ("flat-foot", s.FlatFootRpm ?? s.Rpm) })
            if (!(v >= LowestLaunchRpm && v <= HighestRpm(rom))) throw new InvalidOperationException($"Pick a {what} rpm from {LowestLaunchRpm:N0} to {HighestRpm(rom):N0}. The rev limit in this tune is {RevLimit(rom):N0} rpm.");
    }
}
