using System.Globalization;
using RayTuned.Core;

/// <summary>The ethanol values of a tune with flex fuel: asking the ECU for them, reading and logging them, and what's said when the sensor fails.</summary>
static class EthanolChecks
{
    /// <summary>What the real ECU programs answered in the emulator, and what that has to come out as: content, status, mix, volts, fuel, slot.</summary>
    private static readonly (string What, byte[] Bytes, double[] Values)[] Answers =
    {
        ("a CAN box that hasn't been heard yet", new byte[] { 0x0A, 0, 0, 0, 0x64, 0 }, new[] { 10.0, 0, 0, 0, 0, 0 }),
        ("2.5 V for a moment", new byte[] { 0x0A, 0, 0, 0x80, 0x64, 0 }, new[] { 10.0, 0, 0, 2.5, 0, 0 }),
        ("no ethanol", new byte[] { 0x00, 1, 0, 0x19, 0x60, 0 }, new[] { 0.0, 1, 0, 0.488, -4, 0 }),
        ("20%", new byte[] { 0x14, 1, 0x31, 0x42, 0x68, 0 }, new[] { 20.0, 1, 49, 1.289, 4, 0 }),
        ("30%", new byte[] { 0x1E, 1, 0x63, 0x57, 0x6D, 0 }, new[] { 30.0, 1, 99, 1.699, 9, 0 }),
        ("50%, over the limit", new byte[] { 0x32, 3, 0, 0x80, 0x76, 0 }, new[] { 50.0, 3, 0, 2.5, 18, 0 }),
        ("a broken wire", new byte[] { 0x1E, 2, 0, 0xFE, 0x6D, 0 }, new[] { 30.0, 2, 0, 4.961, 9, 0 }),
        ("a CAN box at 28%", new byte[] { 0x1C, 1, 0x59, 0, 0x6C, 3 }, new[] { 28.0, 1, 89, 0, 8, 3 }),
    };

    private static SimulatedEcu Ecu(byte[] bytes, bool flex = true)
    {
        var ecu = new SimulatedEcu { FlexFuel = flex };
        Rpm(ecu, 3000);
        Put(ecu, bytes);
        return ecu;
    }
    private static void Put(SimulatedEcu ecu, byte[] bytes) { for (int i = 0; i < bytes.Length; i++) ecu.PokeRam(EthanolChannels.Ram + i, bytes[i]); }
    private static void Rpm(SimulatedEcu ecu, int rpm) { ecu.EngineRpm = rpm; ecu.PokeRam(0xFFF8B496, (byte)(rpm * 4 >> 8)); ecu.PokeRam(0xFFF8B497, (byte)(rpm * 4)); }

    private static bool Asked(ICanTransport cable)
    {
        cable.OpenAsync().GetAwaiter().GetResult();
        try { return EthanolChannels.AreInAsync(new EcuClient(new CanLink(cable)), MapSwitching.For("LF9G002T")!).GetAwaiter().GetResult(); }
        finally { cable.CloseAsync().GetAwaiter().GetResult(); }
    }
    private static bool Asked(SimulatedEcu ecu) => Asked(new SimulatedTransport(ecu));

