using System.Text;
using RayTuned.Core;

/// <summary>
/// Cars that don't say everything about themselves. One 2016 WRX answers with a VIN of zeros. RayTunes for Android took the size of
/// the ROM from the VIN, so reading that car stopped at the end of its 2 MB. Here the calibration decides, and when the ECU doesn't
/// give one either, its ECU ID.
/// </summary>
static class NoVinChecks
{
    private const string Zeros = "00000000000000000";

    /// <summary>A pretend car that says what it's told to about itself. A null one is refused, and the first <paramref name="lost"/> questions about the calibration get no answer.</summary>
    private static EcuSession Car(byte[] rom, string? vin, string? cal, string? ecuId, bool ssm = false, int lost = 0)
    {
        byte[] Text(byte pid, string? s) => s == null ? new byte[] { 0x7F, 0x09, 0x12 } : new byte[] { 0x49, pid, 1 }.Concat(Encoding.ASCII.GetBytes(s)).ToArray();
        var ecu = new SimulatedEcu(() => rom)
        {
            EngineRpm = 0, NoSsm = !ssm,
            Answer = q => q switch
            {
                [0x09, 0x02] => Text(2, vin),
                [0x09, 0x04] => lost-- > 0 ? Array.Empty<byte>() : Text(4, cal),
                [0x22, 0xF1, 0x82] => ecuId == null ? new byte[] { 0x7F, 0x22, 0x31 } : new byte[] { 0x62, 0xF1, 0x82 }.Concat(Convert.FromHexString(ecuId)).ToArray(),
                _ => null,
            },
        };
        var s = new EcuSession(new SimulatedTransport(ecu));
        s.ConnectAsync().GetAwaiter().GetResult();
        return s;
    }

    private static string? Why(Func<Task> act)
    {
        try { act().GetAwaiter().GetResult(); return null; }
        catch (Exception e) when (e is FlashException or RomReadException) { return e.Message; }
    }

