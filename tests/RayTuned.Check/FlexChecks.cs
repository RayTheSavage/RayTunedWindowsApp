using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RayTuned.Core;

/// <summary>Flex fuel, which is part of map switching: on every ROM it was worked out for, and in detail on the real LF9G002T ROM.</summary>
static class FlexChecks
{
    /// <summary>
    /// One fingerprint for ten ROMs of each calibration: map switching with rolling launch and starting on the last map, flex fuel as it comes with each
    /// kind of ethanol sensor in turn, first without a launch rpm from a phone and then with. They're made by the tool that made the ROMs the emulator tested.
    /// </summary>
    private static readonly Dictionary<string, string> Tested = new()
    {
        ["LF75200S"] = "63cd21db4a9951dbc988a8786c7fe7fa076aa3050a4e8525a74decb713786bb1",
        ["LF75300H"] = "ba528265d09a976d095a31dc5258f39014bb84461abf9004967b44182f341456",
        ["LF75300S"] = "fa67b339b8cc427b0e09d3569971f2873fa9530ed8c8a395291ba117a44febce",
        ["LF75404H"] = "3fca8a8434c1b88c759668eb52b67a428e6c326b2304ede1b56082aebeeaf808",
        ["LF75404S"] = "e63190879dbc26ad52fb34c848f29eb7d0af6c769e5916d00a05b7bafaf1cf22",
        ["LF79002P"] = "67e9ddbf8ccc1c1a81407d8153c3218fe77a384e69463d516d8d86849251c7c0",
        ["LF79100P"] = "b012a04ee8b0fb2ab189c5894a8ecd065352344ca54e831e89c00b38e447f813",
        ["LF79103P"] = "78c49916020153113086dc096803f73f98b2648e6177591690b689297c5c3f69",
        ["LF9C001P"] = "ed4aa38700b15a13671ab04cc559c57202257cb1548b84d2120f10f45900d0fb",
        ["LF9C100P"] = "9d855f497468f053f67cf5ad4685e10803fcb093be9c7dae50e487db8e4c5dac",
        ["LF9C102P"] = "055602f037eb14ae3c5150ef3218f8c6aaf30ff768bd87eaa2a0ba417a119717",
        ["LF9D012h"] = "77ba6e42885ef3e967ea75f08c8804e9501ef8d9b040a58f776ff5b1e87dcb74",
        ["LF9G002T"] = "a1ea5da589f5f5457fae05815db2e1104ba5be45b46bef17ea814e24c9ecc3fe",
        ["LF9G003T"] = "71ba46237b46c194ff27501832e5852ad378b8e91528cc4e7aebe873477d0eb6",
        ["LF9K000E"] = "1ec3c237688f7a50a0e0101cb67162f4891f4e31b399aafc603627b56852b049",
    };

    /// <summary>The ethanol sensors, in the order of those ten ROMs.</summary>
    private static readonly FlexSettings[] Sensors =
    {
        FlexSettings.Usual, FlexSettings.Usual with { Box = CanBox.MissionControl }, FlexSettings.Usual with { Input = EthanolInput.LeftTumbleValve },
        FlexSettings.Usual with { Input = EthanolInput.RightTumbleValve }, FlexSettings.Usual with { Input = EthanolInput.RearO2 },
    };

