using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RayTuned.Core;

/// <summary>
/// The DAM warning light, which a BRZ, FR-S or 86 calls the IAM warning light: the check engine light flashes while DAM is under 1.00, and three times after each engine start, which shows that
/// it works. One pointer in the factory program goes through a few lines of ours, which run the factory routine first and then say "flash" in
/// its place. That's all that changes: no code is stored, and a scan tool doesn't see the light as on.
///
/// It touches nothing that map switching, launch control and rolling launch do, and has its own space, so a ROM can have it beside any
/// of them. That's why it isn't an <see cref="AddedCode"/>, which a ROM has one of at most.
///
/// Data/dam-light.json holds RayTuned's own code and the addresses. How it works and how it was tested is in RayTuned-Notes,
/// ecu-features/check-engine-light.md. It has run on one car, and in an emulator on every other calibration.
/// </summary>
public sealed class DamLight
{
    /// <summary>What this car calls it: "DAM", or "IAM" on a BRZ, FR-S or 86.</summary>
    public string Word => Channels.DamWord(CalIds[0]);
    public string Name => $"{Word} warning light";
    /// <summary>Whether it's the name of this feature, whichever car it's on.</summary>
    public static bool Is(string name) => All.Any(l => l.Name == name);
    /// <summary>The table with the DAM the ECU starts each drive with. Under 1.00, the light flashes until DAM has climbed there.</summary>
    public const string StartTable = "DAM Initial Value";
    /// <summary>What the definitions of a BRZ, FR-S or 86 call it.</summary>
    private const string OtherStartTable = "Knock Learning Initial Value";
    /// <summary>What it's called in this tune's definition.</summary>
    public static string StartTableIn(TuneDocument doc) => doc.Table(StartTable) == null && doc.Table(OtherStartTable) != null ? OtherStartTable : StartTable;
    public string Broken => $"This ROM has part of the {Name} in it, but not as RayTuned writes it. Don't write it to a car. Start again from a ROM without it.";
    /// <summary>Said wherever a ROM with it is saved or written.</summary>
    public string NotProvenIn(byte[] rom) => $"The {Name} is on. {Tried(rom)}";

    /// <summary>
    /// How far it has got on a car, and what a fault could do. It goes by the calibration and not by the code, because the one that has run on a car
    /// shares its code with a car with a CVT, which hasn't.
    /// </summary>
    public string Tried(byte[] rom) =>
        (AddedCode.CalIdOf(rom)?.Trim() == AddedCode.OnACar ? "It has run on one 2020 WRX for a few days, and the check engine light flashed after a start. Nobody has seen low DAM flash it in a car yet."
        : Word == "DAM" ? "It has run on one 2020 WRX. In this ROM it has only run in an emulator, never in a real ECU."
        : "It has only run in an emulator, never in a real ECU.")
        + " If the added code has a fault, the engine may stall or not start. Have your backup ready.";
    /// <summary>How the ECU stores a DAM of 1.00.</summary>
    private const int Full = 16;

    private (int Start, int End) _program;
    private string _programSha = "";
    private int _start, _end;
    private (int At, byte[] Bytes)[] _code = Array.Empty<(int, byte[])>();
    /// <summary>The one place in the factory program that leads to it.</summary>
    private (int At, byte[] Factory, byte[] Ours) _call;

    /// <summary>The calibrations it's for. Some have the same program, and differ only in their tables.</summary>
    public IReadOnlyList<string> CalIds { get; private init; } = Array.Empty<string>();
    public static IReadOnlyList<DamLight> All { get; } = Load();
    public static DamLight? For(string? calId) => All.FirstOrDefault(m => m.CalIds.Contains(calId?.Trim()));
    public static DamLight? For(byte[] rom) => For(AddedCode.CalIdOf(rom));

    private static DamLight[] Load()
    {
        static int Hex(JsonElement e) => Convert.ToInt32(e.GetString(), 16);
        static byte[] Blob(JsonElement e) => Convert.FromHexString(e.GetString()!);
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("dam-light.json") ?? throw new InvalidOperationException("dam-light.json is missing from the build");
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.GetProperty("roms").EnumerateArray().Select(r =>
        {
            var call = r.GetProperty("calls")[0];
            return new DamLight
            {
                CalIds = r.GetProperty("calIds").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                _program = (Hex(r.GetProperty("program")[0]), Hex(r.GetProperty("program")[1])),
                _programSha = r.GetProperty("programSha256").GetString()!,
                _start = Hex(r.GetProperty("start")),
                _end = Hex(r.GetProperty("end")),
                _code = r.GetProperty("code").EnumerateArray().Select(c => (Hex(c[0]), Blob(c[1]))).ToArray(),
                _call = (Hex(call[0]), Blob(call[1]), Blob(call[2])),
            };
        }).ToArray();
    }

