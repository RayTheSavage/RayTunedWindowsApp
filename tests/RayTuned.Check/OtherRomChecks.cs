using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>Launch control, rolling launch and map switching on every other WRX ROM they were worked out for.</summary>
static class OtherRomChecks
{
    /// <summary>
    /// The factory ROMs with launch control, with rolling launch, and with map switching, its rolling launch and starting on the last map. Then the last
    /// two again, with a launch rpm that a phone may set. The launch is
    /// at 4,000 rpm and flat-foot shift at 4,500. They're the ROMs the emulator tested, or, where two calibrations have the same program, the other
    /// one with the same code in it. RayTuned has to make exactly these, or that testing doesn't count. They're counted from 0x6000 up, where the boot area ends.
    /// </summary>
    private static readonly Dictionary<string, string[]> Tested = new()
    {
        ["LF75200S"] = new[] { "52ed76090fcac62bbc64089ac7eb0e2aa8856977e969b0b23af7e0127df2fbc5", "dc8317b22caaa767b72edd0789f33ac1d45c31f0346dbdaca54a2f6c6e2bc7f1", "3fc868f431bbead11d826c8a72fd23ed4f093f3db28191c8cb2164e0a17dadc9", "e5184c84dba8de3b5cdc75ab2268cee203f54211326340b2ae519ec0762ae584", "e09dd0986c9ad937d560cd06d749f051857c318ab227549dd9e2087204c46dd0" },
        ["LF75300S"] = new[] { "d793b3b6589adf1f183354cb9ec5f72ca5575ce2ed4f2efcf1f8e5633917aaaa", "452b90af948612d5f0013e86a47ec7d4b0bda4c18ef02a19e86ebd80eea26344", "1ced2b1611162d6ecdf90746b2b1519dea942b5a543b942d6b0f99ac5d37cbed", "a72187ed055ce01fd5c1bb2144381ae08bc53bf063a1a69b5aab184c8482b14b", "fc06ce6c9dd311ae0f4c8981a4b2a440daad825a6dc3c82d06c78d9b4d54a610" },
        ["LF75300H"] = new[] { "fc5093e004aee8734b556010f87c8bb91bf917394465e158719bce64645c7117", "75302865705b5c24980ceb3346e5565c3ec62bcaed38c144529be21a1838a0c4", "c4e4eb342b917da23498fa310d4cceac24da909ddfe4897a9e393d21722a0dc8", "107a9422cc2c0dcacd4702e627718b7c07df096af57967ae873e034fe7bd9f8d", "e090d1f1676a23b60da0c0f8bb4a6d26a70c5ed39b6d241ac8747b9fafce8bbb" },
        ["LF75301K"] = new[] { "adaf7427fc7b281ca24a2dd011772d0fdfc265d0f60ec45a8db4338827cd8429", "f375208d7ed31558cc631498219fd6a78216a6c6d6dd38e55bbede2f7765bcf6", "6ff665289c86b863fac1a523f9ea30dcd8f7fadf9917ef092b6f20cbcb3ca10b", "3ff71f3bca68ba34174796a61792c425befd5993cd737b2ff87c3dd421a9e2a5", "05faa8d6311d689885b4756f0d059b06db8ce401f322283e6cc21754d2b6774b" },
        ["LF75400S"] = new[] { "dd1fadec38aa55ce15e305a031969bc342fb5742573b1340062c24c4f735c18b", "8eb1c301b2b4b75d3c6690618e03097924cd0d0e2d9af3d68c4bba3e817f1d57", "7cfdac77601fb0d7382bb8883220ba75a33c4f657548b9ded4813c48bd01801d", "9e76164c583b9264f8669ced39fe5e92f5c2215bd772fd000e7b4cf5c14b047c", "23e48a5b6fde6107490f9949ce374a3a3612fc795f2296a8abf05c1fb01508cf" },
        ["LF75402H"] = new[] { "250ff084e0647462d2439aa78d2cacbe9ce594136de7c75f0e2f0e037084f24f", "0864fda56b90f2e9d2d82f0b13553551a0b434b4f66047c4e8d9a7797f6c0929", "df4780fdef35b65394edb325e250f9e582c643f2777a6f090a95e083c2eb5b27", "b670ec561061e0deedc0eb15e0f2f6c82be6a46a17bae2cbb6af7645319661b1", "3d4f79f411089e9abb689dddb4be3c68850ae922a32cd04deec95c4cfc47459e" },
        ["LF75402S"] = new[] { "05bc6b8cf4b3a580f069be728a114e3b583474143eb489ad23038c3106d49351", "300dc831de84c7f2c1391d376d363f485eb44e703784efc0750c7d96c92eab17", "a3bfcdcca38154879722c80af6cc860990001416c3dca1e74c06497229331f78", "4d9fadddc688b7f3bd905f5dfdf03cc120069239c6c224f3bdfe0ebb6c02b828", "5c1c178749da9d5074712190f3efe333b0d4f650661b69e8d9f15f5e76f64966" },
        ["LF75403S"] = new[] { "4e263cdc0cd698249e8e3a585917169c9001e680ed851615277cde6e99251ade", "67b3e0bf3a60a303d80bd614d9fe42707e6e195ac2fa7bdd6fc3b3f6e45186af", "390bc6b2c93875b5f1ed332065b130cd86ba26087cc1862380a26afedab73db6", "de9e0eed4fd7eb8e9e525cbd48a4171132f7d7a6d2e3fd8ded0a8cfc28294dd6", "de51dc095b91d82e18a1f14172cf90b511d9198e04f3cacffbd1e01d732b2695" },
        ["LF75404S"] = new[] { "aacc39f6b1f6fad9504c2d9086b339fa71c35d08d057e296c6b8dbfcefedf56c", "e54cc18283c718417aeabda025e5be083ac09a4335b1badea4a5ba6c6cf7d609", "093a73d0fa06c6ccdabb1e5be5e7bda049c4e291bf8eab03d8a7999d22369f1c", "fceb33971e56393b67931e7e854b6b9417d6122e342cb9dd0215e4760cbbaeb5", "d76ea7c206f98f9610d832f13019f9a94227ab53922115e2ce6f396ae12dfb87" },
        ["LF75404H"] = new[] { "ff7859c657fb6cc33cc1286ad04315b4648bc10d0aafd666cb8bf4dddbf30eac", "ec6e0f043359ae69e1e3844706a8fe17328b892c54d9bfd1ddd51610f691d0c8", "abf87bf39114263875343dea8db631a4981c84b863116860c31a46afdf9cea7a", "b762f8fd138da6ed89bb3edfad755999e3aac0682b3ef59a6a726bc14a6ec914", "132358598cf98dec1f39a993fc5380026f1d3173ed9ebdfe6c477a2587ca4222" },
        ["LF79002P"] = new[] { "b5c2fe204ed82464035a0af6432e83a8468c388e71d2ff7126963aff41b32cfb", "12572338373a0aaedebe172f05da27dceacdd4b5b7c60ad2379e46d679f9e7d9", "6b7bd0cffba72c32a1b055b70d41d11a51dcc206d2602061f1ddb775263ff964", "ac4e858ad337d2bc9c5e20018dcd68d1a9638f1c08c2606e6fc90de57bf3e5cc", "313e148e3f070319bf3da681f6b8d52cf13369f00ac4b58ed707a0efab1c5c3b" },
        ["LF79100P"] = new[] { "89667a294dd126c339e6109ad94af4c1a3fdccc68aecea8e27509687d1bd74d9", "fb0e19aaebd62d702cac46f7fd2d7ba369ae57485ac54be946cc756b5930ddab", "58f5b3ac814072dfd948387f07883661e6b5a57a2243bf5c075c21137d4b8c4d", "fd7ffca3d5f9bd835848ef307544953fdfa5a6fefa1e3d5da57138537cb9cd65", "4ad145867327934e90c585d68387400b0b36934430eedb401b2f39024fe7e57a" },
        ["LF79101P"] = new[] { "2f7b7868192f5c2951106b89389a486053c4ba3e84d614edcaa793c72f4394ee", "f9056c9a1f759f40c4968c960458e912d5629776e2e9d6efd814bde1d17b1a22", "1a4d539e198cf7e3c7f3c489b3742dfbfa3b279447ae4686c25e2b9de2dc8e8c", "6cbb84bbed4f40d714f634872e695a83887375d6cb923d58b31e0382190cc405", "d2ea4af4ab84dbb86c75bcef8d812b00c4185be407befb90864333cf91cfd5a3" },
        ["LF79103P"] = new[] { "dd42be4e1918fbc0b5853afadb60895aaa9f4c9c1a5e23c387231b9933969d04", "e895f8ded521c11d48a89910c8103a68d62d36acf4b552f11fecfc9f9961e0e0", "c3879d22beb50233f4873400d0d6fdd033804f2d5f7e7d39ba1c6dc34b917315", "3f3824ebf5700b234ebcfd763d5fad27d58b053b7036d6f162d9ca6e4af62015", "d9b8e495654f59d48ec3ed3992c587ef0815e0707d4c79555ea1767f63084091" },
        ["LF9C001P"] = new[] { "c1eead8ef0bece7f97891504d7d7337bc347f27e023e8ff76dc15b74d2f07c04", "0291732cb1c40e24f994eef3a3b22a9941bc7ebc5a015a774f7fadd3f41db86d", "d1a977eebb48ec3041c1d71e53f3d97f8625c2e8f13ad03c223028eb3478566e", "2535ef7cca075f0e93151801539be26906c9095a667d1d43bb72535f023a3eea", "512baf2372d5704eae6b4e2197c9ce50588b802eb9d3946822e50ef4c751a152" },
        ["LF9C100P"] = new[] { "7d8be0efab64d87931d1066145b737d168da85e02e6967d07a65efd4f42a1dfc", "abae4e6b6393675d046d246388d2c6c4a4d45b3f304dd1b16c2a93fd3a5efb8d", "2a7bf2a1fe1c006e8c7a37a36f84edbb23ede1c08e8dc97f0e5ed254a562115d", "eb077532863f15f6d75b3114b0831bb195612da2a28632a384d87af8b53cd985", "2f1981b43af5edff44d8406bf807e43738bc7bae20918fcc4e18e359e616086a" },
        ["LF9C101P"] = new[] { "131c64791ec9060cbe6c47d8c64ecdb562c489f23b938db5e345c5ebbaf44a04", "e6446c0dba3c682fe43a9e0c6b44f47716ce3908321e3be2728a18d0f3aa30da", "3a62c7fbed7c7f239d0ff52aa0ca5438970bf76548c3b8e9ee10774ad1495852", "0ac1287916d9c7ba1b99a6179a532c5981b1c177eae20e6bb98a989f02bd0552", "fe5330eda9c1b10dcddf79344a4f25a6acb8c71f4915b7c983fe3d9b47ec8f9c" },
        ["LF9C102P"] = new[] { "867a47fb54dc6bb2c2800ff93c085d01cf9f81eb6bae5fe1a5c2dc00c1006c0c", "afdff9ca8369a5ee60b2ab801e888439f3fa5a2e1745b89ec739ae3812481500", "1a82a168aa1ec6d494002d8780e1be949c92303df9f5f62f868424889258e69d", "e4099ae31e3711b996e4682168d2e00583e8b1232c29f1218387a2d8ee487bc4", "7ee760b201bcae6943d51dfdcd97d74b97fd5dad3fafa2bddcc476af0158c7bb" },
        ["LF9D012h"] = new[] { "e30293c182162af2f3f6e275a91f3f8e13845f46928d416e492fa8cae8a08544", "311cc006da2229b80cd5b1a9387af830d30bf3e8f77853034364f66cfef673b3", "a06b9bcf15bf3413aea5f098665f1b679672ffecbcfc8a3ae0d11291ad1a9326", "2b98a83c522415c9dc3869fd01a501242a73479806a9403ab63230671f8f010d", "259e6c883c7fcd39d8743514af2684d6cd3ddf4c2eaf12e2c13a3f30d5910d39" },
        ["LF9G001T"] = new[] { "41b9c99cf65b9f7ab07db39becf8cf335165164985326ff78dfa0d5ef672965b", "7ea3c895725e88fc1451c704455f396c91c01978c14af572eb5d79252c19bd01", "99dce63f7165ab42615c66aaba229447bbcf7b886e087b6e5a6235b685ba4522", "fd78a0094f7423245fd9a231074c9f09ee271aee6ea3aed9383c89d6c92d8bd0", "0ef7f3f68338a79baf684df757902c52d37fc4d29aa39db024a5ae10c17781c8" },
        ["LF9G002T"] = new[] { "e6ad24947c0969d305919ca2b960637016574fcb3bdd6220da6b0aec87875885", "fc699aec9414ef449f98636b44aac38ef52a40dfbb0ca30ddeeacb7bc8d454f6", "19bd82bc91bfd01930e023524389c6d1da9f53910e29d1da302ae6ef02a4f991", "82d0c308540a314b466e2194f2f4e88b00777ef1cd186d87ef2460f9386eec4b", "181a54caa9a5642293f6e36a4eecbbff88582fc2920bd816014b90c57f7701c9" },
        ["LF9G003T"] = new[] { "65fe0cce159bf0b06b734807689aa76f82643309e898971705b19aaa06572926", "df84b73bc8abaa180bec6045f3f38c0f6c6161ad7b0310282de76c66f63bb5c8", "9e62bde442123dac45a0bcc43b6a0481f43158b24179f45871464df3fdb36683", "0809e00b1dad4395ec369e8f78047257663ccf00cd69eda7e2e1c6c8732ef90e", "275130cd0cdc4e44be492487665353a855919f50f7e9308fb881b34de06bb7df" },
        ["LF9K000E"] = new[] { "e0d19762836b4e5272c6c09b87441bfb9d8a25ed1dcc5b357fbbaabda2713767", "448e36aa9874934d27997e6fac6f4f0993a37e19e3dcd4c6747309f2a117dc0b", "dcdd26c4cbdf84c8e8b3e084064af765453fe41c8a8b709f02c5d9aeeea5e22e", "9795eba4dbcffa2e2c67ce781612cec56b5f54752c81a97bec626ba28fbbae76", "f9e09e439fae4e38ab9449b1e66b5d6f5b5f2b6839617e54e41859e8f38a8d54" },
    };

