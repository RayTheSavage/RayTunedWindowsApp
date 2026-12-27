using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>Pops and bangs, on every ROM it was worked out for: each level, back to the factory's numbers, and beside each of the other features.</summary>
static class PopsChecks
{
    /// <summary>The factory ROMs at Mild, Medium, Loud and Extreme, one after the other and counted from 0x6000 up, as the emulator tested them.</summary>
    private static readonly Dictionary<string, string> Tested = new()
    {
        ["LF75200S"] = "12c1ecb0faf91086ab87d46d17ac8a1ac8808ae46f6b828771a18f25b3342f2e",
        ["LF75300H"] = "b73468ff776e0ff3ef18aa79eaa6a7f9c4a27c3d921d02da53f4ad8fb10ea63e",
        ["LF75301K"] = "49eecf480842081169087d0c947630d8f2feebd8fd890ba1c0ca74e23ca0b4ea",
        ["LF75400S"] = "b5dd7fe543a298b958a556b47699b5f13a0518f66fab09195f64436adc5b7c69",
        ["LF75402H"] = "a1f87afba74a60e2cbfc18b97e05e06446e03fbe4aaf26772e47cb941f293a1d",
        ["LF75402S"] = "7951bbf5d2e7458c82ad47e5f7e2cb9d64b2587e3f6b25e7aacabeb70489316a",
        ["LF75403S"] = "334e9bfe34b8643ebbd9c2eae1096476df835712a072ead94d769f447484e010",
        ["LF75300S"] = "b8d75f614bcaf7f2bdc6670c15a1164db1da48cb1fefa166af0393e3bb34166c",
        ["LF75404H"] = "ae7fcd6d5318040a52091c02024eb022f3416f747de9b652d61b2b4ec23a02cc",
        ["LF75404S"] = "24f303ba70f7413c2cf54a913004b49c2b55932464d774016c9881d84fa2c862",
        ["LF79002P"] = "8d65c061d5494ad99e4d5412893ad10b4f13c58ed1fa07cc60a8111471314a01",
        ["LF79100P"] = "668f67223c4d60218dd0f0fcc0e0ccfbd80da91bcd91570eaaca8e2518b22655",
        ["LF79101P"] = "432d3e0b01bfe58f0f21b65e3340bd0d683acdea93972c430384bc0f33fc21cc",
        ["LF79103P"] = "df843bd598d8709508708dae7d039d0a9cf393a6c7032e39c92829d2a1b3de9f",
        ["LF9C001P"] = "35e91c6ec8a227f0f4271c8d1d8e26cfa45a036362d4232b45e9ca2fc6121792",
        ["LF9C100P"] = "731a779d50f3fd7eba73dbc3d2fff3524ef01dc2a75fba506e3cb6b65cf34b7e",
        ["LF9C101P"] = "987d7123cd45ab0c2227f8a845074cda01fdc0bd46a025be1c6fbc65777592de",
        ["LF9C102P"] = "d4d18ace4908071ee188222387da1c6cd2e1768835186efa542d327008b625fa",
        ["LF9D012h"] = "636f983472decdd95f1254180fc2f058ed42ce87c675541f965f7e1f8fc0ddaf",
        ["LF9G001T"] = "f430365e44c3c6096e0c61fef2c381edd2ac5a3dee9d126b93a2c6236d4fa449",
        ["LF9G002T"] = "96562cd8944fe4aad0eb44d934a6e3b0067c133182682f0e5ad80d11425ab418",
        ["LF9G003T"] = "f170e684939ae2428a1583e19994d262aba3fe0724533c620a0f94cc97cfa31c",
        ["LF9K000E"] = "3187f21925faf828b4d9bbd151c731eba8144ec4d048519e2ff008e2f44204ba",
        // Cars with a CVT.
        ["LF75500T"] = "6aa83a1134b6bf0c652f89af6dc3d73689919dbc76c322cdf98e10aa2a4567fa",
        ["LF75500A"] = "b355ad91c493bdd5b6601e074cf238aa004464cf329d6a3e0813125d7f84c875",
        ["LF75500G"] = "1ef8e995d8141a61f3ebb6f6c9541ac0efcc2fa36a5e20dc2e52efd724b21ae4",
        ["LF78200B"] = "7cc55908e9cdcb4978439ebc926d9238c3c739222ae2847db64c2ce596d8f24e",
        ["LF79110N"] = "de7d75449a3d870ae4210af136122627342f76c3f61c906b7f1020894c518a03",
        ["LF9C200N"] = "1b79fb62a330cf3753258eb34934b2b5caa14a91fa9290a233fd47f339b8ef92",
        ["LF9C200B"] = "bae649636902c4f07251908209ef963bfd794f9e9ad052cc1d22e1a428817b4a",
        ["LF9D030g"] = "5a2f899a68594d6e893cd44e21fd235400575f72ee41cb1c5716cc6691d5f16d",
        ["LF9G002S"] = "6346f92b9a35f7767be64f3cca20dcb1943d7a8a14fff0b33a5f7d4bf54eab45",
        ["LF9K000D"] = "66d107ab3a3eabbfe800f85055955df243d30b618065eea749981a4df58d4bb7",
    };

