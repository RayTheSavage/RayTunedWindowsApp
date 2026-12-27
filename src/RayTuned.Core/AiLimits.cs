using System.Globalization;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>The jobs a revision can do. One revision does one of them, so the next log says what helped or hurt.</summary>
public enum AiKind { None, Maf, Fueling, Timing, Boost }

/// <summary>The car's parts and fuel, as its owner filled them in. Sent to the AI, so nothing here names the owner or the car.</summary>
public sealed record AiCar
{
    public string Fuel { get; set; } = "";
    public string Intake { get; set; } = "";
    public string Solenoid { get; set; } = "";
    public string JPipe { get; set; } = "";
    public string Intercooler { get; set; } = "";
    public string Injectors { get; set; } = "";
    public string Other { get; set; } = "";
    /// <summary>A wideband of its own, apart from the factory sensor. Without one there's no leaning out and no MAF change in boost.</summary>
    public bool Wideband { get; set; }

    public bool Filled => new[] { Fuel, Intake, Solenoid, JPipe, Intercooler, Injectors, Other }.Any(s => !string.IsNullOrWhiteSpace(s));
}

/// <summary>A log the AI helper can see, with what RayTuned makes of it. <see cref="Other"/> names another tune that was written to the car
/// between the open one being saved and this log, if RayTuned knows of one: the log shows that tune, not the open one.</summary>
public sealed record AiLog(string Name, DateTime When, string? CalId, LoggedData Data, LogVerdict Verdict, string? Other = null);

/// <summary>One cell of a proposed change. <see cref="New"/> is what the ROM can really hold.</summary>
public sealed record AiCell(int Index, double Old, double New);

/// <summary>A proposed change to one table, with the AI's reason.</summary>
public sealed record AiTableChange(string Table, string Reason, IReadOnlyList<AiCell> Cells);

/// <summary>Whether a proposed change is allowed. <see cref="Problems"/> say what's wrong and what would be allowed.</summary>
public sealed record AiRuling(AiKind Kind, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings, bool Adds)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// What the AI helper may change, held here whatever the AI says. Taking power out is allowed at any time. Putting it in takes a
/// log of this very revision with three clean pulls, data in the cells, and small steps. Steps are measured from the tune as it was
/// opened or last saved, so asking twice doesn't get twice as much.
/// </summary>
public static class AiLimits
{
    public const double TimingStepDeg = 1.0, TimingCutDeg = 5.0;
    public const double BoostStepPsi = 1.0, BoostTopPsi = 19.0, BoostFromRpm = 3000;
    public const double DutyStep = 5, DutyMaxOverInitial = 10;
    public const double MafStepPct = 10, MafFreeVolts = 2.6, MafCruiseVolts = 3.0, MafWidebandUpPct = 5, MafWidebandDownPct = 3, MafEdgePct = 2;
    public const double RicherStepAfr = 1.0, LeanerStepAfr = 0.3, RichestAfr = 10.5, LeanestLoadedAfr = 11.5;
    /// <summary>Full-throttle readings a cell, or one beside it, needs before power may be added there.</summary>
    public const int MinSamples = 5;

    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Primary = new(@"^Primary Ignition \(TGV (Open|Closed), AVCS (Active|Inactive)\)$", Rx);
    private static readonly Regex Advance = new(@"^Knock Correction Advance Max (A|B) \(TGV (Open|Closed)\)$", Rx);
    private static readonly Regex Fuel = new(@"^Primary Open Loop Fueling( \((TGV (Open|Closed), AVCS (Active|Inactive)|Alternate|TGV/AVCS Group, Alternate)\))?$", Rx);
    private const string Delay = "Open Loop Delay Load Threshold";
    private const string Target = "Target Boost", Limit = "Boost Limit", Overboost = "Overboost Limit", DutyInitial = "Wastegate Duty Initial", DutyMax = "Wastegate Duty Maximum";
    private const string Proportional = "Boost Proportional", IntegralUp = "Boost Integral Step (Positive Error)", IntegralDown = "Boost Integral Step (Negative Error)";
    private static readonly string[] BoostTables = { Target, Limit, Overboost, DutyInitial, DutyMax, Proportional, IntegralUp, IntegralDown };

    /// <summary>Which job a table belongs to, or None if the AI helper may not change it.</summary>
    public static AiKind KindOf(string table) =>
        table == "MAF Sensor Scaling" ? AiKind.Maf
        : Primary.IsMatch(table) || Advance.IsMatch(table) ? AiKind.Timing
        : Fuel.IsMatch(table) || table == Delay ? AiKind.Fueling
        : BoostTables.Contains(table) ? AiKind.Boost : AiKind.None;

    public static string Name(AiKind k) => k switch { AiKind.Maf => "MAF", AiKind.Fueling => "fueling", AiKind.Timing => "timing", AiKind.Boost => "boost control", _ => "other" };

