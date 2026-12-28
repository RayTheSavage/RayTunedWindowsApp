using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>The DAM warning light, on every ROM it was worked out for: alone, and beside each of the other features.</summary>
static class DamLightChecks
{
    /// <summary>The factory ROMs with only the light in them, as the emulator tested them, counted from 0x6000 up. RayTuned has to make exactly these, or that testing doesn't count.</summary>
    private static readonly Dictionary<string, string> Tested = new()
    {
        ["LF75200S"] = "63bf3d297d8c0c52d6567decc2b0a4632e7b1dd578dbb7c7b524ddca87deb90b",
        ["LF75300H"] = "ad90514ebf690f3a9c75522dbac20f581362560c9d2ffca84d69b75f2c934e58",
        ["LF75301K"] = "7d356baf1d4163694ebeeb228173fdb867dfbdca406ca12ef9e34d83400ce058",
        ["LF75400S"] = "6a4daff2693ae1fbac4dab625a880fec61c4adc4c2511377b35e649f380edc67",
        ["LF75402H"] = "17ba5c7779d3bfe77b72db80a433d97b4d7901bce9242c1e575372ddfcdd1034",
        ["LF75402S"] = "7106f070d0f90ffe668233b022ada46bc5cff8d41ddb1b53e4cc372edac13837",
        ["LF75403S"] = "8a628e32f4b0befea175581c58de233af00d321306ac59379dc6a0f072fb0ddb",
        ["LF75300S"] = "b88b434d05bfbb28b2a4a08ab851d3364a0187139e0765d9dbadccec2de03676",
        ["LF75404H"] = "8e797129cae62b428d8b6f9daa420535b640542c3834bc6b9ea7c5a52e5e56d7",
        ["LF75404S"] = "4270d964d8514d76f28ad6d5e66b74ed7cf59510aa5ffb1e26ff5239fa416882",
        ["LF79002P"] = "822b72c2ead2b0b0a83942e89a82175fbede12bbf4197a413fbc185711a72fbb",
        ["LF79100P"] = "106b246d78a88d259ff941f81262720c1db0276c6ebad452522396fe72f5c84f",
        ["LF79101P"] = "3f89edff3edfbe51673686241731c8d075db48201b919a968c1b09a8bc37ca23",
        ["LF79103P"] = "a9483eaaf97aae60b0c50d185d9e44d0350272eaeba87159b26347aee7f74633",
        ["LF9C001P"] = "f8288a972b889f34392dac738b334d37694c4d7f1eb0ad39fadcba10d0a1aeb1",
        ["LF9C100P"] = "63e8ad939934e07f33c7f4c4ae638eecede64cc252d07b2077b3f788b489fa20",
        ["LF9C101P"] = "d1fb6ec524e0696c5d44526b98ad7cf8a7b3c083f81d19ca745c1795466c9f24",
        ["LF9C102P"] = "d2d6fe937a872e6e97aca110ed030df0e4e5c8280275575265671b219b710cd3",
        ["LF9D012h"] = "118b382b005c96e883c0b7f303c8f56fe02542f0ea8fe3a1b0079f46465d2d7d",
        ["LF9G001T"] = "1dc741cd337ea4c3a07bf36e6d2181a9a5dc4f097b5bb7d2351109728b46876e",
        ["LF9G002T"] = "c891968169ceb7e81a9da20bf72cc1f8e92b82633e3d2fa9b15f41c8e09b01ff",
        ["LF9G003T"] = "f209486fa0eebe2674f81906e0f7da02ff3458f803ecf9a9f4c43460fa634b26",
        ["LF9K000E"] = "3b3a6739fb7c721bbe52b0ce3f009d90fbefd78aa413a736b04e3a679e524603",
        // Cars with a CVT.
        ["LF75500T"] = "6467a42d55f95c51198f8b9a2584a1b7921e094cbfb70da9e8a4072d651ea550",
        ["LF75500A"] = "65b6bcd441992438dccd3cc1754c60b78d8abee1f7538251b565ed1e7d8bf99e",
        ["LF75500G"] = "d2b37c2fbcf6e20b05202e2ed0e89ef57b44a66b06159bede07bf4664203f3e5",
        ["LF78200B"] = "ccf6ea7a60355db701ebdb7c58c8df7220f103ce7b816afbf52f650b9c3e8e94",
        ["LF79110N"] = "23681edd412bf17bcfcc5acab7626214ce6f6c36620412696ec0c4c58d843119",
        ["LF9C200N"] = "37f14f3212d4d843e6ac98fd67fdd336677698138473012699ce4ec2fe001a30",
        ["LF9C200B"] = "9bbf03a63c5a5549b92aeb4a00c403b15abd761e9f91cd88bb68601b247645c3",
        ["LF9D030g"] = "4671d4bfcde55ff65b175c71cb1a85027e6caadcbcd9780c6dca8dbfd18c02af",
        ["LF9G002S"] = "a9538891952d148a77d559be001802b1c73a2a58137fd71800a0fe7c9fe5cc1e",
        ["LF9K000D"] = "ae54f8178c06e0b8709a1b381cda6b97da233eaa485f7f3c73ef891ee2cfe4ca",
    };

