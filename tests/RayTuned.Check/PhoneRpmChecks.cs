using System.Security.Cryptography;
using System.Text.Json;
using RayTuned.Core;

/// <summary>Rolling launch and map switching with a launch rpm that a phone sets, on the real LF9G002T ROM. OtherRomChecks does the same on the others.</summary>
static class PhoneRpmChecks
{
    /// <summary>Where the ECU's own list leads to our numbers: 6 places for rolling launch, 17 for map switching.</summary>
    private const int List = 0x209378, MapList = 0x209334;
    /// <summary>The fingerprint of map switching with one number for all maps, from 0x6000 up, as the emulator tested it and as it's on the car.</summary>
    private const string OnTheCar = "363e90d44f13b1b26dfa076ad36a649387bb479b80daa8184b1076dc41f4f074";

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r) => new("phone.bin", (byte[])r.Clone(), def, null);
        static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.1;
        string Summary(TuneDocument d) { var s = new AiState(d, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false); return new AiHelper(() => s).Call("phone", "tune_summary", JsonSerializer.SerializeToElement(new { })).Text; }
        var doc = Open(rom);
        if (doc.Rolling is not { } roll || doc.MapSwitching is not { } maps || doc.Launch is not { } launch) { check(false, "phone: LF9G002T has all three"); return; }

        // ---- who can have it
        check(roll.CanHavePhone && maps.CanHavePhone && !launch.CanHavePhone && RollingLaunch.All.All(c => c.CanHavePhone) && MapSwitching.All.All(m => m.CanHavePhone != m.Automatic) && !LaunchControl.All.Any(c => c.CanHavePhone), "phone: rolling launch and map switching can have it on every ROM of a manual car, and launch control by itself can't");
        check(!doc.PhoneRpm && Says(() => doc.SetPhoneRpm(true)) != null && doc.Work.SequenceEqual(rom), "phone: it needs one of them to be on");
        doc.SetLaunchControl(new(4000));
        check(!doc.PhoneRpm && Says(() => doc.SetPhoneRpm(true))?.Contains("can't set the launch rpm of launch control") == true && doc.LaunchOn, "phone: launch control by itself says so, and stays as it is");
        doc.SetRollingLaunch(new(4200, 5000));
        check(!doc.PhoneRpm, "phone: nothing has it unless you ask");
        var without = (byte[])doc.Work.Clone();

        // ---- on and off
        doc.SetPhoneRpm(true);
        check(doc.PhoneRpm && doc.RollingOn && doc.StateOf(roll) == FeatureState.On && roll.StateOf(doc.Work) == FeatureState.On && doc.UndoText == "Let a phone set the launch rpm", "phone: it can be turned on later");
        var on = (byte[])doc.Work.Clone();
        uint P(byte[] r, int i) => Bytes.U32(r, List + 4 * i);
        check(P(on, 0) == 0xFFF81A88 && P(on, 1) == 0xFFF81A89 && P(on, 2) == 0xFFF9501E && P(on, 3) == 0x20C404 && P(on, 4) == 0x20C430 && P(on, 5) == 0x20C431, "phone: the six places in the ECU's own list lead to the number, its opposite, the rpm in use, the ROM's own, and the least and most");
        check(on[P(on, 3)] == 4200 / 50 && on[P(on, 4)] * 50 == AddedCode.LowestPhoneRpm && on[P(on, 5)] * 50 == AddedCode.HighestPhoneRpm, "phone: and the last three read right, in steps of 50 rpm");
        var moved = Enumerable.Range(0, rom.Length).Where(i => on[i] != without[i]).ToList();
        check(moved.All(i => i is >= List and < List + 24 or >= 0x20BC00 and < 0x20C500 or >= 0xDE59C and < 0xDE5A2 or >= 0xDD5E2 and < 0xDD5E8 or >= 0x100FEC and < 0x100FF2), $"phone: apart from that list, only our own code and the calls to it change ({string.Join(" ", moved.Where(i => i < 0x20BC00 && i is < List or >= List + 24).Select(i => i.ToString("X")))})");
        check(on.AsSpan(0xD6070, 0x290).SequenceEqual(rom.AsSpan(0xD6070, 0x290)) && on.AsSpan(0, 0x80000).SequenceEqual(rom.AsSpan(0, 0x80000)), "phone: nothing is added to the start-up code, and nothing before the program changes");
        var tune = doc.BuildTune();
        check(RomLayout.Wrx2_5Mb.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null, "phone: the tune has valid checksums and no signature");
        doc.Undo();
        check(!doc.PhoneRpm && doc.Work.SequenceEqual(without), "phone: undo takes it out");
        doc.Redo();
        check(doc.PhoneRpm && doc.Work.SequenceEqual(on), "phone: redo brings it back");
        doc.SetPhoneRpm(false);
        check(!doc.PhoneRpm && doc.RollingOn && doc.Work.SequenceEqual(without) && doc.UndoText == "Stop a phone setting the launch rpm", "phone: turning it off gives the tune without it, byte for byte");
        doc.Undo();

        // ---- the tuner's settings
        doc.SetValues(doc.Table("Launch RPM")!, new[] { (0, 3500.0) }, "test");
        check(Enumerable.Range(0, rom.Length).Where(i => on[i] != doc.Work[i]).All(i => i is 0x20C404 or 0x20C405) && doc.StateOf(roll) == FeatureState.On, "phone: a new launch rpm writes the launch rpm and nothing else, so nothing has to be kept in step");
        doc.SetRollingLaunch(new(3500, 5000), false);
        check(!doc.PhoneRpm && Same(roll.Read(doc.Work).Rpm, 3500) && roll.Read(doc.Work).FlatFootRpm is { } f && Same(f, 5000), "phone: Apply can turn it off, and the rpms stay");
        doc.SetRollingLaunch(new(3600, 5000), true);
        check(doc.PhoneRpm && Same(roll.Read(doc.Work).Rpm, 3600) && doc.UndoText == "Set launch rpm to 3,600", "phone: or turn it on and set the rpm at once");
        doc.SetRollingLaunch(new(3700, 5000));
        check(doc.PhoneRpm, "phone: setting only the rpm leaves it on");

        // ---- to map switching, and there
        doc.SetMapSwitching(true, null, null, true);
        double[] V(string n) => doc.Values(doc.Table(n)!);
        check(doc.MapsOn && doc.PhoneRpm && doc.StateOf(maps) == FeatureState.On && V("Launch RPM").All(v => Same(v, 3700)) && doc.StartsOnLastMap && doc.RollingWorks, "phone: it goes along to map switching, with the launch settings");
        check(AddedCode.For(doc.Work).Count(c => c.Present(doc.Work)) == 1 && doc.Work.AsSpan(List, 24).SequenceEqual(rom.AsSpan(List, 24)), "phone: and nothing of rolling launch by itself is left, so an app that only knows that one can't set the wrong map");
        var at = Enumerable.Range(0, 17).Select(i => Bytes.U32(doc.Work, MapList + 4 * i)).ToArray();
        check(at.SequenceEqual(new uint[] { 0x20CB09, 0xFFF9501F, 0xFFF9501E, 0x20CB24, 0x20CB25, 0x20CB40, 0x20CB50, 0x20CB60, 0x20CB70 }.Concat(Enumerable.Range(0, 8).Select(i => 0xFFF81A90u + (uint)i))), "phone: the 17 places lead to how many maps, the map and rpm in use, the least and most, the ROM's own for each map, and each map's number and its opposite");
        check(doc.Work[at[0]] == 4 && doc.Work[at[3]] == 40 && doc.Work[at[4]] == 120 && at[5..9].All(a => doc.Work[a] == 3700 / 50), "phone: and those in the ROM read right");
        const string req = "Requested Torque (Drive Mode 1, Default)";
        var third = doc.Table(MapSwitching.NameIn(req, 3))!;
        doc.SetValues(third, new[] { (0, doc.Values(third)[0] + 20) }, "test");
        doc.SetValues(doc.Table("Launch RPM")!, new[] { (2, 3000.0) }, "test");
        doc.SetMapRolling(false);
        var tables = doc.Definition.Tables.Where(t => doc.Table(t.Name) != null).ToDictionary(t => t.Name, t => doc.Values(doc.Table(t.Name)!));
        bool Kept() => tables.All(t => doc.Values(doc.Table(t.Key)!).SequenceEqual(t.Value));
        doc.SetPhoneRpm(false);
        check(!doc.PhoneRpm && doc.StateOf(maps) == FeatureState.On && Kept(), $"phone: turning it off keeps all {tables.Count} tables, with map 3's own torque and launch rpm");
        doc.SetPhoneRpm(true);
        check(doc.PhoneRpm && !doc.OnePhoneRpm && doc.StateOf(maps) == FeatureState.On && Kept(), "phone: and so does turning it on");
        doc.SetValues(third, new[] { (1, doc.Values(third)[1] + 10) }, "mark"); doc.SetPhoneRpm(true);
        check(doc.UndoText == "mark", "phone: turning it on twice does nothing the second time");
        doc.Undo();
        doc.CopyMap(3, 2);
        check(doc.StateOf(maps) == FeatureState.On && doc.PhoneRpm, "phone: a map can still be copied");

        // ---- saved and opened again
        var saved = doc.BuildTune();
        check(AddedCode.In(saved) is (MapSwitching, FeatureState.On) && Open(saved) is { MapsOn: true, PhoneRpm: true } && AddedCode.In(tune) is (RollingLaunch, FeatureState.On) && Open(tune).PhoneRpm, "phone: a saved tune opens again with it on");
        check(AddedCode.In(without) is (RollingLaunch, FeatureState.On) && !Open(without).PhoneRpm, "phone: a tune made before there was such a thing opens as it always did");
        var back = Open(saved); back.SetMapSwitching(false);
        check(!back.PhoneRpm && back.Work.Take(0x27F000).SequenceEqual(rom.Take(0x27F000)), "phone: turning map switching off takes it out, down to the last byte");

        // ---- a tune from when one number went for all maps
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b.AsSpan(0x6000))).ToLowerInvariant();
        var made = Open(rom); made.SetMapSwitching(true, null, true, true);
        check(Sha(PhoneBefore.In(made.Work)) == OnTheCar, "phone before: this is the ROM the emulator tested, and the code that ran on the car");
        var mine = made.Table(MapSwitching.NameIn(req, 3))!;
        made.SetValues(mine, new[] { (0, made.Values(mine)[0] + 20) }, "test");
        made.SetValues(made.Table("Launch RPM")!, new[] { (0, 3000.0), (1, 3200.0) }, "test");
        var bare = (byte[])made.Work.Clone();
        made.SetPhoneRpm(true);
        var each = (byte[])made.Work.Clone();
        var one = PhoneBefore.In(bare); RomLayout.Wrx2_5Mb.Checksum.Fix(one);
        var was = Open(one);
        check(AddedCode.In(one) is (MapSwitching, FeatureState.On) && was.StateOf(was.MapSwitching) == FeatureState.On && was.PhoneRpm && was.OnePhoneRpm && was.CanEdit && was.Values(was.Table(mine.Name)!).SequenceEqual(made.Values(mine)), "phone before: it opens as a whole tune, with all its tables");
        check(!made.OnePhoneRpm && !Open(on).OnePhoneRpm && !Open(bare).OnePhoneRpm, "phone before: and no other one looks like it");
        check(maps.NotProvenIn(one) == maps.NotProven && Summary(was).Contains("A phone can set another launch rpm, the same for every map, from 2,000") && RomCompare.Differences(was, Open(each)) is [{ Name: "Map switching", Note: "On (one launch rpm for all maps from a phone) here, On (launch rpm from a phone) there" }], "phone before: what's said about it fits");
        bool Match(byte[] a, byte[] b) { a = (byte[])a.Clone(); b = (byte[])b.Clone(); RomLayout.Wrx2_5Mb.Checksum.Fix(a); RomLayout.Wrx2_5Mb.Checksum.Fix(b); return a.SequenceEqual(b); }
        was.SetValues(was.Table("Launch RPM")!, new[] { (3, 3400.0) }, "test");
        check(was.StateOf(was.MapSwitching) == FeatureState.On && was.OnePhoneRpm, "phone before: it can still be edited");
        was.Undo();
        was.SetPhoneRpm(true);
        check(Match(was.Work, each) && was.PhoneRpm && !was.OnePhoneRpm && was.StateOf(was.MapSwitching) == FeatureState.On && was.UndoText == "Give each map its own launch rpm from a phone", "phone before: one step gives each map its own, and that's the same ROM as one made that way from the start, tables and all");
        was.Undo();
        check(was.Work.SequenceEqual(one) && was.OnePhoneRpm, "phone before: undo goes back");
        was.SetPhoneRpm(false);
        check(Match(was.Work, bare) && !was.PhoneRpm, "phone before: taking it out leaves map switching as it was without");
        was.Undo(); was.SetMapSwitching(false);
        check(was.Work.Take(0x27F000).SequenceEqual(rom.Take(0x27F000)) && was.StateOf(was.MapSwitching) == FeatureState.Off, "phone before: and turning map switching off gives the factory ROM back");

        // ---- only part of it
        AddedCode? Broken(byte[] from, Action<byte[]> change) { var r = (byte[])from.Clone(); change(r); return AddedCode.In(r) is (var c, FeatureState.Damaged) ? c : null; }
        check(Broken(on, r => rom.AsSpan(List, 24).CopyTo(r.AsSpan(List))) is RollingLaunch && Broken(without, r => on.AsSpan(List, 24).CopyTo(r.AsSpan(List))) is RollingLaunch, "phone: our code without the list, or the list without our code, counts as damaged");
        check(Broken(on, r => r[0x20C431] = 160) is RollingLaunch && Broken(on, r => r[List + 3] ^= 1) is RollingLaunch && Broken(on, r => r[0x20BC40] ^= 1) is RollingLaunch && Broken(saved, r => r[0x20CB25] = 160) is MapSwitching, "phone: so does another most rpm, another address in the list, or a changed byte in our code");
        check(Broken(saved, r => rom.AsSpan(MapList, 68).CopyTo(r.AsSpan(MapList))) is MapSwitching && Broken(one, r => rom.AsSpan(List, 24).CopyTo(r.AsSpan(List))) is MapSwitching && Broken(one, r => saved.AsSpan(MapList, 68).CopyTo(r.AsSpan(MapList))) is MapSwitching && Broken(one, r => r[0x20CC40] ^= 1) is MapSwitching, "phone: and with maps, the list of one version with the code of the other, or without any");

        // ---- what's said about it
        RomLayout.Wrx2_5Mb.Checksum.Fix(without); RomLayout.Wrx2_5Mb.Checksum.Fix(on);
        check(roll.NotProvenIn(without) == roll.NotProven && roll.NotProvenIn(on) is var says && says.StartsWith("Rolling launch is on. Rolling launch has only run on one 2020 WRX so far") && says.Contains(roll.PhoneTried) && roll.PhoneTried.StartsWith("With rolling launch,") && says.Contains("never in a real ECU") && says.Contains("bench ECU") && TuneChecks.Run(Open(on)).Contains(says) && !TuneChecks.Run(Open(on)).Contains(roll.NotProven), "phone: saving says that this part has never run in a real ECU with rolling launch");
        check(maps.NotProvenIn(saved) is var also && also.StartsWith("Map switching and launch control are on. Map switching has only run on one 2020 WRX so far") && also.Contains(maps.PhoneTried) && also.Contains("bench ECU") && maps.PhoneTried == "One launch rpm for all maps, set from a phone, has worked on one 2020 WRX. One for each map has only run in an emulator, never in a real ECU.", "phone: and that one for each map hasn't either");
        check(RollingLaunch.All.Cast<AddedCode>().Concat(MapSwitching.All).All(c => c.PhoneTried.Contains("never in a real ECU")) && MapSwitching.All.Count(c => c.PhoneTried.Contains("has worked on one 2020 WRX")) == 1, "phone: one for all maps has, on this ROM and no other");
        check(TuneChecks.Run(Open(on)).Count == TuneChecks.Run(Open(without)).Count, $"phone: and has nothing else to say about a tune as it comes ({string.Join(" | ", TuneChecks.Run(Open(on)).Skip(1))})");
        var low = Open(on); var cut = low.Table("Overboost Limit")!; var axis = cut.Y!.Values(low.Work)!; bool psi = cut.Codec.Units.Contains("psi");
        low.SetValues(cut, low.Values(cut).Select((v, i) => (i, axis[i] <= 2600 ? Math.Min(v, psi ? 4 : 129) : v)).ToList(), "test");
        bool Warns(TuneDocument d) => TuneChecks.Run(d).Any(w => w.StartsWith("Launch Boost Target: is "));
        bool phone = Warns(low);
        low.SetValues(low.Table("Launch RPM")!, new[] { (0, 8000.0) }, "test");
        check(!Warns(low), "phone: but not with launch control switched off, because then a phone can't use it either");
        low.Undo(); low.SetPhoneRpm(false);
        check(phone && !Warns(low), "phone: every rpm a phone can pick is checked against the overboost limit, not just the one in the tune");
        check(Summary(Open(on)).Contains("A phone can set another launch rpm, from 2,000 to 6,000") && Summary(Open(saved)).Contains("A phone can set another launch rpm for each map, from 2,000") && !Summary(Open(without)).Contains("A phone can"), "phone: the AI helper is told about it");
        check(RomCompare.Differences(Open(on), Open(without)) is [{ Name: "Rolling launch", Note: "On (launch rpm from a phone) here, On there", CanCopy: false }], "phone: comparing two tunes says which one has it");
    }
}