    /// <summary>Why the AI helper won't change this tune at all, or null if it may.</summary>
    public static string? WhyNot(TuneDocument doc)
    {
        var id = doc.Definition.RomId;
        bool wrx = string.Equals(id.Model?.Trim(), "WRX", StringComparison.OrdinalIgnoreCase) && id.Submodel?.Contains("2.0 DIT", StringComparison.OrdinalIgnoreCase) == true
            && int.TryParse(id.Year, out int y) && y is >= 2015 and <= 2021;
        if (!wrx) return $"The AI helper only changes tunes for the 2015–2021 WRX (2.0 L FA20DIT) so far. This ROM is {(id.CarText.Length > 0 ? id.CarText : "for another car")}. It can still read the tables and logs and explain them.";
        return doc.CanEdit ? null : "This ROM is view-only, so nothing in it can be changed.";
    }

    /// <summary>The tables of this ROM the AI helper may change.</summary>
    public static IReadOnlyList<string> Allowed(TuneDocument doc) =>
        doc.Definition.Tables.Select(t => t.Name).Distinct().Where(n => KindOf(n) != AiKind.None && doc.Table(n) != null).OrderBy(KindOf).ThenBy(n => n, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Judges a change. <paramref name="doc"/> is the tune as it is now, <paramref name="saved"/> is when it was saved, <paramref name="evidence"/>
    /// the logs the change is based on and <paramref name="others"/> every log that can be seen, so a bad one can't be left out.
    /// </summary>
    public static AiRuling Judge(TuneDocument doc, IReadOnlyList<AiTableChange> changes, AiCar car, DateTime? saved, IReadOnlyList<AiLog> evidence, IReadOnlyList<AiLog> others) =>
        new Case(doc, changes, car, saved, evidence, others).Judge();

    // ------------------------------------------------------------ names of cells

    /// <summary>A cell the way a tuner would say it: "4400 rpm, 2.46 g/rev".</summary>
    public static string Cell(RomTable t, byte[] rom, int index)
    {
        static string At(TableAxis? a, byte[] rom, int k)
        {
            if (a == null) return "";
            var l = a.Labels(rom);
            string unit = a.Units.Length > 0 ? a.Units : Regex.Match(a.Name, @"\(([^)]+)\)\s*$").Groups[1].Value;
            return k < l.Length ? $"{l[k]} {(unit.Equals("RPM", StringComparison.OrdinalIgnoreCase) ? "rpm" : unit)}".Trim() : "";
        }
        return string.Join(", ", new[] { At(t.Y, rom, index / t.Cols), At(t.X, rom, index % t.Cols) }.Where(s => s.Length > 0));
    }

    private static string N(double v, string f = "0.##") => v.ToString(f, CultureInfo.InvariantCulture);

    /// <summary>A change with its sign: "+1.5", "-0.4" or "0".</summary>
    internal static string Signed(double v, int digits = 1) => Math.Round(v, digits) is var r && r == 0 ? "0" : r.ToString((digits == 1 ? "+0.0;-0.0" : "+0.###;-0.###"), CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ one case

    private sealed class Case
    {
        private readonly TuneDocument _doc, _after;
        private readonly IReadOnlyList<AiTableChange> _changes;
        private readonly AiCar _car;
        private readonly DateTime? _saved;
        private readonly IReadOnlyList<AiLog> _evidence, _others;
        private readonly List<string> _problems = new(), _warnings = new();
        /// <summary>What puts power in, in words. Any of it needs a clean log.</summary>
        private readonly List<string> _adds = new();

        public Case(TuneDocument doc, IReadOnlyList<AiTableChange> changes, AiCar car, DateTime? saved, IReadOnlyList<AiLog> evidence, IReadOnlyList<AiLog> others) =>
            (_doc, _after, _changes, _car, _saved, _evidence, _others) = (doc, doc.Copy(), changes, car, saved, evidence, others);

        /// <summary>One table: saved, now, and as proposed.</summary>
        private sealed record View(RomTable T, double[] Saved, double[] Now, double[] New, double[] Stock)
        {
            /// <summary>Half of the smallest step the ROM can store there, so rounding isn't read as a change.</summary>
            public double Eps(int i) => Math.Min(T.Codec.SmallestStep(Saved[i]) * 0.5, 0.05) + 1e-9;
            public bool Raised(int i) => New[i] > Now[i] + Eps(i) && New[i] > Saved[i] + Eps(i);
            public bool Lowered(int i) => New[i] < Now[i] - Eps(i) && New[i] < Saved[i] - Eps(i);
            public bool Moved(int i) => Math.Abs(New[i] - Now[i]) > 1e-9;
        }

        private View Of(string name)
        {
            var t = _after.Table(name)!;
            return new(t, t.Codec.Read(_doc.Comparable(_doc.Saved)), t.Codec.Read(_doc.Work), t.Codec.Read(_after.Work), t.Codec.Read(_doc.Reference));
        }

        private AiRuling Done(AiKind kind) => new(kind, _problems, _warnings, _adds.Count > 0);

        public AiRuling Judge()
        {
            if (WhyNot(_doc) is { } no) { _problems.Add(no); return Done(AiKind.None); }
            if (_changes.Count == 0) { _problems.Add("There's nothing in this change."); return Done(AiKind.None); }

            foreach (var c in _changes)
                if (KindOf(c.Table) == AiKind.None || _doc.Table(c.Table) == null)
                    _problems.Add($"\"{c.Table}\" isn't a table the AI helper may change. It may change: {string.Join("; ", Allowed(_doc))}.");
            if (_problems.Count > 0) return Done(AiKind.None);

            var kinds = _changes.Select(c => KindOf(c.Table)).Distinct().ToList();
            if (kinds.Count > 1) { _problems.Add($"One revision does one job, and this one mixes {string.Join(" and ", kinds.Select(Name))}. Propose them one at a time, with a log in between."); return Done(AiKind.None); }
            var kind = kinds[0];
            if (Unsaved().Where(t => KindOf(t) != kind).ToList() is { Count: > 0 } mixed)
                _problems.Add($"This revision already has changes that aren't {Name(kind)}: {string.Join("; ", mixed.Take(4))}{(mixed.Count > 4 ? $"; and {mixed.Count - 4} more" : "")}. The user has to save them as a revision of their own and log it, or undo them, first.");

            foreach (var c in _changes)
            {
                try { _after.SetValues(_after.Table(c.Table)!, c.Cells.Select(x => (x.Index, x.New)).ToList(), "AI helper"); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { _problems.Add($"{c.Table}: {e.Message}"); }
            }
            if (_problems.Count > 0) return Done(kind);
            if (_after.Work.AsSpan().SequenceEqual(_doc.Work)) { _problems.Add("This wouldn't change anything: the cells already hold those values, or the step is smaller than the ROM can store. read_table gives the smallest step."); return Done(kind); }

            var names = _changes.Select(c => c.Table).Distinct().ToList();
            switch (kind)
            {
                case AiKind.Maf: Maf(Of(names[0])); break;
                case AiKind.Fueling: foreach (var n in names) Fueling(Of(n)); break;
                case AiKind.Timing: Timing(names); break;
                case AiKind.Boost: foreach (var n in names) Boost(Of(n)); break;
            }
            if (_adds.Count > 0) NeedsCleanLogs();

            var monitors = TuneChecks.UnmatchedMonitors(_doc);
            foreach (var m in TuneChecks.UnmatchedMonitors(_after).Except(monitors)) _problems.Add($"{m}: it has a Monitor copy that has to stay the same.");
            var old = TuneChecks.Run(_doc, _doc.Saved);
            _warnings.AddRange(TuneChecks.Run(_after, _doc.Saved).Except(old));
            foreach (var l in _evidence.Where(l => l.CalId == null)) _warnings.Add($"{l.Name} doesn't say which calibration it was recorded on. Make sure it's this car, on this revision.");
            if (_evidence.Count == 0) _warnings.Add("The AI didn't name a log for this change.");
            else if (_doc.MapsOn) _warnings.Add($"Map switching is on, and a log doesn't say which map it was driven on. This changes map 1. Accept it only if the log was driven on map 1{(_doc.FlexOn ? ", with too little ethanol in the tank to mix in the ethanol map" : "")}.");
            return Done(kind);
        }

        /// <summary>Tables with changes that haven't been saved.</summary>
        private IEnumerable<string> Unsaved()
        {
            var saved = _doc.Comparable(_doc.Saved);
            if (_doc.Added is { } added && (!added.Present(_doc.Saved) || added.PhoneIn(_doc.Saved) != _doc.PhoneRpm || added.OneForAllIn(_doc.Saved) != _doc.OnePhoneRpm || (_doc.MapsOn && _doc.MapSwitching!.FlexSettingsIn(_doc.Saved) != _doc.Flex))) yield return added.Name.ToLowerInvariant();
            if (_doc.Light is { } light && light.StateOf(_doc.Saved) != _doc.LightState) yield return light.Name;
            if (_doc.Pops is { } pops && pops.LevelIn(_doc.Saved) != _doc.PopsNow) yield return PopsAndBangs.Name.ToLowerInvariant();
            foreach (var d in _doc.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()))
            {
                if (_doc.IsSwitch(d)) { if (_doc.Switch(d.Name) is { } s && s.Address >= 0 && s.Address + s.Length <= _doc.Work.Length && !_doc.Work.AsSpan(s.Address, s.Length).SequenceEqual(_doc.Saved.AsSpan(s.Address, s.Length))) yield return d.Name; }
                else if (_doc.Table(d.Name)?.Codec is { } c && c.Address >= 0 && c.Address + c.Size <= _doc.Work.Length && !c.Same(_doc.Work, saved)) yield return d.Name;
            }
        }

        /// <summary>One problem for all the cells that share it, with the first few named.</summary>
        private void Refuse(RomTable t, IEnumerable<int> cells, string why, Func<int, string>? more = null)
        {
            var l = cells.ToList();
            if (l.Count == 0) return;
            string At(int i) => Cell(t, _after.Work, i) + (more != null ? $" ({more(i)})" : "");
            _problems.Add($"{t.Name}, {string.Join("; ", l.Take(3).Select(At))}{(l.Count > 3 ? $"; and {l.Count - 3} more" : "")}: {why}");
        }

        private static IEnumerable<int> All(View v) => Enumerable.Range(0, v.T.Cells);

        // ------------------------------------------------------------ evidence

        /// <summary>A log belongs to this revision if it was recorded after the tune was saved, on the same calibration.</summary>
        private string? NotThis(AiLog l)
        {
            var cal = (_doc.Status.CalId ?? _doc.Definition.RomId.XmlId).Trim();
            if (l.CalId is { Length: > 0 } c && !c.Trim().Equals(cal, StringComparison.Ordinal)) return $"{l.Name} was recorded on calibration {c.Trim()}, and this tune is {cal}.";
            if (_saved is { } s && l.When < s) return $"{l.Name} was recorded {Stamp(l.When)}, before this revision was saved ({Stamp(s)}), so it shows an older tune.";
            if (l.Other is { } o) return $"{l.Name} was recorded with {o} in the car, not this tune.";
            return null;
        }

        private static string Stamp(DateTime t) => t.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

        /// <summary>The bad logs of this revision, whether or not the AI mentioned them.</summary>
        private List<AiLog> Bad() => _evidence.Concat(_others).DistinctBy(l => l.Name).Where(l => l.Verdict.Bad && NotThis(l) == null).ToList();

        private void NeedsCleanLogs()
        {
            string what = $"This adds {string.Join(" and ", _adds.Distinct())}";
            if (_evidence.Count == 0) { _problems.Add($"{what}, so it has to name the logs it's based on in evidence_logs."); return; }
            if (_saved == null) _problems.Add($"{what}, but RayTuned can't tell when this tune was saved. The user has to save it as a file first, flash it, and log it.");
            var wrong = _evidence.Select(NotThis).OfType<string>().ToList();
            _problems.AddRange(wrong);
            foreach (var l in Bad()) _problems.Add($"{what}, but {l.Name} says \"{l.Verdict.Title}\": {l.Verdict.Reasons.FirstOrDefault()} Until that's put right, only changes that take power out are allowed.");
            var good = _evidence.Where(l => NotThis(l) == null && !l.Verdict.Bad).ToList();
            int clean = good.Sum(l => l.Verdict.CleanPulls);
            if (wrong.Count == 0 && Bad().Count == 0 && clean < LogVerdict.PullsNeeded)
                _problems.Add($"{what}, which takes {LogVerdict.PullsNeeded} clean pulls on this revision. {(clean == 0 ? "There are none" : clean == 1 ? "There is one" : $"There are {clean}")} in {string.Join(", ", _evidence.Select(l => l.Name))}.{Why()}");

            string Why()
            {
                var w = _evidence.SelectMany(l => l.Verdict.Pulls).Where(p => !p.Clean).Select(p => p.Why).Distinct().Take(3).ToList();
                return w.Count > 0 ? $" Pulls that didn't count: {string.Join(", ", w)}." : "";
            }
        }

        /// <summary>Full-throttle readings of this revision's logs, put on the cells of a table: how many, and the deepest knock correction.</summary>
        private (int[,] Count, double[,] Worst) OnCells(RomTable t)
        {
            var count = new int[t.Rows, t.Cols];
            var worst = new double[t.Rows, t.Cols];
            var loc = new CellLocator(t, _doc.Work);
            foreach (var l in _evidence.Where(l => NotThis(l) == null))
                for (int r = 0; r < l.Data.RowCount; r++)
                {
                    if (!l.Data.IsWideOpen(r) || loc.Locate(role => l.Data.Get(role, r)) is not { } c) continue;
                    count[c.Row, c.Col]++;
                    worst[c.Row, c.Col] = Math.Min(worst[c.Row, c.Col], Math.Min(l.Data.Get("fbkc", r) ?? 0, l.Data.Get("flkc", r) ?? 0));
                }
            return (count, worst);
        }

        /// <summary>Power goes in only where the log has been, with nothing pulled there: that cell or one beside it.</summary>
        private void NeedsData(RomTable t, IReadOnlyList<int> cells)
        {
            if (cells.Count == 0 || _evidence.All(l => NotThis(l) != null)) return;
            var (count, worst) = OnCells(t);
            IEnumerable<(int R, int C)> Near(int i)
            {
                for (int r = Math.Max(0, i / t.Cols - 1); r <= Math.Min(t.Rows - 1, i / t.Cols + 1); r++)
                    for (int c = Math.Max(0, i % t.Cols - 1); c <= Math.Min(t.Cols - 1, i % t.Cols + 1); c++) yield return (r, c);
            }
            Refuse(t, cells.Where(i => !Near(i).Any(x => count[x.R, x.C] >= MinSamples)), "the log has no full-throttle readings there. Add only where the car has been; log_on_table shows where that is.");
            Refuse(t, cells.Where(i => Near(i).Any(x => worst[x.R, x.C] <= -0.3)), "the ECU is pulling timing there or right beside it, so nothing may be added.");
        }

        // ------------------------------------------------------------ timing

        /// <summary>A table by rpm and load, read between its cells the way the ECU does.</summary>
        private sealed class Map
        {
            public readonly double[] Rpm, Load, V;
            private readonly int _cols;
            public Map(RomTable t, byte[] rom, double[] v) => (Rpm, Load, V, _cols) = (t.Y!.Values(rom)!, t.X!.Values(rom)!, v, t.Cols);

            private static (int I, double F) Find(double[] a, double x)
            {
                if (x <= a[0]) return (0, 0);
                for (int i = 1; i < a.Length; i++) if (x <= a[i]) return (i - 1, a[i] > a[i - 1] ? (x - a[i - 1]) / (a[i] - a[i - 1]) : 0);
                return (a.Length - 1, 0);
            }

            public double At(double rpm, double load)
            {
                var (r, fr) = Find(Rpm, rpm); var (c, fc) = Find(Load, load);
                double Get(int i, int j) => V[Math.Min(i, Rpm.Length - 1) * _cols + Math.Min(j, Load.Length - 1)];
                return (Get(r, c) * (1 - fc) + Get(r, c + 1) * fc) * (1 - fr) + (Get(r + 1, c) * (1 - fc) + Get(r + 1, c + 1) * fc) * fr;
            }
        }

        private static bool ByRpmAndLoad(RomTable t) => CellTracking.Classify(t.Y) == AxisKind.Rpm && CellTracking.Classify(t.X) == AxisKind.Load;

        private void Timing(List<string> names)
        {
            foreach (var n in names.Where(n => !ByRpmAndLoad(_after.Table(n)!)).ToList()) { _problems.Add($"{n}: RayTuned can't read this table's rpm and load axes, so it can't check the change."); return; }

            foreach (var n in names)
            {
                var v = Of(n);
                if (n.StartsWith("Knock Correction Advance Max B", StringComparison.OrdinalIgnoreCase)) Refuse(v.T, All(v).Where(v.Raised), "this table may only go down. Add timing in Primary Ignition.");
                if (!Primary.IsMatch(n)) continue;
                // Rows that rise with load would add timing as the engine works harder, most of all when DAM has dropped.
                var rising = new List<int>();
                for (int r = 0; r < v.T.Rows; r++)
                    for (int c = 1; c < v.T.Cols; c++)
                    {
                        int i = v.T.Index(r, c), left = i - 1;
                        if ((v.Moved(i) || v.Moved(left)) && v.New[i] - v.New[left] > Math.Max(0, v.Now[i] - v.Now[left]) + v.Eps(i)) rising.Add(i);
                    }
                Refuse(v.T, rising, "timing would go up as load goes up. It has to stay flat or fall along a row, so take the same amount out of the cells at higher load too.");
            }

            // What the engine fires is Primary Ignition plus the knock advance, so the two are added up before the step is measured.
            foreach (var state in new[] { "Open", "Closed" })
            {
                var advances = new[] { "A", "B" }.Select(x => $"Knock Correction Advance Max {x} (TGV {state})").Where(n => _after.Table(n) is { } t && ByRpmAndLoad(t)).ToList();
                foreach (var cam in new[] { "Active", "Inactive" })
                {
                    string primary = $"Primary Ignition (TGV {state}, AVCS {cam})";
                    if (_after.Table(primary) is not { } pt || !ByRpmAndLoad(pt) || !names.Any(n => n == primary || advances.Contains(n))) continue;
                    // How far each table moves from the saved tune, and from the tune as it is now. A lower knock advance doesn't make up for
                    // more Primary Ignition: the advance goes away when DAM drops, and what's in Primary Ignition stays.
                    List<Map> Moves(Func<View, double[]> from, bool all = false) => advances.Prepend(primary).Select(n => { var v = Of(n); var f = from(v); return new Map(v.T, _after.Work, v.New.Select((x, i) => all || n == primary ? x - f[i] : Math.Max(0, x - f[i])).ToArray()); }).ToList();
                    List<Map> total = Moves(v => v.Saved), step = Moves(v => v.Now), whole = Moves(v => v.Saved, true);
                    (double Rpm, double Load, double Deg)? most = null, least = null;
                    foreach (double rpm in total.SelectMany(m => m.Rpm).Distinct())
                        foreach (double load in total.SelectMany(m => m.Load).Distinct())
                        {
                            double cut = -whole.Sum(m => m.At(rpm, load));
                            if (cut > TimingCutDeg + 0.2 && cut > (least?.Deg ?? 0)) least = (rpm, load, cut);
                            double deg = total.Sum(m => m.At(rpm, load));
                            if (deg > 0.05 && step.Sum(m => m.At(rpm, load)) > 0.05 && deg > (most?.Deg ?? 0)) most = (rpm, load, deg);
                        }
                    if (least is { } y)
                        _problems.Add($"{(names.Contains(primary) ? primary : names[0])}: this takes {N(y.Deg)}° out at {N(y.Rpm, "0")} rpm, {N(y.Load)} g/rev. Late timing makes the exhaust very hot, so the most one revision may take out is {N(TimingCutDeg, "0")}°. If it knocks that badly, the user should go back to the last clean revision and look for a cause.");
                    if (most is not { } x) continue;
                    _adds.Add("timing");
                    if (x.Deg > TimingStepDeg + 0.06)   // three of the ROM's steps are 1.05°
                        _problems.Add($"{(names.Contains(primary) ? primary : names[0])}: this adds {N(x.Deg)}° at {N(x.Rpm, "0")} rpm, {N(x.Load)} g/rev, counting Primary Ignition and the knock advance together. The most one revision may add is {N(TimingStepDeg, "0.0")}°.");
                    foreach (var n in advances.Prepend(primary).Where(names.Contains))
                    {
                        var v = Of(n);
                        double[] rpm = v.T.Y!.Values(_after.Work)!, load = v.T.X!.Values(_after.Work)!;
                        NeedsData(v.T, All(v).Where(i => v.Raised(i) && total.Sum(m => m.At(rpm[i / v.T.Cols], load[i % v.T.Cols])) > 0.05).ToList());
                    }
                }
            }
            for (int i = _problems.Count - 1; i > 0; i--) if (_problems.IndexOf(_problems[i]) < i) _problems.RemoveAt(i);   // the cams' two tables can say the same thing
        }

        // ------------------------------------------------------------ boost

        private static double? Psi(double v, string units) => TuneChecks.KpaAbs(v, units) is double k ? (k - 101.325) * 0.1450377 : null;

        /// <summary>The highest Target Boost of the change at an engine speed, in psi.</summary>
        private double? TopTarget(double rpm)
        {
            if (_after.Table(Target) is not { } t || CellTracking.Classify(t.Y) != AxisKind.Rpm) return null;
            double[] ys = t.Y!.Values(_after.Work)!, v = t.Codec.Read(_after.Work);
            double Row(int r) => Enumerable.Range(0, t.Cols).Max(c => Psi(v[t.Index(r, c)], t.Codec.Units) ?? double.NaN);
            if (rpm <= ys[0]) return Row(0);
            for (int i = 1; i < ys.Length; i++) if (rpm <= ys[i]) return Row(i - 1) + (Row(i) - Row(i - 1)) * (rpm - ys[i - 1]) / (ys[i] - ys[i - 1]);
            return Row(ys.Length - 1);
        }

        private void Boost(View v)
        {
            var t = v.T;
            if (t.Name is Proportional or IntegralUp or IntegralDown) { Feedback(v); return; }
            var raised = All(v).Where(v.Raised).ToList();
            if (raised.Count == 0) return;
            if (CellTracking.Classify(t.Y) != AxisKind.Rpm) { _problems.Add($"{t.Name}: RayTuned can't read this table's rpm axis, so it can't check the change."); return; }
            var rpm = t.Y!.Values(_after.Work)!;
            double Rpm(int i) => rpm[i / t.Cols];
            _adds.Add("boost");
            Refuse(t, raised.Where(i => Rpm(i) < BoostFromRpm - 1), $"nothing may be raised below {BoostFromRpm:0} rpm. High load at low rpm is where these engines break.");

            if (t.Name is DutyInitial or DutyMax)
            {
                Refuse(t, raised.Where(i => v.New[i] - v.Saved[i] > DutyStep + 0.05), $"the most one revision may add is {DutyStep:0} points of duty.", i => $"+{N(v.New[i] - v.Saved[i], "0.0")}");
                if (t.Name == DutyMax && _after.Table(DutyInitial) is { } it && it.Cells == t.Cells)
                {
                    var initial = it.Codec.Read(_after.Work);
                    Refuse(t, raised.Where(i => v.New[i] - initial[i] > DutyMaxOverInitial + 0.05), $"the maximum may be at most {DutyMaxOverInitial:0} points above Wastegate Duty Initial.");
                }
                DutyIsNeeded(t, raised, Rpm);
                return;
            }
            if (Psi(0, t.Codec.Units) == null) { _problems.Add($"{t.Name}: RayTuned doesn't know the unit {t.Codec.Units}, so it can't check the change."); return; }
            double P(double x) => Psi(x, t.Codec.Units)!.Value;
            Refuse(t, raised.Where(i => P(v.New[i]) - P(v.Saved[i]) > BoostStepPsi + 0.08), $"the most one revision may add is {N(BoostStepPsi, "0.0")} psi.", i => $"+{N(P(v.New[i]) - P(v.Saved[i]), "0.0")} psi");
            double top = t.Name == Limit ? BoostTopPsi + 0.5 : BoostTopPsi;
            Refuse(t, raised.Where(i => P(v.New[i]) > top + 0.08), $"the AI helper stops at {N(top, "0.0")} psi.", i => $"{N(P(v.New[i]), "0.0")} psi");
            if (t.Name == Target) { HasBeen(t, raised, Rpm); return; }
            double over = t.Name == Limit ? 0.5 : 0;
            Refuse(t, raised.Where(i => TopTarget(Rpm(i)) is double m && P(v.New[i]) > m + over + 0.15), t.Name == Limit ? "Boost Limit may be at most 0.5 psi over Target Boost." : "Overboost Limit may be no higher than Target Boost, or the overboost cut comes too late.");
        }

        /// <summary>Full-throttle rows of this revision's logs near an engine speed, as boost less target.</summary>
        private List<double?> NearRpm(double rpm) =>
            _evidence.Where(l => NotThis(l) == null).SelectMany(l => Enumerable.Range(0, l.Data.RowCount).Where(r => l.Data.IsWideOpen(r) && Math.Abs((l.Data.Get("rpm", r) ?? -9999) - rpm) <= 300)
                .Select(r => l.Data.Get("boost", r) - l.Data.Get("targetBoost", r))).ToList();

        private void HasBeen(RomTable t, List<int> raised, Func<int, double> rpm)
        {
            if (_evidence.All(l => NotThis(l) != null)) return;
            Refuse(t, raised.Where(i => NearRpm(rpm(i)).Count < MinSamples).GroupBy(rpm).Select(g => g.First()), "the log has no full-throttle readings at that engine speed.");
        }

        /// <summary>More duty is for boost that falls short. Where it already reaches the target, more only overshoots.</summary>
        private void DutyIsNeeded(RomTable t, List<int> raised, Func<int, double> rpm)
        {
            if (_evidence.All(l => NotThis(l) != null)) return;
            HasBeen(t, raised, rpm);
            Refuse(t, raised.Where(i => NearRpm(rpm(i)).Where(x => x != null).ToList() is { Count: >= MinSamples } e && e.Average() >= 0).GroupBy(rpm).Select(g => g.First()), "boost already reaches the target at that engine speed, so more duty would only overshoot.");
        }

        private void Feedback(View v)
        {
            var (least, most, say) = v.T.Name switch
            {
                Proportional => (0.5, 1.0, "between half of the factory value and the factory value"),
                IntegralUp => (0.0, 1.0, "between zero and the factory value"),
                _ => (0.75, 1.25, "within a quarter of the factory value, because this is what pulls boost back down"),
            };
            Refuse(v.T, All(v).Where(v.Moved).Where(i =>
            {
                double s = v.Stock[i], tol = v.T.Codec.SmallestStep(s) + 1e-9;
                return Math.Abs(s) < 1e-9 ? Math.Abs(v.New[i]) > tol : v.New[i] < Math.Min(s * least, s * most) - tol || v.New[i] > Math.Max(s * least, s * most) + tol;
            }), $"it has to stay {say}.", i => $"factory {v.T.Codec.Format(v.Stock[i])}, asked for {v.T.Codec.Format(v.New[i])}");
            // A higher number is more duty for the same error, also on the side that takes duty away.
            if (All(v).Any(v.Raised)) _adds.Add("boost");
        }

        // ------------------------------------------------------------ fueling

        private void Fueling(View v)
        {
            var t = v.T;
            if (t.Name == Delay) { Refuse(t, All(v).Where(i => v.New[i] > v.Now[i] + v.Eps(i)), "this may only go down, so that the richer fuel starts sooner."); return; }
            if (!t.Codec.Units.Contains("AFR", StringComparison.OrdinalIgnoreCase)) { _problems.Add($"{t.Name}: it isn't in AFR ({t.Codec.Units}), so RayTuned can't check the change."); return; }
            Refuse(t, All(v).Where(i => v.Lowered(i) && v.Saved[i] - v.New[i] > RicherStepAfr + 0.06), $"the most one revision may richen is {N(RicherStepAfr, "0.0")} AFR.", i => $"-{N(v.Saved[i] - v.New[i])} AFR");
            Refuse(t, All(v).Where(i => v.Lowered(i) && v.New[i] < RichestAfr - 0.06), $"richer than {N(RichestAfr, "0.0")} AFR washes power away and the factory sensor can't check it.");

            var leaner = All(v).Where(v.Raised).ToList();
            if (leaner.Count == 0) return;
            _adds.Add("a leaner mixture");
            if (!_car.Wideband) { Refuse(t, leaner, "making it leaner takes a separate wideband, and the user says there isn't one. The factory sensor can read richer than the truth in boost."); return; }
            Refuse(t, leaner.Where(i => v.New[i] - v.Saved[i] > LeanerStepAfr + 0.06), $"the most one revision may lean out is {N(LeanerStepAfr, "0.0")} AFR.", i => $"+{N(v.New[i] - v.Saved[i])} AFR");
            Refuse(t, leaner.Where(i => v.New[i] > 14.76), "nothing may be leaner than 14.7 AFR.");
            if (ByRpmAndLoad(t))
            {
                var load = t.X!.Values(_after.Work)!;
                Refuse(t, leaner.Where(i => load[i % t.Cols] >= load.Max() * 0.55 && v.New[i] > LeanestLoadedAfr + 0.06), $"under load the leanest target allowed is {N(LeanestLoadedAfr, "0.0")} AFR.");
            }
            NeedsData(t, leaner);
        }

        // ------------------------------------------------------------ MAF

        private void Maf(View v)
        {
            var t = v.T;
            var volts = AutoTune.Axis(t)?.Values(_after.Work);
            if (volts == null || volts.Length != v.New.Length) { _problems.Add($"{t.Name}: RayTuned can't read the voltage axis, so it can't check the change."); return; }
            double Pct(int i) => v.Saved[i] != 0 ? (v.New[i] / v.Saved[i] - 1) * 100 : 0;

            var falls = All(v).Skip(1).Where(i => v.New[i] <= v.New[i - 1] && v.Saved[i] > v.Saved[i - 1]).ToList();
            Refuse(t, falls, "airflow has to keep rising with voltage.");
            Refuse(t, All(v).Where(i => v.Moved(i) && Math.Abs(Pct(i)) > MafStepPct + 0.05), $"the most one revision may move the curve is {MafStepPct:0}%.", i => $"{Signed(Pct(i))}%");

            // The fuel trims say how far off the curve is, so the change has to agree with them.
            var logs = _evidence.Where(l => NotThis(l) == null).ToList();
            if (_evidence.Count == 0) { _problems.Add("A MAF change has to name the log it's based on in evidence_logs."); return; }
            if (logs.Count == 0) { _problems.AddRange(_evidence.Select(NotThis).OfType<string>()); return; }
            var best = logs.Select(l => AutoTune.Suggest(t, _doc.Saved, l.Data)).OrderByDescending(r => r.UsedSamples).First();
            var said = new double[t.Cells];
            foreach (var c in best.Changes) said[t.Index(c.Row, c.Col)] = c.ChangePct;
            if (!best.HasChanges && !_car.Wideband) { _problems.Add($"The log doesn't call for a MAF change: {best.Message}"); return; }

            bool Boosted(int i) => volts[i] > MafCruiseVolts + 0.001;
            Refuse(t, All(v).Where(i => v.Moved(i) && !_car.Wideband && Boosted(i) && Math.Abs(Pct(i)) > 0.3), $"above {N(MafCruiseVolts, "0.0")} V the engine is in boost, and the curve can't be checked there without a separate wideband.");
            Refuse(t, All(v).Where(i => v.Moved(i) && !(_car.Wideband && volts[i] > MafFreeVolts) && !Boosted(i) && (Pct(i) < Math.Min(0, said[i]) - 1 || Pct(i) > Math.Max(0, said[i]) + 1)),
                "that isn't what the fuel trims in the log say.", i => $"asked for {Signed(Pct(i))}%, the trims say {Signed(said[i])}%");
            if (_car.Wideband)
            {
                Refuse(t, All(v).Where(i => v.Moved(i) && volts[i] > MafFreeVolts && Pct(i) > Math.Max(MafWidebandUpPct, said[i]) + 0.05), $"above {N(MafFreeVolts, "0.0")} V the most one revision may add is {MafWidebandUpPct:0}%.");
                Refuse(t, All(v).Where(i => v.Moved(i) && volts[i] > MafFreeVolts && Pct(i) < Math.Min(-MafWidebandDownPct, said[i]) - 0.05), $"above {N(MafFreeVolts, "0.0")} V the most one revision may take out is {MafWidebandDownPct:0}%, because a lower curve is leaner and fires more timing.");
            }
            // A block moved by one percentage with nothing blended leaves a kink the mixture stumbles over.
            Refuse(t, All(v).Skip(1).Where(i => (v.Moved(i) || v.Moved(i - 1)) && Math.Abs(Pct(i) - Pct(i - 1)) > Math.Max(MafEdgePct, Math.Abs(said[i] - said[i - 1]) + 0.5) + 0.05), $"this leaves a step in the curve. Neighbours may differ by {MafEdgePct:0} points, so blend the ends in.", i => $"{Signed(Pct(i - 1))}% beside {Signed(Pct(i))}%");

            if (All(v).Any(i => v.Lowered(i) && Pct(i) < -0.3))
            {
                if (Bad() is { Count: > 0 } bad) _problems.Add($"Lowering the curve leans the mixture and adds timing, and {bad[0].Name} says \"{bad[0].Verdict.Title}\": {bad[0].Verdict.Reasons.FirstOrDefault()} Put that right first.");
                if (All(v).Any(i => v.Lowered(i) && Boosted(i) && Pct(i) < -0.3)) _adds.Add("a leaner mixture and timing in boost");
                _warnings.Add("Lowering the MAF curve also lowers the load the ECU works out, which picks cells with more timing. Watch for knock on the next log.");
            }
        }
    }
}