    private const int Boot = 0x6000, Twin = 0x1005C, Open = 0x1068E;
    private static readonly PopsLevel[] On = { PopsLevel.Mild, PopsLevel.Medium, PopsLevel.Loud, PopsLevel.Extreme };
    private static readonly string[] Tables = { WrxPops.DelayTable, WrxPops.HoldTable, WrxPops.OpenTable, WrxPops.ClosedTable };
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }

    private static void Each(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument New(byte[] r) => new("pops.bin", (byte[])r.Clone(), def, null);
        var doc = New(rom);
        check(doc.Pops?.CalIds.Contains(id) == true && doc.PopsNow == PopsLevel.Off && !doc.PopsOn && doc.WhyNoPops() == null, $"{id}: pops and bangs can be set, and the factory ROM has it off ({doc.PopsNow}, {doc.WhyNoPops()})");
        if (doc.Pops == null) return;

        // ---- each level from the factory ROM
        var at = new Dictionary<PopsLevel, byte[]>();
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var level in On)
        {
            var d = New(rom);
            d.SetPops(level);
            at[level] = (byte[])d.Work.Clone();
            all.AppendData(d.Work.AsSpan(Boot));
            var tune = d.BuildTune();
            var changed = d.ChangedTables();
            check(d.PopsNow == level && d.PopsOn && RomLayout.For(tune)!.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null && rom.AsSpan(0, Boot).SequenceEqual(tune.AsSpan(0, Boot)), $"{id}: {level} is set, with valid checksums, no signature and the same boot area");
            check(d.Added == null && d.Damaged == null && d.LightState == FeatureState.Off && !changed.Except(Tables).Any() && changed.Count == Tables.Count(t => d.Table(t) != null), $"{id}: {level} changes its own tables and nothing else ({string.Join("; ", changed)})");
            check(TuneChecks.Run(d) is [var w] && w == d.Pops!.About(level) && w.Contains($"set to {level}. The catalytic converter") && w.Contains("never on a car"), $"{id}: {level}: a save says what it does to the car, and nothing else ({string.Join(" | ", TuneChecks.Run(d))})");

            // The file on its own, as on a PC that has never seen the factory ROM.
            var again = New(tune);
            check(again.PopsNow == level && again.WhyNoPops() == null, $"{id}: a saved tune opens again at {level}");
            foreach (var next in On.Where(n => n != level)) again.SetPops(next);
            again.SetPops(PopsLevel.Off);
            check(RomCheck.Diff(rom, again.BuildTune(), Array.Empty<(int, int)>()).Count == 0, $"{id}: from there through the other levels to Off, it's the factory ROM again");
        }
        check(Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant() == Tested[id], $"{id}: they're the ROMs the emulator tested, byte for byte");

        doc.SetPops(PopsLevel.Extreme); doc.SetPops(PopsLevel.Mild);
        check(doc.Work.SequenceEqual(at[PopsLevel.Mild]) && doc.UndoText == "Set pops and bangs to Mild", $"{id}: Mild is the same after Extreme as on its own ({doc.UndoText})");
        doc.Undo();
        check(doc.PopsNow == PopsLevel.Extreme, $"{id}: undo goes back one level");
        doc.Undo(); doc.Redo(); doc.SetPops(PopsLevel.Off);
        check(doc.Work.SequenceEqual(rom) && doc.UndoText == "Turn off pops and bangs" && doc.ChangedTables().Count == 0 && TuneChecks.Run(doc).Count == 0, $"{id}: off gives back the factory ROM, with nothing left to say");
        doc.SetPops(PopsLevel.Off);
        check(doc.UndoText == "Turn off pops and bangs", $"{id}: off when it's off is no edit");

        // ---- beside the others, in either order
        var others = new (string Name, Action<TuneDocument, bool> Set)[]
        {
            ("launch control", (d, on) => d.SetLaunchControl(on ? new(4000, 4500) : null)),
            ("rolling launch", (d, on) => d.SetRollingLaunch(on ? new(4000, 4500) : null, on)),
            ("map switching", (d, on) => { if (on) d.SetMapSwitching(true, null, true, true, true); else d.SetMapSwitching(false); }),
            ("flex fuel", (d, on) => { if (on) { d.SetMapSwitching(true, null, true, true); d.SetFlexFuel(FlexSettings.Usual); } else d.SetMapSwitching(false); }),
            ("the DAM warning light", (d, on) => d.SetDamLight(on)),
        };
        bool cvt = doc.Pops.Automatic;
        if (cvt) others = new (string, Action<TuneDocument, bool>)[]
        {
            ("map switching", (d, on) => d.SetMapSwitching(on)),
            ("flex fuel", (d, on) => { if (on) d.SetFlexFuel(d.MapSwitching!.UsualFlex); else d.SetMapSwitching(false); }), others[^1],
        };
        if (doc.MapSwitching?.CanHaveFlex == false) others = others.Where(o => o.Name != "flex fuel").ToArray();
        foreach (var (name, set) in others)
        {
            var last = New(rom); set(last, true); var alone = (byte[])last.Work.Clone(); last.SetPops(PopsLevel.Extreme);
            var first = New(rom); first.SetPops(PopsLevel.Extreme); set(first, true);
            check(first.Work.SequenceEqual(last.Work) && first.PopsNow == PopsLevel.Extreme && first.Damaged == null && (first.Added != null || first.LightState == FeatureState.On), $"{id}: with {name}, both are on, and the order doesn't matter");
            check(!Enumerable.Range(0, rom.Length).Any(i => alone[i] != rom[i] && last.Work[i] != alone[i]), $"{id}: it writes over nothing of {name}");
            last.SetPops(PopsLevel.Off);
            check(last.Work.SequenceEqual(alone), $"{id}: turning it off leaves {name} as it was");
            set(first, false);
            check(first.Work.SequenceEqual(at[PopsLevel.Extreme]), $"{id}: turning {name} off leaves pops and bangs as it was");
        }

        // ---- numbers of the tuner's own
        if (doc.Table(WrxPops.DelayTable) is { } delay)
        {
            var own = New(rom);
            own.SetValues(delay, new[] { (63, 0.2) }, "test");
            check(own.PopsNow == null && !own.PopsOn && own.WhyNoPops() == null && !TuneChecks.Run(own).Any(w => w.StartsWith(PopsAndBangs.Name)), $"{id}: with the delay changed by hand it's none of the levels");
            own.SetPops(PopsLevel.Loud);
            check(own.Work.SequenceEqual(at[PopsLevel.Loud]), $"{id}: and a level replaces that");
            own.SetValues(delay, new[] { (63, 0.2) }, "test"); own.SetPops(PopsLevel.Off);
            check(own.Work.SequenceEqual(rom), $"{id}: and so does Off");
        }
        var axis = (byte[])rom.Clone(); axis[0x105DE + 2 * 9]++; RomLayout.For(axis)!.Checksum.Fix(axis);
        var unused = (byte[])rom.Clone(); unused[0x1071E] = 0; RomLayout.For(unused)!.Checksum.Fix(unused);
        check(new[] { axis, unused }.All(r => New(r).WhyNoPops()?.Contains("the levels don't fit it") == true && Says(() => New(r).SetPops(PopsLevel.Mild)) != null), $"{id}: a ROM with other axes, or with the tables turned off, is refused");
        if (cvt) { Cvt(check, id, rom, New, at); return; }
        // Loud, and the rows the factory numbers come from changed too: only the factory ROM still knows them.
        var lost = (byte[])at[PopsLevel.Loud].Clone(); lost[Twin + 20]++; RomLayout.For(lost)!.Checksum.Fix(lost);
        check(New(lost).PopsNow == PopsLevel.Loud && New(lost).WhyNoPops()?.Contains("can't find the factory numbers") == true && Says(() => New(lost).SetPops(PopsLevel.Off)) != null && doc.Pops.With(lost, PopsLevel.Off, rom) is var back && back.AsSpan(Open, 144).SequenceEqual(rom.AsSpan(Open, 144)) && back[Twin + 20] == lost[Twin + 20], $"{id}: without the factory numbers anywhere it won't guess, and with the factory ROM it finds them");
    }

    /// <summary>A CVT car's timing tables have other engine speeds, so a level moves rows. Everything that looks at those tables has to follow.</summary>
    private static void Cvt(Action<bool, string> check, string id, byte[] rom, Func<byte[], TuneDocument> open, Dictionary<PopsLevel, byte[]> at)
    {
        string[] timing = { WrxPops.OpenTable, WrxPops.ClosedTable };
        static double[] Speeds(byte[] r) => Enumerable.Range(0, 16).Select(i => (r[0x105DE + 2 * i] << 8 | r[0x105DF + 2 * i]) * 0.1953125).ToArray();
        // What the ECU makes of a table at an engine speed: a straight line between two rows, and the last row above it.
        static double Timing(byte[] r, int table, double rpm, int col)
        {
            var s = Speeds(r); int hi = Array.FindIndex(s, v => v >= rpm);
            double V(int row) => (sbyte)r[table + 16 * row + col] / 2.0;
            return hi < 0 ? V(15) : hi == 0 ? V(0) : V(hi - 1) + (V(hi) - V(hi - 1)) * (rpm - s[hi - 1]) / (s[hi] - s[hi - 1]);
        }
        var doc = open(rom);
        int[] tables = timing.Select(n => doc.Table(n)!.Codec.Address).ToArray();
        bool Same(byte[] a, byte[] b, int below) => tables.All(t => Enumerable.Range(4, below / 100 - 4 + 1).All(k => Enumerable.Range(0, 16).All(c => Math.Abs(Timing(a, t, k * 100, c) - Timing(b, t, k * 100, c)) < 1e-9)));
        check(On.All(l => Same(rom, at[l], WrxPops.Set.First(s => s.Level == l).TimingFrom - 400)) && On.All(l => !Same(rom, at[l], 6000)), $"{id}: every level leaves the timing alone at every engine speed below its own");

        // Seen beside the factory's, only what a level really changes is marked, and a table can go back on its own.
        doc.SetPops(PopsLevel.Extreme);
        var t0 = doc.Table(timing[0])!;
        check(Enumerable.Range(0, 7 * 16).All(i => !doc.IsCellChanged(t0, i)) && Enumerable.Range(7 * 16, 9 * 16).All(i => doc.IsCellChanged(t0, i)) && t0.Y!.Labels(doc.Work).Length == 16, $"{id}: at Extreme the rows from 2,400 rpm up are marked as changed, and the ones that only moved aren't");
        doc.RevertTable(t0);
        check(!doc.IsChanged(t0) && doc.IsChanged(doc.Table(timing[1])!) && doc.PopsNow == null && Enumerable.Range(4, 60).All(k => Enumerable.Range(0, 16).All(c => Math.Abs(Timing(doc.Work, tables[0], k * 100, c) - Timing(rom, tables[0], k * 100, c)) < 1e-9)), $"{id}: one timing table put back to stock has the factory's timing at every engine speed, though its rows are at others");
        doc.SetPops(PopsLevel.Off);
        check(doc.Work.SequenceEqual(rom), $"{id}: and Off still gives back the factory ROM");

        // A tune opened with a level in it, on a PC without the factory ROM, is compared with itself.
        var loud = (byte[])at[PopsLevel.Loud].Clone(); RomLayout.For(loud)!.Checksum.Fix(loud);
        var alone = open(loud);
        alone.SetPops(PopsLevel.Off);
        check(alone.BuildTune().SequenceEqual(rom) && Enumerable.Range(0, 11 * 16).All(i => !alone.IsCellChanged(alone.Table(timing[0])!, i)), $"{id}: turned off in a tune that came with it, the rows line up with the tune as it was");
        check(RomCompare.Differences(open(loud), open(rom)).Where(d => timing.Contains(d.Name)).ToList() is { Count: 2 } two && two.All(d => !d.CanCopy && d.Note.Contains("axis values differ")), $"{id}: another ROM with the rows elsewhere can't be copied from cell by cell");

        // Numbers of the tuner's own: kept in the rows that stay, and refused in the ones that would have to go.
        var own = open(rom);
        own.SetValues(own.Table(timing[0])!, Enumerable.Range(0, 16).Select(c => (c, 9.0)).ToList(), "test");
        var mine = (byte[])own.Work.Clone();
        check(own.PopsNow == PopsLevel.Off && own.WhyNoPops() == null, $"{id}: with the 400 rpm row changed it can still be set");
        own.SetPops(PopsLevel.Medium);
        check(own.PopsNow == PopsLevel.Medium && own.Values(own.Table(timing[0])!).Take(16).All(v => v == 9), $"{id}: the level keeps that row");
        own.SetPops(PopsLevel.Off);
        check(own.Work.SequenceEqual(mine), $"{id}: and so does Off");
        foreach (int row in new[] { 4, 6, 10, 13, 15 })
        {
            var no = open(rom); no.SetValues(no.Table(timing[1])!, new[] { (row * 16 + 3, 1.5) }, "test"); var before = (byte[])no.Work.Clone();
            check(no.PopsNow == null && no.WhyNoPops()?.Contains("Put both tables back to stock first") == true && Says(() => no.SetPops(PopsLevel.Mild)) != null && no.Work.SequenceEqual(before), $"{id}: with its own number in row {row + 1}, which a level would lose, it's refused and nothing changes");
            no.RevertTable(no.Table(timing[1])!);
            check(no.WhyNoPops() == null && no.Work.SequenceEqual(rom), $"{id}: and putting the table back to stock is the way out ({row + 1})");
        }
    }

    public static void Run(Action<bool, string> check, DefinitionLibrary lib, IEnumerable<string> files)
    {
        var seen = new HashSet<string>(); var offered = new List<string>(); var work = new List<(string Id, byte[] Rom, ResolvedDefinition Def)>();
        var all = files.Select(f => (File: f, Rom: File.ReadAllBytes(f))).ToList();
        foreach (var (f, rom) in all)
        {
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } match || match.RomId.InternalIdString is not { } id || !seen.Add(id)) continue;
            if (!Tested.ContainsKey(id)) { if (PopsAndBangs.For(rom) != null) offered.Add(id); continue; }
            if (rom.AsSpan(0, Boot).IndexOfAnyExcept((byte)0xFF) < 0) all.First(a => a.Rom.Length == rom.Length && RomLayout.For(a.Rom)!.Checksum.IsValid(a.Rom)).Rom.AsSpan(0, Boot).CopyTo(rom);
            work.Add((id, rom, lib.Resolve(match)));
        }
        if (seen.Count == 0) { Console.WriteLine("SKIP  pops and bangs: no WRX ROMs here"); return; }
        var results = new List<(bool Ok, string Name)>[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => { var l = results[i] = new(); Each((ok, name) => l.Add((ok, name)), work[i].Id, work[i].Rom, work[i].Def); });
        foreach (var (ok, name) in results.SelectMany(r => r)) check(ok, name);
        check(Tested.Keys.All(seen.Contains), $"pops and bangs: every ROM it was worked out for was checked ({string.Join(", ", Tested.Keys.Where(k => !seen.Contains(k)))})");
        check(offered.Count == 0, $"pops and bangs: no other WRX ROM here is offered it ({string.Join(", ", offered)})");
        check(new[] { false, true }.All(cvt => PopsAndBangs.All.Where(m => m is WrxPops && m.Automatic == cvt).SelectMany(m => m.CalIds).Order().SequenceEqual(MapSwitching.All.Where(m => m.Turbo && m.Automatic == cvt).SelectMany(m => m.CalIds).Order())) && PopsAndBangs.All.Where(m => m is WrxPops && m.Automatic).SelectMany(m => m.CalIds).Count() == 10, "pops and bangs: it's there for the same calibrations as map switching, and for ten with a CVT");
        check(WrxPops.Set.Select(l => l.Level).SequenceEqual(On) && WrxPops.Set.Zip(WrxPops.Set.Skip(1)).All(p => p.First.Seconds < p.Second.Seconds && p.First.Timing > p.Second.Timing && p.First.From >= p.Second.From) && WrxPops.Set.All(l => l.Seconds <= 2.55 && l.Timing >= -25), "pops and bangs: each level is more than the one before, and none is past what the ECU can store or fire at");

        var (first, bytes, def) = work[0];
        TuneDocument New() => new("on.bin", (byte[])bytes.Clone(), def, null);
        var on = New(); on.SetPops(PopsLevel.Loud);
        var diffs = RomCompare.Differences(on, New());
        check(diffs[0].Name == PopsAndBangs.Name && diffs[0].Note == "Loud here, Off there" && !diffs[0].CanCopy && diffs.Skip(1).All(d => Tables.Contains(d.Name)), $"{first}: comparing with a ROM without it says so, and then lists its tables ({string.Join(", ", diffs.Select(d => d.Name + " " + d.Note))})");
        check(on.Copy().PopsNow == PopsLevel.Loud && !AiLimits.Allowed(on).Intersect(Tables).Any(), $"{first}: a copy of the tune has it too, and the AI helper may not change its tables");
        string Told(TuneDocument d) => new AiHelper(() => new AiState(d, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false)).Call("pops", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text;
        check(Told(on).Contains("Pops and bangs is set to Loud: with a warm engine, after a lift from 3,000 rpm or more the fuel stays on for 1.7 s and is fired at about -18°"), $"{first}: the AI helper is told that it's on");
        on.SetPops(PopsLevel.Off);
        check(!Told(on).Contains(PopsAndBangs.Name), $"{first}: and not when it's off");
    }
}