    public static void Run(Action<bool, string> check)
    {
        // ---- is it there?
        var twenty = Answers[3].Bytes;
        check(Answers.All(a => Asked(Ecu(a.Bytes))), "ethanol: the ECU is asked for flex fuel, and every answer a real program gave means yes");
        check(!Asked(Ecu(twenty, flex: false)), "ethanol: a tune without flex fuel means no, even when that memory holds numbers that look right");
        var junk = new byte[] { 0xB3, 0x91, 0x07, 0xFF, 0x22, 0x40 };
        var off = Ecu(junk);
        bool running = Asked(off); off.EngineRpm = 0;
        check(!running && Asked(off), "ethanol: with the engine running the answers have to make sense; before the first start they can be anything");
        var silent = Ecu(twenty); silent.NoSsm = true;
        check(!Asked(silent), "ethanol: an ECU that doesn't answer has none");
        check(Asked(new FlakyTransport(new SimulatedTransport(Ecu(twenty)), dropSends: 1)), "ethanol: one lost message doesn't hide it");
        check(!Asked(new BadCable(new SimulatedTransport(Ecu(twenty))) { FailEvery = 1, Error = new OperationCanceledException() }), "ethanol: a cable that fails is a no, not a crash");

        // ---- the values, read as the app reads them
        var ecu = Ecu(twenty);
        var session = new EcuSession(new SimulatedTransport(ecu));
        var info = session.ConnectAsync().GetAwaiter().GetResult();
        var catalog = SubUdsDef.SimulatorDriveParams().Concat(EthanolChannels.All).ToList();
        var wrong = new List<string>();
        var engine = new LogEngine(session.Ecu, info, catalog);
        foreach (var (what, bytes, values) in Answers)
        {
            Put(ecu, bytes);
            var got = engine.ReadOnceAsync().GetAwaiter().GetResult();
            for (int i = 0; i < values.Length; i++)
                if (!got.TryGetValue(EthanolChannels.All[i].Id, out var v) || Math.Abs(v - values[i]) > 0.001) wrong.Add($"{what}: {EthanolChannels.All[i].Name}");
        }
        check(wrong.Count == 0, $"ethanol: all six values are right for {Answers.Length} answers from real programs{(wrong.Count > 0 ? ", but " + string.Join("; ", wrong) : "")}");
        Put(ecu, junk);
        var odd = engine.ReadOnceAsync().GetAwaiter().GetResult();
        check(!odd.ContainsKey(EthanolChannels.ContentId) && !odd.ContainsKey(EthanolChannels.StatusId) && !odd.ContainsKey("flex_slot") && odd.ContainsKey("subuds_J01"), "ethanol: a byte that can't be right gives no value, and nothing else is lost");

        // ---- on the fast stream, with the engine stopping and starting
        var rows = new List<LogSample>();
        bool fast = false;
        void Log(EcuInfo car, int ms, Action during)
        {
            var e = new LogEngine(session.Ecu, car, DefaultChannels.Pick(catalog));
            rows.Clear(); fast = false;
            using var stop = new CancellationTokenSource();
            var run = Task.Run(() => e.RunAsync(s => { lock (rows) rows.Add(s); fast |= e.FastActive; }, ct: stop.Token));
            Thread.Sleep(ms / 2); during(); Thread.Sleep(ms / 2);
            stop.Cancel(); run.Wait(4000);
        }
        static double Speed(LogSample s) => s.Values["subuds_J01"];
        foreach (bool stream in new[] { false, true })
        {
            var car = stream ? info with { CalId = "LF9G002T" } : info;   // the simulator's own ID has no key for the fast stream
            string how = stream ? "on the fast stream" : "polled";
            Rpm(ecu, 3000); Put(ecu, twenty);
            Log(car, 1800, () => Put(ecu, Answers[6].Bytes));
            var content = rows.Where(r => r.Values.ContainsKey(EthanolChannels.ContentId)).ToList();
            check(fast == stream && content.Count > 2 && content[0].Values[EthanolChannels.ContentId] == 20 && content[^1].Values[EthanolChannels.ContentId] == 30 && content[^1].Values[EthanolChannels.StatusId] == 2, $"ethanol: it's logged as it changes ({how})");
            Rpm(ecu, 0); Put(ecu, junk);
            Log(car, 3000, () => { Put(ecu, twenty); Rpm(ecu, 900); });
            int first = rows.FindIndex(r => r.Values.ContainsKey(EthanolChannels.ContentId)), start = rows.FindIndex(r => Speed(r) >= 500);
            check(fast == stream && start > 0 && first > start && rows.Take(first).All(r => !r.Values.Keys.Any(k => k.StartsWith("flex_"))) && rows[first].TimeMs - rows[start].TimeMs is >= 400 and < 1100,
                $"ethanol: nothing with the engine off, when the numbers mean nothing, and from half a second after it starts ({how})");
        }
        session.CloseAsync().GetAwaiter().GetResult();

        // ---- the 100 Hz slots
        var defs = SubUdsDef.LoadEmbedded();
        List<string> Fast(IReadOnlyList<LogParam> set)
        {
            var names = set.ToDictionary(p => p.Id, p => p.Name);
            return SubUdsPeriodicPlan.Build(set.Select(p => (p.Id, S: (ParamSource.SubUds)p.Source)).Select(x => new SubUds.Need(x.Id, x.S.Address, x.S.Length)).ToList(), k => FastSlotPriority.Weight(names[k])).FastKeys.Order().ToList();
        }
        int cars = 0;
        var pushed = new List<string>();
        foreach (var id in defs.SelectMany(d => d.Addresses.Keys).Distinct().Where(k => k.Length == 10))
        {
            var own = SubUdsDef.ForEcu(defs, id);
            var plain = DefaultChannels.Pick(own);
            if (ChannelMap.ForParams(plain) is var m && (m.Col("clTarget") < 0 || m.Col("exCam") < 0)) continue;   // the turbo cars with the fast stream
            cars++;
            var with = DefaultChannels.Pick(own.Concat(EthanolChannels.All).ToList());
            if (with.Count != plain.Count + 4 || !Fast(with).SequenceEqual(Fast(plain))) pushed.Add(id);
        }
        check(cars > 250 && pushed.Count == 0, $"ethanol: four values are added to the automatic set, and every fast slot stays with what had it, on {cars} ECUs{(pushed.Count > 0 ? ", but not " + string.Join(", ", pushed.Take(5)) : "")}");

        // ---- choosing them
        List<string> Chosen(params string[] ids) => StandardParams.Chosen(catalog, ids).Select(p => p.Name).ToList();
        check(Chosen("subuds_J01", "subuds_J08").SequenceEqual(new[] { "Engine Speed", "Manifold Relative Pressure" }), "ethanol: a pick without it stays as it was");
        check(Chosen("subuds_J08", EthanolChannels.ContentId).SequenceEqual(new[] { "Engine Speed", "Manifold Relative Pressure", "Ethanol Content", "Ethanol Sensor Status" }), "ethanol: the content always comes with its status, and with the engine speed that says whether it counts");

        // ---- names: on a 2020 WRX the short-term trim is called "Fuel Correction"
        check(EthanolChannels.All.All(p => !p.Name.Contains("fuel correction", StringComparison.OrdinalIgnoreCase)), "ethanol: none of the names can be taken for the short-term fuel trim");
        ChannelMap Of(params string[] names) => new(names.Select(n => (n, "%")).ToList());
        check(Of("Engine Speed", "Ethanol Fuel Correction").Col("stft") == -1 && Of("Ethanol Fuel Correction", "Fuel Correction").Col("stft") == 1 && Of("Ethanol Fuel Correction").Col("ethanolFuel") == 0, "ethanol: and if a log does call it that, it still isn't");
        var all = ChannelMap.ForParams(catalog);
        var others = Channels.AllRoles.Where(r => !r.StartsWith("ethanol") && all.Col(r) >= 0 && EthanolChannels.Is(catalog[all.Col(r)])).ToList();
        check(others.Count == 0 && new[] { "ethanol", "ethanolStatus", "ethanolMix", "ethanolFuel" }.All(r => all.Col(r) >= 0), "ethanol: each is found by its own name, and as nothing else");

        // ---- alarms
        static LoggedData Drive(int seconds, Func<double, (double Rpm, string Content, string Status)> at) => LoggedData.Parse(Enumerable.Range(0, seconds * 10).Select(i =>
        { var (r, c, s) = at(i / 10.0); return string.Create(CultureInfo.InvariantCulture, $"{i * 100},{r},{c},{s}"); }).Prepend("Time (msec),Engine Speed (rpm),Ethanol Content (%),Ethanol Sensor Status (0-3)").ToList());
        static List<Alarm> Alarms(LoggedData d, AlarmSettings? s = null) { var m = new AlarmMonitor(s ?? new()); return Enumerable.Range(0, d.RowCount).SelectMany(r => m.Push(d, r)).ToList(); }
        var healthy = Drive(60, _ => (2500, "26", "1"));
        check(Alarms(healthy).Count == 0 && Alarms(Drive(60, _ => (2500, "10", "0"))).Count == 0, "ethanol: a good reading and one that hasn't come yet are quiet");
        check(Alarms(Drive(20, t => (2500, "26", t is >= 5 and < 6.5 ? "2" : "1"))).Count == 0, "ethanol: a CAN box that's gone for a moment is quiet");
        var lost = Drive(20, t => (2500, "26", t >= 5 ? "2" : "1"));
        var alarm = Alarms(lost);
        check(alarm.Count == 1 && alarm[0].Kind == AlarmKind.Ethanol && alarm[0].Text.StartsWith("Ethanol sensor lost") && alarm[0].TimeS is >= 6.9 and <= 7.2, "ethanol: a lost sensor sets off its alarm after two seconds");
        var over = Drive(20, t => (2500, t >= 5 ? "50" : "34", t >= 5 ? "3" : "1"));
        check(Alarms(over) is [var o] && o.Text == "Ethanol 50%: more than the tune allows" && Alarms(over, new() { Ethanol = false }).Count == 0, "ethanol: so does more ethanol than the tune allows, unless that alarm is off");
        check(Alarms(Drive(20, t => (t < 5 ? 2500 : 0, t < 5 ? "26" : "", t < 5 ? "1" : ""))).Count == 0, "ethanol: turning the engine off is quiet");

        // ---- the log check
        static (CheckState? State, Insight? Said) Judge(LoggedData d) { var r = LogAnalyzer.Analyze(d); return (r.Checks.FirstOrDefault(c => c.Name == "Ethanol sensor")?.State, r.Insights.FirstOrDefault(i => i.Category == "Flex fuel")); }
        check(Judge(healthy) is (CheckState.Passed, null), "ethanol: a log with a good reading passes its check");
        check(Judge(LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm)", "0,900", "100,900" })) is (null, null), "ethanol: a log without flex fuel doesn't hear about it");
        check(Judge(Drive(60, t => (2500, "26", t is >= 5 and < 9 or >= 20 and < 30 ? "2" : "1"))) is (CheckState.Found, { Title: "The ethanol sensor was lost", Samples: 2 } l1) && l1.Detail.StartsWith("2 times") && l1.TimeS is >= 6.9 and <= 7.2, "ethanol: the log check counts how often the sensor was lost, and says where first");
        check(Judge(over) is (CheckState.Found, { Title: "More ethanol than the tune allows" } l2) && l2.Detail.StartsWith("Up to 50%"), "ethanol: and finds too much ethanol");
        check(Judge(Drive(60, _ => (2500, "10", "0"))) is (CheckState.Found, { Title: "The ethanol sensor never gave a reading" } l3) && l3.Detail.Contains("10%") && Judge(Drive(10, _ => (2500, "10", "0"))).State == CheckState.Passed && Judge(Drive(60, t => (2500, "26", t < 6 ? "0" : "1"))).State == CheckState.Passed,
            "ethanol: and a sensor that never gave a reading, but not the first seconds of a drive");
    }
}
