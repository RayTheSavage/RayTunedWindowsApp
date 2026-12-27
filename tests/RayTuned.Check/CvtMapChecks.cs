using System.Security.Cryptography;
using System.Text.Json;
using RayTuned.Core;

/// <summary>Map switching and flex fuel for a car with a CVT, on every ROM they were worked out for: no launch control, and no CAN box.</summary>
static class CvtMapChecks
{
    /// <summary>
    /// The factory ROMs with map switching, with starting on the last map too, and with flex fuel on top of that from the left tumble valve wire, the right
    /// one, and the rear O2 wire. They're made by the tool that made the ROMs the emulator tested, and counted from 0x6000 up. RayTuned has to make exactly
    /// these, or that testing doesn't count.
    /// </summary>
    private static readonly Dictionary<string, string[]> Tested = new()
    {
        ["LF75500T"] = new[] { "e8bb7acb9d0a4c85e4685a96c1e9745e8fdcd1041f84e242a2f047b9bdf92488", "4ff75937f98a898d880d74cb1b032a1d2aa1cb89a1df9f7c6e52255ba25c2007", "4e27b05001b7ca83dbfe43c4fe4ba7902421498c7b2c13a38bb2dac903507932", "2ddeff47024e383991e0ef271f78392db72e3ffafb3fa81069d89cac52e7c441", "c4e95c5225b72bfde7e24326a6eccd8472d08df02b4b81046eb9cfcb6f60bcd0" },
        ["LF75500A"] = new[] { "11405cdeda1c68738bb47e61bac1bace64d1613eecd90493cf27c096ad7985dd", "56db6d99679ce06202ad2cce9f2ca5d8c0f461e5e47cbfb7f375e61756c71792", "e9ec03364c107b60b809fef619f4a6840ff47b1ade3a30e83c9bea423dea3898", "0186fe0e2bc23dea65925fd1dfda455fc5f6f01315c789545ab9df9bf231acb2", "3c8c6fc0461c5e60fc565fc25f10a61d8ab04e45cf3886210eaf4d04dd48b40f" },
        ["LF75500G"] = new[] { "f9e42e5e24fbbfa678f6615291138a85ef8f8cdf639e4b6c7d6dd32e662a61e9", "a88da7b0be62e444553669317095c2e22ae04deaefdaa0a6657f8c69d9bed46c", "6a81fa0b43d51978f6c0c7b97e8798cf5b3f3cda33646b2c3e5f58d5d60a2163", "cf076ae5f572f9ca69ad629da2538fa0e8a5a9c24313624785bdc40e16956112", "9d35781b1528a1b334c85fdb7713868d997b2fb80b8f15b6ed02fbd2b03bf5d4" },
        ["LF78200B"] = new[] { "f77fb552bf7dd170fc41a5fc6f6ed2643c68c9ade30624ddca524420c2812c13", "6b339b9a92ffe13e6d517821d7ff02fcaf74d089b7b18bf1ec3be32d36044317", "3617b7defe9f121c9f5de5937904234af6786f9665ba998de18b1aed70f7cd09", "429d9cfc66a910b5fb4a4a1d8edfff70401ec152a24bbacba1cfe7c60033be54", "43228cbd600e83eab3afaf22391246d6c1964b56e45c5d5152a4f34d398280e3" },
        ["LF79110N"] = new[] { "c82e34ad3b0389df49940660c377b3981b49539ab4084fb619224bed48568981", "696d96749fac605765aba2dcaacae32da9912552e30682fd0ae26b9f8d4477dc", "f5ec235247036a2ee33f48dc1fd66b44a9712546641121e14a2191bf83407682", "c6990ab14a87a5f31acaae9994144024f1d07100d9baf50414ba0aa8ab9da6f7", "4a3f74c4df2878ff728c0f6c47c0ee9517848940562dffc112e5211bd726e3a0" },
        ["LF9C200N"] = new[] { "a845ef35c8e1dfb1e3b2afeb6b604b49b0ec4ac951968ba5580b6509ff0c13cb", "e800e24f4886b933a1033dd6745a529b18666cb894538dfee7012f217787d56c", "50b1a6916b2d77f46c9de896eaf91512622f7b959bd87447a4d59f720c5d6920", "852ce1a55b33bb7c1dd07587816934fe5f04c4911bffa73541c639490aa71622", "379b26f51c5b0bc077bb3bdd0ae776cb7a735c41cf971efc04de3773f418d50f" },
        ["LF9C200B"] = new[] { "66925331762d473b4c1a406e5ae9ff5f60e3471b82f2163a5173f1d6f19c912f", "0a4021f8d6152fd4d4d6f3708ac3feaac89174d2e96cb98604ceb25f74e946a2", "05aef5c680eef4eb0612daefb8f8998d58ffb6619737b899c6dfffefea594755", "ef96658db8fb29080e7df8aa98bf6359f4fc4603844f3f4f64cb61787d60980a", "2fdd27306942a416bea89b10b1482ca01c86031aa8a9be35ce34004afc370960" },
        ["LF9D030g"] = new[] { "0061995d200bfda00e6fb1aa842276877a7925774399c0769a970f02739a2859", "26d720d9d6599d5b9cd356d9df8fe133d2801f1823f8e0bc238617eb99d7569f", "d6025ff3597bcae927c5531a99e4164c056e95aa3ce841131d253941cc5fd79c", "4be6e80e9cdcdd3d214328a019f6b1357df901b5227990a06307728d25c244ae", "7f04c951e8766f2a242bbaf50d67519d70ab5f23ec63ae1b1541fa5d0dbf8494" },
        ["LF9G002S"] = new[] { "741dafc79c167836bb76bdb82076e048f795edc4cfed7dab4f75838658d124c6", "88343052d45fe8251126c46f886c38ab2af49ad8d5fe38e85a785a49df98ab0f", "af9c19d926bcd7bdaa3de0dec66985266d68f9d5a3601740be2e10c3fa70c6bc", "dfa799ee5d02398fdeb22163bf8625181bde6aa2128b5682d531799dd18e35a3", "3c6a6100906535430b07684878361b13038e85ee73e2121c80b39b2dc57e2926" },
        ["LF9K000D"] = new[] { "3c759c23bc108b95933d51ea81c706bd5392f55a0f26a2e34f4c1a86aca0683b", "3128f0f7698e303b3f31e28accc21bb0ba1350de5bb7b926f985904e5ade149a", "35904cc12a5e3ff7fb4c3e99897071ac1a1cbe4a2fdcb7788425a4129581e668", "5324a0bfe22b0aa8191f95f58aab4d956f8c3bf83b92db962383c8a85b37668f", "d9e8e3fd2ddd317b4458c0c46e2b48753d1b3c514fa2cecd07203ab10c6a6e98" },
    };