    /// <summary>The ones that come without flex fuel, though others with the same program have it.</summary>
    private static readonly string[] NoFlex = { "LF75301K", "LF75400S", "LF75402S", "LF75403S", "LF75402H", "LF79101P", "LF9C101P", "LF9G001T" };

    private const int Boot = 0x6000;

    /// <summary>They take a while, so they can be shared out: this does every <paramref name="of"/>th calibration, and the first share does the rest too.</summary>
    public static void Run(Action<bool, string> check, DefinitionLibrary lib, IEnumerable<string> files, int share = 0, int of = 1)
    {
        var mine = Tested.Keys.Where((_, n) => n % of == share).ToHashSet();
        var seen = new HashSet<string>(); int automatic = 0; var offered = new List<string>();
        var all = files.Select(f => (File: f, Rom: File.ReadAllBytes(f))).ToList();
        foreach (var (f, rom) in all)
        {
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } match || match.RomId.InternalIdString is not { } id || !seen.Add(id) || Tested.ContainsKey(id) && !mine.Contains(id)) continue;
            // Some of the shared files have an empty boot area. Nothing of ours is in there, so another ROM's will do.
            if (Tested.ContainsKey(id) && rom.AsSpan(0, Boot).IndexOfAnyExcept((byte)0xFF) < 0) all.First(a => a.Rom.Length == rom.Length && RomLayout.For(a.Rom)!.Checksum.IsValid(a.Rom)).Rom.AsSpan(0, Boot).CopyTo(rom);
            var doc = new TuneDocument(f, (byte[])rom.Clone(), lib.Resolve(match), null);
            if (!Tested.TryGetValue(id, out var tested))
            {
                automatic++;
                if (doc.Launch != null || doc.Rolling != null || doc.MapSwitching is { Automatic: false }) offered.Add(id);
                continue;
            }
            One(check, id, rom, lib.Resolve(match), doc, tested);
            if (NoFlex.Contains(id)) FlexChecks.None(check, id, rom, lib.Resolve(match)); else FlexChecks.Each(check, id, rom, lib.Resolve(match));
        }
        if (seen.Count == 0) { Console.WriteLine("SKIP  features: no other WRX ROMs here"); return; }
        check(mine.All(seen.Contains), $"features: every ROM they were worked out for was checked ({string.Join(", ", mine.Where(k => !seen.Contains(k)))})");
        if (share > 0) return;
        check(offered.Count == 0, $"features: the {automatic} other WRX ROMs here aren't offered them ({string.Join(", ", offered)})");
        var manual = MapSwitching.All.Where(m => m.CanRoll).ToList();
        check(manual.SelectMany(m => m.CalIds).Order().SequenceEqual(Tested.Keys.Append("LF9D010h").Order()) && LaunchControl.All.Where(l => l.Turbo).SelectMany(l => l.CalIds).Order().SequenceEqual(manual.SelectMany(m => m.CalIds).Order())
            && RollingLaunch.All.SelectMany(l => l.CalIds).Order().SequenceEqual(manual.SelectMany(m => m.CalIds).Order()), "features: all three are there for the same calibrations");
        check(MapSwitching.All.Where(m => !m.CanHaveFlex).SelectMany(m => m.CalIds).Order().SequenceEqual(NoFlex.Order()), "features: flex fuel is left out only where it should be");
    }

    private static void One(Action<bool, string> check, string id, byte[] rom, ResolvedDefinition def, TuneDocument doc, string[] tested)
    {
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b.AsSpan(Boot))).ToLowerInvariant();
        bool Whole() { var t = doc.BuildTune(); return RomLayout.For(t)!.Checksum.IsValid(t) && RayTuneBlock.Find(t) == null && rom.AsSpan(0, Boot).SequenceEqual(t.AsSpan(0, Boot)); }
        double[] V(string n) => doc.Values(doc.Table(n)!);
        if (doc.Launch is not { } launch || doc.Rolling is not { } rolling || doc.MapSwitching is not { } maps) { check(false, $"{id}: it has all three"); return; }
        bool car = id is "LF9G002T" or "LF9G003T";
        check(new AddedCode[] { launch, rolling, maps }.All(c => doc.StateOf(c) == FeatureState.Off && doc.WhyNot(c) == null), $"{id}: launch control, rolling launch and map switching can be turned on ({doc.WhyNot(launch)}{doc.WhyNot(rolling)}{doc.WhyNot(maps)})");
        check(launch.NotProven.Contains("never in a real ECU") && new AddedCode[] { rolling, maps }.All(c => c.NotProven.Contains("never in a real ECU") != car && c.NotProven.Contains("one 2020 WRX")), $"{id}: they say how far they've been tried");

        // ---- each one, on its own
        doc.SetLaunchControl(new(4000, 4500));
        check(Sha(doc.Work) == tested[0] && doc.StateOf(launch) == FeatureState.On && Whole(), $"{id}: launch control is the ROM the emulator tested, with valid checksums and the same boot area");
        doc.SetLaunchControl(null);
        check(doc.Work.SequenceEqual(rom), $"{id}: turning it off gives back the factory ROM");
        doc.SetRollingLaunch(new(4000, 4500));
        check(Sha(doc.Work) == tested[1] && doc.StateOf(rolling) == FeatureState.On && Whole(), $"{id}: so is rolling launch");
        doc.SetRollingLaunch(null);
        check(doc.Work.SequenceEqual(rom), $"{id}: and it comes out again");
        doc.SetRollingLaunch(new(4000, 4500), true);
        check(Sha(doc.Work) == tested[3] && doc.PhoneRpm && doc.StateOf(rolling) == FeatureState.On && Whole() && rolling.NotProvenIn(doc.Work).Contains("never in a real ECU"), $"{id}: with the launch rpm from a phone, it's the ROM the emulator tested too");
        doc.SetPhoneRpm(false);
        check(Sha(doc.Work) == tested[1], $"{id}: and without that, the one before");
        doc.SetRollingLaunch(null);
        doc.SetMapSwitching(true, null, true, true, true);
        check(Sha(doc.Work) == tested[4] && doc.PhoneRpm && doc.StateOf(maps) == FeatureState.On && Whole() && !TuneChecks.Run(doc).Skip(1).Any(), $"{id}: so is map switching with it ({string.Join(" | ", TuneChecks.Run(doc).Skip(1))})");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: which comes out again as well");
        int plain = doc.Definition.Tables.Count;
        doc.SetMapSwitching(true, null, true, true);
        check(Sha(doc.Work) == tested[2] && doc.StateOf(maps) == FeatureState.On && Whole(), $"{id}: and map switching, with {maps.Maps} maps");

        // ---- its tables
        // Older definitions don't have LF9D012h's six knock cap torque tables. Then nobody can change them on any map, so the maps still match.
        int each = id == "LF9D012h" && !def.Tables.Any(t => t.Address == 0x2BD24) ? 72 : rom.Length == 0x280000 ? 78 : id.StartsWith("LF75") || id == "LF79002P" ? 71 : 72;
        var added = doc.Definition.Tables.Skip(plain).ToList(); var own = added.Where(t => t.Name.EndsWith(']')).ToList();
        var bad = own.Where(t => doc.Table(t.Name) is not { } mine || doc.Table(t.Name[..t.Name.LastIndexOf(" [Map ", StringComparison.Ordinal)]) is not { } one || !doc.Values(one).SequenceEqual(doc.Values(mine))).Select(t => t.Name).ToList();
        check(maps.Maps == (rom.Length == 0x280000 ? 4 : 2) && own.Count == each * (maps.Maps - 1) && added.Count == own.Count + 21 && bad.Count == 0, $"{id}: its {own.Count} other tables appear, and start the same as map 1 ({bad.FirstOrDefault()})");
        check(new[] { "Target Boost", "Overboost Limit", "Requested Torque (Drive Mode 1, Default)" }.All(n => doc.Table(MapSwitching.NameIn(n, maps.Maps)) != null) && doc.Table(MapSwitching.NameIn("Target Boost", maps.Maps + 1)) == null, $"{id}: boost, torque and the boost cut are among them, and there's no map {maps.Maps + 1}");
        check(V("Launch RPM").Length == maps.Maps && V("Number of Maps")[0] == maps.Maps && doc.Table("Number of Maps")!.Codec.Scaling.Max == maps.Maps, $"{id}: and one launch rpm for each map");
        var spans = own.Select(t => doc.Table(t.Name)!.Codec).OrderBy(c => c.Address).ToList();
        check(spans.Zip(spans.Skip(1)).All(p => p.First.Address + p.First.Size <= p.Second.Address), $"{id}: none of them overlap");
        const string req = "Requested Torque (Drive Mode 1, Default)";
        var two = doc.Table(MapSwitching.NameIn(req, 2))!; var before = (byte[])doc.Work.Clone(); var changed = doc.ChangedTables().ToList();
        doc.SetValues(two, new[] { (3, doc.Values(two)[3] + 20) }, "test");
        check(doc.ChangedTables().Except(changed).SequenceEqual(new[] { two.Name }) && Enumerable.Range(0, before.Length).Where(i => before[i] != doc.Work[i]).All(i => i >= two.Codec.Address && i < two.Codec.Address + two.Codec.Size) && doc.StateOf(maps) == FeatureState.On, $"{id}: a table in map 2 can be edited without touching map 1");
        doc.CopyMap(2, 1);
        check(V(req).SequenceEqual(doc.Values(two)) && !TuneChecks.Run(doc).Any(w => w.Contains("Monitor")), $"{id}: copying map 2 to map 1 takes the torque monitor's copy with it");
        doc.Undo(); doc.Undo();
        check(doc.Work.SequenceEqual(before), $"{id}: and undo takes both back");

        // ---- saved, opened again, and from one to another
        var again = new TuneDocument("again.bin", doc.BuildTune(), def, null);
        check(again.MapsOn && again.StateOf(maps) == FeatureState.On && again.RollingWorks && again.StartsOnLastMap, $"{id}: a saved tune opens again with it on");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom), $"{id}: turning map switching off gives back the factory ROM");
        doc.SetLaunchControl(new(3700, 4600));
        doc.SetRollingLaunch(doc.Launch!.Read(doc.Work));
        doc.SetMapSwitching(true, null, true);
        check(doc.MapsOn && V("Launch RPM").All(v => Math.Abs(v - 3700) < 0.1) && V("Flat-Foot Shift RPM").All(v => Math.Abs(v - 4600) < 0.1), $"{id}: the launch settings go along from launch control to rolling launch to map switching");
        if (doc.GearLimits is { } gears)
        {
            var was = (byte[])doc.Work.Clone();
            doc.SetValues(gears, new[] { (1, 200.0) }, "test");
            check(doc.StateOf(maps) == FeatureState.On && Enumerable.Range(1, maps.Maps).All(m => GearTorque.BoostWith(doc, 200, m) != null) && !was.SequenceEqual(doc.Work), $"{id}: boost by gear works with the maps");
            doc.Undo();
        }

        // ---- files it won't touch
        var other = (byte[])rom.Clone(); other[0x100000] ^= 1;
        var full = (byte[])doc.Work.Clone();
        doc.SetMapSwitching(false);
        int at = Enumerable.Range(0, rom.Length).First(i => rom[i] == 0xFF && full[i] != 0xFF && i > 0x8000);
        var used = (byte[])rom.Clone(); used[at] = 0;
        check(maps.WhyNot(other) != null && launch.WhyNot(other) != null && rolling.WhyNot(other) != null && maps.WhyNot(used)?.Contains("already stored") == true, $"{id}: a ROM with another program, or with something in the space, is refused");
        check(rom.Length != 0x280000 || AddedCode.For(rom[..0x200000]).Count == 0, $"{id}: a read that stopped at 2 MB isn't offered any of them");
    }
}
