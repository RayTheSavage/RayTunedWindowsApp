using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>
/// Launch control, map switching, pops and bangs and the DAM warning light in the US BRZ, FR-S and 86, on every ROM they were worked out for. These
/// cars have no turbo, so nothing may speak of boost, and nothing that needs it may be offered.
/// </summary>
static class BrzFeatureChecks
{
    /// <summary>
    /// The factory ROMs with map switching, with the DAM warning light, with the four levels of pops and bangs one after another, with map switching that starts
    /// on the last map and lets a phone set the launch rpm of a manual, the light and Extreme together, and on a manual with launch control. They're made by the tools that made the ROMs the emulator tested, and counted from
    /// 0x8000 up. RayTuned has to make exactly these, or that testing doesn't count.
    /// </summary>
    private static readonly Dictionary<string, string[]> Tested = new()
    {
        ["ZA1JB01C"] = new[] { "0d93903bede9ce11386b49858f37cd411b1e7dc2624906c2c3693f11574118ec", "46a83c4fda8c5e3ac46189b95c5261e1d3f0777c550185f57fb95941b0143056", "6e420c44ec3680de49c0ca73b28b4f221961e2dc141af8285535c829a495ee10", "1682801959442f4257bdea5738038c54587a7ce411fd3d27dbec54a61afbd2da", "ec6611febce7b090e735f96c73a62cb5a497ab45fdc145b0816f2d575c3135cd" },
        ["ZA1JD00C"] = new[] { "b27549233647c6b8cbd3cdd8b579cf64e20662e7c1e6506d1922d84e4aac3a6d", "5d274564cfe25b3f8dbcab86bcc05d9783e9dfd58d5e68d4d3e7dc905ee679be", "e1eb30758d061dc1f23d462b0c66be243eb903de9c9bda904f2757a25824fa07", "2e5e74382dafd8412961f0de82d8c1b3a3d976f3654eeeba7e0b9cd5094f9769", "1145f13f5863c6df397255219c415f25e6c2ab100ec111cd5ee6c6725741d616" },
        ["ZA1JF40C"] = new[] { "f73337168bb43407c4b363d1fd593b95661f1fde7cec05e0f90ac85f8371f923", "270e29d3f304e2c507a344d337e2dbf3f2e40b34c37587e3bef6bbe156dd8393", "25b459c45f051ceeacfe4e4be219b69c36dac578db233b60b643b22ff6d70890", "a23688a6224d674f122a8219c528488054b8ec6fd33b14e747b38e11ad36bbac", "c336bb7b16b8f68d95593d6d14e5813aeae95432c28afdbb037e844658169f9f" },
        ["ZA1JK00C"] = new[] { "efa0ef6c400b7785392dc6fe4dadcaac1b3cf7fec56e51aa285e9783c642b110", "736223160c0695cd7c2e2c994a77758dbd42ef49b42c49fc0c3758e7a6370f13", "246c1e2f2623465a17df456a79a14182919b2a9dcd613387c0086a4f7ed7d6bd", "6f24df1dd12567c3a90df5aeaf74ec3d232fc9154a327c76af17ad4c3f654891", "95edd497144d5933a06713a0ef6ab1da88b9c31f16bbb8f3c6a24736d6eb0b19" },
        ["ZA1JN10C"] = new[] { "a5765b6f420a301b92fdfee63f834b12a56727408c57fbdc94f52c06acb3c9b8", "98ba587c0f1a47c995f7a5ddc34b86c16f2526b907a4071bfef4f9db8ea7e8ad", "f63c538d842703da37ce1f76a6dd6dcb78a617d6dcb94287bba8c96bc47298b5", "1cc6b2f018673b2d3b742340a493afcfeef06b6d87a161c15826ad0038a43d9d", "1f81e7e62150430ee4e155bc28621af087585490b2d4cef437283410d20586db" },
        ["ZA1JN20C"] = new[] { "46fddf6b893f927c5bfc199058a30223193dabfd5a4b989aa1bad5a37dd4695f", "f8f5e7c5d7aaeccb2bd127e5d96019060ce0fe1e43b6dd12dd48df78aa32a890", "5f7c620b79025c2b6ccd65f5e2a267404c085cfe53df9e1c72d40f61cb9ccf99", "466cae6dc0580ec9f6811c45073ea8cb0917d4c269146ae6d04b48b1e4ff5c7e", "78275be253be636195a452c88c627e89adc0acbeb87d0d27f533b2109806c077" },
        ["ZA1JS10C"] = new[] { "cecfe2290b906de2ab2b18fa569747488ebd0ea0cce7b81d3273329173f1e710", "94d76dbe7675638875652873918a4128372be18ccfd720733d97f1a018bf2f7a", "0bb87df969f183631f9a640f3a9645289ddf894ab2cbaae521f9f5753de775a7", "bed448dd7b5a68a8cd3551a3314fd4aa7aebaa876941a29fb1d680aa876d86e2", "359e671d9facaf0d0c555263badd6ac969c58ef787b8efdf43b1cec76ae8fb14" },
        ["ZA1JV00C"] = new[] { "e5df74151f3b8f37b00d9103bd1dc9b79af4139a4223a686c6d458ebdfd55806", "bbdaf5d2f47e3e478f4e79eddd6d663b9d75e7dd13888372dfe102bcb8f68347", "5fc48933ed7b56553addd7ac5cf62efe70ce9d887c9af1c4a618f272a6bea37d", "8cfc8df3e478106acf8ce8920348a701fb2ef60b4a47eb031ea2d14e5e4990f6", "9900d1d5ad9e1952c7d02d0b299018d56218c5680db8593bc7f5f05e7e0c8983" },
        ["ZA1JB01D"] = new[] { "9f101cd62f9235f83120fafd97a9a651a5c7bcd322689f620fe8b257e78b0fb8", "37c2653bfb3d2a75fbb4671197883f7f50fc1e063e4958f371e00e1df17205ea", "546a27f21f248fa151d06e306f6c1aa6bf0d1f490344519457f01615bfe13745", "0441cc1f275798136396c280220e866307e3aa624f371fa4396bb6236fb5de71" },
        ["ZA1JF00D"] = new[] { "e5a9f037094b1f6f66a297ae18ad008c57b3bcf9a4e292e22d4444f4431d43ac", "8bf9b30bab1dc21e5ebf793092784af69389ffeffee0313fb005dbfcb61fe7f1", "8ac04aa013223d548046f7a2eebb22a5d38bea534bde218163b5dc988222ef12", "e8f09d1acb397880b2d87ffa218f19faab2781ca2c47fde5a97e203a717bb176" },
        ["ZA1JV01D"] = new[] { "bc75339b73f38b477ca21895c0dbc4d9ca0cd9b410f877bf03c9c283d2b963f3", "0375c45c354409bd60a7bbe4aa63c033dd32e7e54d482ee53b0ebae0020f3d24", "f2ed28674e4ab879833c3b70d9838c7922ba32bae19e80047c02dc4a3c6ebfd2", "fba25b5e680b09fcab9600c284e2a2aa2099159c47f3187e1fe54ac14f1418f0" },
    };