    private static readonly EthanolInput[] Wires = { EthanolInput.LeftTumbleValve, EthanolInput.RightTumbleValve, EthanolInput.RearO2 };
    private const int Boot = 0x6000;
    private const string Req = "Requested Torque (Drive Mode 1, Default, AT/CVT)";
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }

    private static void Each(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b.AsSpan(Boot))).ToLowerInvariant();
        TuneDocument Open(byte[] r) => new("cvt.bin", (byte[])r.Clone(), def, null);
        var doc = Open(rom); var tested = Tested[id];
        bool Whole() { var t = doc.BuildTune(); return RomLayout.For(t)!.Checksum.IsValid(t) && RayTuneBlock.Find(t) == null && rom.AsSpan(0, Boot).SequenceEqual(t.AsSpan(0, Boot)); }
        double[] V(string n) => doc.Values(doc.Table(n)!);
        if (doc.MapSwitching is not { Automatic: true, Turbo: true } maps) { check(false, $"{id}: it has map switching for a CVT"); return; }
        check(doc.Launch == null && doc.Rolling == null && doc.StateOf(maps) == FeatureState.Off && doc.WhyNot(maps) == null && doc.WhyNoFlex() == null, $"{id}: map switching and flex fuel can be turned on, launch control isn't there ({doc.WhyNot(maps)}{doc.WhyNoFlex()})");
        check(maps.NotProven.StartsWith("Map switching is on. ") && !maps.NotProven.Contains("launch", StringComparison.OrdinalIgnoreCase) && maps.NotProven.Contains("For a CVT it has only run in an emulator, never in a real ECU"), $"{id}: it says how far it's been tried, and nothing of a launch");

        // ---- map switching
        int plain = doc.Definition.Tables.Count, each = rom.Length == 0x280000 ? 78 : id.StartsWith("LF75") || id == "LF78200B" ? 71 : 72;
        doc.SetMapSwitching(true);
        check(Sha(doc.Work) == tested[0] && doc.StateOf(maps) == FeatureState.On && Whole(), $"{id}: map switching is the ROM the emulator tested, with valid checksums and the same boot area");
        check(doc.ChangedTables().Count == 0, $"{id}: turning it on changes no table ({string.Join(", ", doc.ChangedTables().Take(3))})");
        doc.SetStartOnLastMap(true);
        check(Sha(doc.Work) == tested[1] && doc.StartsOnLastMap && doc.StateOf(maps) == FeatureState.On, $"{id}: so is starting on the last map");
        var added = doc.Definition.Tables.Skip(plain).ToList(); var own = added.Where(t => t.Name.EndsWith(']')).ToList();
        var bad = own.Where(t => doc.Table(t.Name) is not { } mine || doc.Table(t.Name[..t.Name.LastIndexOf(" [Map ", StringComparison.Ordinal)]) is not { } one || !doc.Values(one).SequenceEqual(doc.Values(mine))).Select(t => t.Name).ToList();
        check(maps.Maps == (rom.Length == 0x280000 ? 4 : 2) && own.Count == each * (maps.Maps - 1) && bad.Count == 0, $"{id}: its {own.Count} other tables appear, and start the same as map 1 ({bad.FirstOrDefault()})");
        check(added.Except(own).Select(t => t.Name).SequenceEqual(new[] { "Number of Maps", MapSwitching.LastMapTable, "Map Change Hold Time" }) && V("Number of Maps")[0] == maps.Maps && V(MapSwitching.LastMapTable)[0] == 1 && Math.Abs(V("Map Change Hold Time")[0] - 1) < 0.01 && !doc.RollingWorks && !doc.PhoneRpm, $"{id}: its own settings are the three without a launch");
        var spans = own.Select(t => doc.Table(t.Name)!.Codec).OrderBy(c => c.Address).ToList();
        check(spans.Zip(spans.Skip(1)).All(p => p.First.Address + p.First.Size <= p.Second.Address), $"{id}: none of them overlap");
        // The factory has torque tables for a manual gearbox in these ROMs too. A CVT doesn't read those, so another copy of them would do nothing.
        var torque = own.Where(t => t.Name.Contains("Requested Torque")).Select(t => t.Name).ToList();
        check(torque.Count == 4 * (maps.Maps - 1) && torque.All(n => n.Contains("AT/CVT")) && new[] { "Target Boost", "Overboost Limit", Req }.All(n => doc.Table(MapSwitching.NameIn(n, maps.Maps)) != null), $"{id}: boost, the boost cut and the CVT's torque are among them, the manual gearbox's aren't ({torque.Count}, {torque.FirstOrDefault(n => !n.Contains("AT/CVT"))})");

        // ---- what needs a clutch, or the mailboxes
        var before = (byte[])doc.Work.Clone();
        var fresh = Open(rom);
        check(Says(() => doc.SetPhoneRpm(true)) == maps.NoLaunch && Says(() => doc.SetMapRolling(true)) == maps.NoLaunch && Says(() => fresh.SetMapSwitching(true, 4000)) == maps.NoLaunch && Says(() => fresh.SetMapSwitching(true, null, true)) == maps.NoLaunch
            && Says(() => fresh.SetMapSwitching(true, null, null, false, true)) == maps.NoLaunch && Says(() => fresh.SetLaunchControl(new(4000, 4500))) != null && Says(() => fresh.SetRollingLaunch(new(4000, 4500))) != null && fresh.Work.SequenceEqual(rom), $"{id}: a launch, a rolling launch and a launch rpm from a phone are refused");
        check(new[] { CanBox.Zeitronix, CanBox.MissionControl, new CanBox(0x650) }.All(b => Says(() => doc.SetFlexFuel(FlexSettings.Usual with { Box = b })) == MapSwitching.NoCanBox) && Says(() => fresh.SetFlexFuel(FlexSettings.Usual)) == MapSwitching.NoCanBox && doc.Work.SequenceEqual(before) && fresh.Work.SequenceEqual(rom), $"{id}: so is a CAN box, and nothing changes");

        // ---- one map leaves the other alone
        var changed = doc.ChangedTables().ToList();
        var two = doc.Table(MapSwitching.NameIn(Req, 2))!;
        doc.SetValues(two, new[] { (3, doc.Values(two)[3] + 20) }, "test");
        check(doc.ChangedTables().Except(changed).SequenceEqual(new[] { two.Name }) && doc.IsChanged(two) && Enumerable.Range(0, before.Length).Where(i => before[i] != doc.Work[i]).All(i => i >= two.Codec.Address && i < two.Codec.Address + two.Codec.Size) && doc.StateOf(maps) == FeatureState.On, $"{id}: a table in map 2 can be edited by itself ({string.Join(", ", doc.ChangedTables().Take(3))})");
        doc.CopyMap(2, 1);
        check(V(Req).SequenceEqual(doc.Values(two)) && !TuneChecks.Run(doc).Any(w => w.Contains("Monitor")), $"{id}: copying map 2 to map 1 takes the torque monitor's copy with it ({string.Join(" | ", TuneChecks.Run(doc).Skip(1).Take(2))})");
        doc.Undo(); doc.Undo();
        check(doc.Work.SequenceEqual(before), $"{id}: and undo takes both back");

        // ---- flex fuel, from one wire to the next without turning it off
        check(maps.UsualFlex.Input != EthanolInput.Can && maps.UsualFlex.Problem() == null, $"{id}: flex fuel comes with a wire");
        for (int i = 0; i < Wires.Length; i++)
        {
            var s = FlexSettings.Usual with { Input = Wires[i] };
            doc.SetFlexFuel(s);
            check(Sha(doc.Work) == tested[2 + i] && doc.FlexOn && doc.Flex == s && doc.StateOf(maps) == FeatureState.On && maps.StateOf(doc.Work) == FeatureState.On && Whole(), $"{id}: flex fuel from the {s.From} is the ROM the emulator tested");
        }
        var random = new Random(9); int wrong = 0;
        for (int i = 0; i < 60; i++)
        {
            int start = random.Next(0, 96), all100 = random.Next(start + 5, 101); double low = random.Next(0, 301) / 100.0, high = random.Next((int)Math.Round(low * 100) + 200, 501) / 100.0;
            var s = FlexSettings.Usual with { Input = Wires[random.Next(3)], LowVolts = low, HighVolts = high, Start = start, Full = all100, Limit = random.Next(all100, 101) };
            doc.SetFlexFuel(s);
            if (doc.Flex != s || (i % 10 == 0 && maps.StateOf(doc.Work) != FeatureState.On)) wrong++;
        }
        check(wrong == 0, $"{id}: 60 random settings come back out of the ROM as they went in ({wrong} didn't)");
        doc.SetFlexFuel(maps.UsualFlex);
        var ethanol = doc.Definition.Tables.Where(t => t.Name.EndsWith(" [Ethanol]")).ToList();
        check(ethanol.Count == each && ethanol.All(t => AddedCode.Adds(t) && doc.Table(t.Name) != null) && doc.MapsToPick == maps.Maps - 1 && doc.Table(MapSwitching.FuelTable) != null && doc.Table(MapSwitching.FirstEthanolTable) != null && doc.Table("Launch RPM") == null
            && (maps.Maps == 2 ? doc.Table("Number of Maps") == null : doc.Table("Number of Maps")!.Codec.Scaling.Max == maps.Maps - 1), $"{id}: its last map is the ethanol map, with {ethanol.Count} tables");
        var said = TuneChecks.Run(doc);
        check(said[0].StartsWith("Map switching and flex fuel are on. ") && said[0].Contains("never in a real ECU") && !said[0].Contains("launch", StringComparison.OrdinalIgnoreCase), $"{id}: saving says it was never in a real ECU ({said[0][..60]})");
        string told = new AiHelper(() => new AiState(doc, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false)).Call("cvt", "tune_summary", JsonSerializer.SerializeToElement(new { })).Text;
        check(told.Contains("Map switching is on") && told.Contains("Flex fuel is on") && !told.Contains("launch", StringComparison.OrdinalIgnoreCase), $"{id}: the AI helper is told, and nothing of a launch");

        // A ROM with a CAN box set in it isn't one of ours: that setting is never written for these cars.
        var with = (byte[])doc.Work.Clone();
        var left = (byte[])doc.Work.Clone(); doc.SetFlexFuel(FlexSettings.Usual with { Input = EthanolInput.RightTumbleValve });
        var differ = Enumerable.Range(0, left.Length).Where(i => left[i] != doc.Work[i]).ToList();
        int input = differ.First(i => left[i] == 1 && doc.Work[i] == 2);
        foreach (byte v in new byte[] { 0, 9 }) { var r = (byte[])with.Clone(); r[input] = v; check(maps.StateOf(r) == FeatureState.Damaged, $"{id}: with ethanol input {v} in it, it isn't taken for whole"); }
        doc.Undo();

        // ---- saved, opened again, and out again
        var again = Open(doc.BuildTune());
        check(again.MapsOn && again.FlexOn && again.Flex == doc.Flex && again.StartsOnLastMap && again.StateOf(maps) == FeatureState.On && AddedCode.In(again.Work) is (RayTuned.Core.MapSwitching { Automatic: true }, FeatureState.On), $"{id}: a saved tune opens again with both on");
        doc.SetFlexFuel(null);
        check(!doc.FlexOn && doc.MapsOn && V("Number of Maps")[0] == maps.Maps - 1, $"{id}: flex fuel can be turned off by itself, and the last map can't be picked until you say so");
        doc.SetValues(doc.Table("Number of Maps")!, new[] { (0, (double)maps.Maps) }, "test");
        check(Sha(doc.Work) == tested[1], $"{id}: then it's as it was before");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: turning map switching off gives back the factory ROM");
        doc.SetFlexFuel(maps.UsualFlex);
        check(doc.MapsOn && doc.FlexOn && doc.UndoText == "Turn on map switching and flex fuel", $"{id}: flex fuel brings map switching along");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom) && !doc.FlexOn, $"{id}: and goes with it");

        // ---- everything there is for this car at once, put in and taken out in different orders
        var all = new (string Name, Action<TuneDocument, bool> Set)[]
        {
            ("maps", (d, on) => d.SetMapSwitching(on)), ("light", (d, on) => d.SetDamLight(on)), ("pops", (d, on) => d.SetPops(on ? PopsLevel.Extreme : PopsLevel.Off)),
        };
        byte[]? same = null; bool alike = true, clean = true;
        foreach (var order in new[] { new[] { 0, 1, 2 }, new[] { 2, 1, 0 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 } })
        {
            var d = Open(rom); foreach (int k in order) all[k].Set(d, true);
            d.SetFlexFuel(maps.UsualFlex);
            alike &= (same ??= (byte[])d.Work.Clone()).SequenceEqual(d.Work) && d.FlexOn && d.LightState == FeatureState.On && d.PopsNow == PopsLevel.Extreme && d.Damaged == null && RomLayout.For(d.Work) != null;
            foreach (int k in order) all[k].Set(d, false);
            clean &= d.Work.SequenceEqual(rom);
        }
        check(alike, $"{id}: with the DAM light, pops and bangs, map switching and flex fuel all on, the order doesn't matter");
        check(clean, $"{id}: and all of it comes out again");
        var off = Open(rom); var on = Open(same!);
        var lines = RomCompare.Differences(on, off).Where(x => x.Name == maps.Name || DamLight.Is(x.Name)).ToList();
        check(lines.Count == 2 && lines.All(x => !x.CanCopy), $"{id}: comparing says map switching and the light are on, a line each ({string.Join(", ", lines.Select(x => x.Name + ": " + x.Note))})");
        var popped = Open(rom); popped.SetPops(PopsLevel.Extreme); var only = popped.ChangedTables().Order().ToList();
        popped.SetMapSwitching(true);
        check(popped.ChangedTables().Order().SequenceEqual(only), $"{id}: with pops and bangs in it, map switching still changes no other table ({string.Join(", ", popped.ChangedTables().Except(only).Take(3))})");

        // ---- files it won't touch
        doc.SetMapSwitching(true); var full = (byte[])doc.Work.Clone(); doc.SetMapSwitching(false);
        var other = (byte[])rom.Clone(); other[0x100000] ^= 1;
        var used = (byte[])rom.Clone(); used[Enumerable.Range(0, rom.Length).First(i => rom[i] == 0xFF && full[i] != 0xFF && i > 0x8000)] = 0;
        check(maps.WhyNot(other)?.Contains("another tool") == true && maps.WhyNot(used)?.Contains("already stored") == true, $"{id}: a ROM with another program, or with something in the space, is refused");
        var half = (byte[])full.Clone(); int hook = Enumerable.Range(0, rom.Length).First(i => rom[i] != 0xFF && full[i] != rom[i]); half[hook] = rom[hook];
        check(maps.StateOf(half) == FeatureState.Damaged && Open(half) is var dam && !dam.MapsOn && TuneChecks.Run(dam).Contains(MapSwitching.Broken), $"{id}: one with a part of it missing is called that");
        check(rom.Length != 0x280000 || AddedCode.For(rom[..0x200000]).Count == 0, $"{id}: a read that stopped at 2 MB isn't offered it");
    }

    public static void Run(Action<bool, string> check, DefinitionLibrary lib, IEnumerable<string> files)
    {
        var seen = new HashSet<string>(); var work = new List<(string Id, byte[] Rom, ResolvedDefinition Def)>();
        var all = files.Select(f => File.ReadAllBytes(f)).ToList();
        foreach (var rom in all)
        {
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } match || match.RomId.InternalIdString is not { } id || !Tested.ContainsKey(id) || !seen.Add(id)) continue;
            // Some of the shared files have an empty boot area. Nothing of ours is in there, so another ROM's will do.
            if (rom.AsSpan(0, Boot).IndexOfAnyExcept((byte)0xFF) < 0) all.First(a => a.Length == rom.Length && RomLayout.For(a)?.Checksum.IsValid(a) == true).AsSpan(0, Boot).CopyTo(rom);
            work.Add((id, rom, lib.Resolve(match)));
        }
        if (seen.Count == 0) { Console.WriteLine("SKIP  maps for a CVT: no WRX ROMs here"); return; }
        // Each ROM on its own, four at a time. The results are told in order afterwards.
        var results = new List<(bool Ok, string Name)>[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => { var l = results[i] = new(); Each((ok, name) => l.Add((ok, name)), work[i].Id, work[i].Rom, work[i].Def); });
        foreach (var (ok, name) in results.SelectMany(r => r)) check(ok, name);
        check(Tested.Keys.All(seen.Contains), $"maps for a CVT: every ROM they were worked out for was checked ({string.Join(", ", Tested.Keys.Where(k => !seen.Contains(k)))})");
        check(MapSwitching.All.Where(m => m.Automatic && m.Turbo).SelectMany(m => m.CalIds).Order().SequenceEqual(Tested.Keys.Order()) && PopsAndBangs.All.Where(m => m is WrxPops && m.Automatic).SelectMany(m => m.CalIds).Order().SequenceEqual(Tested.Keys.Order()), "maps for a CVT: they're there for the same calibrations as pops and bangs");
    }
}
