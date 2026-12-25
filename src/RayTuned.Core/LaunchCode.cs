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
    private byte[] _settings = Array.Empty<byte>();
    private (int At, byte[] Bytes)[] _code = Array.Empty<(int, byte[])>();
    private (int At, byte[] Factory, byte[] Ours)[] _calls = Array.Empty<(int, byte[], byte[])>();
    private int _revLimit;

    /// <summary>Where the launch rpm is in the settings. The flat-foot rpm comes right after it.</summary>
    protected abstract int LaunchAt { get; }

    /// <summary>For a whole ROM file. A read that stops before the space it needs doesn't count.</summary>
    protected static T? Pick<T>(IEnumerable<T> all, byte[] rom) where T : LaunchCode => RomLayout.For(rom)?.CalId(rom) is { } id && Pick(all, id) is { } m && m.End <= rom.Length ? m : null;
    protected static T? Pick<T>(IEnumerable<T> all, string? calId) where T : LaunchCode => all.FirstOrDefault(m => string.Equals(m.CalId, calId?.Trim(), StringComparison.Ordinal));

    protected static T[] Load<T>(string file) where T : LaunchCode, new()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file) ?? throw new InvalidOperationException(file + " is missing from the build");
        using var doc = JsonDocument.Parse(s);
        static int A(JsonElement e) => Convert.ToInt32(e.GetString(), 16);
        static byte[] B(JsonElement e) => Convert.FromHexString(e.GetString()!);
        return doc.RootElement.GetProperty("roms").EnumerateArray().Select(r => new T
        {
            CalId = r.GetProperty("calId").GetString()!,
            Program = (A(r.GetProperty("program")[0]), A(r.GetProperty("program")[1])),
            ProgramSha = r.GetProperty("programSha256").GetString()!,
            End = A(r.GetProperty("end")),
            SettingsAt = A(r.GetProperty("settingsAt")),
            _revLimit = A(r.GetProperty("revLimit")),
            _settings = B(r.GetProperty("settings")),
            _code = r.GetProperty("code").EnumerateArray().Select(x => (A(x[0]), B(x[1]))).ToArray(),
            _calls = r.GetProperty("calls").EnumerateArray().Select(c => (A(c[0]), B(c[1]), B(c[2]))).ToArray(),
        }).ToArray();
    }

    // ------------------------------------------------------------ turning it on and off

    public override bool Present(byte[] rom) => _calls.Any(c => Has(rom, c.At, c.Ours));

    protected override bool OtherVersion(byte[] rom) => OtherVersion(rom, _calls.Select(c => (c.At, c.Factory)));

    public override string? WhyNot(byte[] rom) => NoRoom(rom, Program.End) ?? (_calls.All(c => c.At >= Program.Start && c.At < Program.End && Has(rom, c.At, c.Factory)) ? null : NotFactory);

    protected override IEnumerable<(int Address, int Length)> TunerBytes() => new[] { (SettingsAt, _settings.Length) };

    public override List<(int Address, byte[] Bytes)> TurnOn(byte[] rom)
    {
        if (WhyNot(rom) is { } no) throw new InvalidOperationException(no);
        return _code.Append((SettingsAt, _settings)).Concat(_calls.Select(c => (c.At, c.Ours))).ToList();
    }

    public override List<(int Address, byte[] Bytes)> TurnOff(byte[] rom)
    {
        if (!_calls.All(c => Has(rom, c.At, c.Ours))) throw new InvalidOperationException($"{Name} isn't all there in this ROM, so it can't be taken out. Start again from a ROM without it.");
        var empty = new byte[End - Program.End];
        Array.Fill(empty, (byte)0xFF);
        return _calls.Select(c => (c.At, c.Factory)).Append((Program.End, empty)).ToList();
    }

    public override byte[] ToCompare(byte[] rom)
    {
        if (Present(rom)) return rom;
        var r = (byte[])rom.Clone();
        _settings.CopyTo(r, SettingsAt);
        return r;
    }

    // ------------------------------------------------------------ its two speeds

    /// <summary>The factory rev limit in this ROM. Launch control only works below it.</summary>
    public double RevLimit(byte[] rom) => Bytes.U16(rom, _revLimit) * RpmPerCount;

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