    private const int Boot = 0x6000;
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }

    /// <summary>What's checked on every ROM.</summary>
    public static void Each(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b.AsSpan(Boot))).ToLowerInvariant();
        TuneDocument Open(byte[] r) => new("light.bin", (byte[])r.Clone(), def, null);
        var doc = Open(rom);
        check(doc.Light?.CalIds.Contains(id) == true && doc.LightState == FeatureState.Off && doc.WhyNoLight() == null, $"{id}: the DAM warning light can be turned on ({doc.WhyNoLight()})");
        if (doc.Light is not { } light) return;

        // ---- alone
        int tables = doc.Definition.Tables.Count;
        doc.SetDamLight(true);
        var tune = doc.BuildTune();
        check(Sha(doc.Work) == Tested[id] && doc.LightState == FeatureState.On, $"{id}: it's the ROM the emulator tested, byte for byte ({Sha(doc.Work)[..12]})");
        check(RomLayout.For(tune)!.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null && rom.AsSpan(0, Boot).SequenceEqual(tune.AsSpan(0, Boot)), $"{id}: with valid checksums, no signature, and the same boot area");
        check(doc.Added == null && doc.Damaged == null && AddedCode.In(tune) is (null, FeatureState.Off) && doc.ChangedTables().Count == 0 && doc.Definition.Tables.Count == tables, $"{id}: it changes no table, and isn't taken for another feature");
        var again = Open(tune);
        check(again.LightState == FeatureState.On && again.CanEdit, $"{id}: a saved tune opens again with it on");
        doc.Undo();
        check(doc.LightState == FeatureState.Off && doc.Work.SequenceEqual(rom), $"{id}: undo takes it out");
        doc.Redo();
        check(doc.LightState == FeatureState.On, $"{id}: redo brings it back");
        doc.SetDamLight(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: turning it off gives back the factory ROM");

        // ---- beside the others, in either order
        var others = new (string Name, Action<TuneDocument, bool> Set)[]
        {
            ("launch control", (d, on) => d.SetLaunchControl(on ? new(4000, 4500) : null)),
            ("rolling launch", (d, on) => d.SetRollingLaunch(on ? new(4000, 4500) : null)),
            ("rolling launch with the rpm from a phone", (d, on) => d.SetRollingLaunch(on ? new(4000, 4500) : null, on)),
            ("map switching", (d, on) => { if (on) d.SetMapSwitching(true, null, true, true); else d.SetMapSwitching(false); }),
            ("map switching with the rpm from a phone", (d, on) => { if (on) d.SetMapSwitching(true, null, true, true, true); else d.SetMapSwitching(false); }),
            ("flex fuel", (d, on) => { if (on) { d.SetMapSwitching(true, null, true, true); d.SetFlexFuel(FlexSettings.Usual); } else d.SetMapSwitching(false); }),
        };
        bool cvt = PopsAndBangs.For(id)!.Automatic;
        check(cvt == (doc.Launch == null) && cvt == (doc.Rolling == null) && doc.MapSwitching?.Automatic == cvt, $"{id}: launch control and rolling launch are only there with a manual gearbox, map switching with both");
        if (cvt) others = new (string, Action<TuneDocument, bool>)[]
        {
            ("map switching", (d, on) => d.SetMapSwitching(on)),
            ("flex fuel", (d, on) => { if (on) d.SetFlexFuel(d.MapSwitching!.UsualFlex); else d.SetMapSwitching(false); }),
        };
        if (doc.MapSwitching?.CanHaveFlex == false) others = others.Where(o => o.Name != "flex fuel").ToArray();
        foreach (var (name, set) in others)
        {
            var only = Open(rom); set(only, true); var alone = (byte[])only.Work.Clone();
            only.SetDamLight(true); var lightLast = (byte[])only.Work.Clone();
            var first = Open(rom); first.SetDamLight(true); set(first, true);
            var ok = first.Work.SequenceEqual(lightLast) && first.LightState == FeatureState.On && first.Added is { } a && first.StateOf(a) == FeatureState.On && first.Damaged == null && a.StateOf(first.Work) == FeatureState.On;
            check(ok, $"{id}: with {name}, both are on, and the order doesn't matter");
            int own = Enumerable.Range(0, rom.Length).Count(i => alone[i] != rom[i] && lightLast[i] != alone[i]);
            check(own == 0, $"{id}: the light writes over nothing of {name} ({own})");
            only.SetDamLight(false);
            check(only.Work.SequenceEqual(alone), $"{id}: turning the light off leaves {name} as it was");
            set(first, false);
            check(first.LightState == FeatureState.On && Sha(first.Work) == Tested[id], $"{id}: turning {name} off leaves the light on");
        }
        var chain = Open(rom);
        if (!cvt)
        {
        chain.SetDamLight(true); chain.SetLaunchControl(new(3700, 4600)); chain.SetRollingLaunch(chain.Launch!.Read(chain.Work)); chain.SetMapSwitching(true, null, true);
        check(chain.LightState == FeatureState.On && chain.MapsOn && chain.Damaged == null, $"{id}: it stays on from launch control to rolling launch to map switching");
        chain.SetMapSwitching(false); chain.SetDamLight(false);
        check(chain.Work.SequenceEqual(rom), $"{id}: and all of it comes out again");
        }

        // ---- the DAM the tune starts with
        doc.SetDamLight(true);
        check(DamLight.StartIn(doc) is { } start && Math.Abs(start - 0.6875) < 1e-9, $"{id}: the factory ROM starts DAM at 0.69 ({DamLight.StartIn(doc)})");
        check(DamLight.AboutStart(doc) is { } about && about.Contains("0.69") && about.Contains("Set DAM Initial Value to 1") && TuneChecks.Run(doc).Any(w => w.StartsWith("DAM warning light: this tune starts DAM at 0.69")) && TuneChecks.Run(doc).Contains(doc.Light!.NotProvenIn(doc.Work)), $"{id}: and it's said that the light will flash because of that");
        var tried = light.NotProvenIn(doc.Work);
        check(tried.StartsWith("The DAM warning light is on. It has run on one 2020 WRX") && tried.EndsWith("Have your backup ready.") && tried.Contains("never in a real ECU") == (id != "LF9G002T") && tried.Contains("Nobody has seen low DAM flash it") == (id == "LF9G002T"), $"{id}: it says how far it has been tried on a car ({tried[29..80]}…)");
        if (doc.Table(DamLight.StartTable) is { } t)
        {
            doc.SetValues(t, new[] { (0, 1.0) }, "test");
            check(doc.Work[t.Codec.Address] == 16 && DamLight.StartIn(doc) == 1 && DamLight.AboutStart(doc) == null && !TuneChecks.Run(doc).Any(w => w.StartsWith("DAM warning light:")), $"{id}: setting the table to 1 is what stops that ({doc.Work[t.Codec.Address]})");
            check(doc.LightState == FeatureState.On, $"{id}: and leaves the light on");
        }

        // ---- files it won't touch, and one with a part of it missing
        var program = (byte[])rom.Clone(); program[0x100000] ^= 1;
        var tuned = Open(tune); int at = Enumerable.Range(0, rom.Length).First(i => i > Boot && tuned.Work[i] != rom[i] && rom[i] == 0xFF && i % 0x100 < 0x7C);
        var used = (byte[])rom.Clone(); used[at] = 0;
        check(light.WhyNot(program)?.Contains("isn't the factory one") == true && light.WhyNot(used)?.Contains("already stored") == true && Says(() => Open(used).SetDamLight(true)) != null, $"{id}: a ROM with another program, or with something in the space, is refused");
        var part = (byte[])tune.Clone(); part[at + 20] ^= 1; RomLayout.For(part)!.Checksum.Fix(part);
        var hurt = Open(part);
        check(hurt.LightState == FeatureState.Damaged && hurt.WhyNoLight() == hurt.Light!.Broken && TuneChecks.Run(hurt).Contains(hurt.Light.Broken), $"{id}: a ROM with only part of it is called that");
    }

    public static void Run(Action<bool, string> check, DefinitionLibrary lib, IEnumerable<string> files)
    {
        var seen = new HashSet<string>(); var offered = new List<string>(); var work = new List<(string Id, byte[] Rom, ResolvedDefinition Def)>();
        var all = files.Select(f => (File: f, Rom: File.ReadAllBytes(f))).ToList();
        foreach (var (f, rom) in all)
        {
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } match || match.RomId.InternalIdString is not { } id || !seen.Add(id)) continue;
            if (!Tested.ContainsKey(id)) { if (new TuneDocument(f, (byte[])rom.Clone(), lib.Resolve(match), null).Light != null) offered.Add(id); continue; }
            // Some of the shared files have an empty boot area. Nothing of ours is in there, so another ROM's will do.
            if (rom.AsSpan(0, Boot).IndexOfAnyExcept((byte)0xFF) < 0) all.First(a => a.Rom.Length == rom.Length && RomLayout.For(a.Rom)!.Checksum.IsValid(a.Rom)).Rom.AsSpan(0, Boot).CopyTo(rom);
            work.Add((id, rom, lib.Resolve(match)));
        }
        if (seen.Count == 0) { Console.WriteLine("SKIP  DAM warning light: no WRX ROMs here"); return; }
        // Each ROM on its own, four at a time. The results are told in order afterwards.
        var results = new List<(bool Ok, string Name)>[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => { var l = results[i] = new(); Each((ok, name) => l.Add((ok, name)), work[i].Id, work[i].Rom, work[i].Def); });
        foreach (var (ok, name) in results.SelectMany(r => r)) check(ok, name);
        check(Tested.Keys.All(seen.Contains), $"DAM warning light: every ROM it was worked out for was checked ({string.Join(", ", Tested.Keys.Where(k => !seen.Contains(k)))})");
        check(offered.Count == 0, $"DAM warning light: no other WRX ROM here is offered it ({string.Join(", ", offered)})");
        check(DamLight.All.SelectMany(m => m.CalIds).Order().SequenceEqual(PopsAndBangs.All.SelectMany(m => m.CalIds).Order()), "DAM warning light: it's there for the same calibrations as pops and bangs");

        // ---- compared, and copied, on one of them
        var (first, bytes, def) = work[0];
        var on = new TuneDocument("on.bin", (byte[])bytes.Clone(), def, null); on.SetDamLight(true);
        var diffs = RomCompare.Differences(on, new TuneDocument("off.bin", (byte[])bytes.Clone(), def, null));
        check(diffs.Count == 1 && diffs[0].Name == "DAM warning light" && diffs[0].Note == "On here, Off there" && !diffs[0].CanCopy, $"{first}: comparing with a ROM without the light says so, in one line ({string.Join(", ", diffs.Select(d => d.Name + " " + d.Note))})");
        check(on.Copy().LightState == FeatureState.On, $"{first}: a copy of the tune has it too");
        check(on.UndoText == "Turn on the DAM warning light", $"{first}: undo names it ({on.UndoText})");
        string Told(TuneDocument d) => new AiHelper(() => new AiState(d, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false)).Call("light", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text;
        check(Told(on).Contains("The DAM warning light is on: the check engine light flashes while DAM is under 1.00"), $"{first}: the AI helper is told that it's on");
        on.Undo();
        check(!Told(on).Contains("DAM warning light"), $"{first}: and not when it's off");
    }
}
