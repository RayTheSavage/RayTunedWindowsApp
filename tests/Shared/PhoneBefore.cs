using System.Text.Json;
using RayTuned.Core;

/// <summary>Map switching with a launch rpm from a phone as it was on 25 December 2026, when one number went for all maps. RayTuned can't make that any more, but one car has it.</summary>
static class PhoneBefore
{
    /// <summary>This LF9G002T tune, which has map switching without a phone, with that in it.</summary>
    public static byte[] In(byte[] maps)
    {
        using var s = typeof(MapSwitching).Assembly.GetManifestResourceStream("map-switching.json")!;
        using var json = JsonDocument.Parse(s);
        var all = json.RootElement.GetProperty("roms").EnumerateArray().First(r => r.GetProperty("calIds")[0].GetString() == "LF9G002T");
        var before = all.GetProperty("phoneBefore");
        var rom = (byte[])maps.Clone();
        void Put(JsonElement at, JsonElement bytes) => Convert.FromHexString(bytes.GetString()!).CopyTo(rom, Convert.ToInt32(at.GetString(), 16));
        // Our own code comes in a few pieces, which are in other places there.
        foreach (var c in all.GetProperty("code").EnumerateArray()) rom.AsSpan(Convert.ToInt32(c[0].GetString(), 16), c[1].GetString()!.Length / 2).Fill(0xFF);
        foreach (var c in before.GetProperty("code").EnumerateArray()) Put(c[0], c[1]);
        foreach (var c in before.GetProperty("calls").EnumerateArray()) Put(c[0], c[2]);
        Put(before.GetProperty("settings")[0], before.GetProperty("settings")[1]);
        return rom;
    }
}