    private static bool Has(byte[] rom, int at, byte[] bytes) => at + bytes.Length <= rom.Length && rom.AsSpan(at, bytes.Length).SequenceEqual(bytes);

    /// <summary>What to write to turn it on: the code, with nothing in the rest of its space, and the pointer to it.</summary>
    private List<(int Address, byte[] Bytes)> On()
    {
        var space = new byte[_end - _start];
        Array.Fill(space, (byte)0xFF);
        foreach (var (at, bytes) in _code) bytes.CopyTo(space, at - _start);
        return new() { (_start, space), (_call.At, _call.Ours) };
    }

    public FeatureState StateOf(byte[] rom) =>
        On().All(w => Has(rom, w.Address, w.Bytes)) ? FeatureState.On
        // The factory program leads somewhere else than it should, and there's something in its space.
        : !Has(rom, _call.At, _call.Factory) && (Has(rom, _call.At, _call.Ours) || !Empty(rom)) ? FeatureState.Damaged : FeatureState.Off;

    private bool Empty(byte[] rom) => rom.AsSpan(_start, _end - _start).IndexOfAnyExcept((byte)0xFF) < 0;

    /// <summary>Why it can't be turned on in this ROM, which mustn't have map switching, launch control or rolling launch in it, or null if it can.</summary>
    public string? WhyNot(byte[] rom) => StateOf(rom) switch
    {
        FeatureState.On => "It's already in this ROM.",
        FeatureState.Damaged => Broken,
        _ when !Empty(rom) => "Something is already stored in the part of the ROM it needs.",
        _ => Convert.ToHexString(SHA256.HashData(rom.AsSpan(_program.Start, _program.End - _program.Start))).Equals(_programSha, StringComparison.OrdinalIgnoreCase) ? null
            : $"The program in this ROM isn't the factory one, so another tool has changed more than its tables. The {Name} is only safe on the factory program.",
    };

    /// <summary>The ROM with it turned on or off, and everything else as it is. <see cref="WhyNot"/> has to be asked first.</summary>
    public byte[] With(byte[] rom, bool on)
    {
        var to = (byte[])rom.Clone();
        if (on) AddedCode.Write(to, On());
        else if (StateOf(rom) == FeatureState.On) { to.AsSpan(_start, _end - _start).Fill(0xFF); _call.Factory.CopyTo(to, _call.At); }
        return to;
    }

    /// <summary>
    /// The ROM with the factory's own pointer in the one place this changes, for the features that check the factory program before they
    /// go in. A ROM without it is returned as it is.
    /// </summary>
    internal static byte[] FactoryProgram(byte[] rom)
    {
        if (For(rom) is not { } l || !Has(rom, l._call.At, l._call.Ours)) return rom;
        var to = (byte[])rom.Clone();
        l._call.Factory.CopyTo(to, l._call.At);
        return to;
    }

    /// <summary>The DAM this ROM starts each drive with, or null if its definition doesn't say where that is.</summary>
    public static double? StartIn(TuneDocument doc) => doc.Table(StartTableIn(doc)) is not { Codec: var c } ? null
        : c.Size switch { 1 => doc.Work[c.Address] / (double)Full, 4 => BitConverter.UInt32BitsToSingle(Bytes.U32(doc.Work, c.Address)), _ => null };

    /// <summary>What to do about the DAM this tune starts with, or null if it's 1.00 and there's nothing to do.</summary>
    public static string? AboutStart(TuneDocument doc) => StartIn(doc) switch
    {
        >= 1 => null,
        { } dam => $"This tune starts {doc.DamWord} at {dam:0.00}, so the light will flash on every drive until {doc.DamWord} climbs to 1.00. Set {StartTableIn(doc)} to 1 to stop that.",
        _ => $"{StartTableIn(doc)} has to be 1 in this tune, or the light will flash on every drive until {doc.DamWord} climbs to 1.00. This definition doesn't have that table.",
    };
}