    private const int Boot = 0x6000;
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }

    /// <summary>A calibration it's left out for: map switching works, and nothing can turn flex fuel on.</summary>
    public static void None(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        var doc = new TuneDocument("noflex.bin", (byte[])rom.Clone(), def, null);
        check(doc.MapSwitching is { CanHaveFlex: false } && doc.WhyNoFlex() == MapSwitching.NoFlexHere && !doc.FlexOn && doc.Flex == null, $"{id}: flex fuel isn't offered ({doc.WhyNoFlex()})");
        check(Says(() => doc.SetFlexFuel(FlexSettings.Usual)) != null && doc.Work.SequenceEqual(rom), $"{id}: and can't be turned on in the factory ROM");
        doc.SetMapSwitching(true, null, true, true);
        var maps = (byte[])doc.Work.Clone();
        check(Says(() => doc.SetFlexFuel(FlexSettings.Usual with { Input = EthanolInput.LeftTumbleValve })) != null && doc.Work.SequenceEqual(maps) && doc.MapsToPick == doc.MapSwitching!.Maps && doc.Definition.Tables.All(t => t.Category != MapSwitching.FlexFolder), $"{id}: nor with map switching on, where every map can be picked");
    }

    /// <summary>What's checked on every ROM.</summary>
    public static void Each(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        var doc = new TuneDocument("flex.bin", (byte[])rom.Clone(), def, null);
        var maps = doc.MapSwitching!;
        // The last map's own launch settings stay in the ROM for when flex fuel is turned off again. Nothing uses them until then, and that tool leaves them out.
        string Sha(byte[] b) { b = (byte[])b.Clone(); b.AsSpan(doc.Table(MapSwitching.FirstTable)!.Codec.Address + 16 * (maps.Maps - 1), 16).Fill(0xFF); return Convert.ToHexString(SHA256.HashData(b.AsSpan(Boot))).ToLowerInvariant(); }
        doc.SetMapSwitching(true, null, true, true);
        var plain = (byte[])doc.Work.Clone();
        int tables = doc.Definition.Tables.Count(t => t.Name.EndsWith($" [Map {maps.Maps}]"));
        var all = new StringBuilder(); bool good = true, back = true;
        foreach (bool phone in new[] { false, true })
        {
            doc.SetPhoneRpm(phone);
            var before = (byte[])doc.Work.Clone();
            foreach (var s in Sensors)
            {
                doc.SetFlexFuel(s);      // from one sensor to the next, without turning it off
                all.Append(Sha(doc.Work));
                var file = doc.BuildTune();
                good &= doc.FlexOn && doc.Flex == s && doc.PhoneRpm == phone && doc.StateOf(maps) == FeatureState.On && RomLayout.For(file)!.Checksum.IsValid(file) && rom.AsSpan(0, Boot).SequenceEqual(file.AsSpan(0, Boot));
            }
            doc.SetFlexFuel(null);
            back &= !doc.FlexOn && doc.StateOf(maps) == FeatureState.On && doc.Values(doc.Table("Number of Maps")!)[0] == maps.Maps - 1;
            doc.SetValues(doc.Table("Number of Maps")!, new[] { (0, (double)maps.Maps) }, "test");
            back &= doc.Work.SequenceEqual(before);
        }
        check(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(all.ToString()))).ToLowerInvariant() == Tested.GetValueOrDefault(id), $"{id}: flex fuel with each sensor, with and without a phone, is what the tool behind the emulator tests makes");
        check(good, $"{id}: each of them is whole, with valid checksums and the same boot area");
        check(back, $"{id}: turning flex fuel off leaves map switching as it was, but for the last map, which can't be picked until you say so");
        doc.SetPhoneRpm(false);
        check(doc.Work.SequenceEqual(plain), $"{id}: and nothing of it is left");

        doc.SetFlexFuel(Sensors[4]);
        var ethanol = doc.Definition.Tables.Where(t => t.Name.EndsWith(" [Ethanol]")).ToList();
        check(ethanol.Count == tables && tables > 60 && ethanol.All(t => AddedCode.Adds(t) && doc.Table(t.Name) != null) && !doc.Definition.Tables.Any(t => t.Name.EndsWith($" [Map {maps.Maps}]")) && doc.MapsToPick == maps.Maps - 1
            && doc.Values(doc.Table(MapSwitching.FirstTable)!).Length == maps.Maps - 1 && (maps.Maps == 2 ? doc.Table("Number of Maps") == null : doc.Table("Number of Maps")!.Codec.Scaling.Max == maps.Maps - 1), $"{id}: its last map is the ethanol map, with {ethanol.Count} tables, and the launch settings are for the others");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom) && !doc.FlexOn, $"{id}: turning map switching off takes flex fuel out too, and gives back the factory ROM");
    }

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r, string name = "flex.bin") => new(name, (byte[])r.Clone(), def, null);
        string Summary(TuneDocument d) { var s = new AiState(d, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false); return new AiHelper(() => s).Call("flex", "tune_summary", JsonSerializer.SerializeToElement(new { })).Text; }
        var usual = FlexSettings.Usual;

        // ---- what can be set, and how it's kept
        var random = new Random(5); int wrong = 0;
        var doc = Open(rom); var maps = doc.MapSwitching!;
        doc.SetFlexFuel(usual);
        for (int i = 0; i < 300; i++)
        {
            int start = random.Next(0, 96), full = random.Next(start + 5, 101), id = random.Next(0x620, 0x65F), at = random.Next(8), status = random.Next(9);
            double low = random.Next(0, 301) / 100.0, high = random.Next((int)Math.Round(low * 100) + 200, 501) / 100.0;
            var s = new FlexSettings((EthanolInput)random.Next(4), new CanBox(id, at, random.Next(26, 1281) / 256.0, random.Next(-25600, 25601) / 256.0, status == 8 || status == at ? null : status, random.Next(256)), low, high, start, full, random.Next(full, 101));
            doc.SetFlexFuel(s);
            if (s.Problem() != null || doc.Flex != s || (i % 20 == 0 && doc.StateOf(maps) != FeatureState.On) || (i % 20 == 0 && maps.StateOf(doc.Work) != FeatureState.On)) wrong++;
        }
        check(wrong == 0, $"flex: 300 random settings come back out of the ROM as they went in ({wrong} didn't)");
        var bad = new[]
        {
            usual with { Box = new CanBox(0x188) }, usual with { Box = new CanBox(0) }, usual with { Box = new CanBox(0x800) }, usual with { Box = new CanBox(0x7E8) }, usual with { Box = new CanBox(0x650, 8) }, usual with { Box = new CanBox(0x650, 1, StatusByte: 1) },
            usual with { Box = new CanBox(0x650, PercentPerCount: 0) }, usual with { Box = new CanBox(0x650, PercentPerCount: double.NaN) }, usual with { Input = EthanolInput.RearO2, LowVolts = 3, HighVolts = 4.5 }, usual with { Input = EthanolInput.RearO2, HighVolts = 5.5 },
            usual with { Start = 28 }, usual with { Start = -1 }, usual with { Full = 101, Limit = 101 }, usual with { Limit = 29 }, usual with { Limit = 101 },
        };
        var was = (byte[])doc.Work.Clone();
        check(bad.All(b => b.Problem() is { } p && Says(() => doc.SetFlexFuel(b)) == p) && doc.Work.SequenceEqual(was), "flex: settings that can't work are refused with a reason, and nothing changes");

        // ---- on, off, undo
        doc = Open(rom); maps = doc.MapSwitching!;
        int tables = doc.Definition.Tables.Count;
        check(!doc.FlexOn && doc.Flex == null && doc.WhyNoFlex() == null, "flex: it's off in a factory ROM, and can be turned on");
        doc.SetLaunchControl(new(4000, 4500));
        doc.SetFlexFuel(usual);
        check(doc.MapsOn && doc.FlexOn && !doc.LaunchOn && doc.UndoText == "Turn on map switching and flex fuel" && doc.Values(doc.Table("Launch RPM")!).SequenceEqual(Enumerable.Repeat(doc.Values(doc.Table("Launch RPM")!)[0], 3)) && Math.Abs(doc.Values(doc.Table("Launch RPM")!)[0] - 4000) < 0.1, "flex: it brings map switching along in one step, with the launch settings that were on");
        doc.Undo();
        check(doc.LaunchOn && !doc.FlexOn && doc.Table(MapSwitching.FuelTable) == null, "flex: undo takes both out again");
        doc.Redo();
        check(doc.FlexOn && doc.Table(MapSwitching.FuelTable) != null, "flex: and redo brings them back");
        doc.SetFlexFuel(null);
        check(!doc.FlexOn && doc.MapsOn && doc.Table("Target Boost [Ethanol]") == null && doc.Table("Target Boost [Map 4]") != null && doc.UndoText == "Turn off flex fuel", "flex: it can be turned off by itself, and the last map gets its number back");
        doc = Open(rom); maps = doc.MapSwitching!;
        doc.SetMapSwitching(true); var changed = doc.ChangedTables().ToList();
        doc.SetFlexFuel(usual);
        check(doc.ChangedTables().SequenceEqual(changed) && doc.UndoText == "Turn on flex fuel", $"flex: turning it on doesn't show up as changed tables ({string.Join(", ", doc.ChangedTables().Except(changed).Take(3))})");

        // ---- its tables
        double[] V(string n) => doc.Values(doc.Table(n)!);
        var fuel = V(MapSwitching.FuelTable);
        check(fuel.Length == 14 && Math.Abs(fuel[0] + 3.8) < 0.1 && fuel.Zip(fuel.Skip(1)).All(p => p.Second > p.First) && Math.Abs(fuel[1] + (fuel[2] - fuel[1]) / 4) < 0.1 && Math.Abs(fuel[12] - 49.3) < 0.1, $"flex: the fuel goes from {fuel[0]:0.0}% without ethanol to {fuel[^1]:0.0}%, and is 0 at the 10% in pump gas");
        check(Math.Abs(V(MapSwitching.FirstEthanolTable)[0] - 10) < 0.01 && doc.Definition.Tables.Count(t => t.Category == MapSwitching.FlexFolder) == 2 && doc.Definition.Tables.Where(t => t.Category == MapSwitching.FlexFolder).All(AddedCode.Adds), "flex: it starts from 10% ethanol, and its two tables have their own folder");
        doc.SetValues(doc.Table(MapSwitching.FuelTable)!, new[] { (4, fuel[4] + 2) }, "test");
        doc.SetValues(doc.Table("Target Boost [Ethanol]")!, new[] { (0, V("Target Boost [Ethanol]")[0] + 1) }, "test");
        doc.SetFlexFuel(usual with { Input = EthanolInput.LeftTumbleValve, LowVolts = 0, HighVolts = 5, Full = 85, Limit = 100 });
        doc.SetPhoneRpm(true);
        check(Math.Abs(V(MapSwitching.FuelTable)[4] - fuel[4] - 2) < 0.05 && doc.ChangedTables().Except(changed).Order().SequenceEqual(new[] { MapSwitching.FuelTable, "Target Boost [Ethanol]" }.Order()) && doc.FlexOn && doc.StateOf(maps) == FeatureState.On, "flex: changing how it's set leaves what you did in the tables alone, and so does the phone option");
        doc.CopyMap(4, 2);
        check(V("Target Boost [Map 2]").SequenceEqual(V("Target Boost [Ethanol]")) && doc.UndoText == "Copy the ethanol map to map 2", "flex: the ethanol map copies like any other");
        doc.Undo();

        // ---- saved and opened again
        var again = Open(doc.BuildTune());
        check(again.FlexOn && again.Flex == doc.Flex && again.PhoneRpm && AddedCode.In(again.Work) is (MapSwitching, FeatureState.On) && again.Values(again.Table(MapSwitching.FuelTable)!).SequenceEqual(V(MapSwitching.FuelTable)), "flex: a saved tune opens again with it on, as it was set");

        // ---- what's said about it
        var said = TuneChecks.Run(doc);
        check(said[0].Contains("flex fuel are on") && said[0].Contains("Flex fuel has only run in an emulator, never in a real ECU") && said.Any(w => w.Contains("up to 100% ethanol")), "flex: saving and writing it says it was never in a real ECU, and that this much ethanol needs more than the factory fuel system");
        doc.SetFlexFuel(usual);
        check(!TuneChecks.Run(doc).Any(w => w.Contains("factory fuel system")), "flex: up to 35% doesn't");
        var cut = doc.Table("Overboost Limit [Ethanol]")!;
        doc.SetValues(cut, V(cut.Name).Select((v, i) => (i, v - 9)).ToList(), "test");
        check(TuneChecks.Run(doc).Any(w => w.StartsWith("Target Boost [Ethanol]") && w.Contains("Raise Overboost Limit [Ethanol]")), $"flex: boost in the ethanol map is checked against its own overboost limit ({string.Join(" | ", TuneChecks.Run(doc).Skip(1).Take(2))})");
        doc.Undo();
        check(Summary(doc).Contains("Flex fuel is on") && Summary(doc).Contains("one of 3 maps") && Summary(doc).Contains("[Ethanol]"), "flex: the AI helper is told");
        var blocked = AiLimits.Judge(doc, new[] { new AiTableChange("Target Boost [Ethanol]", "test", new[] { new AiCell(0, 0, 1) }) }, new AiCar(), null, Array.Empty<AiLog>(), Array.Empty<AiLog>());
        check(blocked.Problems.Count > 0, "flex: and can't change the ethanol map");
        var without = Open(rom, "without.bin"); without.SetMapSwitching(true);
        var line = RomCompare.Differences(doc, without).FirstOrDefault(d => d.Name == maps.Name);
        check(line?.Note.Contains("with flex fuel (CAN 0EC; mixes from 10% to 30%, up to 35%) here") == true, $"flex: comparing two ROMs shows how it's set ({line?.Note})");

        // ---- not all there
        byte[] Broken(Action<byte[]> change) { var r = (byte[])doc.Work.Clone(); change(r); RomLayout.Wrx2_5Mb.Checksum.Fix(r); return r; }
        const int config = 0x221100;
        check(new Action<byte[]>[] { r => r[config + 0x110] ^= 1, r => r[config + 17] ^= 8, r => r[config + 5] = 9, r => r[config + 5] = 3, r => r[config] ^= 1, r => rom.AsSpan(0x8ED90, 4).CopyTo(r.AsSpan(0x8ED90)), r => rom.AsSpan(0xD6D8E, 8).CopyTo(r.AsSpan(0xD6D8E)), r => r[0x2219CF] ^= 1 }
            .All(c => AddedCode.In(Broken(c)) is (MapSwitching, FeatureState.Damaged)), "flex: one with a byte changed in its code, its settings or the factory program isn't taken for whole");
        var dam = Open(Broken(r => r[config + 0x110] ^= 1));
        check(!dam.FlexOn && Says(() => dam.SetFlexFuel(usual)) != null && TuneChecks.Run(dam).Contains(MapSwitching.Broken), "flex: and RayTuned leaves that one alone");
        var used = (byte[])rom.Clone(); used[0x221900] = 0; RomLayout.Wrx2_5Mb.Checksum.Fix(used);
        var tight = Open(used); tight.SetMapSwitching(true); was = (byte[])tight.Work.Clone();
        check(Says(() => tight.SetFlexFuel(usual))?.Contains("already stored") == true && tight.Work.SequenceEqual(was), "flex: nor does it write over something in the space it needs");
        var before = Open(rom); before.SetMapSwitching(true);
        var one = PhoneBefore.In(before.Work); RomLayout.Wrx2_5Mb.Checksum.Fix(one);
        var old = Open(one); was = (byte[])old.Work.Clone();
        check(old.OnePhoneRpm && Says(() => old.SetFlexFuel(usual))?.Contains("give each map its own first") == true && old.Work.SequenceEqual(was), "flex: a tune with one launch rpm from a phone for all maps has to get one for each first");
        old.SetPhoneRpm(true); old.SetFlexFuel(usual);
        check(old.FlexOn && old.PhoneRpm && old.StateOf(old.MapSwitching) == FeatureState.On, "flex: then it works");
    }
}