    public static void Run(Action<bool, string> check)
    {
        const string twoCal = "LF75301K";
        var two = NewCars.Rom(twoCal);
        var late = NewCars.Rom("LF9G002T");
        var frs = NewCars.Rom("ZA1JB01C");

        // The list has to give one clear answer for every ID.
        check(EcuIds.Calibrations.Where(x => x.Value.Length > 0).All(x => EcuIds.CalibrationOf(x.Value) == x.Key), "no VIN: every stock ECU ID leads back to its own calibration");
        check(EcuIds.Calibrations.Where(x => x.Value.Length > 0).All(x => CalFamily.For(x.Key) != null), "no VIN: and every one of those is a kind of ECU RayTuned knows");
        check(EcuIds.CalibrationOf("a669b07007") == "LF75301K" && EcuIds.CalibrationOf("A669B07087") == null && EcuIds.CalibrationOf("A669B07107") == "LF75400K" && EcuIds.CalibrationOf(null) == null && EcuIds.CalibrationOf("") == null,
            "no VIN: only the exact ID counts, never a tuned one, and a similar one is another car's");

        // A VIN of zeros is no VIN.
        check(Obd2.IsFiller(Zeros) && Obd2.IsFiller("") && !Obd2.IsFiller(SimulatedEcu.Vin), "no VIN: zeros aren't a VIN");
        check(VehicleDetector.Detect(Zeros) is { Platform: Platform.Unknown, Name: "Unknown vehicle" }, "no VIN: zeros don't make it another make of car");
        foreach (var vin in new[] { Zeros, null })
            foreach (var (rom, cal) in new[] { (two, twoCal), (late, "LF9G002T") })
            {
                string what = $"no VIN: {(vin == null ? "none" : "zeros")}, {rom.Length / 1024 / 1024.0:0.#} MB";
                var s = Car(rom, vin, cal, null);
                check(s.Info is { Vin: null, CanRead: true, NoWrite: null, CalIdFromEcuId: false } i && i.CalId == cal && i.Vehicle.Platform == Platform.Unknown, $"{what}: connects by its calibration");
                var b = s.BackupRomAsync().GetAwaiter().GetResult();
                check(b.StoppedAt == null && b.Rom.AsSpan().SequenceEqual(rom), $"{what}: the whole ROM is read");
                check(Why(() => EcuFlasher.FlashAsync(s, (byte[])rom.Clone(), b, 13.0)) == null, $"{what}: and written");
            }

        // No calibration either: the ECU ID says what it is.
        foreach (var (rom, id, cal) in new[] { (two, EcuIds.ForCalibration(twoCal)!, twoCal), (late, EcuIds.ForCalibration("LF9G002T")!, "LF9G002T") })
        {
            string what = $"no calibration: {rom.Length / 1024 / 1024.0:0.#} MB";
            foreach (var blank in new[] { null, "00000000", "????????" })
            {
                var s = Car(rom, Zeros, blank, id);
                check(s.Info is { CalIdFromEcuId: true, CanRead: true, NoWrite: null } i && i.CalId == EcuIds.CalibrationOf(id) && i.Layout == RomLayout.For(rom), $"{what}: found by its ECU ID ({blank ?? "no answer"})");
                if (blank != null) continue;
                var b = s.BackupRomAsync().GetAwaiter().GetResult();
                check(b.StoppedAt == null && b.Rom.AsSpan().SequenceEqual(rom), $"{what}: the whole ROM is read, though the plain read is refused");
                var other = rom == two ? late : two;
                check(Why(() => EcuFlasher.FlashAsync(s, (byte[])other.Clone(), null, 13.0, allowDifferentCalId: true)) is { } no && no.Contains("Nothing was changed") && no.Contains("different kind of ECU"), $"{what}: a file for another kind of ECU is still refused");
            }
        }
        {
            // The ID belongs to another calibration than the file, on the same kind of ECU.
            var s = Car(late, Zeros, null, EcuIds.ForCalibration("LF9G003T"));
            check(s.Info?.CalId == "LF9G003T" && Why(() => EcuFlasher.FlashAsync(s, (byte[])late.Clone(), null, 13.0)) is { } no && no.Contains("LF9G003T") && no.Contains("Nothing was changed"), "no calibration: a file for another calibration is refused, which it couldn't be before");
        }
        check(Car(late, Zeros, "LF9G002T", "A669B07007").Info is { CalId: "LF9G002T", CalIdFromEcuId: false }, "no calibration: what the ECU says comes first");
        check(Car(late, null, "LF9G002T", null, lost: 1).Info is { CalId: "LF9G002T", CalIdFromEcuId: false }, "no calibration: a lost answer is asked for again");
        check(Car(frs, "JF1ZCAC16G9SIM001", null, null).Info is { CalId: null, Layout.Id: "fa20d" }, "no calibration: a BRZ still goes by its VIN");

        // An ID it can't place: no guess, and the reason says what's missing.
        foreach (var id in new[] { "A669B07087", "FFFFFFFF07" })
        {
            var s = Car(two, Zeros, null, id);
            check(s.Info is { CalId: null, Layout: null, CalIdFromEcuId: false } && Why(() => s.BackupRomAsync()) is { } why && why.Contains(id) && why.Contains("Nothing in the car changed"), $"no calibration: {id} isn't guessed at, and the reason names it");
            var open = Car(two, Zeros, null, id, ssm: true);
            check(open.BackupRomAsync().GetAwaiter().GetResult().Rom.AsSpan().SequenceEqual(two), $"no calibration: {id} is still read the plain way if the ECU allows it");
        }
        check(Why(() => Car(two, Zeros, "QQ123456", "A669B07007").BackupRomAsync()) is { } unknown && unknown.Contains("QQ123456"), "no calibration: one RayTuned doesn't know is named too");

        History(check, two, late);
    }

    private static void History(Action<bool, string> check, byte[] two, byte[] late)
    {
        check(LogMeta.EndOf(Zeros) == null && LogMeta.EndOf("000000") == null && LogMeta.EndOf(SimulatedEcu.Vin) == SimulatedEcu.Vin[^6..], "no VIN: zeros aren't kept as the end of a VIN");
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-novin-" + Guid.NewGuid().ToString("N"));
        try
        {
            var h = new TuneHistory(dir);
            h.Add(HistoryKind.Read, two, "a.bin", "Unknown vehicle", Zeros);
            h.Add(HistoryKind.Read, late, "b.bin", "Unknown vehicle", null);
            var cars = h.Cars();
            check(cars.Count == 2 && cars.Any(c => c is { Key: "cal:LF9G002T", Name: "Unknown vehicle, LF9G002T" }), "no VIN: two such cars don't share a history, and the names tell them apart");

            // What an earlier version kept.
            var list = Path.Combine(dir, "history.json");
            File.WriteAllText(list, File.ReadAllText(list).Replace("\"VinEnd\": null", "\"VinEnd\": \"000000\""));
            check(File.ReadAllText(list).Contains("000000") && new TuneHistory(dir).Cars() is { Count: 2 } old && old.All(c => c.Key.StartsWith("cal:") && !c.Name.Contains("VIN")), "no VIN: a history from before is sorted out too");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