    /// <summary>
    /// The same for flex fuel: one fingerprint for the ROMs with each kind of ethanol sensor in turn, on a manual first without a launch rpm from a phone and
    /// then with, and one for the ROM that had everything in it at once for the emulator's drives.
    /// </summary>
    private static readonly Dictionary<string, (string Sensors, string Every)> TestedFlex = new()
    {
        ["ZA1JB01C"] = ("0b998962ed6d23f87992d5678c59b3c27c668b894c4406d4df66e69df86fb2bc", "86ed3b59d2dfeeeaa627c953221a899d6bc95dd8eba272f568e3902886e5e400"),
        ["ZA1JD00C"] = ("a5e81d9d99439f79885ce508a99092de6e6602663161d813dbed45c320fc3418", "dc149e6fe462ab5a942c97bd6a86adf4e6ab06dafe755b02ffc090ffeac5204e"),
        ["ZA1JF40C"] = ("62c1bc8a64f9ea91aabdc48b5162ee9382157ec0566b11b02fbcc93f340140c2", "08c8845e7902be5f56d240221ce033cf21d4b52cc540647a41f641eea5970fdc"),
        ["ZA1JK00C"] = ("80f084066e100916c654719db2c446f73935e97431e9482f13c53800fc885a82", "f00613d9080096c5c532214614e00bcb643e7fa0ad3cd065a76e49b918884a85"),
        ["ZA1JN10C"] = ("ba683e4169f3f9c800f4ba0b489afbeff2e515cac2f8753f9dfe1beb65d558bf", "24f1a8aa7dcaf0c22810f586d10580f65feac2e8ea8a6b7c1c890ddad90e0b32"),
        ["ZA1JN20C"] = ("d8707c54ef222f3af5d499503e4ae78083ce6e5a814b89fde76c10207e855511", "e1c555ff102974b1010dbdd123cc46c27c916a63c7e8f9434de71daa2945c15e"),
        ["ZA1JS10C"] = ("303f2b6fdc38a5cb3c7145086de67c1607975b1b8cc62415c0bb54a74da77c09", "5b46de1d5af504197a7fd656a3a6cf78ac4dc0d43474f6c6a6fc06048499c4d4"),
        ["ZA1JV00C"] = ("95871b177cce5443e406c51c6925147c47d205bbc693afc8a6506dd833eda483", "39c95cf3bcf5030e9f109e3f7232ef56c8b37acbcf1bdde7d5ae5c31a3dda18d"),
        ["ZA1JB01D"] = ("53bd0e282c20207db1954434d91792aa120388f4341a63d8969c3050b5474e97", "4f450118d8f62c883219dc51899760662ba6396733b05cff17760a541afb0090"),
        ["ZA1JF00D"] = ("9112813c18c19830f55e6032bcd617f5411dac42e93258fa7a4ddceac818a9c5", "75dbaeba8595cba22234c6f0573de0d24e0eb13b4350d63271fb9a40732fd28c"),
        ["ZA1JV01D"] = ("ebac6b67fe2c3e53e71bec763611f5f62a6cdb833b7637e106c4fe44dfdc9bc5", "6f330a084e2b4f58176fc91c1247eb1c6d41c1a5337b47c1cc0f37d4b485fd03"),
    };
    /// <summary>The ethanol sensors these cars can have, in the order of those ROMs.</summary>
    private static readonly FlexSettings[] Sensors = { FlexSettings.Usual, FlexSettings.Usual with { Box = CanBox.MissionControl }, FlexSettings.Usual with { Input = EthanolInput.EvapPressure } };
    private static readonly FlexSettings Strong = Sensors[2] with { Full = 70, Limit = 95 };

    private const int Boot = 0x8000, SettingsAt = 0xE5700;
    private static readonly PopsLevel[] On = { PopsLevel.Mild, PopsLevel.Medium, PopsLevel.Loud, PopsLevel.Extreme };
    private static readonly string[] Shared = { "Number of Maps", MapSwitching.LastMapTable, "Map Change Hold Time" };
    private static readonly string[] PerMap = { LaunchControl.FirstTable, "Launch and Flat-Foot Pedal", "Launch Top Speed", "Flat-Foot Shift RPM", "Flat-Foot Lowest Speed" };
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b.AsSpan(Boot))).ToLowerInvariant();

    private static void Each(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r) => new("brz.bin", (byte[])r.Clone(), def, null);
        var doc = Open(rom); var tested = Tested[id];
        bool manual = tested.Length == 5;
        bool Whole(TuneDocument d) { var t = d.BuildTune(); return RomLayout.For(t)!.Checksum.IsValid(t) && RayTuneBlock.Find(t) == null && rom.AsSpan(0, Boot).SequenceEqual(t.AsSpan(0, Boot)); }
        double[] V(string n) => doc.Values(doc.Table(n)!);
        if (doc.MapSwitching is not { Turbo: false } maps || doc.Light == null || doc.Pops is not BrzPops pops) { check(false, $"{id}: it has map switching, the light and pops and bangs"); return; }
        check(maps.Automatic != manual && pops.Automatic != manual && (doc.Launch != null) == manual && doc.Rolling == null && doc.GearLimits == null, $"{id}: launch control is only there with a manual gearbox, and rolling launch and boost by gear not at all");
        check(maps.CanHaveFlex && doc.WhyNoFlex() == null && maps.CanHavePhone == manual && maps.WhyNot(rom) == null && doc.WhyNot(maps) == null && doc.WhyNoLight() == null && doc.WhyNoPops() == null, $"{id}: everything else can be turned on ({doc.WhyNot(maps)}{doc.WhyNoLight()}{doc.WhyNoPops()})");
        check(new[] { maps.NotProven, doc.Launch?.NotProven ?? maps.NotProven }.All(n => n.Contains("only run in an emulator, never in a real ECU") && !n.Contains("WRX") && !n.Contains("CVT")) && maps.NotProven.Contains("launch control") == manual, $"{id}: it says how far they've been tried ({maps.NotProven})");

        // ---- launch control
        if (doc.Launch is { } launch)
        {
            double limit = launch.RevLimit(rom);
            check(limit is > 7000 and < 7600 && launch.HighestRpm(rom) is var top && top < limit && top >= limit - 100, $"{id}: it knows the rev limit ({limit:0})");
            doc.SetLaunchControl(new(4000));
            check(Sha(doc.Work) == tested[4] && doc.LaunchOn && Whole(doc) && doc.ChangedTables().Count == 0, $"{id}: launch control is the ROM the emulator tested, with valid checksums and the same boot area");
            check(PerMap.All(n => doc.Table(n) != null) && V(PerMap[0])[0] == 4000 && Math.Abs(V("Launch and Flat-Foot Pedal")[0] - 60) < 0.5 && V("Launch Top Speed")[0] == 5 && V("Flat-Foot Lowest Speed")[0] == 20 && doc.Definition.Tables.Count(t => t.Category == doc.Launch.Folder) == PerMap.Length, $"{id}: its five settings appear");
            doc.SetLaunchControl(new(4500, 5000));
            check(launch.Read(doc.Work) == new LaunchSettings(4500, 5000) && Says(() => doc.SetLaunchControl(new(launch.HighestRpm(rom) + 50))) != null && Says(() => doc.SetLaunchControl(new(1950))) != null, $"{id}: both speeds can be set, and none at the rev limit or under 2,000");
            doc.SetMapSwitching(true, launch.Read(doc.Work).Rpm);
            check(doc.MapsOn && !doc.LaunchOn && V(PerMap[0]).SequenceEqual(Enumerable.Repeat(4500.0, 4)), $"{id}: map switching takes its place, with its rpm for every map");
            doc.SetMapSwitching(false);
            check(doc.Work.SequenceEqual(rom), $"{id}: and turning that off gives back the factory ROM");
        }
        else check(Says(() => doc.SetLaunchControl(new(4000))) != null && Says(() => doc.SetMapSwitching(true, 4000)) == maps.NoLaunch && maps.NoLaunch.Contains("an automatic gearbox") && !maps.NoLaunch.Contains("rolling") && doc.Work.SequenceEqual(rom), $"{id}: a launch is refused");
        check(Says(() => doc.SetRollingLaunch(new(4000))) != null && Says(() => doc.SetMapSwitching(true, null, true)) != null && (manual || Says(() => doc.SetMapSwitching(true, null, null, false, true)) == maps.NoLaunch) && doc.Work.SequenceEqual(rom) && !doc.MapsOn, $"{id}: so is a rolling launch, and with an automatic a launch rpm from a phone, and nothing changes");

        // ---- map switching
        int plain = doc.Definition.Tables.Count;
        doc.SetMapSwitching(true);
        check(Sha(doc.Work) == tested[0] && doc.StateOf(maps) == FeatureState.On && Whole(doc) && doc.ChangedTables().Count == 0, $"{id}: map switching is the ROM the emulator tested, with valid checksums and the same boot area, and changes no table ({string.Join(", ", doc.ChangedTables().Take(3))})");
        var added = doc.Definition.Tables.Skip(plain).ToList(); var own = added.Where(t => t.Name.EndsWith(']')).ToList();
        var bad = own.Where(t => doc.Table(t.Name) is not { } mine || doc.Table(t.Name[..t.Name.LastIndexOf(" [Map ", StringComparison.Ordinal)]) is not { } one || !doc.Values(one).SequenceEqual(doc.Values(mine))).Select(t => t.Name).ToList();
        check(maps.Maps == 4 && own.Count >= 33 && own.Count % 3 == 0 && bad.Count == 0, $"{id}: its {own.Count} other tables appear, and start the same as map 1 ({bad.FirstOrDefault()})");
        check(new[] { "Base Timing", "Knock Correction Advance Max", "Primary Open Loop Fueling", "Requested Torque (Accelerator Pedal)", "Exhaust Cam Target" }.All(n => new[] { 2, 3, 4 }.All(m => doc.Table(MapSwitching.NameIn(n, m)) != null)), $"{id}: timing, fuel, torque and cams are among them");
        check(added.Except(own).Select(t => t.Name).SequenceEqual(manual ? PerMap.Concat(Shared) : Shared) && V("Number of Maps")[0] == 4 && Math.Abs(V("Map Change Hold Time")[0] - 1) < 0.01 && !doc.StartsOnLastMap && !doc.RollingWorks && !doc.PhoneRpm, $"{id}: its own settings are there and no others ({string.Join(", ", added.Except(own).Select(t => t.Name))})");
        if (manual) check(PerMap.All(n => doc.Table(n)!.Codec.Count == 4) && V(PerMap[0]).All(v => v == 4000) && V("Flat-Foot Shift RPM").All(v => v > 12000), $"{id}: each map has its own launch settings, and flat-foot shift is off");
        var spans = own.Select(t => doc.Table(t.Name)!.Codec).OrderBy(c => c.Address).ToList();
        check(spans.Zip(spans.Skip(1)).All(p => p.First.Address + p.First.Size <= p.Second.Address), $"{id}: none of them overlap");
        check(Says(() => doc.SetMapRolling(true)) != null && (manual || Says(() => doc.SetPhoneRpm(true)) == maps.NoLaunch) && Sha(doc.Work) == tested[0], $"{id}: what this car can't have is refused, and nothing changes");
        var off = (byte[])doc.Work.Clone(); doc.SetStartOnLastMap(true);
        check(doc.StartsOnLastMap && V(MapSwitching.LastMapTable)[0] == 1 && doc.StateOf(maps) == FeatureState.On && Enumerable.Range(0, off.Length).Count(i => off[i] != doc.Work[i]) == 1 && doc.Work[SettingsAt + 0x1B] == 1 && Open(doc.BuildTune()).StartsOnLastMap, $"{id}: it can start on the last map, which is one byte of its settings");
        doc.SetStartOnLastMap(false);
        check(doc.Work.SequenceEqual(off), $"{id}: and always on map 1 again");
        if (manual) Phone(check, id, rom, doc, maps, Open);

        const string Torque = "Requested Torque (Accelerator Pedal)";
        var before = (byte[])doc.Work.Clone();
        var two = doc.Table(MapSwitching.NameIn(Torque, 2))!;
        doc.SetValues(two, new[] { (30, doc.Values(two)[30] + 10) }, "test");
        check(doc.ChangedTables().SequenceEqual(new[] { two.Name }) && Enumerable.Range(0, before.Length).Where(i => before[i] != doc.Work[i]).All(i => i >= two.Codec.Address && i < two.Codec.Address + two.Codec.Size) && doc.StateOf(maps) == FeatureState.On, $"{id}: a table in map 2 can be edited, and map 1 stays");
        doc.CopyMap(2, 4);
        check(doc.Values(doc.Table(MapSwitching.NameIn(Torque, 4))!).SequenceEqual(doc.Values(two)) && !V(Torque).SequenceEqual(doc.Values(two)), $"{id}: a map can be copied to another");
        doc.Undo(); doc.Undo();
        check(doc.Work.SequenceEqual(before), $"{id}: and undo takes both back");
        var again = Open(doc.BuildTune());
        check(again.MapsOn && again.StateOf(maps) == FeatureState.On && again.Definition.Tables.Count == doc.Definition.Tables.Count, $"{id}: a saved tune opens again with its maps");
        again.SetMapSwitching(false);
        check(again.BuildTune().SequenceEqual(rom), $"{id}: turned off, it's the factory ROM again");
        var hurt = (byte[])doc.Work.Clone(); hurt[0xE5508] ^= 1; RomLayout.For(hurt)!.Checksum.Fix(hurt);
        check(Open(hurt) is { MapsOn: false } broken && broken.Damaged == broken.MapSwitching && TuneChecks.Run(broken).Contains(maps.NotWhole), $"{id}: one wrong bit in our code, and it's called damaged");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: turning it off here gives back the factory ROM too");

        // ---- the DAM warning light
        doc.SetDamLight(true);
        check(Sha(doc.Work) == tested[1] && doc.LightState == FeatureState.On && Whole(doc), $"{id}: the DAM warning light is the ROM the emulator tested");
        string table = DamLight.StartTableIn(doc);
        check(table == "Knock Learning Initial Value" && DamLight.StartIn(doc) is { } start && Math.Abs(start - 0.7) < 1e-6 && DamLight.AboutStart(doc) is { } about && about.Contains(table) && TuneChecks.Run(doc).Any(w => w.Contains(table)), $"{id}: the factory starts DAM at 0.70, and it names the table for that ({table}, {DamLight.StartIn(doc)})");
        doc.SetValues(doc.Table(table)!, new[] { (0, 1.0) }, "test");
        check(DamLight.StartIn(doc) == 1 && DamLight.AboutStart(doc) == null, $"{id}: at 1 it has nothing more to say");
        // These cars' own world calls it IAM. Nothing a tuner reads here may say DAM.
        doc.Undo();
        string[] said = { doc.UndoText ?? "", doc.Light!.Name, doc.Light.NotProvenIn(doc.Work), doc.Light.Broken, DamLight.AboutStart(doc) ?? "", string.Join(" ", TuneChecks.Run(doc)) };
        check(said[0] == "Turn on the IAM warning light" && said[4].StartsWith("This tune starts IAM at 0.70") && said.All(s => s.Contains("IAM") && !s.Contains("DAM")), $"{id}: it's the IAM warning light here, never DAM ({said.FirstOrDefault(s => !s.Contains("IAM") || s.Contains("DAM"))})");
        doc.SetDamLight(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: off gives back the factory ROM");

        Flex(check, id, rom, Open, maps, manual);
        Pops(check, id, rom, Open, pops, tested[2]);

        // ---- all of it together, in any order
        var orders = new[] { "mlp", "mpl", "lmp", "lpm", "pml", "plm" };
        TuneDocument All(string order)
        {
            var d = Open(rom);
            foreach (char c in order) { if (c == 'm') d.SetMapSwitching(true, null, null, true, manual); else if (c == 'l') d.SetDamLight(true); else d.SetPops(PopsLevel.Extreme); }
            return d;
        }
        var every = orders.Select(All).ToList();
        check(every.All(d => Sha(d.Work) == tested[3] && d.MapsOn && d.LightState == FeatureState.On && d.PopsNow == PopsLevel.Extreme && d.StartsOnLastMap && d.PhoneRpm == manual && Whole(d)), $"{id}: with map switching, the light and pops together it's the ROM the emulator drove, whatever the order");
        foreach (var (d, order) in every.Zip(orders))
            foreach (char c in order) { if (c == 'm') d.SetMapSwitching(false); else if (c == 'l') d.SetDamLight(false); else d.SetPops(PopsLevel.Off); }
        check(every.All(d => d.Work.SequenceEqual(rom)), $"{id}: and with all of it off again it's the factory ROM");
        var whole = new[] { "mflp", "plfm", "fmpl", "lpmf" }.Select(order =>
        {
            var d = Open(rom);
            foreach (char c in order) { if (c == 'm') { if (d.MapsOn) { d.SetStartOnLastMap(true); if (manual) d.SetPhoneRpm(true); } else d.SetMapSwitching(true, null, null, true, manual); } else if (c == 'f') d.SetFlexFuel(Strong); else if (c == 'l') d.SetDamLight(true); else d.SetPops(PopsLevel.Extreme); }
            return d;
        }).ToList();
        check(whole.All(d => Sha(d.Work) == TestedFlex[id].Every && d.Flex == Strong && d.LightState == FeatureState.On && d.PopsNow == PopsLevel.Extreme && d.StartsOnLastMap && d.PhoneRpm == manual && Whole(d)), $"{id}: with flex fuel as well it's the ROM the emulator drove, whatever the order");
        foreach (var d in whole) { d.SetPops(PopsLevel.Off); d.SetMapSwitching(false); d.SetDamLight(false); }
        check(whole.All(d => d.Work.SequenceEqual(rom)), $"{id}: and all of that comes out again too");
    }

    /// <summary>Flex fuel, from a CAN box or on the EVAP pressure sensor's wire: the ROMs the emulator tested, what a box and a wire each change in the factory program, and what's refused.</summary>
    private static void Flex(Action<bool, string> check, string id, byte[] rom, Func<byte[], TuneDocument> open, MapSwitching maps, bool manual)
    {
        var doc = open(rom); doc.SetMapSwitching(true, null, null, true); var plain = (byte[])doc.Work.Clone(); int copies = doc.Definition.Tables.Count(t => t.Name.EndsWith(" [Map 4]"));
        var all = new System.Text.StringBuilder(); bool good = true, back = true; var made = new List<byte[]>();
        foreach (bool phone in manual ? new[] { false, true } : new[] { false })
        {
            if (manual) doc.SetPhoneRpm(phone);
            var before = (byte[])doc.Work.Clone();
            foreach (var s in Sensors)
            {
                doc.SetFlexFuel(s); all.Append(Sha(doc.Work)); made.Add((byte[])doc.Work.Clone());
                var again = open(doc.BuildTune());
                good &= doc.Flex == s && doc.PhoneRpm == phone && doc.StateOf(maps) == FeatureState.On && again.Flex == s && again.StateOf(maps) == FeatureState.On && RomLayout.For(again.Work)!.Checksum.IsValid(again.Work) && rom.AsSpan(0, Boot).SequenceEqual(again.Work.AsSpan(0, Boot)) && doc.ChangedTables().SequenceEqual(new[] { MapSwitching.LastMapTable });
            }
            doc.SetFlexFuel(null);
            back &= !doc.FlexOn && doc.StateOf(maps) == FeatureState.On && doc.Values(doc.Table("Number of Maps")!)[0] == 3;
            doc.SetValues(doc.Table("Number of Maps")!, new[] { (0, 4.0) }, "test");
            back &= doc.Work.SequenceEqual(before);
        }
        check(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(all.ToString()))).ToLowerInvariant() == TestedFlex[id].Sensors, $"{id}: flex fuel with each sensor is what the tool behind the emulator tests makes");
        check(good, $"{id}: each of them is whole, opens again as it was set, and changes no table of the factory's");
        if (manual) doc.SetPhoneRpm(false);
        check(back && doc.Work.SequenceEqual(plain), $"{id}: turning flex fuel off leaves map switching as it was, but for the last map, which can't be picked until you say so");

        // In the factory program a box and a wire differ in three places: the sensor's scale, and the message the ECU listens for and what it does with it.
        var places = Enumerable.Range(Boot, 0xE5000 - Boot).Concat(Enumerable.Range(0x100000, rom.Length - 0x100000)).Where(i => made[0][i] != made[2][i] && i < 0x13FF00).ToList();
        int list = Enumerable.Range(0xC000, 0x1800).First(i => i % 4 == 0 && Bytes.U32(rom, i) == 0x720 && Bytes.U32(made[0], i) == 0x0EC), scale = places.First(i => i >= 0x100000);
        check(Bytes.U32(made[1], list) == 0x0E1 && Bytes.U32(made[2], list) == 0x720 && places.Count(i => i < 0xE5000) is 3 or 4 && places.Where(i => i >= 0x100000).All(i => i < scale + 8) && Bytes.U32(rom, scale) == 0x43099D71 && Bytes.U32(made[2], scale) == 0 && Bytes.U32(made[2], scale + 4) == BitConverter.SingleToUInt32Bits(760) && Bytes.U32(made[0], scale) == 0x43099D71,
            $"{id}: a CAN box only changes the message the ECU listens for, and the wire only its own sensor's scale, which gives a steady 760 mmHg ({places.Count} bytes, list at {list:X}, scale at {scale:X})");

        doc.SetFlexFuel(FlexSettings.Usual with { Box = new CanBox(0x65E, 2, 0.5) });
        check(Bytes.U32(doc.Work, list) == 0x65E && doc.Flex?.Box.Id == 0x65E && doc.StateOf(maps) == FeatureState.On, $"{id}: a box on another ID gets that one in both places");
        var hurt = (byte[])doc.Work.Clone(); hurt[list + 3] = 0x5D; RomLayout.For(hurt)!.Checksum.Fix(hurt);
        check(open(hurt) is { MapsOn: false } broken && broken.Damaged == broken.MapSwitching, $"{id}: when the two don't agree, it's called damaged");
        var was = (byte[])doc.Work.Clone();
        check(new[] { EthanolInput.LeftTumbleValve, EthanolInput.RightTumbleValve, EthanolInput.RearO2 }.All(i => !maps.Takes(i) && Says(() => doc.SetFlexFuel(FlexSettings.Usual with { Input = i })) is { } no && no.Contains("no such wire"))
            && new[] { 0x14A, 0x3D7, 0x4C1, 0x63B, 0x360, 0x720, 0x7E0 }.All(x => Says(() => doc.SetFlexFuel(FlexSettings.Usual with { Box = new CanBox(x) })) == $"The car uses CAN ID {x:X3} itself. Set the box to another one.") && doc.Work.SequenceEqual(was), $"{id}: wires this car doesn't have and IDs it uses itself are refused, and nothing changes");

        doc.SetFlexFuel(Strong);
        var ethanol = doc.Definition.Tables.Where(t => t.Name.EndsWith(" [Ethanol]")).ToList();
        check(ethanol.Count == copies && copies >= 11 && ethanol.All(t => AddedCode.Adds(t) && doc.Table(t.Name) != null) && doc.MapsToPick == 3 && doc.Table("Number of Maps")!.Codec.Scaling.Max == 3 && doc.Values(doc.Table(MapSwitching.FuelTable)!) is { Length: 14 } fuel && Math.Abs(fuel[0] + 3.8) < 0.06 && doc.Table(MapSwitching.FirstEthanolTable) != null
            && (!manual || doc.Values(doc.Table(PerMap[0])!).Length == 3), $"{id}: its last map is the ethanol map, with {ethanol.Count} tables, and the fuel for each ethanol content can be set");
        var said = TuneChecks.Run(doc);
        check(said.Any(w => w.Contains("up to 95% ethanol") && w.Contains(MapSwitching.FuelNotTested)) && maps.NotProvenIn(doc.Work) is { } tried && tried.Contains("flex fuel are on. None of it has run in a real ECU, only in an emulator. A wrong ethanol reading") && tried.Contains("bench ECU") && !tried.Contains("WRX") && !said.Any(w => w.Contains("about 30%")), $"{id}: it says how far it's been tried, and nothing of what a WRX's fuel system can do");

        // The practice ECU, and a real one in the same way: the mark says it's there, then the six values are read from where this car has them.
        var ecu = new SimulatedEcu(() => rom); using (new SimulatedDrive(ecu, (Strong, maps))) { }
        ecu.EngineRpm = 3000; byte[] six = { 26, 1, 80, 78, 107, 0 }; for (int i = 0; i < 6; i++) ecu.PokeRam(EthanolChannels.BrzRam + i, six[i]);
        bool Asked(SimulatedEcu e) { var cable = new SimulatedTransport(e); cable.OpenAsync().GetAwaiter().GetResult(); try { return EthanolChannels.AreInAsync(new EcuClient(new CanLink(cable)), maps).GetAwaiter().GetResult(); } finally { cable.CloseAsync().GetAwaiter().GetResult(); } }
        check(Asked(ecu) && !Asked(new SimulatedEcu(() => rom)) && !Asked(new SimulatedEcu(() => rom) { FlexFuel = true }), $"{id}: the ECU is asked for flex fuel by its mark, and without it the answer is no");
        check(EthanolChannels.For(maps).Select(p => (p.Id, p.Name, ((ParamSource.SubUds)p.Source).Address)).SequenceEqual(EthanolChannels.All.Select((p, i) => (p.Id, p.Name, EthanolChannels.BrzRam + i))) && EthanolChannels.For(MapSwitching.For("LF9G002T")!) == EthanolChannels.All, $"{id}: the ethanol channels have the same names as on a WRX, and this car's own addresses");

        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom) && !doc.FlexOn, $"{id}: turning map switching off takes flex fuel out too, and gives back the factory ROM");
    }

    /// <summary>The launch rpm of each map from a phone. The factory's own messages for reading and writing memory do it, and our list of what they may touch takes the place of the ECU's.</summary>
    private static void Phone(Action<bool, string> check, string id, byte[] rom, TuneDocument doc, MapSwitching maps, Func<byte[], TuneDocument> open)
    {
        var without = (byte[])doc.Work.Clone(); doc.SetPhoneRpm(true); var with = (byte[])doc.Work.Clone();
        check(doc.PhoneRpm && !doc.OnePhoneRpm && doc.MapsOn && doc.StateOf(maps) == FeatureState.On && doc.ChangedTables().Count == 0 && open(doc.BuildTune()) is { PhoneRpm: true, MapsOn: true }, $"{id}: a phone can be let set the launch rpm, and a saved tune still has that");
        check(doc.Values(doc.Table(PerMap[0])!).All(v => v == 4000) && maps.PhoneTried.Contains("only run in an emulator, never in a real ECU") && !maps.PhoneTried.Contains("WRX") && maps.NotProvenIn(with) == maps.NotProven, $"{id}: the ROM keeps its own launch rpm, and it says how far this has been tried ({maps.PhoneTried})");
        // What the phone app goes by: a mark, the lowest and the highest rpm in fifties, and where its numbers are.
        uint kept = Bytes.U32(with, SettingsAt + 0x28);
        check(with.AsSpan(SettingsAt + 0x20, 8).SequenceEqual(new byte[] { 0x3C, 0x96, 0xFF, 0xFF, (byte)(AddedCode.LowestPhoneRpm / 50), (byte)(AddedCode.HighestPhoneRpm / 50), 0xFF, 0xFF }) && kept is >= 0xFFF80000 and < 0xFFF84000 && kept % 16 == 0 && without.AsSpan(SettingsAt + 0x20, 12).IndexOfAnyExcept((byte)0xFF) < 0, $"{id}: the phone app can find where its numbers go ({kept:X8})");

        // Every address, before and after: which can be read and written without the unlock. The lists are 12 bytes a row.
        int at = Enumerable.Range(0x8000, 0x8000).First(i => without[i] != with[i]) & ~3, count = Enumerable.Range(0x8000, 0x8000).Count(i => without[i] != with[i]);
        static List<(uint First, uint Last, uint How)> List(byte[] r, int p) => Enumerable.Range(0, r[p]).Select(i => (int)Bytes.U32(r, p + 4) + 12 * i).Select(q => (Bytes.U32(r, q), Bytes.U32(r, q + 4), Bytes.U32(r, q + 8))).ToList();
        static uint? How(List<(uint First, uint Last, uint How)> l, uint a) => l.Where(x => a >= x.First && a <= x.Last).Select(x => (uint?)x.How).SingleOrDefault();
        static bool Free(uint? how) => how is { } h && (h >> 8 & 0xFF) == 1;
        var lists = new[] { 0, 8 }.Select(o => (Before: List(rom, at + o), After: List(with, at + o))).ToArray();
        var ends = lists.SelectMany(l => l.Before.Concat(l.After)).SelectMany(x => new[] { x.First, x.First - 1, x.Last, x.Last + 1 }).Distinct().ToList();
        bool Ours(uint a) => a >= kept + 4 && a < kept + 12;
        bool Settings(uint a) => a >= SettingsAt && a < SettingsAt + 0x80 || a >= 0xFFF8FF98 && a < 0xFFF8FF9C;
        check(count <= 16 && lists[0].Before.Count == 2 && ends.All(a => How(lists[0].After, a) == How(lists[0].Before, a) || Settings(a) && Free(How(lists[0].After, a))) && Enumerable.Range(0, 0x80).All(i => Free(How(lists[0].After, (uint)(SettingsAt + i)))), $"{id}: a phone can read the launch settings, and everything else as before");
        check(ends.All(a => Free(How(lists[1].After, a)) == Ours(a) && (Ours(a) || How(lists[1].After, a) == How(lists[1].Before, a))) && lists[1].Before.All(x => !Free(x.How)) && Enumerable.Range(0, 8).All(i => Free(How(lists[1].After, kept + 4 + (uint)i))), $"{id}: and write its own 8 bytes, and nothing more than before");

        doc.SetValues(doc.Table(PerMap[0])!, new[] { (1, 3500.0) }, "test"); doc.SetStartOnLastMap(true); doc.SetPhoneRpm(false);
        check(!doc.PhoneRpm && doc.StateOf(maps) == FeatureState.On && doc.Values(doc.Table(PerMap[0])!)[1] == 3500 && doc.StartsOnLastMap, $"{id}: it can be turned off again, and the launch settings stay");
        doc.Undo(); doc.Undo(); doc.Undo();
        var hurt = (byte[])with.Clone(); hurt[at + 13] ^= 1; RomLayout.For(hurt)!.Checksum.Fix(hurt);
        check(open(hurt) is { MapsOn: false } broken && broken.Damaged == broken.MapSwitching, $"{id}: with another list of what a phone may write, it's called damaged");
        doc.SetPhoneRpm(false);
        check(doc.Work.SequenceEqual(without), $"{id}: and without the phone it's the same ROM as before");
    }

    private static void Pops(Action<bool, string> check, string id, byte[] rom, Func<byte[], TuneDocument> open, BrzPops pops, string tested)
    {
        bool manual = !pops.Automatic; string timing = manual ? BrzPops.TimingTable : BrzPops.AutomaticTimingTable;
        var at = new Dictionary<PopsLevel, byte[]>();
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var level in On)
        {
            var d = open(rom);
            check(d.PopsNow == PopsLevel.Off, $"{id}: the factory ROM has pops and bangs off");
            d.SetPops(level); at[level] = (byte[])d.Work.Clone(); all.AppendData(d.Work.AsSpan(Boot));
            var changed = d.ChangedTables();
            check(d.PopsNow == level && d.PopsOn && d.Added == null && changed.Contains(timing) && changed.All(c => c == timing || c.StartsWith(BrzPops.DelayTable) || c == BrzPops.HotTable) && changed.Count(c => c.StartsWith(BrzPops.DelayTable)) == 5, $"{id}: {level} changes its own tables and nothing else ({string.Join("; ", changed)})");
            check(TuneChecks.Run(d) is [var w] && w == pops.About(level) && w.Contains($"set to {level}. The catalytic converter") && !w.Contains("turbo") && w.Contains("never on a car"), $"{id}: {level}: a save says what it does to the car, and nothing else ({string.Join(" | ", TuneChecks.Run(d))})");
            var alone = open(d.BuildTune());
            check(alone.PopsNow == level, $"{id}: a saved tune opens again at {level}");
            // The delays under the level's engine speed are all it still knows of the factory's, so without a factory ROM it can't go back.
            check(alone.WhyNoPops()?.Contains("can't find the factory numbers") == true && Says(() => alone.SetPops(PopsLevel.Off)) != null, $"{id}: without the factory ROM it won't guess");
            check(On.Append(PopsLevel.Off).All(next => pops.With(d.Work, next, rom) is var n && pops.LevelIn(n) == next && (next == PopsLevel.Off ? n.SequenceEqual(rom) : n.SequenceEqual(open(rom) is var o ? With(o, next) : n))), $"{id}: from {level} every other level comes out the same as from the factory ROM");
        }
        check(Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant() == tested, $"{id}: they're the ROMs the emulator tested, byte for byte");
        static byte[] With(TuneDocument d, PopsLevel l) { d.SetPops(l); return d.Work; }

        // What the ECU makes of the timing at an engine speed: a straight line between two columns, and the last one above them.
        var doc = open(rom);
        TableAxis Speeds(RomTable t) => (manual ? t.X : t.Y ?? t.X)!;
        double Timing(byte[] r, int row, double rpm)
        {
            var t = doc.Table(timing)!; var x = Speeds(t).Values(r)!; var v = t.Codec.Read(r); int n = x.Length, hi = Array.FindIndex(x, s => s >= rpm);
            return hi < 0 ? v[row * n + n - 1] : hi == 0 ? v[row * n] : v[row * n + hi - 1] + (v[row * n + hi] - v[row * n + hi - 1]) * (rpm - x[hi - 1]) / (x[hi] - x[hi - 1]);
        }
        int rows = manual ? 2 : 1;
        check(On.All(l => pops.Levels.First(s => s.Level == l) is var s && Enumerable.Range(4, 80).Select(k => k * 100).All(r => r <= s.TimingFrom - 300 ? Enumerable.Range(0, rows).All(y => Math.Abs(Timing(at[l], y, r) - Timing(rom, y, r)) < 1e-6)
            : r >= s.TimingFrom ? Math.Abs(Timing(at[l], rows - 1, r) - s.Timing) < 0.2 : true)), $"{id}: every level leaves the timing alone below its own engine speed, and has its own from there up");
        if (manual) check(On.All(l => Enumerable.Range(4, 80).All(k => Math.Abs(Timing(at[l], 0, k * 100) - Timing(rom, 0, k * 100)) < 1e-6)), $"{id}: with a cool engine the timing is the factory's at every engine speed");

        // Seen beside the factory's, only what a level really changes is marked.
        doc.SetPops(PopsLevel.Extreme);
        var t0 = doc.Table(timing)!; int cols = t0.Codec.Count / rows;
        check(Enumerable.Range(0, t0.Codec.Count).All(i => doc.IsCellChanged(t0, i) == (i / cols == rows - 1 && i % cols >= cols - 2)), $"{id}: at Extreme the two columns with late timing are marked as changed, and the ones that only moved aren't");
        doc.RevertTable(t0);
        check(!doc.IsChanged(t0) && doc.PopsNow == null && Enumerable.Range(4, 80).All(k => Math.Abs(Timing(doc.Work, rows - 1, k * 100) - Timing(rom, rows - 1, k * 100)) < 1e-6), $"{id}: that table put back to stock has the factory's timing at every engine speed");
        doc.SetPops(PopsLevel.Off);
        check(doc.Work.SequenceEqual(rom) && TuneChecks.Run(doc).Count == 0, $"{id}: and Off still gives back the factory ROM");

        // Numbers of the tuner's own: kept where a level doesn't need the place, and refused where it does.
        var own = open(rom); int last = t0.Codec.Count - 1;
        own.SetValues(own.Table(timing)!, new[] { (last - 3, own.Values(own.Table(timing)!)[last - 3] + 2) }, "test"); var mine = (byte[])own.Work.Clone();
        check(own.PopsNow == PopsLevel.Off && own.WhyNoPops() == null, $"{id}: with a column changed that stays it can still be set");
        own.SetPops(PopsLevel.Medium); own.SetPops(PopsLevel.Loud); own.SetPops(PopsLevel.Off);
        check(own.Work.SequenceEqual(mine), $"{id}: and Off keeps that number");
        var no = open(rom); no.SetValues(no.Table(timing)!, new[] { (1, 3.0) }, "test"); var held = (byte[])no.Work.Clone();
        check(no.WhyNoPops()?.Contains("Put that table back to stock first") == true && Says(() => no.SetPops(PopsLevel.Mild)) != null && no.Work.SequenceEqual(held), $"{id}: with its own number in a column that a level would lose, it's refused and nothing changes");
        var delay = open(rom); var first = delay.Table(BrzPops.DelayTable + "1")!;
        delay.SetValues(first, new[] { (first.Codec.Count - 1, delay.Values(first)[^1] + 10) }, "test");
        check(delay.PopsNow == null && delay.WhyNoPops() == null, $"{id}: with a delay changed by hand it's none of the levels");
        delay.SetPops(PopsLevel.Loud);
        check(delay.Work.SequenceEqual(at[PopsLevel.Loud]), $"{id}: and a level replaces that");
        var axis = (byte[])rom.Clone(); axis[Speeds(t0).Codec!.Address + 2]++; RomLayout.For(axis)!.Checksum.Fix(axis);
        check(open(axis).WhyNoPops()?.Contains("the levels don't fit it") == true, $"{id}: a ROM with other axes is refused");
    }

    public static void Run(Action<bool, string> check, string roms)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RayTuned", "definitions", "jengacat");
        if (!Directory.Exists(roms) || !Directory.Exists(folder)) { Console.WriteLine($"SKIP  features of the BRZ, FR-S and 86: {(Directory.Exists(roms) ? folder : roms)} not found"); return; }
        var lib = new DefinitionLibrary(); lib.Folders.Add(folder); lib.Refresh();
        var work = new List<(string Id, byte[] Rom, ResolvedDefinition Def)>(); var offered = new List<string>(); int others = 0;
        foreach (var f in Directory.GetFiles(roms, "*.bin").Order())
        {
            var rom = File.ReadAllBytes(f);
            if (RomLayout.For(rom)?.CalId(rom) is not { } id || work.Any(w => w.Id == id)) continue;
            if (!Tested.ContainsKey(id)) { others++; if (MapSwitching.For(id) != null || LaunchControl.For(id) != null || DamLight.For(id) != null || PopsAndBangs.For(id) != null) offered.Add(id); continue; }
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } match) { check(false, $"{id}: there's a definition for it"); continue; }
            work.Add((id, rom, lib.Resolve(match)));
        }
        var results = new List<(bool Ok, string Name)>[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => { var l = results[i] = new(); Each((ok, name) => l.Add((ok, name)), work[i].Id, work[i].Rom, work[i].Def); });
        foreach (var (ok, name) in results.SelectMany(r => r)) check(ok, name);
        check(Tested.Keys.All(k => work.Any(w => w.Id == k)), $"BRZ features: every ROM they were worked out for was checked ({string.Join(", ", Tested.Keys.Where(k => work.All(w => w.Id != k)))})");
        check(offered.Count == 0, $"BRZ features: the {others} other ROMs here aren't offered them ({string.Join(", ", offered)})");
        var ids = Tested.Keys.Order().ToList();
        check(MapSwitching.All.Where(m => !m.Turbo).SelectMany(m => m.CalIds).Order().SequenceEqual(ids) && PopsAndBangs.All.OfType<BrzPops>().SelectMany(m => m.CalIds).Order().SequenceEqual(ids) && LaunchControl.All.Where(m => !m.Turbo).SelectMany(m => m.CalIds).Order().SequenceEqual(Tested.Where(t => t.Value.Length == 5).Select(t => t.Key).Order())
            && RollingLaunch.All.All(m => m.Turbo), "BRZ features: all are there for the same calibrations, and launch control for the manuals");
        check(BrzPops.Set.Select(l => l.Level).SequenceEqual(On) && BrzPops.Set.Zip(BrzPops.Set.Skip(1)).All(p => p.First.Seconds < p.Second.Seconds && p.First.Timing > p.Second.Timing && p.First.From >= p.Second.From) && BrzPops.Set.All(l => l.Seconds <= 2.55 && l.Timing >= -20), "BRZ features: each level of pops is more than the one before, and none is later than the table can hold");

        if (work.Count == 0) return;
        foreach (var (first, bytes, def) in new[] { work.First(w => Tested[w.Id].Length == 5), work.First(w => Tested[w.Id].Length == 4) })
        {
            TuneDocument New() => new("on.bin", (byte[])bytes.Clone(), def, null);
            var on = New(); on.SetMapSwitching(true, null, null, true, on.Launch != null); on.SetDamLight(true); on.SetPops(PopsLevel.Loud);
            var diffs = RomCompare.Differences(on, New());
            check(diffs.Take(3).Select(d => d.Name).SequenceEqual(new[] { "Map switching", "IAM warning light", PopsAndBangs.Name }) && diffs[2].Note == "Loud here, Off there", $"{first}: comparing with a ROM without them says so first ({string.Join(", ", diffs.Take(4).Select(d => d.Name + " " + d.Note))})");
            var copy = on.Copy();
            check(copy.MapsOn && copy.PopsNow == PopsLevel.Loud && copy.LightState == FeatureState.On && !AiLimits.Allowed(on).Any(t => t.StartsWith(BrzPops.DelayTable) || t.Contains("[Map ") || t == BrzPops.TimingTable || t == BrzPops.AutomaticTimingTable), $"{first}: a copy of the tune has them too, and the AI helper may not change their tables");
            check(!string.Join(" ", TuneChecks.Run(on)).Contains("DAM") && !diffs.Any(d => (d.Name + d.Note).Contains("DAM")), $"{first}: with everything on, nothing it says calls it DAM");
            string told = new AiHelper(() => new AiState(on, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false)).Call("brz", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text;
            check(told.Contains("The IAM warning light is on: the check engine light flashes while IAM is under 1.00") && told.Contains("look at IAM and at misfires"), $"{first}: the AI helper is told it as IAM");
            check(told.Contains("Pops and bangs is set to Loud: ") && told.Contains("the fuel stays on for 1.7 s and is fired at about -15°") && told.Contains("The driver picks one of 4 maps") && !told.Contains("Rolling launch is on") && !told.Contains("Flex fuel is on") && told.Contains("or the launch control settings") == (on.Launch != null) && told.Contains("A phone can set another launch rpm for each map") == (on.Launch != null), $"{first}: the AI helper is told what's on");
        }
    }
}
